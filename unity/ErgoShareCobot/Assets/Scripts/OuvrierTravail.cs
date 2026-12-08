// J6 - L'ouvrier travaille : il exécute en boucle SES tâches du plan (plan/affectation = « homme »),
// chacune pendant sa durée d_h. Les gestes sont faits par IK (Humanoid) sur la pose Repos :
// mains et regard vont sur des points devant lui, à l'établi (visser, contrôler, étiqueter, prendre bas, poser haut).
// Besoin : « IK Pass » coché sur la couche de son Animator (fait par Construire l'usine).
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Animator))]
public class OuvrierTravail : MonoBehaviour
{
    [Tooltip("Le lien MQTT de la scène (trouvé tout seul si vide)")]
    public MqttLink lien;
    [Tooltip("Durée homme de chaque tâche T1..T5, en secondes (comme l'optimiseur)")]
    public float[] durees = { 16f, 14f, 10f, 18f, 10f };
    [Tooltip("1 = temps réel ; plus grand = cycle accéléré pour la démo")]
    public float acceleration = 1f;

    Animator anim;
    RuntimeAnimatorController controleurTravail;      // son Animator « à son poste »
    readonly List<int> mesTaches = new List<int>();   // index 0..4 des tâches données à l'homme
    int courante = -1;                                 // -1 = pas de plan : il attend
    float debut, poids;                                // poids IK 0..1 (fondu doux)
    Vector3 mainD, mainG, regard;
    bool init;

    void Start()
    {
        anim = GetComponent<Animator>();
        controleurTravail = anim.runtimeAnimatorController;
        if (lien == null) lien = FindAnyObjectByType<MqttLink>();
        if (lien != null) lien.MessageRecu += Recevoir;
    }

    void OnDestroy()
    {
        if (lien != null) lien.MessageRecu -= Recevoir;
    }

    // Même lecture prudente que l'écran IHM : un plan invalide est ignoré.
    void Recevoir(string topic, string texte)
    {
        if (topic != "plan/affectation") return;
        var plan = EcranIHM.LirePlan(texte);
        if (plan == null) return;
        mesTaches.Clear();
        for (int i = 0; i < EcranIHM.Taches.Length; i++)
            if (plan.affectation.TryGetValue(EcranIHM.Taches[i].id, out var qui) && qui == "homme") mesTaches.Add(i);
        courante = mesTaches.Count > 0 ? 0 : -1;
        debut = Time.time;
    }

    bool Pilote => anim.runtimeAnimatorController != controleurTravail;   // pris au clavier (Tab) : il ne travaille plus

    void Update()
    {
        bool travaille = courante >= 0 && !Pilote;
        poids = Mathf.MoveTowards(poids, travaille ? 1f : 0f, 2f * Time.deltaTime);
        if (!travaille) return;
        if (Time.time - debut >= durees[mesTaches[courante]] / Mathf.Max(0.1f, acceleration))
        {
            courante = (courante + 1) % mesTaches.Count;   // tâche suivante, puis on recommence le cycle
            debut = Time.time;
        }
    }

    void OnAnimatorIK(int couche)
    {
        anim.SetIKPositionWeight(AvatarIKGoal.RightHand, poids);
        anim.SetIKPositionWeight(AvatarIKGoal.LeftHand, poids);
        anim.SetLookAtWeight(poids * 0.8f, 0.15f, 0.7f);
        if (poids <= 0f || courante < 0) { init = false; return; }

        float s = (Time.time - debut) * acceleration;
        Cibles(mesTaches[courante], s, durees[mesTaches[courante]], out var d, out var g, out var r);

        // Repère de l'ouvrier en mètres (sa taille est mise à l'échelle : on n'utilise pas TransformPoint)
        Vector3 W(Vector3 l) => transform.position + transform.rotation * l;
        float k = 1f - Mathf.Exp(-6f * Time.deltaTime);   // les mains glissent vers la cible, sans saut
        if (!init) { mainD = W(d); mainG = W(g); regard = W(r); init = true; }
        mainD = Vector3.Lerp(mainD, W(d), k);
        mainG = Vector3.Lerp(mainG, W(g), k);
        regard = Vector3.Lerp(regard, W(r), k);

        anim.SetIKPosition(AvatarIKGoal.RightHand, mainD);
        anim.SetIKPosition(AvatarIKGoal.LeftHand, mainG);
        anim.SetLookAtPosition(regard);
    }

    // Points des mains (droite d, gauche g) et du regard r, dans le repère de l'ouvrier :
    // x = à sa droite, y = hauteur depuis le sol, z = devant lui (bord de l'établi à ~0,35 m, plateau à 0,80 m).
    static void Cibles(int tache, float s, float duree, out Vector3 d, out Vector3 g, out Vector3 r)
    {
        switch (tache)
        {
            case 0: // T1 prendre la pièce dans le bac bas : mains en bas, puis remonte la pièce sur l'établi
            {
                bool bas = Mathf.Repeat(s, 3f) < 1.4f;
                d = bas ? new Vector3(0.15f, 0.70f, 0.30f) : new Vector3(0.08f, 0.92f, 0.45f);
                g = bas ? new Vector3(-0.05f, 0.70f, 0.30f) : new Vector3(-0.04f, 0.92f, 0.45f);
                r = bas ? new Vector3(0.05f, 0.2f, 0.6f) : new Vector3(0.02f, 0.85f, 0.5f);
                break;
            }
            case 1: // T2 visser 4 vis : la gauche tient la pièce, la droite tourne sur chaque vis l'une après l'autre
            {
                int vis = Mathf.FloorToInt(s / (duree / 4f)) % 4;
                float a = s * 2f * Mathf.PI * 1.5f;                       // 1,5 tour par seconde
                var centre = new Vector3(-0.02f + 0.05f * vis, 0.90f, 0.46f);
                d = centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 0.025f;
                g = new Vector3(-0.12f, 0.88f, 0.44f);
                r = centre + Vector3.down * 0.05f;
                break;
            }
            case 2: // T3 contrôle visuel : la pièce levée devant les yeux, tournée lentement
            {
                float o = Mathf.Sin(s * 1.2f) * 0.04f;
                d = new Vector3(0.06f + o, 1.28f, 0.32f);
                g = new Vector3(-0.06f + o, 1.28f, 0.32f);
                r = new Vector3(o, 1.28f, 0.32f);
                break;
            }
            case 3: // T4 poser le carton en hauteur : les deux mains montent au-dessus de la tête, redescendent
            {
                bool haut = Mathf.Repeat(s, 4f) >= 2f;
                float y = haut ? 1.80f : 0.95f;
                d = new Vector3(0.20f, y, 0.42f);
                g = new Vector3(-0.20f, y, 0.42f);
                r = new Vector3(0f, haut ? 2.1f : 0.9f, 0.6f);
                break;
            }
            default: // T5 étiqueter : prend l'étiquette à droite, la colle en la lissant sur la pièce
            {
                float p = Mathf.Repeat(s, 2.5f) / 2.5f;
                d = p < 0.35f ? new Vector3(0.32f, 0.90f, 0.36f)
                              : Vector3.Lerp(new Vector3(-0.02f, 0.91f, 0.48f), new Vector3(0.12f, 0.91f, 0.48f), (p - 0.35f) / 0.65f);
                g = new Vector3(-0.10f, 0.89f, 0.45f);
                r = new Vector3(0.05f, 0.85f, 0.5f);
                break;
            }
        }
    }

    void OnGUI()
    {
        if (Pilote) return;
        string texte = courante < 0
            ? "Ouvrier : attend le plan (plan/affectation)"
            : $"Ouvrier : {EcranIHM.Taches[mesTaches[courante]].id} {EcranIHM.Taches[mesTaches[courante]].nom}" +
              $"   ({(Time.time - debut) * acceleration:0} / {durees[mesTaches[courante]]:0} s)";
        AideEcran.Ligne(3, texte);
    }
}
