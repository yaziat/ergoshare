// J6 - Outil : calcule les poses du cobot (son gabarit, le tampon, sa sortie, son carton) par cinématique inverse numérique,
// sur les vrais Transforms du UR5e de la scène. Menu ErgoShare > Calculer les poses du cobot.
// Résultat : Console + Temp/ErgoShare_poses_calculees.txt, au format de POSES (control/controleur.py).
// Les poses restent dans la famille « épaule levée, coude en haut, poignet vers le bas » des poses existantes,
// et chacune part de la précédente : le bras passe de l'une à l'autre sans grand détour.
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class CalculerPoses
{
    const float Pointe = 0.12f;   // bout de la pince, sur l'axe outil (y local de la bride), comme VerifierPoses

    // Plages autorisées par axe (degrés) : J2 épaule levée, J3 coude en haut, J5 poignet vers le bas
    static readonly Vector2[] Plages =
    {
        new Vector2(-270, 270), new Vector2(-170, -10), new Vector2(10, 170),
        new Vector2(-200, 20), new Vector2(-100, -80), new Vector2(0, 0),
    };

    [MenuItem("ErgoShare/Calculer les poses du cobot")]
    static void Calculer()
    {
        var go = GameObject.Find("UR5e_Poste (pilotable)");
        var etabli = GameObject.Find("Poste_ErgoShare/Etabli");
        var carton = GameObject.Find("Poste_ErgoShare/Carton_Cobot");
        if (go == null || etabli == null || carton == null) { Debug.LogError("Ouvre la scène Usine reconstruite (bras, Etabli, Carton_Cobot)."); return; }
        var arm = go.GetComponent<Arm>();
        var avant = (float[])arm.angles.Clone();

        // Dessus d'une pièce posée sur une « Place » (gabarit du cobot, tampon, sortie)
        Vector3 Dessus(string place) => etabli.transform.Find(place).position + Vector3.up * Produit.HautBoitier;
        Vector3 hp = Dessus("Gabarit_Cobot/Place"), ht = Dessus("Tampon/Place"), hs = Dessus("Sortie_Cobot/Place");
        Vector3 hc = Haut(carton.transform);
        // La pièce du bac que vise « bac_bas » (la 5e, celle que Flux remplace par une pièce neuve)
        Transform PieceDuBac()
        {
            int n = 0;
            foreach (Transform t in GameObject.Find("Poste_ErgoShare/Bac_Bas_T1").transform) if (t.name == "Piece" && n++ == 4) return t;
            return null;
        }
        Vector3 Dessus2(Transform t) => t.position + Vector3.up * Produit.HautBoitier;
        var auDessusBac = new float[] { 153, -68, 113, -130, -90, 0 };   // pose existante, point de départ côté bac
        var versGabarit = new float[] { 76, -106, 134, -117, -90, 0 };   // vers SON gabarit
        // (nom, cible, départ : null = on essaie plusieurs J1 ; "nom" = la pose calculée juste avant)
        (string nom, Vector3 cible, string depart)[] cibles =
        {
            ("etabli",           hp + Vector3.up * 0.10f,  "gabarit"),
            ("vissage",          hp + Vector3.up * Contact, "etabli"),
            ("au_dessus_tampon", ht + Vector3.up * 0.15f,  "etabli"),
            ("tampon",           ht + Vector3.up * Contact, "au_dessus_tampon"),
            ("au_dessus_sortie", hs + Vector3.up * 0.15f,  null),
            ("sortie",           hs + Vector3.up * Contact, "au_dessus_sortie"),
            ("bac_bas",          Dessus2(PieceDuBac()) + Vector3.up * Contact, "bac"),
            ("au_dessus_carton", hc + Vector3.up * 0.20f,  "bac"),
            ("carton",           hc + Vector3.up * 0.02f,  "au_dessus_carton"),
        };

        var calculees = new System.Collections.Generic.Dictionary<string, float[]> { ["bac"] = auDessusBac, ["gabarit"] = versGabarit };
        var sb = new StringBuilder();
        foreach (var (nom, cible, depart) in cibles)
        {
            float[] meilleur = null; float coutMin = float.MaxValue;
            var departs = depart != null ? new[] { calculees[depart] }
                        : new[] { 30f, 90f, 150f, 210f, 250f }.Select(j1 => new float[] { j1, -100, 110, -100, -90, 0 }).ToArray();
            foreach (var d in departs)
            {
                var q = Resoudre(arm, cible, d, out float c);
                if (c < coutMin) { coutMin = c; meilleur = q; }
            }
            calculees[nom] = meilleur;
            Cout(arm, meilleur, cible, meilleur, out float err, out float outilY);
            string a = string.Join(", ", System.Array.ConvertAll(meilleur, v => Mathf.Round(v).ToString(CultureInfo.InvariantCulture)));
            sb.AppendLine($"    \"{nom}\": [{a}],   # écart {err * 100f:0.0} cm, outil.y = {outilY:0.00}");
        }
        arm.angles = avant;
        arm.Appliquer();

        Debug.Log("Poses calculées (à recopier dans POSES de controleur.py) :\n" + sb);
        File.WriteAllText(Path.Combine(Application.dataPath, "../Temp/ErgoShare_poses_calculees.txt"), sb.ToString());
    }

    // Recherche par motifs : on essaie ± pas sur chaque axe, on garde ce qui améliore ; sinon pas / 2.
    static float[] Resoudre(Arm arm, Vector3 cible, float[] depart, out float cout)
    {
        var q = (float[])depart.Clone();
        for (int j = 0; j < 6; j++) q[j] = Mathf.Clamp(q[j], Plages[j].x, Plages[j].y);
        cout = Cout(arm, q, cible, depart, out _, out _);
        float pas = 20f;
        for (int it = 0; it < 8000 && pas > 0.01f; it++)
        {
            bool mieux = false;
            for (int j = 0; j < 5; j++)                       // J6 ne change ni la position ni la direction de l'outil
                foreach (var s in new[] { pas, -pas })
                {
                    var essai = (float[])q.Clone();
                    essai[j] = Mathf.Clamp(essai[j] + s, Plages[j].x, Plages[j].y);
                    float ce = Cout(arm, essai, cible, depart, out _, out _);
                    if (ce < cout) { cout = ce; q = essai; mieux = true; }
                }
            if (!mieux) pas *= 0.5f;
        }
        return q;
    }

    // Coût = distance² pince → cible + outil pas vertical + petit écart à la pose de départ (continuité)
    static float Cout(Arm arm, float[] q, Vector3 cible, float[] depart, out float err, out float outilY)
    {
        arm.angles = q;
        arm.Appliquer();
        var bride = arm.moteurs[5];
        var pointe = bride.TransformPoint(0, Pointe, 0);
        err = Vector3.Distance(pointe, cible);
        outilY = bride.up.y;                               // -1 = pince vers le bas
        float ecart = 0f;
        for (int j = 0; j < 5; j++) ecart += (q[j] - depart[j]) * (q[j] - depart[j]);
        return err * err + 0.02f * (outilY + 1f) + 2e-8f * ecart;
    }

    const float Contact = 0.005f;   // bout des doigts à 5 mm du dessus de la pièce (la pince la touche)

    static Vector3 Haut(Transform t)
    {
        float haut = t.position.y;
        foreach (var r in t.GetComponentsInChildren<Renderer>()) haut = Mathf.Max(haut, r.bounds.max.y);
        return new Vector3(t.position.x, haut, t.position.z);
    }
}
