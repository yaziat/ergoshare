// J5 - Construit la scène « Poste » en un clic : menu ErgoShare > Construire le poste.
// Script d'ÉDITEUR (dossier Editor) : il sert seulement dans Unity, pas dans le jeu.
// Le cobot est un vrai UR5e : maillages officiels Universal Robots (BSD-3), dimensions de
// default_kinematics.yaml, convertis du repère ROS vers Unity par RobotSources/UR5e/Data/*.bytes.
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class ConstruirePoste
{
    const string DONNEES = "RobotSources/UR5e/Data";
    const string MAILLAGES = "Assets/Robots/UR5e";

    [MenuItem("ErgoShare/Construire le poste")]
    static void Construire()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("Arrête d'abord le mode Play (bouton ■)."); return; }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        // --- Le poste ---
        Forme(PrimitiveType.Plane,   "Sol",       null, new Vector3(0, 0, 0),    Vector3.one,                     Couleur("Sol", new Color(0.35f, 0.35f, 0.38f), 0, 0.3f));
        Forme(PrimitiveType.Cube,    "Table",     null, new Vector3(0, 0.4f, 0), new Vector3(1.2f, 0.8f, 0.8f),   Couleur("Table", new Color(0.55f, 0.4f, 0.25f), 0, 0.2f));
        var bleu = Couleur("Operateur", new Color(0.2f, 0.45f, 0.85f), 0, 0.3f);
        Forme(PrimitiveType.Capsule, "Operateur", null, new Vector3(0, 0.9f, -1), new Vector3(0.5f, 0.9f, 0.5f), bleu);
        Forme(PrimitiveType.Sphere,  "Tete",      null, new Vector3(0, 1.95f, -1), new Vector3(0.3f, 0.3f, 0.3f), bleu);

        // --- Le cobot UR5e, posé sur la table, tourné vers le centre du poste ---
        var robot = ConstruireUR5e();
        robot.position = new Vector3(0.35f, 0.8f, 0.1f);
        robot.rotation = Quaternion.Euler(0, -90, 0);

        // --- La caméra regarde le poste de biais ---
        var cam = Camera.main.transform;
        cam.position = new Vector3(1.7f, 1.7f, -1.9f);
        cam.LookAt(new Vector3(0.1f, 1.05f, -0.1f));

        EditorSceneManager.SaveScene(scene, "Assets/Scenes/Poste.unity");
        Selection.activeTransform = robot;
        Debug.Log("ErgoShare : scène Poste construite avec le UR5e (Assets/Scenes/Poste.unity)");
    }

    // ---------- Le UR5e ----------
    // Chaque articulation = un pivot FIXE (position/orientation officielles) + un « Moteur » qui tourne.
    internal static Transform ConstruireUR5e()
    {
        var racine = new GameObject("UR5e").transform;
        var socle = Vide("Socle", racine, Vector3.zero, Q(0, 0, Mathf.PI));      // base_link -> base_link_inertia
        Visuel("base", socle);

        // (nom, maillage, origine xyz ROS, origine rpy ROS) — default_kinematics.yaml du UR5e
        var axes = new (string nom, string mesh, Vector3 xyz, Vector3 rpy)[]
        {
            ("J1_Base",     "shoulder", new Vector3(0, 0, 0.1625f),       Vector3.zero),
            ("J2_Epaule",   "upperarm", Vector3.zero,                      new Vector3(1.570796327f, 0, 0)),
            ("J3_Coude",    "forearm",  new Vector3(-0.425f, 0, 0),        Vector3.zero),
            ("J4_Poignet1", "wrist1",   new Vector3(-0.3922f, 0, 0.1333f), Vector3.zero),
            ("J5_Poignet2", "wrist2",   new Vector3(0, -0.0997f, 0),       new Vector3(1.570796327f, 0, 0)),
            ("J6_Poignet3", "wrist3",   new Vector3(0, 0.0996f, 0),        new Vector3(1.570796326589793f, Mathf.PI, Mathf.PI)),
        };

        var moteurs = new Transform[axes.Length];
        Transform parent = socle;
        for (int i = 0; i < axes.Length; i++)
        {
            var a = axes[i];
            var pivot = Vide(a.nom, parent, V(a.xyz), Q(a.rpy.x, a.rpy.y, a.rpy.z));
            var moteur = Vide("Moteur", pivot, Vector3.zero, Quaternion.identity);   // seul ce Transform tourne
            Visuel(a.mesh, moteur);
            moteurs[i] = moteur;
            parent = moteur;
        }

        var arm = racine.gameObject.AddComponent<Arm>();
        arm.moteurs = moteurs;
        arm.Appliquer();                      // pose de travail par défaut
        return racine;
    }

    // Repère ROS (x avant, y gauche, z haut) -> Unity (x droite, y haut, z avant)
    static Vector3 V(Vector3 r) => new Vector3(-r.y, r.z, r.x);

    static Quaternion Q(float roll, float pitch, float yaw)
    {
        float cr = Mathf.Cos(roll / 2), sr = Mathf.Sin(roll / 2);
        float cp = Mathf.Cos(pitch / 2), sp = Mathf.Sin(pitch / 2);
        float cy = Mathf.Cos(yaw / 2), sy = Mathf.Sin(yaw / 2);
        float qx = sr * cp * cy - cr * sp * sy, qy = cr * sp * cy + sr * cp * sy;
        float qz = cr * cp * sy - sr * sp * cy, qw = cr * cp * cy + sr * sp * sy;
        return new Quaternion(qy, -qz, -qx, qw);
    }

    static void Visuel(string nom, Transform parent)
    {
        var go = new GameObject("Visuel_" + nom);
        go.transform.SetParent(parent, false);
        var mesh = Maillage(nom, out var mats);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var materiaux = new Material[mats.Length];
        for (int i = 0; i < mats.Length; i++) materiaux[i] = MateriauUR(mats[i]);
        go.AddComponent<MeshRenderer>().sharedMaterials = materiaux;
    }

    static Mesh Maillage(string nom, out string[] mats)
    {
        using var br = new BinaryReader(File.OpenRead($"{DONNEES}/{nom}.bytes"));
        int nbSous = br.ReadInt32();
        mats = new string[nbSous];
        var pos = new List<Vector3>(); var nor = new List<Vector3>(); var sous = new List<int[]>();
        for (int s = 0; s < nbSous; s++)
        {
            mats[s] = Encoding.UTF8.GetString(br.ReadBytes(br.ReadInt32()));
            int n = br.ReadInt32();
            var idx = new int[n];
            for (int i = 0; i < n; i++)
            {
                pos.Add(new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()));
                nor.Add(new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()));
                idx[i] = pos.Count - 1;
            }
            sous.Add(idx);
        }
        var mesh = new Mesh { name = "UR5e_" + nom, indexFormat = IndexFormat.UInt32 };
        mesh.SetVertices(pos);
        mesh.SetNormals(nor);
        mesh.subMeshCount = nbSous;
        for (int s = 0; s < nbSous; s++) mesh.SetTriangles(sous[s], s);
        mesh.RecalculateBounds();

        if (!AssetDatabase.IsValidFolder(MAILLAGES)) { Dossier("Assets/Robots"); Dossier(MAILLAGES); }
        string chemin = $"{MAILLAGES}/{nom}.asset";
        var existant = AssetDatabase.LoadAssetAtPath<Mesh>(chemin);   // plusieurs robots partagent le même maillage
        if (existant != null) return existant;
        AssetDatabase.CreateAsset(mesh, chemin);
        return mesh;
    }

    static Material MateriauUR(string nom) => nom switch
    {
        "URBlue"    => Couleur("UR_Bleu",       new Color(0.49f, 0.68f, 0.80f), 0.1f, 0.55f),
        "LinkGrey"  => Couleur("UR_Aluminium",  new Color(0.82f, 0.82f, 0.82f), 0.8f, 0.65f),
        "JointGrey" => Couleur("UR_Articulation", new Color(0.40f, 0.40f, 0.42f), 0.3f, 0.5f),
        _           => Couleur("UR_Noir",       new Color(0.05f, 0.05f, 0.05f), 0.0f, 0.4f),
    };

    // ---------- Outils ----------
    internal static void Dossier(string chemin)
    {
        if (AssetDatabase.IsValidFolder(chemin)) return;
        AssetDatabase.CreateFolder(Path.GetDirectoryName(chemin).Replace('\\', '/'), Path.GetFileName(chemin));
    }

    static Transform Vide(string nom, Transform parent, Vector3 position, Quaternion rotation)
    {
        var t = new GameObject(nom).transform;
        t.SetParent(parent, false);
        t.localPosition = position;
        t.localRotation = rotation;           // Scale reste 1,1,1 : sinon les enfants se déforment
        return t;
    }

    static void Forme(PrimitiveType type, string nom, Transform parent, Vector3 position, Vector3 taille, Material mat)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = nom;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = taille;
        go.GetComponent<Renderer>().sharedMaterial = mat;
    }

    internal static Material Couleur(string nom, Color c, float metal, float lisse)
    {
        Dossier("Assets/Materials");
        string chemin = $"Assets/Materials/{nom}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(chemin);
        if (mat == null)
        {
            mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(mat, chemin);
        }
        mat.SetColor("_BaseColor", c);
        mat.SetFloat("_Metallic", metal);
        mat.SetFloat("_Smoothness", lisse);
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
