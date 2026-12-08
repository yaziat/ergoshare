// J6 - Outil : applique chaque pose du contrôleur au bras du poste et mesure OÙ arrive la pince (vrais Transforms Unity).
// Menu ErgoShare > Vérifier les poses du cobot. Résultat dans la Console et dans Temp/ErgoShare_poses.txt.
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class VerifierPoses
{
    // Mêmes valeurs que POSES dans control/controleur.py
    static readonly (string nom, float[] angles)[] Poses =
    {
        ("attente",       new float[] { 0, -110, 100, -80, -90, 0 }),
        ("etabli",        new float[] { 2, -80, 109, -117, -90, 0 }),
        ("vissage",       new float[] { 2, -72, 114, -128, -90, 0 }),
        ("au_dessus_bac", new float[] { 153, -68, 113, -130, -90, 0 }),
        ("bac_bas",       new float[] { 153, -38, 110, -155, -90, 0 }),
        ("haut",          new float[] { -129, -93, 52, -57, -89, 0 }),
        ("etagere",       new float[] { -90, -61, 36, -87, -87, 0 }),
    };

    [MenuItem("ErgoShare/Vérifier les poses du cobot")]
    static void Verifier()
    {
        var go = GameObject.Find("UR5e_Poste (pilotable)");
        if (go == null) { Debug.LogError("Bras UR5e_Poste introuvable : ouvre la scène Usine."); return; }
        var arm = go.GetComponent<Arm>();
        var avant = (float[])arm.angles.Clone();

        var cibles = new Dictionary<string, Vector3>();
        var etabli = GameObject.Find("Poste_ErgoShare/Etabli");
        var bac = GameObject.Find("Poste_ErgoShare/Bac_Bas_T1");
        if (etabli != null) cibles["piece_etabli"] = Haut(etabli.transform, 1);
        if (bac != null) cibles["piece_bac"] = Haut(bac.transform, 4);

        var sb = new StringBuilder();
        foreach (var c in cibles) sb.AppendLine($"{c.Key} : dessus = {F(c.Value)}");
        foreach (var (nom, angles) in Poses)
        {
            arm.angles = (float[])angles.Clone();
            arm.Appliquer();
            var bride = arm.moteurs[5];
            var pointe = bride.TransformPoint(0, 0.12f, 0);
            var outil = bride.up;
            sb.Append($"{nom,-14} pince = {F(pointe)}  outil.y = {outil.y:0.00}");
            foreach (var c in cibles) sb.Append($"  | {c.Key} : écart {F(pointe - c.Value)}");
            sb.AppendLine();
        }
        arm.angles = avant;                     // on remet le bras comme avant
        arm.Appliquer();

        Debug.Log("Poses du cobot :\n" + sb);
        File.WriteAllText(Path.Combine(Application.dataPath, "../Temp/ErgoShare_poses.txt"), sb.ToString());
    }

    // Dessus de la n-ième pièce (enfants nommés « Piece ») d'un groupe
    static Vector3 Haut(Transform groupe, int n)
    {
        var pieces = new List<Transform>();
        foreach (Transform t in groupe) if (t.name == "Piece") pieces.Add(t);
        var p = pieces[Mathf.Min(n, pieces.Count - 1)];
        float haut = p.position.y;                          // boîtier = groupe : le dessus = le plus haut de ses rendus
        foreach (var r in p.GetComponentsInChildren<Renderer>()) haut = Mathf.Max(haut, r.bounds.max.y);
        return new Vector3(p.position.x, haut, p.position.z);
    }

    static string F(Vector3 v) => $"({v.x:0.000}, {v.y:0.000}, {v.z:0.000})";
}
