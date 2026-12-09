// Usine - Construit la scène « Usine » en un clic : menu ErgoShare > Construire l'usine.
// Un hall industriel entier autour du poste ErgoShare : le cobot UR5e pilotable (J1..J6, Arm.cs),
// l'ouvrier Mixamo qui prend les pièces dans le bac bas (tâche T1), puis la ligne de convoyage,
// d'autres cellules UR5e automatiques, des centres d'usinage, des racks et l'éclairage du hall.
// La scène « Poste » (menu Construire le poste) n'est pas modifiée.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class ConstruireUsine
{
    const string OUVRIER = "Assets/Personnages/Ouvrier";
    const string TEXTURES = "Assets/Textures";

    [MenuItem("ErgoShare/Construire l'usine")]
    static void Construire()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("Arrête d'abord le mode Play (bouton ■)."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;   // ne rien perdre de la scène ouverte
        ImportOuvrier.PreparerTextures();                                           // textures de l'ouvrier Mixamo
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        AssetDatabase.DeleteAsset($"{OUVRIER}/Ouvrier_Travail.controller");
        AssetDatabase.DeleteAsset($"{OUVRIER}/Ouvrier_Repos.controller");
        AssetDatabase.DeleteAsset($"{OUVRIER}/Ouvrier_Pilote.controller");
        pilotables.Clear();

        Batiment();
        var robot = PosteErgoShare();
        LigneConvoyeur();
        Usinage();
        Stockage();
        Eclairage();
        PostTraitement();
        Camera(robot);

        EditorSceneManager.SaveScene(scene, "Assets/Scenes/Usine.unity");
        Selection.activeTransform = robot;
        Debug.Log("ErgoShare : usine construite (Assets/Scenes/Usine.unity). Play, puis pavé 1-6 + flèches pour le cobot du poste.");
    }

    // ================= Matériaux =================
    static Material M(string nom, float r, float g, float b, float metal = 0f, float lisse = 0.4f)
        => OutilsUsine.Couleur("Usine_" + nom, new Color(r, g, b), metal, lisse);

    static Material Emissif(string nom, Color c, float intensite)
    {
        var mat = M(nom, c.r * 0.3f, c.g * 0.3f, c.b * 0.3f, 0f, 0.5f);
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor", c * intensite);
        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;   // sinon URP retire _EMISSION à la validation
        BaseShaderGUI.SetMaterialKeywords(mat);   // écrit déjà ce que URP réécrirait → plus de faux changements
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static Material Transparent(string nom, Color c)
    {
        var mat = M(nom, c.r, c.g, c.b, 0.2f, 0.6f);
        mat.SetColor("_BaseColor", c);
        mat.SetFloat("_Surface", 1);
        mat.SetFloat("_Blend", 0);
        mat.SetFloat("_ZWrite", 0);
        mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        mat.SetOverrideTag("RenderType", "Transparent");
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.renderQueue = (int)RenderQueue.Transparent;
        mat.SetShaderPassEnabled("DepthOnly", false);
        mat.SetShaderPassEnabled("ShadowCaster", false);
        BaseShaderGUI.SetMaterialKeywords(mat);   // écrit déjà ce que URP réécrirait → plus de faux changements
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static Material Beton    => M("Beton", 0.42f, 0.43f, 0.44f, 0f, 0.35f);
    static Material Bardage  => M("Bardage", 0.68f, 0.71f, 0.74f, 0.1f, 0.3f);
    static Material Acier    => M("Acier", 0.26f, 0.32f, 0.38f, 0.6f, 0.5f);
    static Material Inox     => M("Inox", 0.72f, 0.74f, 0.76f, 0.85f, 0.7f);
    static Material Sombre   => M("Sombre", 0.12f, 0.12f, 0.13f, 0.2f, 0.4f);
    static Material Jaune    => M("Jaune", 0.95f, 0.75f, 0.05f, 0f, 0.4f);
    static Material Noir     => M("Noir", 0.03f, 0.03f, 0.03f, 0f, 0.3f);
    static Material Carton   => M("Carton", 0.62f, 0.46f, 0.28f, 0f, 0.15f);
    static Material Bois     => M("Bois_Palette", 0.66f, 0.52f, 0.34f, 0f, 0.1f);
    static Material BleuRack => M("Bleu_Rack", 0.08f, 0.24f, 0.58f, 0.3f, 0.5f);
    static Material Orange   => M("Orange_Rack", 0.95f, 0.42f, 0.05f, 0.2f, 0.5f);
    static Material Machine  => M("Machine", 0.86f, 0.87f, 0.88f, 0.1f, 0.55f);
    static Material Vitre    => M("Vitre", 0.06f, 0.08f, 0.1f, 0.3f, 0.95f);
    static Material BleuUR   => M("Bleu_Bande", 0.1f, 0.35f, 0.75f, 0.1f, 0.5f);

    // ================= Formes =================
    static Transform Groupe(string nom, Transform parent, Vector3 pos, float rotY = 0f)
    {
        var t = new GameObject(nom).transform;
        t.SetParent(parent, false);
        t.localPosition = pos;
        t.localRotation = Quaternion.Euler(0, rotY, 0);
        return t;
    }

    static GameObject Bloc(string nom, Transform parent, Vector3 pos, Vector3 taille, Material mat,
                           bool statique = true, bool ombre = true, PrimitiveType type = PrimitiveType.Cube)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = nom;
        if (!statique) Object.DestroyImmediate(go.GetComponent<Collider>());   // le décor fixe garde son collider : les ouvriers ne traversent pas les machines
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = taille;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        if (!ombre) r.shadowCastingMode = ShadowCastingMode.Off;
        go.isStatic = statique;
        return go;
    }

    // Cylindre debout : diamètre d, hauteur h (le cylindre Unity fait 2 m de haut à l'échelle 1)
    static GameObject Cyl(string nom, Transform parent, Vector3 pos, float d, float h, Material mat, bool statique = true)
        => Bloc(nom, parent, pos, new Vector3(d, h / 2f, d), mat, statique, true, PrimitiveType.Cylinder);

    // Bande de sol jaune / noire autour d'une zone (comme les zones robot réelles)
    static void ZoneHachuree(Transform parent, Vector3 centre, float sx, float sz, float pas = 0.3f)
    {
        var z = Groupe("Marquage_Zone", parent, centre);
        void Cote(Vector3 a, Vector3 b)
        {
            float L = Vector3.Distance(a, b); int n = Mathf.Max(1, Mathf.RoundToInt(L / pas));
            var dir = (b - a) / n; bool x = Mathf.Abs(dir.x) > Mathf.Abs(dir.z);
            for (int i = 0; i < n; i++)
            {
                var p = a + dir * (i + 0.5f); p.y = 0.007f;
                var taille = x ? new Vector3(dir.magnitude, 0.012f, 0.1f) : new Vector3(0.1f, 0.012f, dir.magnitude);
                Bloc("Bande", z, p, taille, i % 2 == 0 ? Jaune : Noir, true, false);
            }
        }
        float hx = sx / 2, hz = sz / 2;
        Cote(new Vector3(-hx, 0, -hz), new Vector3(hx, 0, -hz));
        Cote(new Vector3(-hx, 0, hz), new Vector3(hx, 0, hz));
        Cote(new Vector3(-hx, 0, -hz), new Vector3(-hx, 0, hz));
        Cote(new Vector3(hx, 0, -hz), new Vector3(hx, 0, hz));
    }

    static void LigneSol(Transform parent, Vector3 centre, Vector3 taille, Material mat)
        => Bloc("Ligne_Sol", parent, new Vector3(centre.x, 0.006f, centre.z), new Vector3(taille.x, 0.012f, taille.z), mat, true, false);

    // Colonne lumineuse : vert (marche), orange, rouge — comme sur les machines réelles
    static void Balise(Transform parent, Vector3 pos, int allume = 0)
    {
        var b = Groupe("Balise", parent, pos);
        Cyl("Tige", b, new Vector3(0, 0.15f, 0), 0.025f, 0.3f, Sombre);
        Color[] c = { new Color(0.1f, 1f, 0.2f), new Color(1f, 0.55f, 0f), new Color(1f, 0.08f, 0.05f) };
        string[] n = { "Vert", "Orange", "Rouge" };
        for (int i = 0; i < 3; i++)
        {
            var mat = i == allume ? Emissif("Balise_" + n[i] + "_On", c[i], 4f) : M("Balise_" + n[i] + "_Off", c[i].r * 0.35f, c[i].g * 0.35f, c[i].b * 0.35f, 0f, 0.8f);
            Cyl(n[i], b, new Vector3(0, 0.36f + i * 0.085f, 0), 0.07f, 0.08f, mat);
        }
        Cyl("Chapeau", b, new Vector3(0, 0.62f, 0), 0.072f, 0.02f, Sombre);
    }

    // Clôture grillagée entre a et b (hauteur 1,8 m), poteaux tous les ~1,4 m
    static void Cloture(Transform parent, Vector3 a, Vector3 b)
    {
        var g = new GameObject("Cloture").transform; g.SetParent(parent, false);
        var grille = Transparent("Grillage", new Color(0.15f, 0.16f, 0.18f, 0.35f));
        var cadre = M("Cadre_Cloture", 0.9f, 0.7f, 0.05f, 0.3f, 0.5f);
        float L = Vector3.Distance(a, b); int n = Mathf.Max(1, Mathf.CeilToInt(L / 1.4f));
        var dir = (b - a) / n; bool x = Mathf.Abs(dir.x) > Mathf.Abs(dir.z);
        for (int i = 0; i <= n; i++) Bloc("Poteau", g, a + dir * i + Vector3.up * 0.9f, new Vector3(0.05f, 1.8f, 0.05f), cadre);
        for (int i = 0; i < n; i++)
        {
            var m = a + dir * (i + 0.5f);
            float l = dir.magnitude - 0.05f;
            var s = x ? new Vector3(l, 1f, 0.01f) : new Vector3(0.01f, 1f, l);
            Bloc("Panneau", g, m + Vector3.up * 1.0f, new Vector3(s.x, 1.5f, s.z), grille, true, false);
            Bloc("Lisse_Haut", g, m + Vector3.up * 1.78f, x ? new Vector3(l, 0.04f, 0.04f) : new Vector3(0.04f, 0.04f, l), cadre);
            Bloc("Lisse_Bas", g, m + Vector3.up * 0.22f, x ? new Vector3(l, 0.04f, 0.04f) : new Vector3(0.04f, 0.04f, l), cadre);
        }
    }

    // ================= 1. Le hall =================
    static void Batiment()
    {
        var b = new GameObject("Batiment").transform;
        Bloc("Sol", b, new Vector3(0, -0.05f, 3), new Vector3(30, 0.1f, 22), Beton);

        // Murs (sans ombre portée : la lumière vient de l'intérieur du hall)
        Bloc("Mur_Fond", b, new Vector3(0, 4, 14.1f), new Vector3(30.4f, 8, 0.2f), Bardage, true, false);
        Bloc("Mur_Avant", b, new Vector3(0, 4, -8.1f), new Vector3(30.4f, 8, 0.2f), Bardage, true, false);
        Bloc("Mur_Gauche", b, new Vector3(-15.1f, 4, 3), new Vector3(0.2f, 8, 22), Bardage, true, false);
        Bloc("Mur_Droit", b, new Vector3(15.1f, 4, 3), new Vector3(0.2f, 8, 22), Bardage, true, false);
        var soubassement = M("Soubassement", 0.18f, 0.27f, 0.38f, 0.1f, 0.3f);
        Bloc("Soubassement_Fond", b, new Vector3(0, 0.6f, 13.98f), new Vector3(30, 1.2f, 0.04f), soubassement, true, false);
        Bloc("Soubassement_Avant", b, new Vector3(0, 0.6f, -7.98f), new Vector3(30, 1.2f, 0.04f), soubassement, true, false);
        Bloc("Soubassement_Gauche", b, new Vector3(-14.98f, 0.6f, 3), new Vector3(0.04f, 1.2f, 22), soubassement, true, false);
        Bloc("Soubassement_Droit", b, new Vector3(14.98f, 0.6f, 3), new Vector3(0.04f, 1.2f, 22), soubassement, true, false);

        // Bandeaux vitrés en hauteur (lumière du jour)
        var jour = Emissif("Fenetre", new Color(0.85f, 0.92f, 1f), 1.6f);
        for (float x = -12; x <= 12; x += 4) Bloc("Fenetre", b, new Vector3(x, 6.3f, 13.97f), new Vector3(3.2f, 1.2f, 0.03f), jour, true, false);
        for (float z = -5; z <= 11; z += 4)
        {
            Bloc("Fenetre", b, new Vector3(-14.97f, 6.3f, z), new Vector3(0.03f, 1.2f, 3.2f), jour, true, false);
            Bloc("Fenetre", b, new Vector3(14.97f, 6.3f, z), new Vector3(0.03f, 1.2f, 3.2f), jour, true, false);
        }

        // Poteaux de charpente, pied protégé jaune / noir
        void Poteau(Vector3 p)
        {
            var g = Groupe("Poteau", b, p);
            Bloc("Fut", g, new Vector3(0, 4, 0), new Vector3(0.4f, 8, 0.4f), Acier);
            Bloc("Protection", g, new Vector3(0, 0.5f, 0), new Vector3(0.46f, 1f, 0.46f), Jaune);
            Bloc("Bande1", g, new Vector3(0, 0.3f, 0), new Vector3(0.47f, 0.12f, 0.47f), Noir);
            Bloc("Bande2", g, new Vector3(0, 0.7f, 0), new Vector3(0.47f, 0.12f, 0.47f), Noir);
        }
        for (float x = -12; x <= 12; x += 6) Poteau(new Vector3(x, 0, 13.75f));
        for (float z = -6; z <= 9; z += 5) { Poteau(new Vector3(-14.75f, 0, z)); Poteau(new Vector3(14.75f, 0, z)); }

        // Toiture et fermes
        Bloc("Toit", b, new Vector3(0, 8.1f, 3), new Vector3(30.4f, 0.2f, 22.4f), Sombre, true, false);
        for (float z = -6; z <= 12; z += 3) Bloc("Ferme", b, new Vector3(0, 7.7f, z), new Vector3(30, 0.35f, 0.18f), Acier, true, false);
        for (float x = -9; x <= 9; x += 6) Bloc("Panne", b, new Vector3(x, 7.45f, 3), new Vector3(0.15f, 0.15f, 22), Acier, true, false);

        // Allées de circulation (lignes jaunes) et passage piéton vert
        LigneSol(b, new Vector3(0, 0, -2.3f), new Vector3(28, 0, 0.1f), Jaune);
        LigneSol(b, new Vector3(0, 0, -3.9f), new Vector3(28, 0, 0.1f), Jaune);
        LigneSol(b, new Vector3(-11.2f, 0, 5.05f), new Vector3(0.1f, 0, 14.3f), Jaune);
        LigneSol(b, new Vector3(-9.6f, 0, 5.05f), new Vector3(0.1f, 0, 14.3f), Jaune);
        var vert = M("Vert_Sol", 0.1f, 0.55f, 0.25f, 0f, 0.4f);
        for (int i = 0; i < 6; i++) LigneSol(b, new Vector3(-10.4f, 0, -2.55f - i * 0.25f), new Vector3(1.4f, 0, 0.12f), vert);
    }

    // ================= 2. Le poste ErgoShare (cœur de la démo) =================
    static Transform PosteErgoShare()
    {
        var p = new GameObject("Poste_ErgoShare").transform;

        // Établi acier : plateau à 0,80 m (le cobot est posé dessus, comme dans la scène Poste)
        var etabli = Groupe("Etabli", p, Vector3.zero);
        Bloc("Plateau", etabli, new Vector3(0, 0.775f, 0), new Vector3(1.2f, 0.05f, 0.8f), Inox);
        foreach (var sx in new[] { -0.55f, 0.55f }) foreach (var sz in new[] { -0.35f, 0.35f })
            Bloc("Pied", etabli, new Vector3(sx, 0.375f, sz), new Vector3(0.05f, 0.75f, 0.05f), Acier);
        Bloc("Etagere", etabli, new Vector3(0, 0.15f, 0), new Vector3(1.1f, 0.03f, 0.7f), Acier);
        Cyl("Embase_Robot", etabli, new Vector3(0.35f, 0.81f, 0.1f), 0.2f, 0.02f, Sombre);
        PosteDetaille(p, etabli);   // J6 : vrais objets des 5 tâches + poste rangé (gabarit, visseuse, loupe, étiquettes, cartons…)

        // Le cobot UR5e pilotable (clavier aujourd'hui, ordres MQTT au J6)
        var robot = OutilsUsine.ConstruireUR5e();
        robot.name = "UR5e_Poste (pilotable)";
        robot.SetParent(p, false);
        robot.localPosition = new Vector3(0.35f, 0.8f, 0.1f);
        robot.localRotation = Quaternion.Euler(0, -90, 0);
        Pince(robot.GetComponent<Arm>());
        robot.gameObject.AddComponent<MqttLink>();         // J6 : relié au broker (compte cobot)
        robot.gameObject.AddComponent<RecepteurCobot>();   // J6 : exécute cobot/cmd, répond sur cobot/etat
        robot.gameObject.AddComponent<CobotObjets>();      // J6 : il prend, visse, contrôle, étiquette la pièce de SON gabarit
        robot.gameObject.AddComponent<ZoneSecurite>();     // J7 : ralentit / arrête le bras près de l'opérateur
        robot.gameObject.AddComponent<OrderVerifier>();    // J7 : signature, anti-rejeu, limites, zone
        var bras = robot.GetComponent<Arm>();
        bras.angles = new float[] { 57, -139, 120, -71, -90, 0 };   // départ = pose « attente » (au-dessus de SA zone)
        bras.Appliquer();

        // Bac bas (tâche T1 « Prendre la pièce, bac bas » : RULA 5, confiée au cobot par l'optimiseur)
        var bleu = M("Bac_Bleu", 0.08f, 0.33f, 0.72f, 0f, 0.35f);
        // Placé à portée du cobot (UR5e : 0,85 m max), sur un support bas à droite de l'établi
        Bloc("Support_Bac", p, new Vector3(0.87f, 0.25f, -0.1f), new Vector3(0.5f, 0.5f, 0.4f), Acier);
        // T4 du cobot : son carton attend sur un support à côté du bac, il le pose sur l'étagère haute du fond
        Bloc("Support_Carton", p, new Vector3(0.87f, 0.25f, 0.35f), new Vector3(0.4f, 0.5f, 0.3f), Acier);
        CartonFerme("Carton_Cobot", p, new Vector3(0.87f, 0.5f, 0.35f));
        var bac = Groupe("Bac_Bas_T1", p, new Vector3(0.87f, 0.5f, -0.1f));
        Bloc("Fond", bac, new Vector3(0, 0.02f, 0), new Vector3(0.5f, 0.04f, 0.4f), bleu);
        Bloc("Paroi_Av", bac, new Vector3(0, 0.15f, -0.19f), new Vector3(0.5f, 0.26f, 0.02f), bleu);
        Bloc("Paroi_Ar", bac, new Vector3(0, 0.15f, 0.19f), new Vector3(0.5f, 0.26f, 0.02f), bleu);
        Bloc("Paroi_G", bac, new Vector3(-0.24f, 0.15f, 0), new Vector3(0.02f, 0.26f, 0.4f), bleu);
        Bloc("Paroi_D", bac, new Vector3(0.24f, 0.15f, 0), new Vector3(0.02f, 0.26f, 0.4f), bleu);
        for (int i = 0; i < 6; i++) Boitier("Piece", bac, new Vector3(-0.15f + (i % 3) * 0.15f, 0.04f, -0.08f + (i / 3) * 0.16f));   // boîtiers alu bruts

        // L'ouvrier réel (Mixamo) : debout à ~5 cm du bord de l'établi ; ses objets sont dans sa zone de portée normale (≤ 0,4 m).
        var ouvrierPoste = Ouvrier("Ouvrier_Poste", p, new Vector3(-0.2f, 0, -0.55f), 0f, false);
        if (ouvrierPoste.GetComponent<Animator>() != null)
            ouvrierPoste.AddComponent<OuvrierTravail>();   // J6 : il fait SES tâches du plan sur les vrais objets (IK)
        var vert = M("Vert_Sol", 0.1f, 0.55f, 0.25f, 0f, 0.4f);   // zone de travail de l'ouvrier
        LigneSol(p, new Vector3(-0.2f, 0, -1.05f), new Vector3(0.7f, 0, 0.06f), vert);
        LigneSol(p, new Vector3(-0.2f, 0, -0.45f), new Vector3(0.7f, 0, 0.06f), vert);

        // Pupitre IHM : le Gantt homme / cobot de l'optimiseur (J4) à côté de l'ouvrier
        // L'écran regarde vers l'ouvrier et la caméra (face visible = -z local, tournée de -65°)
        var ihm = Groupe("IHM_Pupitre", p, new Vector3(-1.85f, 0, -0.55f), -65f);
        Cyl("Pied", ihm, new Vector3(0, 0.55f, 0), 0.06f, 1.1f, Acier);
        Bloc("Socle", ihm, new Vector3(0, 0.02f, 0), new Vector3(0.4f, 0.04f, 0.4f), Acier);
        var ecran = Groupe("Ecran", ihm, new Vector3(0, 1.3f, 0));
        ecran.localRotation = Quaternion.Euler(12, 0, 0);
        Bloc("Boitier", ecran, Vector3.zero, new Vector3(0.6f, 0.42f, 0.05f), Sombre);
        var vue = Bloc("Affichage", ecran, new Vector3(0, 0, -0.027f), new Vector3(0.54f, 0.36f, 1f), MaterielIHM(), true, false, PrimitiveType.Quad);
        ecran.gameObject.AddComponent<EcranIHM>();   // J6 : en Play, l'écran affiche le vrai plan (plan/affectation)

        // Zone de la cellule, clôture à l'arrière et sur le côté (l'avant reste ouvert : c'est un cobot)
        ZoneHachuree(p, new Vector3(0, 0, 0.1f), 4.2f, 3.2f);
        Cloture(p, new Vector3(-2.1f, 0, 1.75f), new Vector3(2.15f, 0, 1.75f));
        Cloture(p, new Vector3(2.15f, 0, 1.75f), new Vector3(2.15f, 0, -0.6f));

        // Armoire électrique de la cellule + colonne lumineuse (vert = en marche)
        var armoire = Groupe("Armoire_Electrique", p, new Vector3(2.9f, 0, 1.2f));
        var gris = M("Armoire", 0.78f, 0.79f, 0.8f, 0.2f, 0.45f);
        Bloc("Socle", armoire, new Vector3(0, 0.05f, 0), new Vector3(0.9f, 0.1f, 0.5f), Sombre);
        Bloc("Caisson", armoire, new Vector3(0, 1.05f, 0), new Vector3(0.9f, 1.9f, 0.5f), gris);
        Bloc("Joint_Portes", armoire, new Vector3(0, 1.05f, -0.252f), new Vector3(0.008f, 1.85f, 0.005f), Sombre);
        Bloc("Poignee", armoire, new Vector3(0.07f, 1.1f, -0.265f), new Vector3(0.02f, 0.15f, 0.03f), Sombre);
        Bloc("Ecran_Armoire", armoire, new Vector3(-0.22f, 1.5f, -0.253f), new Vector3(0.22f, 0.15f, 0.005f), Emissif("Ecran_Cyan", new Color(0.2f, 0.8f, 1f), 1.5f));
        Bloc("Etiquette_Danger", armoire, new Vector3(-0.22f, 1.2f, -0.253f), new Vector3(0.12f, 0.12f, 0.005f), Jaune);
        Balise(armoire, new Vector3(0.3f, 2.0f, 0), 0);
        return robot;
    }

    // ================= Poste détaillé : les vrais objets des 5 tâches =================
    // Positions alignées sur les poses mesurées du cobot (ErgoShare > Vérifier les poses) :
    // pince « vissage » = (-0,15 ; 0,88 ; -0,05) au-dessus du gabarit, « etagere » = (0,21 ; 1,33 ; 0,84).
    // Les objets qui bougeront (étapes 2 et 3) sont non statiques et gardent un nom stable.
    static Material Alu        => M("Alu_Boitier", 0.78f, 0.80f, 0.82f, 0.9f, 0.55f);
    static Material AluSombre  => M("Alu_Couvercle", 0.52f, 0.55f, 0.58f, 0.85f, 0.5f);
    static Material Blanc      => M("Blanc", 0.92f, 0.92f, 0.9f, 0f, 0.3f);
    static Material Rouge      => M("Rouge", 0.8f, 0.1f, 0.08f, 0f, 0.45f);
    static Material OrangeOutil => M("Orange_Outil", 0.95f, 0.45f, 0.05f, 0.1f, 0.45f);

    static void PosteDetaille(Transform p, Transform etabli)
    {
        // Tapis ESD vert sur la moitié « ouvrier » de l'établi + tapis anti-fatigue au sol
        Bloc("Tapis_ESD", etabli, new Vector3(-0.22f, 0.8015f, -0.1f), new Vector3(0.74f, 0.003f, 0.56f), M("Tapis_ESD", 0.1f, 0.32f, 0.28f, 0f, 0.2f), true, false);
        var tapisSol = Groupe("Tapis_Anti_Fatigue", p, new Vector3(-0.2f, 0, -0.8f));
        Bloc("Caoutchouc", tapisSol, new Vector3(0, 0.008f, 0), new Vector3(0.9f, 0.016f, 0.55f), Noir, true, false);
        foreach (var sz in new[] { -0.265f, 0.265f }) Bloc("Bord_Jaune", tapisSol, new Vector3(0, 0.017f, sz), new Vector3(0.9f, 0.002f, 0.02f), Jaune, true, false);

        // Travail EN DÉCALÉ (takt) : chacun son gabarit. Celui qui a T1 (amont) prépare la pièce n+1 pendant que
        // l'autre (aval) finit la pièce n ; la pièce passe de l'un à l'autre par la zone TAMPON.
        GabaritSerrage("Gabarit", etabli, new Vector3(-0.15f, 0.80f, -0.18f));          // gabarit de l'ouvrier
        Place(etabli.Find("Gabarit"), 0.02f);
        GabaritSerrage("Gabarit_Cobot", etabli, new Vector3(0.40f, 0.80f, -0.25f));     // gabarit du cobot, à sa droite (ISO/TS 15066)
        Place(etabli.Find("Gabarit_Cobot"), 0.02f);
        var voyantC = Groupe("Voyant_Cobot", etabli, new Vector3(0.55f, 0.80f, -0.40f));
        Bloc("Boitier", voyantC, new Vector3(0, 0.02f, 0), new Vector3(0.06f, 0.04f, 0.04f), Sombre);
        Cyl("Lampe", voyantC, new Vector3(0, 0.05f, 0), 0.03f, 0.02f, M("Voyant_Off", 0.18f, 0.3f, 0.18f, 0f, 0.8f), false);
        Plateau("Tampon", etabli, new Vector3(0.06f, 0.80f, -0.15f), Jaune);               // entre les deux : une pièce au plus
        Plateau("Sortie_Ouvrier", etabli, new Vector3(-0.40f, 0.80f, -0.30f), M("Vert_Sortie", 0.1f, 0.55f, 0.25f, 0f, 0.4f));   // pièces finies
        Plateau("Sortie_Cobot", etabli, new Vector3(0.50f, 0.80f, 0.30f), M("Vert_Sortie", 0.1f, 0.55f, 0.25f, 0f, 0.4f));
        // Les pièces qui circulent (réserve) : « Piece » est dans le gabarit de l'ouvrier, les autres attendent cachées
        for (int i = 0; i < 6; i++)
        {
            var piece = Boitier(i == 0 ? "Piece" : "Piece_" + (i + 1), etabli, new Vector3(-0.15f, 0.82f, -0.18f));
            piece.gameObject.AddComponent<Produit>();   // ses vis, ses étiquettes
            piece.gameObject.SetActive(i == 0);
        }
        etabli.gameObject.AddComponent<Flux>();         // qui a la pièce où : gabarits, tampon, sorties (selon le plan)


        // T2 : visseuse sans fil debout sur sa batterie + bac à vis
        var vis = Groupe("Visseuse", etabli, new Vector3(-0.42f, 0.80f, -0.12f), 20f);
        Bloc("Batterie", vis, new Vector3(0, 0.017f, 0), new Vector3(0.06f, 0.034f, 0.075f), Sombre, false);
        Bloc("Poignee", vis, new Vector3(0, 0.085f, -0.005f), new Vector3(0.032f, 0.1f, 0.042f), OrangeOutil, false);
        Bloc("Moteur", vis, new Vector3(0, 0.15f, 0.02f), new Vector3(0.042f, 0.046f, 0.12f), OrangeOutil, false);
        Bloc("Gachette", vis, new Vector3(0, 0.115f, 0.022f), new Vector3(0.012f, 0.025f, 0.012f), Noir, false);
        var mandrin = Cyl("Mandrin", vis, new Vector3(0, 0.15f, 0.095f), 0.03f, 0.035f, Sombre, false);
        mandrin.transform.localRotation = Quaternion.Euler(90, 0, 0);
        var embout = Cyl("Embout", vis, new Vector3(0, 0.15f, 0.13f), 0.006f, 0.04f, Inox, false);
        embout.transform.localRotation = Quaternion.Euler(90, 0, 0);
        var bacVis = Groupe("Bac_Vis", etabli, new Vector3(-0.30f, 0.80f, 0.17f));
        Bloc("Fond", bacVis, new Vector3(0, 0.003f, 0), new Vector3(0.12f, 0.006f, 0.09f), Sombre);
        foreach (var (pos, t) in new[] { (new Vector3(0, 0.015f, -0.044f), new Vector3(0.12f, 0.03f, 0.004f)), (new Vector3(0, 0.015f, 0.044f), new Vector3(0.12f, 0.03f, 0.004f)),
                                         (new Vector3(-0.058f, 0.015f, 0), new Vector3(0.004f, 0.03f, 0.09f)), (new Vector3(0.058f, 0.015f, 0), new Vector3(0.004f, 0.03f, 0.09f)) })
            Bloc("Paroi", bacVis, pos, t, Sombre);
        for (int i = 0; i < 14; i++)
            Cyl("Vis", bacVis, new Vector3(-0.045f + (i % 7) * 0.015f, 0.012f, -0.02f + (i / 7) * 0.035f + (i % 2) * 0.006f), 0.006f, 0.012f, Inox, false);

        // T3 : lampe-loupe articulée (à gauche, hors du passage du cobot) + voyant du contrôle (gris = pas encore contrôlé)
        var lampe = Groupe("Lampe_Loupe", etabli, Vector3.zero);
        var a = new Vector3(-0.56f, 0.86f, 0.3f); var b = new Vector3(-0.52f, 1.28f, 0.16f); var c = new Vector3(-0.4f, 1.16f, -0.02f);
        Bloc("Pince_Table", lampe, new Vector3(-0.56f, 0.82f, 0.3f), new Vector3(0.05f, 0.05f, 0.06f), Sombre);
        Tube("Bras_Bas", lampe, a, b, 0.02f, Blanc);
        Tube("Bras_Haut", lampe, b, c, 0.018f, Blanc);
        Cyl("Rotule", lampe, b, 0.035f, 0.035f, Sombre);
        var tete = Groupe("Tete", lampe, c);
        tete.localRotation = Quaternion.Euler(0, 0, 18);
        Cyl("Anneau", tete, Vector3.zero, 0.17f, 0.035f, Blanc);
        Cyl("Led", tete, new Vector3(0, -0.012f, 0), 0.15f, 0.014f, Emissif("Loupe_Led", new Color(1f, 0.97f, 0.9f), 2.5f), true);
        Cyl("Verre", tete, new Vector3(0, -0.02f, 0), 0.11f, 0.004f, Transparent("Verre_Loupe", new Color(0.8f, 0.9f, 1f, 0.3f)));
        var voyant = Groupe("Voyant_Controle", etabli, new Vector3(-0.15f, 0.80f, 0.05f));
        Bloc("Boitier", voyant, new Vector3(0, 0.02f, 0), new Vector3(0.06f, 0.04f, 0.04f), Sombre);
        Cyl("Lampe", voyant, new Vector3(0, 0.05f, 0), 0.03f, 0.02f, M("Voyant_Off", 0.18f, 0.3f, 0.18f, 0f, 0.8f), false);

        // T5 : dérouleur d'étiquettes (rouleau blanc, une étiquette qui dépasse)
        var der = Groupe("Derouleur_Etiquettes", etabli, new Vector3(-0.47f, 0.80f, 0.08f));   // l'étiquette sort vers l'ouvrier
        Bloc("Corps", der, new Vector3(0, 0.035f, 0), new Vector3(0.08f, 0.07f, 0.11f), Sombre);
        var rouleau = Cyl("Rouleau", der, new Vector3(0, 0.08f, 0.01f), 0.07f, 0.05f, Blanc);
        rouleau.transform.localRotation = Quaternion.Euler(0, 0, 90);
        Bloc("Etiquette", der, new Vector3(0, 0.05f, -0.06f), new Vector3(0.045f, 0.002f, 0.03f), Blanc, false);

        // T4 : cartons prêts (pliés à plat + un carton monté) à droite, devant le cobot
        var pile = Groupe("Cartons_A_Plat", etabli, new Vector3(0.12f, 0.80f, -0.3f));
        for (int i = 0; i < 4; i++) Bloc("Carton_Plie", pile, new Vector3(0, 0.004f + i * 0.008f, 0), new Vector3(0.22f, 0.007f, 0.16f), Carton);
        CartonFerme("Carton_T4", etabli, new Vector3(0.12f, 0.832f, -0.3f));

        // Côté ouvrier : bac bas à sa droite (T1), étagère haute à sa gauche (T4)
        var basOuv = Groupe("Bac_Bas_Ouvrier", p, new Vector3(0.15f, 0, -0.62f));
        foreach (var sx in new[] { -0.15f, 0.15f }) foreach (var sz in new[] { -0.12f, 0.12f })
            Bloc("Pied", basOuv, new Vector3(sx, 0.19f, sz), new Vector3(0.03f, 0.38f, 0.03f), Acier);
        Bloc("Plateau", basOuv, new Vector3(0, 0.38f, 0), new Vector3(0.34f, 0.02f, 0.28f), Acier);
        var bacOuv = PetitBac("Bac", basOuv, new Vector3(0, 0.39f, 0), M("Bac_Orange", 0.9f, 0.45f, 0.05f, 0f, 0.35f));
        foreach (var sz in new[] { -0.06f, 0.06f }) Boitier("Piece_Stock", bacOuv, new Vector3(0, 0.01f, sz));
        var etOuv = Groupe("Etagere_Ouvrier", p, new Vector3(-0.65f, 0, -0.62f));
        foreach (var sx in new[] { -0.18f, 0.18f }) foreach (var sz in new[] { -0.15f, 0.15f })
            Bloc("Montant", etOuv, new Vector3(sx, 0.875f, sz), new Vector3(0.035f, 1.75f, 0.035f), BleuRack);
        Bloc("Planche_Basse", etOuv, new Vector3(0, 1.0f, 0), new Vector3(0.4f, 0.025f, 0.34f), Orange);
        Bloc("Planche_Haute", etOuv, new Vector3(0, 1.6f, 0), new Vector3(0.4f, 0.025f, 0.34f), Orange);
        var place = Groupe("Emplacement", etOuv, new Vector3(0, 1.6125f, 0));   // le carton posé en hauteur (RULA 6)
        Bloc("Marque", place, new Vector3(0, 0.001f, 0), new Vector3(0.22f, 0.002f, 0.16f), Jaune, true, false);
        CartonFerme("Carton_Stocke", etOuv, new Vector3(0, 1.0125f, 0));

        // Étagère haute derrière l'établi : la pince « etagere » pose le carton sur la planche haute (dessus à 1,23 m)
        var et = Groupe("Etagere_Haute", p, new Vector3(0.2f, 0, 0.86f));
        foreach (var sx in new[] { -0.6f, 0.6f }) foreach (var sz in new[] { -0.14f, 0.14f })
            Bloc("Montant", et, new Vector3(sx, 0.75f, sz), new Vector3(0.04f, 1.5f, 0.04f), BleuRack);
        Bloc("Planche_Basse", et, new Vector3(0, 0.45f, 0), new Vector3(1.24f, 0.03f, 0.32f), Orange);
        Bloc("Planche_Haute", et, new Vector3(0, 1.215f, 0), new Vector3(1.24f, 0.03f, 0.32f), Orange);
        Bloc("Barre_LED", et, new Vector3(0, 1.19f, -0.12f), new Vector3(1.1f, 0.012f, 0.025f), Emissif("LED_Blanc", Color.white, 1.5f), true, false);
        Bloc("Emplacement", et, new Vector3(0, 1.231f, 0), new Vector3(0.26f, 0.002f, 0.2f), Jaune, true, false);   // place libre du carton
        foreach (var x in new[] { -0.45f, -0.22f, 0.45f }) CartonFerme("Carton_Stocke", et, new Vector3(x, 1.23f, 0));
        Color[] bacs = { new Color(0.08f, 0.33f, 0.72f), new Color(0.9f, 0.45f, 0.05f), new Color(0.1f, 0.55f, 0.25f), new Color(0.08f, 0.33f, 0.72f) };
        for (int i = 0; i < bacs.Length; i++) PetitBac("Bac_Rangement", et, new Vector3(-0.42f + i * 0.28f, 0.465f, -0.02f), M("Bac_" + i, bacs[i].r, bacs[i].g, bacs[i].b, 0f, 0.35f));

        // Panneau à outils (« shadow board ») sous la planche haute : chaque outil a sa silhouette peinte
        var pan = Groupe("Panneau_Outils", et, new Vector3(0, 0.84f, 0.14f));
        Bloc("Panneau", pan, Vector3.zero, new Vector3(1.16f, 0.7f, 0.012f), Blanc);
        var silhouette = M("Silhouette", 0.25f, 0.25f, 0.27f, 0f, 0.3f);
        (string nom, Vector3 pos, Vector3 taille, float rot, Material mat)[] outils =
        {
            ("Cle_Plate", new Vector3(-0.45f, 0.1f, 0), new Vector3(0.02f, 0.2f, 0.008f), 0f, Inox),
            ("Cle_Plate", new Vector3(-0.39f, 0.08f, 0), new Vector3(0.02f, 0.17f, 0.008f), 0f, Inox),
            ("Pince_Coupante", new Vector3(-0.25f, 0.05f, 0), new Vector3(0.05f, 0.18f, 0.012f), 10f, Rouge),
            ("Tournevis", new Vector3(-0.1f, 0.08f, 0), new Vector3(0.018f, 0.22f, 0.018f), 0f, OrangeOutil),
            ("Tournevis", new Vector3(-0.05f, 0.08f, 0), new Vector3(0.018f, 0.2f, 0.018f), 0f, BleuUR),
            ("Cle_Dynamo", new Vector3(0.12f, 0.06f, 0), new Vector3(0.03f, 0.3f, 0.02f), -15f, Sombre),
            ("Metre", new Vector3(0.32f, 0.1f, 0), new Vector3(0.07f, 0.07f, 0.035f), 0f, Jaune),
            ("Cutter", new Vector3(0.45f, 0.1f, 0), new Vector3(0.025f, 0.14f, 0.012f), 0f, OrangeOutil),
            ("Pistolet_Ruban", new Vector3(0.36f, -0.18f, 0), new Vector3(0.16f, 0.1f, 0.04f), 0f, Rouge),
        };
        foreach (var o in outils)
        {
            var s = Bloc("Silhouette", pan, o.pos + new Vector3(0, 0, -0.007f), o.taille + new Vector3(0.01f, 0.01f, -o.taille.z + 0.001f), silhouette, true, false);
            s.transform.localRotation = Quaternion.Euler(0, 0, o.rot);
            var t = Bloc(o.nom, pan, o.pos + new Vector3(0, 0, -0.008f - o.taille.z / 2f), o.taille, o.mat);
            t.transform.localRotation = Quaternion.Euler(0, 0, o.rot);
        }

        // Fiche de poste (instruction de travail) devant l'ouvrier, sur le montant gauche de l'étagère
        var fiche = Groupe("Fiche_De_Poste", et, new Vector3(-0.6f, 1.0f, -0.165f));
        Bloc("Support", fiche, new Vector3(0, 0, 0.005f), new Vector3(0.23f, 0.31f, 0.006f), Sombre);
        Bloc("Feuille", fiche, Vector3.zero, new Vector3(0.21f, 0.297f, 0.002f), Blanc, true, false);
        Bloc("Titre", fiche, new Vector3(0, 0.125f, -0.002f), new Vector3(0.19f, 0.025f, 0.001f), BleuUR, true, false);
        for (int i = 0; i < 9; i++)
            Bloc("Ligne", fiche, new Vector3(-0.01f + (i % 3) * 0.01f, 0.08f - i * 0.024f, -0.002f), new Vector3(0.15f - (i % 3) * 0.02f, 0.006f, 0.001f), silhouette, true, false);

        // Multiprise à l'arrière de l'établi, bacs sous l'établi, bac rebut rouge à gauche
        var prise = Groupe("Multiprise", etabli, new Vector3(-0.25f, 0.80f, 0.36f));
        Bloc("Corps", prise, new Vector3(0, 0.015f, 0), new Vector3(0.32f, 0.03f, 0.05f), Blanc);
        for (int i = 0; i < 4; i++) Bloc("Prise", prise, new Vector3(-0.11f + i * 0.07f, 0.031f, 0), new Vector3(0.03f, 0.002f, 0.03f), Sombre, true, false);
        Bloc("Interrupteur", prise, new Vector3(0.14f, 0.031f, 0), new Vector3(0.015f, 0.004f, 0.02f), Rouge, true, false);
        for (int i = 0; i < 3; i++) PetitBac("Bac_Pieces", etabli, new Vector3(-0.35f + i * 0.35f, 0.165f, -0.05f), M("Bac_Bleu", 0.08f, 0.33f, 0.72f, 0f, 0.35f));
        var rebut = Groupe("Bac_Rebut", p, new Vector3(-0.85f, 0, -0.15f));
        Bloc("Cuve", rebut, new Vector3(0, 0.2f, 0), new Vector3(0.3f, 0.4f, 0.3f), Rouge);
        Bloc("Bande_Blanche", rebut, new Vector3(0, 0.3f, -0.152f), new Vector3(0.22f, 0.06f, 0.002f), Blanc, true, false);
    }

    // Gabarit de serrage : semelle, butées jaunes, pions de centrage, bride rapide (sauterelle) rouge
    // « Place » = où se pose le DESSOUS d'une pièce (gabarit, tampon, sortie) : le script Flux s'en sert
    static Transform Place(Transform parent, float y)
    {
        var t = Groupe("Place", parent, new Vector3(0, y, 0));
        return t;
    }

    // Petit plateau à rebords (16 × 13 cm) : zone tampon, bac de sortie
    static void Plateau(string nom, Transform parent, Vector3 pos, Material bord)
    {
        var pl = Groupe(nom, parent, pos);
        Bloc("Fond", pl, new Vector3(0, 0.003f, 0), new Vector3(0.16f, 0.006f, 0.13f), Sombre);
        foreach (var (c, t) in new[] { (new Vector3(0, 0.012f, -0.063f), new Vector3(0.16f, 0.018f, 0.004f)), (new Vector3(0, 0.012f, 0.063f), new Vector3(0.16f, 0.018f, 0.004f)),
                                       (new Vector3(-0.078f, 0.012f, 0), new Vector3(0.004f, 0.018f, 0.13f)), (new Vector3(0.078f, 0.012f, 0), new Vector3(0.004f, 0.018f, 0.13f)) })
            Bloc("Rebord", pl, c, t, bord);
        Place(pl, 0.006f);
    }

    static void GabaritSerrage(string nom, Transform parent, Vector3 pos)
    {
        var gab = Groupe(nom, parent, pos);
        Bloc("Semelle", gab, new Vector3(0, 0.01f, 0), new Vector3(0.24f, 0.02f, 0.2f), Acier);
        Bloc("Butee_G", gab, new Vector3(-0.068f, 0.03f, 0), new Vector3(0.012f, 0.02f, 0.11f), Jaune);
        Bloc("Butee_Ar", gab, new Vector3(0, 0.03f, 0.053f), new Vector3(0.15f, 0.02f, 0.012f), Jaune);
        foreach (var sx in new[] { -0.095f, 0.095f }) Cyl("Pion", gab, new Vector3(sx, 0.03f, -0.075f), 0.012f, 0.02f, Inox);
        var sauterelle = Groupe("Sauterelle", gab, new Vector3(0.098f, 0.02f, 0.06f));
        Bloc("Socle", sauterelle, new Vector3(0, 0.01f, 0), new Vector3(0.03f, 0.02f, 0.04f), Sombre);
        var levier = Bloc("Levier", sauterelle, new Vector3(0, 0.045f, -0.01f), new Vector3(0.012f, 0.06f, 0.012f), Rouge);
        levier.transform.localRotation = Quaternion.Euler(-35, 0, 0);
    }

    // Boîtier alu (corps + couvercle + 4 trous de vis) posé par le dessous à « bas » : dessus à +4,7 cm
    static Transform Boitier(string nom, Transform parent, Vector3 bas)
    {
        var b = Groupe(nom, parent, bas);
        Bloc("Corps", b, new Vector3(0, 0.02f, 0), new Vector3(0.12f, 0.04f, 0.09f), Alu, false);
        Bloc("Couvercle", b, new Vector3(0, 0.043f, 0), new Vector3(0.115f, 0.006f, 0.085f), AluSombre, false);
        foreach (var sx in new[] { -0.045f, 0.045f }) foreach (var sz in new[] { -0.03f, 0.03f })
            Cyl("Trou", b, new Vector3(sx, 0.0465f, sz), 0.008f, 0.002f, Noir, false);
        Bloc("Connecteur", b, new Vector3(0.062f, 0.02f, 0), new Vector3(0.006f, 0.015f, 0.03f), Noir, false);
        return b;
    }

    // Carton fermé (20 × 10 × 14 cm) posé par le dessous, avec son ruban adhésif
    static Transform CartonFerme(string nom, Transform parent, Vector3 bas)
    {
        var c = Groupe(nom, parent, bas);
        Bloc("Boite", c, new Vector3(0, 0.05f, 0), new Vector3(0.2f, 0.1f, 0.14f), Carton, false);
        Bloc("Ruban", c, new Vector3(0, 0.1005f, 0), new Vector3(0.2f, 0.002f, 0.04f), M("Ruban", 0.75f, 0.62f, 0.4f, 0f, 0.7f), false, false);
        return c;
    }

    static Transform PetitBac(string nom, Transform parent, Vector3 bas, Material mat)
    {
        var b = Groupe(nom, parent, bas);
        Bloc("Fond", b, new Vector3(0, 0.005f, 0), new Vector3(0.22f, 0.01f, 0.28f), mat);
        Bloc("Paroi_Av", b, new Vector3(0, 0.05f, -0.135f), new Vector3(0.22f, 0.07f, 0.01f), mat);   // façade basse (prise facile)
        Bloc("Paroi_Ar", b, new Vector3(0, 0.07f, 0.135f), new Vector3(0.22f, 0.13f, 0.01f), mat);
        Bloc("Paroi_G", b, new Vector3(-0.105f, 0.06f, 0), new Vector3(0.01f, 0.11f, 0.28f), mat);
        Bloc("Paroi_D", b, new Vector3(0.105f, 0.06f, 0), new Vector3(0.01f, 0.11f, 0.28f), mat);
        Bloc("Etiquette", b, new Vector3(0, 0.05f, -0.141f), new Vector3(0.08f, 0.03f, 0.002f), Blanc, true, false);
        return b;
    }

    // Cylindre tendu entre deux points (bras de lampe, tubes)
    static GameObject Tube(string nom, Transform parent, Vector3 a, Vector3 b, float d, Material mat)
    {
        var go = Cyl(nom, parent, (a + b) / 2f, d, Vector3.Distance(a, b), mat);
        go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, b - a);
        return go;
    }

    static void Pince(Arm arm)
    {
        var bride = arm.moteurs[5];                    // bride outil du UR5e (axe outil = y local)
        var noir = M("Pince", 0.08f, 0.08f, 0.09f, 0.3f, 0.5f);
        Cyl("Pince_Adaptateur", bride, new Vector3(0, 0.01f, 0), 0.075f, 0.02f, noir, false);
        Bloc("Pince_Corps", bride, new Vector3(0, 0.045f, 0), new Vector3(0.09f, 0.05f, 0.05f), noir, false);
        Bloc("Doigt_G", bride, new Vector3(-0.025f, 0.095f, 0), new Vector3(0.012f, 0.05f, 0.025f), Inox, false);
        Bloc("Doigt_D", bride, new Vector3(0.025f, 0.095f, 0), new Vector3(0.012f, 0.05f, 0.025f), Inox, false);
        // Caméra de vision sur la pince (T3 contrôle visuel par le cobot)
        Bloc("Camera_Vision", bride, new Vector3(0.065f, 0.05f, 0), new Vector3(0.035f, 0.03f, 0.045f), noir, false);
        Cyl("Objectif", bride, new Vector3(0.065f, 0.07f, 0), 0.02f, 0.012f, Vitre, false);
    }

    // ================= 3. Ligne de convoyage + cellules UR5e automatiques =================
    static void LigneConvoyeur()
    {
        var l = new GameObject("Ligne_Convoyeur").transform;
        l.position = new Vector3(-4f, 0, 4.5f);
        var cadre = M("Cadre_Convoyeur", 0.25f, 0.4f, 0.55f, 0.4f, 0.5f);
        var tapis = M("Tapis", 0.07f, 0.07f, 0.08f, 0f, 0.3f);
        Bloc("Tapis", l, new Vector3(0, 0.85f, 0), new Vector3(14, 0.05f, 0.6f), tapis);
        Bloc("Rive_Av", l, new Vector3(0, 0.89f, -0.33f), new Vector3(14, 0.1f, 0.05f), cadre);
        Bloc("Rive_Ar", l, new Vector3(0, 0.89f, 0.33f), new Vector3(14, 0.1f, 0.05f), cadre);
        for (float x = -7; x <= 7; x += 2)
            foreach (var z in new[] { -0.28f, 0.28f }) Bloc("Pied", l, new Vector3(x, 0.4f, z), new Vector3(0.06f, 0.8f, 0.06f), cadre);
        foreach (var x in new[] { -7.05f, 7.05f })
        {
            var rouleau = Cyl("Rouleau", l, new Vector3(x, 0.85f, 0), 0.1f, 0.62f, Inox);
            rouleau.transform.localRotation = Quaternion.Euler(90, 0, 0);
        }

        // Cartons qui avancent (script Convoyeur)
        var cartons = Groupe("Cartons", l, Vector3.zero);
        cartons.gameObject.AddComponent<Convoyeur>();
        var scotch = M("Scotch", 0.75f, 0.62f, 0.4f, 0f, 0.6f);
        for (int i = 0; i < 7; i++)
        {
            var c = Groupe("Carton", cartons, new Vector3(-6.5f + i * 2f, 1.025f, 0));
            Bloc("Boite", c, Vector3.zero, new Vector3(0.4f, 0.3f, 0.35f), Carton, false);
            Bloc("Scotch", c, new Vector3(0, 0.151f, 0), new Vector3(0.4f, 0.003f, 0.06f), scotch, false, false);
        }

        // Trois cellules UR5e automatiques le long de la ligne (même modèle que le cobot du poste)
        (float x, float z, float rot, float phase)[] cellules = { (-4f, 0.85f, -90f, 0f), (0.5f, 0.85f, -90f, 2.7f), (5f, -0.85f, 90f, 5.1f) };
        foreach (var c in cellules)
        {
            var cell = Groupe("Cellule_UR5e", l, new Vector3(c.x, 0, c.z));
            Bloc("Socle", cell, new Vector3(0, 0.4f, 0), new Vector3(0.45f, 0.8f, 0.45f), Sombre);
            var r = OutilsUsine.ConstruireUR5e();
            r.name = "UR5e_Auto";
            r.SetParent(cell, false);
            r.localPosition = new Vector3(0, 0.8f, 0);
            r.localRotation = Quaternion.Euler(0, c.rot, 0);
            var arm = r.GetComponent<Arm>();
            arm.clavier = false;
            Pince(arm);
            var cycle = r.gameObject.AddComponent<CycleAuto>();
            cycle.decalage = c.phase;
            ZoneHachuree(cell, Vector3.zero, 1.6f, 1.6f);
            Balise(cell, new Vector3(0.18f, 0.8f, 0.18f), 0);
        }

        // Fin de ligne : palettes de cartons prêtes à partir
        var fin = Groupe("Fin_De_Ligne", l, new Vector3(8.8f, 0, 0));
        Palette(fin, new Vector3(0, 0, -0.7f), 3);
        Palette(fin, new Vector3(0, 0, 0.7f), 2);

        // Un logisticien attend devant les palettes de fin de ligne
        Ouvrier("Logisticien", l, new Vector3(8.8f, 0, -1.8f), 0f, false);
    }

    static void Palette(Transform parent, Vector3 pos, int couches)
    {
        var p = Groupe("Palette", parent, pos);
        Bloc("Plancher", p, new Vector3(0, 0.12f, 0), new Vector3(1.2f, 0.03f, 0.8f), Bois);
        foreach (var x in new[] { -0.55f, 0f, 0.55f }) Bloc("Dé", p, new Vector3(x, 0.05f, 0), new Vector3(0.1f, 0.1f, 0.8f), Bois);
        for (int k = 0; k < couches; k++)
            for (int i = 0; i < 3; i++) for (int j = 0; j < 2; j++)
                Bloc("Carton", p, new Vector3(-0.4f + i * 0.4f, 0.285f + k * 0.3f, -0.2f + j * 0.4f), new Vector3(0.39f, 0.29f, 0.39f), Carton);
    }

    // ================= 4. Centres d'usinage (CNC) le long du mur du fond =================
    static void Usinage()
    {
        var u = new GameObject("Atelier_Usinage").transform;
        foreach (var x in new[] { -10f, -6f, -2f, 2f })
        {
            var m = Groupe("Centre_Usinage", u, new Vector3(x, 0, 11.4f));
            Bloc("Socle", m, new Vector3(0, 0.15f, 0), new Vector3(2.6f, 0.3f, 2.0f), Sombre);
            Bloc("Carter", m, new Vector3(0, 1.25f, 0), new Vector3(2.6f, 1.9f, 2.0f), Machine);
            Bloc("Toit", m, new Vector3(0, 2.25f, 0), new Vector3(2.4f, 0.1f, 1.9f), Sombre);
            Bloc("Bande", m, new Vector3(0, 1.95f, -1.005f), new Vector3(2.6f, 0.15f, 0.01f), BleuUR);
            Bloc("Porte_Vitree", m, new Vector3(-0.25f, 1.25f, -1.006f), new Vector3(1.4f, 0.95f, 0.01f), Vitre);
            Bloc("Cadre_Porte", m, new Vector3(-0.25f, 1.25f, -1.003f), new Vector3(1.5f, 1.05f, 0.005f), Sombre);
            Bloc("Pupitre", m, new Vector3(1.05f, 1.4f, -1.1f), new Vector3(0.4f, 0.6f, 0.15f), Sombre);
            Bloc("Ecran", m, new Vector3(1.05f, 1.5f, -1.176f), new Vector3(0.3f, 0.22f, 0.004f), Emissif("Ecran_CNC", new Color(0.3f, 0.9f, 1f), 1.4f));
            Balise(m, new Vector3(1.1f, 2.3f, 0.8f), x == -6f ? 1 : 0);   // une machine en attente (orange)
        }
        // Un deuxième opérateur surveille un centre d'usinage
        Ouvrier("Operateur_Usinage", u, new Vector3(-6f, 0, 9.9f), 0f, false);
        ZoneHachuree(u, new Vector3(-4f, 0, 11.4f), 15f, 2.6f, 0.4f);
    }

    // ================= 5. Stockage : racks à palettes le long du mur droit =================
    static void Stockage()
    {
        var s = new GameObject("Stockage").transform;
        var hasard = new System.Random(7);
        for (float z = -1; z <= 11; z += 4)
            foreach (var x in new[] { 12.6f, 13.8f }) Bloc("Echelle", s, new Vector3(x, 2.25f, z), new Vector3(0.1f, 4.5f, 0.1f), BleuRack);
        foreach (var y in new[] { 0.2f, 1.7f, 3.2f })
            for (float z = 1; z <= 9; z += 4)
            {
                foreach (var x in new[] { 12.6f, 13.8f }) Bloc("Lisse", s, new Vector3(x, y, z), new Vector3(0.08f, 0.12f, 4f), Orange);
                for (int k = 0; k < 3; k++)
                    if (hasard.NextDouble() > 0.2)
                    {
                        var pal = Groupe("Emplacement", s, new Vector3(13.2f, y + 0.06f, z - 1.3f + k * 1.3f), 90f);
                        Palette(pal, Vector3.zero, 1 + hasard.Next(0, 3));
                    }
            }
        ZoneHachuree(s, new Vector3(13.2f, 0, 5f), 2.0f, 12.4f, 0.4f);
    }

    // ================= 6. Éclairage du hall =================
    static void Eclairage()
    {
        var e = new GameObject("Eclairage").transform;
        foreach (var l in Object.FindObjectsByType<Light>())
            if (l.type == LightType.Directional)
            {
                l.transform.rotation = Quaternion.Euler(55, -35, 0);
                l.intensity = 0.9f;
                l.color = new Color(1f, 0.97f, 0.92f);
                l.shadows = LightShadows.Soft;
            }

        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.55f, 0.58f, 0.63f);
        RenderSettings.ambientEquatorColor = new Color(0.4f, 0.41f, 0.43f);
        RenderSettings.ambientGroundColor = new Color(0.2f, 0.2f, 0.21f);
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Exponential;
        RenderSettings.fogDensity = 0.012f;
        RenderSettings.fogColor = new Color(0.6f, 0.63f, 0.68f);

        // Réglettes LED suspendues + projecteurs vers le bas
        var lampe = Emissif("LED", new Color(1f, 0.98f, 0.94f), 5f);
        foreach (var x in new[] { -9f, -3f, 3f, 9f })
            foreach (var z in new[] { -3f, 3f, 9f })
            {
                var g = Groupe("Reglette", e, new Vector3(x, 6.6f, z));
                Bloc("Boitier", g, Vector3.zero, new Vector3(1.4f, 0.1f, 0.35f), Sombre, true, false);
                Bloc("Diffuseur", g, new Vector3(0, -0.055f, 0), new Vector3(1.3f, 0.01f, 0.28f), lampe, true, false);
                foreach (var dx in new[] { -0.6f, 0.6f }) Bloc("Cable", g, new Vector3(dx, 0.55f, 0), new Vector3(0.01f, 1.0f, 0.01f), Sombre, true, false);
                Projecteur(g, new Vector3(0, -0.2f, 0), Quaternion.Euler(90, 0, 0), 120f, 14f, 3.2f, false);
            }
        // Projecteur principal au-dessus du poste ErgoShare (ombres douces)
        var spot = Groupe("Spot_Poste", e, new Vector3(-0.3f, 4.6f, -1.2f));
        spot.LookAt(new Vector3(-0.3f, 0.6f, 0.2f));
        Projecteur(spot, Vector3.zero, Quaternion.identity, 55f, 10f, 5f, true);

        // Sonde de réflexion : les métaux (UR5e, inox) reflètent le hall
        var sonde = new GameObject("Sonde_Reflexion").AddComponent<ReflectionProbe>();
        sonde.transform.SetParent(e, false);
        sonde.transform.position = new Vector3(0, 2.5f, 2f);
        sonde.size = new Vector3(30, 8, 22);
        sonde.center = new Vector3(0, 1.5f, 1f);
        sonde.mode = ReflectionProbeMode.Realtime;
        sonde.refreshMode = ReflectionProbeRefreshMode.OnAwake;
        sonde.boxProjection = true;
    }

    static void Projecteur(Transform parent, Vector3 pos, Quaternion rot, float angle, float portee, float intensite, bool ombres)
    {
        var go = new GameObject("Projecteur");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = rot;
        var l = go.AddComponent<Light>();
        l.type = LightType.Spot;
        l.spotAngle = angle;
        l.innerSpotAngle = angle * 0.5f;
        l.range = portee;
        l.intensity = intensite;
        l.color = new Color(1f, 0.97f, 0.9f);
        l.shadows = ombres ? LightShadows.Soft : LightShadows.None;
        l.shadowStrength = 0.8f;
    }

    // ================= 7. Post-traitement (rendu plus réaliste) =================
    static void PostTraitement()
    {
        const string chemin = "Assets/Settings/Usine_Volume.asset";
        AssetDatabase.DeleteAsset(chemin);
        var profil = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(profil, chemin);

        var tone = profil.Add<Tonemapping>(true);
        tone.mode.value = TonemappingMode.ACES;
        var bloom = profil.Add<Bloom>(true);
        bloom.threshold.value = 1.0f; bloom.intensity.value = 0.6f; bloom.scatter.value = 0.65f;
        var couleurs = profil.Add<ColorAdjustments>(true);
        couleurs.postExposure.value = 0.35f; couleurs.contrast.value = 12f; couleurs.saturation.value = -5f;
        couleurs.colorFilter.overrideState = false; couleurs.hueShift.overrideState = false;
        var vignette = profil.Add<Vignette>(true);
        vignette.intensity.value = 0.22f; vignette.smoothness.value = 0.4f;
        vignette.color.overrideState = false; vignette.center.overrideState = false; vignette.rounded.overrideState = false;
        foreach (var c in profil.components) AssetDatabase.AddObjectToAsset(c, profil);   // sinon perdus à la réouverture
        EditorUtility.SetDirty(profil);
        AssetDatabase.SaveAssets();

        var go = new GameObject("Volume_Global");
        var vol = go.AddComponent<Volume>();
        vol.isGlobal = true;
        vol.sharedProfile = profil;
    }

    // ================= 8. Caméra =================
    static void Camera(Transform robot)
    {
        var cam = UnityEngine.Camera.main;
        cam.transform.position = new Vector3(2.4f, 2.0f, -3.4f);
        cam.transform.LookAt(new Vector3(-0.35f, 0.95f, 0.25f));
        cam.fieldOfView = 55f;
        cam.farClipPlane = 80f;
        var data = cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing = true;
        data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        cam.gameObject.AddComponent<CameraLibre>();
        var controle = cam.gameObject.AddComponent<ControleOuvriers>();   // Tab = piloter un ouvrier
        controle.ouvriers = pilotables.ToArray();
        controle.controleurPilote = ControleurPilote();
    }

    // ================= L'ouvrier Mixamo =================
    static GameObject Ouvrier(string nom, Transform parent, Vector3 pos, float rotY, bool travail)
    {
        string fbx = $"{OUVRIER}/Ouvrier.fbx";
        var modele = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
        if (modele == null)
        {
            Debug.LogWarning($"ErgoShare : {fbx} introuvable, l'ouvrier est remplacé par une capsule.");
            var cap = Bloc(nom, parent, pos + Vector3.up * 0.9f, new Vector3(0.5f, 0.9f, 0.5f), M("Operateur_Bleu", 0.2f, 0.45f, 0.85f), false, true, PrimitiveType.Capsule);
            return cap;
        }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(modele, parent);
        go.name = nom;
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(0, rotY, 0);

        // Taille réelle ~1,80 m (casque compris), quelle que soit l'unité du FBX
        var rs = go.GetComponentsInChildren<Renderer>();
        if (rs.Length > 0)
        {
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            if (b.size.y > 0.1f && Mathf.Abs(b.size.y - 1.8f) > 0.1f) go.transform.localScale *= 1.8f / b.size.y;
        }

        var anim = go.GetComponent<Animator>();
        if (anim == null) anim = go.AddComponent<Animator>();
        if (anim.avatar == null) anim.avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
        anim.applyRootMotion = false;
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        anim.runtimeAnimatorController = Controleur(travail);

        // Corps physique pour la marche au clavier : gravité + blocage par le décor
        float s = go.transform.lossyScale.y;
        var cc = go.AddComponent<CharacterController>();
        cc.center = new Vector3(0, 0.9f / s, 0);
        cc.height = 1.8f / s;
        cc.radius = 0.25f / s;
        cc.stepOffset = 0.3f / s;
        cc.skinWidth = 0.02f / s;
        pilotables.Add(cc);
        return go;
    }

    static readonly List<CharacterController> pilotables = new List<CharacterController>();

    // Animator de l'ouvrier piloté : Repos <-> Marcher selon « Vitesse » (qui règle aussi le sens et l'allure du pas)
    static AnimatorController ControleurPilote()
    {
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath($"{OUVRIER}/Ouvrier_Pilote.controller");
        ctrl.AddParameter("Vitesse", AnimatorControllerParameterType.Float);
        var sm = ctrl.layers[0].stateMachine;
        var repos = sm.AddState("Repos");
        repos.motion = Clip("Repos");
        var marcher = sm.AddState("Marcher");
        marcher.motion = Clip("Marcher");
        marcher.speedParameterActive = true;
        marcher.speedParameter = "Vitesse";          // négatif = pas joués à l'envers (reculer)
        sm.defaultState = repos;

        var enAvant = repos.AddTransition(marcher);
        enAvant.hasExitTime = false; enAvant.duration = 0.15f;
        enAvant.AddCondition(AnimatorConditionMode.Greater, 0.1f, "Vitesse");
        var enArriere = repos.AddTransition(marcher);
        enArriere.hasExitTime = false; enArriere.duration = 0.15f;
        enArriere.AddCondition(AnimatorConditionMode.Less, -0.1f, "Vitesse");
        var stop = marcher.AddTransition(repos);
        stop.hasExitTime = false; stop.duration = 0.2f;
        stop.AddCondition(AnimatorConditionMode.Greater, -0.1f, "Vitesse");
        stop.AddCondition(AnimatorConditionMode.Less, 0.1f, "Vitesse");
        return ctrl;
    }

    static AnimationClip Clip(string nom)
        => AssetDatabase.LoadAllAssetsAtPath($"{OUVRIER}/Ouvrier@{nom}.fbx").OfType<AnimationClip>()
                        .FirstOrDefault(c => !c.name.StartsWith("__preview__"));

    static AnimatorController Controleur(bool travail)
    {
        string chemin = $"{OUVRIER}/{(travail ? "Ouvrier_Travail" : "Ouvrier_Repos")}.controller";
        var existant = AssetDatabase.LoadAssetAtPath<AnimatorController>(chemin);
        if (existant != null) return existant;
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(chemin);
        var sm = ctrl.layers[0].stateMachine;
        var repos = sm.AddState("Repos");
        repos.motion = Clip("Repos");
        sm.defaultState = repos;
        if (travail)
        {
            var ramasser = sm.AddState("Ramasser");
            ramasser.motion = Clip("Ramasser");
            sm.defaultState = ramasser;
            var aller = ramasser.AddTransition(repos);   // se penche, prend la pièce…
            aller.hasExitTime = true; aller.exitTime = 0.95f; aller.duration = 0.3f;
            var retour = repos.AddTransition(ramasser);  // … souffle un peu, recommence
            retour.hasExitTime = true; retour.exitTime = 0.35f; retour.duration = 0.3f;
        }
        var couches = ctrl.layers;
        couches[0].iKPass = true;                        // J6 : OuvrierTravail place les mains et le regard par IK
        ctrl.layers = couches;
        return ctrl;
    }

    // Écran de l'IHM : un petit Gantt « homme / cobot » dessiné en pixels (rappel du J4)
    static Material MaterielIHM()
    {
        OutilsUsine.Dossier(TEXTURES);
        string png = $"{TEXTURES}/IHM_Gantt.png";
        const int L = 512, H = 340;
        var tex = new Texture2D(L, H);
        var fond = new Color(0.05f, 0.08f, 0.12f);
        var px = Enumerable.Repeat(fond, L * H).ToArray();
        void Rect(int x0, int y0, int w, int h, Color c)
        {
            for (int y = y0; y < y0 + h && y < H; y++) for (int x = x0; x < x0 + w && x < L; x++) px[y * L + x] = c;
        }
        Rect(0, H - 40, L, 40, new Color(0.1f, 0.35f, 0.75f));                   // bandeau « ErgoShare »
        Rect(16, H - 28, 140, 16, Color.white);
        Color vert = new Color(0.2f, 0.75f, 0.3f), orange = new Color(1f, 0.6f, 0.1f), rouge = new Color(0.9f, 0.2f, 0.15f), gris = new Color(0.3f, 0.35f, 0.4f);
        // Avant : homme seul (T1..T5)
        Rect(20, 220, 70, 36, rouge); Rect(92, 220, 60, 36, vert); Rect(154, 220, 44, 36, vert); Rect(200, 220, 80, 36, rouge); Rect(282, 220, 44, 36, vert);
        // Après : homme
        Rect(20, 150, 60, 36, vert); Rect(82, 150, 44, 36, vert); Rect(128, 150, 44, 36, vert);
        // Après : cobot
        Rect(20, 80, 80, 36, gris); Rect(102, 80, 70, 36, gris);
        Rect(300, 60, 4, 210, rouge);                                              // takt
        Rect(360, 20, 130, 24, vert); Rect(20, 20, 300, 8, orange);
        tex.SetPixels(px); tex.Apply();
        System.IO.File.WriteAllBytes(png, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(png);
        var mat = OutilsUsine.Couleur("Usine_IHM_Ecran", Color.white, 0, 0.8f);
        mat.shader = Shader.Find("Universal Render Pipeline/Unlit");
        mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(png));
        mat.SetColor("_BaseColor", Color.white * 1.3f);
        BaseShaderGUI.SetMaterialKeywords(mat);   // écrit déjà ce que URP réécrirait → plus de faux changements
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
