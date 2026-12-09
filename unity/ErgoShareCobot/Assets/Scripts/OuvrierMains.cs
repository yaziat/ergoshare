// J6 - Les doigts de l'ouvrier et le texte au-dessus de sa tête.
// Doigts : au démarrage on calcule une fois la main FERMÉE (muscles Humanoid, valables pour tout avatar), puis on remet
// le squelette tel quel. Ensuite, à chaque image (après l'animation et l'IK), on tourne SEULEMENT les os des doigts
// entre leur pose animée et la pose fermée. (Ne jamais réécrire toute la pose : sur un avatar redimensionné, le corps se déplace.)
// OuvrierTravail dit, à chaque image, pour chaque main : la forme (poing, gâchette, plat, pince) et le serrage (0 ouvert → 1 serré).
using System.Collections.Generic;
using UnityEngine;

public enum FormeMain { Poing, Gachette, Plat, Pince }

[RequireComponent(typeof(Animator))]
public class OuvrierMains : MonoBehaviour
{
    [Tooltip("Valeur du muscle « Stretched » de la main fermée (-1 = poing complet)")]
    public float ferme = -1f;
    [Tooltip("Petits mouvements des doigts quand la main est libre")]
    public float vie = 0.12f;
    [Tooltip("Hauteur du texte au-dessus de la tête (m)")]
    public float hauteurTexte = 0.35f;

    // Commandes, écrites par OuvrierTravail à chaque image
    [HideInInspector] public FormeMain formeD, formeG;
    [HideInInspector] public float serreD, serreG;     // cible 0..1
    [HideInInspector] public float appui;              // 0..1 : l'index appuie sur la gâchette
    [HideInInspector] public string texte;             // ce qu'il est en train de faire

    static readonly string[] Doigts = { "Thumb", "Index", "Middle", "Ring", "Little" };
    static readonly string[] Phalanges = { "Proximal", "Intermediate", "Distal" };
    Animator anim;
    readonly Dictionary<string, (Transform os, Quaternion fermee)[]> doigts = new Dictionary<string, (Transform, Quaternion)[]>();
    float sD, sG;                                         // serrage lissé
    Transform tete;
    GUIStyle style;

    void Start()
    {
        anim = GetComponent<Animator>();
        if (anim.avatar == null || !anim.avatar.isHuman) { enabled = false; return; }
        tete = anim.GetBoneTransform(HumanBodyBones.Head);

        // 1) on note tout le squelette, 2) on ferme les mains par les muscles, 3) on lit les doigts fermés, 4) on remet tout
        var tous = GetComponentsInChildren<Transform>();
        var avant = new (Vector3 p, Quaternion r, Vector3 e)[tous.Length];
        for (int i = 0; i < tous.Length; i++) avant[i] = (tous[i].localPosition, tous[i].localRotation, tous[i].localScale);
        using (var poseur = new HumanPoseHandler(anim.avatar, transform))
        {
            var pose = new HumanPose();
            poseur.GetHumanPose(ref pose);
            var noms = new List<string>(HumanTrait.MuscleName);
            foreach (var cote in new[] { "Left", "Right" })
                foreach (var d in Doigts)
                    for (int j = 1; j <= 3; j++)
                    {
                        int k = noms.IndexOf($"{cote} {d} {j} Stretched");
                        if (k >= 0) pose.muscles[k] = ferme;
                    }
            poseur.SetHumanPose(ref pose);
            foreach (var cote in new[] { "Left", "Right" })
                foreach (var d in Doigts)
                {
                    var l = new (Transform, Quaternion)[3];
                    for (int j = 0; j < 3; j++)
                    {
                        var os = anim.GetBoneTransform((HumanBodyBones)System.Enum.Parse(typeof(HumanBodyBones), cote + d + Phalanges[j]));
                        l[j] = (os, os != null ? os.localRotation : Quaternion.identity);
                    }
                    doigts[$"{cote} {d}"] = l;
                }
        }
        for (int i = 0; i < tous.Length; i++) { tous[i].localPosition = avant[i].p; tous[i].localRotation = avant[i].r; tous[i].localScale = avant[i].e; }
    }

    void LateUpdate()
    {
        if (doigts.Count == 0) return;
        float k = 1f - Mathf.Exp(-12f * Time.deltaTime);
        sD = Mathf.Lerp(sD, serreD, k); sG = Mathf.Lerp(sG, serreG, k);
        Main("Right", formeD, sD, 0f);
        Main("Left", formeG, sG, 7f);
    }

    // Courbure de chaque doigt (0 = comme l'animation → 1 = fermé) selon la forme et le serrage
    void Main(string cote, FormeMain forme, float s, float graine)
    {
        for (int d = 0; d < 5; d++)
        {
            float c;
            switch (forme)
            {
                case FormeMain.Gachette: c = d == 1 ? s * (0.45f + 0.45f * appui) : d == 0 ? s * 0.6f : s; break;   // l'index sur la gâchette
                case FormeMain.Plat:     c = s * (d == 0 ? 0.1f : 0.3f); break;                                  // sous le carton
                case FormeMain.Pince:    c = d <= 1 ? s * 0.65f : s * 0.9f; break;                                 // pouce + index pincent
                default:                 c = d == 0 ? s * 0.6f : s; break;                                        // poing autour de l'objet
            }
            c += vie * (1f - s) * (Mathf.PerlinNoise(Time.time * 0.6f + d * 1.7f, graine) - 0.3f);              // la main libre vit un peu
            c = Mathf.Clamp01(c);
            var l = doigts[$"{cote} {Doigts[d]}"];
            for (int j = 0; j < 3; j++)
                if (l[j].os != null) l[j].os.localRotation = Quaternion.Slerp(l[j].os.localRotation, l[j].fermee, c * (j == 0 ? 0.8f : 1f));
        }
    }

    // Le texte au-dessus de sa tête : ce qu'il fait en ce moment
    void OnGUI()
    {
        if (string.IsNullOrEmpty(texte) || tete == null || Camera.main == null) return;
        Vector3 p = Camera.main.WorldToScreenPoint(tete.position + Vector3.up * hauteurTexte);
        if (p.z <= 0f) return;                                     // derrière la caméra
        if (style == null)
            style = new GUIStyle(GUI.skin.box) { fontSize = 18, alignment = TextAnchor.MiddleCenter, wordWrap = false,
                                                  normal = { textColor = Color.white } };
        var contenu = new GUIContent(texte);
        Vector2 t = style.CalcSize(contenu) + new Vector2(16f, 8f);
        GUI.Box(new Rect(p.x - t.x / 2f, Screen.height - p.y - t.y, t.x, t.y), contenu, style);
    }
}
