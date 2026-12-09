// J7 - Zone de sécurité autour de l'opérateur (surveillance continue, comme un vrai cobot : ISO/TS 15066).
// À chaque image : plus petite distance entre le BRAS (segments base → coude → poignet → pince)
// et le CORPS de l'ouvrier (mains, avant-bras, tête, buste).
//   distance ≥ ralentir           -> vitesse normale
//   arret < distance < ralentir   -> le cobot ralentit (plus il est près, plus il est lent)
//   distance ≤ arret              -> le cobot s'arrête ; il ne repart qu'au-delà de « redemarrage »
//                                    (marge : pas d'arrêt / redémarrage en rafale si l'ouvrier reste à la limite)
// Sert aussi à OrderVerifier (4e barrière) : où sera la pince si on exécute cet ordre ?
using UnityEngine;

[RequireComponent(typeof(Arm))]
public class ZoneSecurite : MonoBehaviour
{
    [Tooltip("En dessous : le cobot ralentit (m)")]
    public float ralentir = 0.5f;
    [Tooltip("En dessous : le cobot s'arrête (m)")]
    public float arret = 0.15f;
    [Tooltip("Après un arrêt, il ne repart qu'au-delà de cette distance (m) : marge de redémarrage")]
    public float redemarrage = 0.20f;
    [Tooltip("Vitesse minimale quand il ralentit (fraction)")]
    public float vitesseMin = 0.25f;

    [Header("Mesures (lecture seule)")]
    public float tempsPerdu;                          // secondes perdues à cause des ralentissements / arrêts (takt !)
    public int arrets;                                // nombre d'arrêts de protection
    public float distance = 99f;                      // distance actuelle bras ↔ ouvrier (m)
    public string pointsProches;                      // quelle partie du bras, quelle partie du corps
    public float plusPetite = 99f;                    // plus petite distance vue depuis le lancement
    [TextArea(2, 4)] public string plusPetiteQuand;   // à ce moment-là : où, ce que faisaient le bras et l'ouvrier
    public float facteur = 1f;                        // 1 = normal, 0 = arrêté

    public bool Arrete => facteur <= 0f;

    Arm arm;
    MqttLink lien;
    OuvrierMains mainsOuvrier;
    Transform[] corps;
    string[] nomsCorps;
    readonly Vector3[] bras = new Vector3[6];
    static readonly string[] nomsBras = { "épaule", "coude", "poignet 1", "poignet 2", "poignet 3", "pince" };
    static readonly HumanBodyBones[] os =
    {
        HumanBodyBones.RightHand, HumanBodyBones.LeftHand, HumanBodyBones.RightLowerArm, HumanBodyBones.LeftLowerArm,
        HumanBodyBones.Head, HumanBodyBones.UpperChest,
    };

    void Start()
    {
        arm = GetComponent<Arm>();
        lien = FindAnyObjectByType<MqttLink>();
        var ouvrier = FindAnyObjectByType<OuvrierTravail>();          // l'opérateur du poste (jumeau de la personne filmée)
        var anim = ouvrier != null ? ouvrier.GetComponent<Animator>() : null;
        mainsOuvrier = ouvrier != null ? ouvrier.GetComponent<OuvrierMains>() : null;
        if (anim == null || !anim.isHuman) { Debug.LogWarning("Zone de sécurité : ouvrier introuvable"); return; }
        corps = new Transform[os.Length];
        nomsCorps = new string[os.Length];
        for (int i = 0; i < os.Length; i++)
        {
            corps[i] = anim.GetBoneTransform(os[i]) ?? anim.GetBoneTransform(HumanBodyBones.Chest);
            nomsCorps[i] = os[i].ToString();
        }
    }

    void LateUpdate()                                  // après l'animation de l'ouvrier et le mouvement du bras
    {
        if (corps == null) return;
        PointsDuBras(bras);
        distance = PlusProche(bras, out pointsProches);
        if (distance < plusPetite)
        {
            plusPetite = distance;
            plusPetiteQuand = $"{Time.time:0.0} s : {pointsProches} ; bras [{string.Join(", ", System.Array.ConvertAll(arm.angles, a => a.ToString("0")))}]"
                            + $" ; ouvrier : {(mainsOuvrier != null ? mainsOuvrier.texte : "?")}";
        }

        bool etaitArrete = Arrete;
        float seuil = etaitArrete ? redemarrage : arret;  // arrêté : il faut s'éloigner plus pour repartir
        facteur = distance >= ralentir ? 1f
                : distance > seuil ? Mathf.Lerp(vitesseMin, 1f, (distance - arret) / (ralentir - arret))
                : 0f;
        tempsPerdu += (1f - facteur) * Time.deltaTime;  // (majorant : compté même quand le bras est immobile)
        if (Arrete && !etaitArrete)                    // on vient de s'arrêter : une alerte (pas une par image)
        {
            arrets++;
            string detail = $"ouvrier à {distance * 100f:0} cm ({pointsProches}) : arrêt de protection";
            Debug.LogWarning("Sécurité : " + detail);
            if (lien != null)
                lien.Publier("securite/alerte", JsonUtility.ToJson(new Alerte { type = "surete", detail = detail }));
        }
    }

    [System.Serializable] class Alerte { public string type; public string detail; }

    // Les 6 points du bras : 5 axes après la base + le bout de la pince
    void PointsDuBras(Vector3[] p)
    {
        for (int i = 1; i < 6; i++) p[i - 1] = arm.moteurs[i].position;
        p[5] = arm.moteurs[5].TransformPoint(0f, 0.12f, 0f);
    }

    // Plus petite distance entre chaque SEGMENT du bras et chaque point du corps
    float PlusProche(Vector3[] p, out string ou)
    {
        float mini = 99f; ou = "";
        for (int s = 0; s < p.Length - 1; s++)
            for (int c = 0; c < corps.Length; c++)
            {
                if (corps[c] == null) continue;
                Vector3 q = corps[c].position;
                Vector3 ab = p[s + 1] - p[s];
                float t = Mathf.Clamp01(Vector3.Dot(q - p[s], ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
                float d = Vector3.Distance(q, p[s] + t * ab);
                if (d < mini) { mini = d; ou = $"{nomsBras[s + 1]} ↔ {nomsCorps[c]}"; }
            }
        return mini;
    }

    /// 4e barrière (OrderVerifier) : distance bras ↔ ouvrier si le bras était DÉJÀ sur ces angles.
    /// On pose le bras sur la cible le temps d'un calcul, puis on le remet (rien n'est affiché entre-temps).
    public float DistanceSiCible(float[] cible, out string ou)
    {
        ou = "";
        if (corps == null) return 99f;
        var avant = new Quaternion[6];
        for (int i = 0; i < 6; i++)
        {
            avant[i] = arm.moteurs[i].localRotation;
            arm.moteurs[i].localRotation = Quaternion.AngleAxis(-cible[i], Vector3.up);   // même calcul que Arm.Appliquer
        }
        var p = new Vector3[6];
        PointsDuBras(p);
        for (int i = 0; i < 6; i++) arm.moteurs[i].localRotation = avant[i];
        return PlusProche(p, out ou);
    }

    void OnGUI()
    {
        if (corps == null) return;
        string etat = Arrete ? "ARRÊT de protection" : facteur < 1f ? $"ralenti à {facteur * 100f:0} %" : "vitesse normale";
        AideEcran.Ligne(4, $"Zone de sécurité : ouvrier à {distance * 100f:0} cm ({pointsProches}) → {etat}", facteur < 1f);
    }
}
