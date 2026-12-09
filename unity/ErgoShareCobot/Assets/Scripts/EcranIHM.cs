// J6 - Écran IHM 3D vivant : affiche le DERNIER plan de l'optimiseur (plan/affectation) sur le pupitre de l'usine.
// J7 : en haut à droite, l'état de la PROTECTION du cobot (vert = ON, rouge = OFF), en direct.
// Même message que l'IHM Streamlit du J8. Le compte « cobot » n'a que le droit de LIRE ce topic (ACL).
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

public class EcranIHM : MonoBehaviour
{
    [Tooltip("Le lien MQTT de la scène (trouvé tout seul si vide)")]
    public MqttLink lien;

    // Noms des tâches (comme TACHES_EXEMPLE de l'optimiseur) — aussi lus par OuvrierTravail
    internal static readonly (string id, string nom)[] Taches =
    {
        ("T1", "Prendre la pièce (bac bas)"), ("T2", "Visser 4 vis"), ("T3", "Contrôle visuel"),
        ("T4", "Poser le carton en hauteur"), ("T5", "Étiqueter"),
    };
    static readonly Color Fond = new Color(0.05f, 0.08f, 0.12f), Homme = new Color(0.15f, 0.45f, 0.85f),
                          Cobot = new Color(0.95f, 0.55f, 0.1f), Gris = new Color(0.25f, 0.28f, 0.32f);

    public class Plan { public Dictionary<string, string> affectation = new Dictionary<string, string>();
                        public float rulaAvant, rulaApres, tHomme, tCobot;
                        public float chargeAvant, chargeApres; public bool aCharge;   // charge = somme RULA × durée
                        public bool fatigue; }   // mode fatigue : le cobot prend la majorité du travail

    readonly Dictionary<string, (Image barre, Text qui)> lignes = new Dictionary<string, (Image, Text)>();
    Text etat, bilan;
    Font police;
    OrderVerifier verif;                              // J7 : on lit son état de protection
    Image fondProtection;
    Text texteProtection;
    int protectionAffichee = -2;                      // -1 = inconnu, 0 = OFF, 1 = ON, 2 = MODE SÛR
    static readonly Color Vert = new Color(0.1f, 0.6f, 0.25f), Rouge = new Color(0.8f, 0.1f, 0.1f),
                          Alarme = new Color(0.6f, 0f, 0.6f);

    void Start()
    {
        if (lien == null) lien = FindAnyObjectByType<MqttLink>();
        police = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        Construire();
        if (lien != null) lien.MessageRecu += Recevoir;
        verif = FindAnyObjectByType<OrderVerifier>();
    }

    // Protection ON / OFF : change dès que l'interrupteur (HMI ou Inspector) bascule
    void Update()
    {
        int etatActuel = verif == null ? -1 : verif.modeSur ? 2 : verif.protection ? 1 : 0;
        if (etatActuel == 2)                          // mode sûr : le badge clignote, impossible de le rater
            fondProtection.color = Time.time % 1f < 0.5f ? Alarme : Rouge;
        if (etatActuel == protectionAffichee) return;
        protectionAffichee = etatActuel;
        fondProtection.color = etatActuel == 2 ? Alarme : etatActuel == 1 ? Vert : etatActuel == 0 ? Rouge : Gris;
        texteProtection.text = etatActuel == 2 ? "ATTAQUE : MODE SÛR" : etatActuel == 1 ? "PROTECTION ON"
                             : etatActuel == 0 ? "PROTECTION OFF" : "PROTECTION ?";
    }

    void OnDestroy()
    {
        if (lien != null) lien.MessageRecu -= Recevoir;
    }

    void Recevoir(string topic, string texte)
    {
        if (topic != "plan/affectation") return;
        var plan = LirePlan(texte);
        if (plan == null) { etat.text = "Plan refusé : format invalide"; return; }
        Afficher(plan);
    }

    // Ne jamais croire un message : tâches connues, valeurs homme / cobot, nombres plausibles.
    public static Plan LirePlan(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > 4000) return null;
        var bloc = Regex.Match(json, "\"affectation\"\\s*:\\s*\\{([^{}]*)\\}");
        if (!bloc.Success) return null;
        var plan = new Plan();
        foreach (Match m in Regex.Matches(bloc.Groups[1].Value, "\"([^\"]+)\"\\s*:\\s*\"([^\"]*)\""))
        {
            string id = m.Groups[1].Value, qui = m.Groups[2].Value;
            if (System.Array.FindIndex(Taches, t => t.id == id) < 0 || (qui != "homme" && qui != "cobot")) return null;
            plan.affectation[id] = qui;
        }
        if (plan.affectation.Count == 0) return null;
        if (!Nombre(json, "rula_avant", 0, 7, out plan.rulaAvant) || !Nombre(json, "rula_apres", 0, 7, out plan.rulaApres) ||
            !Nombre(json, "t_homme", 0, 600, out plan.tHomme) || !Nombre(json, "t_cobot", 0, 600, out plan.tCobot)) return null;
        // Charge de l'homme : affichée à la place de la moyenne (absente d'un ancien plan -> on montre la moyenne)
        plan.aCharge = Nombre(json, "charge_avant", 0, 5000, out plan.chargeAvant) && Nombre(json, "charge_apres", 0, 5000, out plan.chargeApres);
        plan.fatigue = Regex.IsMatch(json, "\"mode\"\\s*:\\s*\"fatigue\"");   // absent ou autre valeur = normal
        return plan;
    }

    static bool Nombre(string json, string cle, float min, float max, out float valeur)
    {
        valeur = 0;
        var m = Regex.Match(json, $"\"{cle}\"\\s*:\\s*(-?[0-9.]+)");
        return m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out valeur)
               && valeur >= min && valeur <= max;
    }

    void Afficher(Plan plan)
    {
        foreach (var (id, _) in Taches)
        {
            var (barre, qui) = lignes[id];
            bool connu = plan.affectation.TryGetValue(id, out var q);
            barre.color = !connu ? Gris : q == "cobot" ? Cobot : Homme;
            qui.text = !connu ? "-" : q == "cobot" ? "COBOT" : "HOMME";
        }
        string penibilite = plan.aCharge
            ? $"Charge homme : {plan.chargeAvant:0} → {plan.chargeApres:0} (-{(plan.chargeAvant > 0 ? 100 * (plan.chargeAvant - plan.chargeApres) / plan.chargeAvant : 0):0} %)"
            : $"RULA homme : {plan.rulaAvant:0.0} → {plan.rulaApres:0.0}";
        bilan.text = $"{penibilite}     Homme {plan.tHomme:0} s · Cobot {plan.tCobot:0} s (takt 60 s)";
        etat.text = (plan.fatigue ? "Mode FATIGUE : le cobot soulage l'ouvrier" : "Mode normal : homme / cobot équilibrés")
                    + $"  ·  plan reçu à {System.DateTime.Now:HH:mm:ss}";
        etat.color = plan.fatigue ? Cobot : Color.white;
    }

    // L'écran en UI « World Space » posé devant la dalle (0,54 × 0,36 m), face au même côté qu'elle.
    void Construire()
    {
        var canvasGo = new GameObject("Ecran_Vivant", typeof(RectTransform), typeof(Canvas));
        var rt = (RectTransform)canvasGo.transform;
        rt.SetParent(transform, false);
        rt.localPosition = new Vector3(0, 0, -0.03f);
        rt.localRotation = Quaternion.identity;
        rt.sizeDelta = new Vector2(1080, 720);
        rt.localScale = Vector3.one * 0.0005f;                       // 1080 px × 0,0005 = 0,54 m
        canvasGo.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;

        Bloc(rt, "Fond", Vector2.zero, new Vector2(1080, 720), Fond);
        Bloc(rt, "Bandeau", new Vector2(0, 640), new Vector2(1080, 80), new Color(0.1f, 0.35f, 0.75f));
        Texte(rt, "ErgoShare · plan homme / cobot", new Vector2(30, 645), new Vector2(700, 70), 44, TextAnchor.MiddleLeft);
        fondProtection = Bloc(rt, "Protection", new Vector2(740, 652), new Vector2(320, 56), Gris);
        texteProtection = Texte(rt, "PROTECTION ?", new Vector2(740, 652), new Vector2(320, 56), 34, TextAnchor.MiddleCenter);
        texteProtection.resizeTextForBestFit = true; texteProtection.resizeTextMinSize = 20; texteProtection.resizeTextMaxSize = 34;

        float y = 540;
        foreach (var (id, nom) in Taches)
        {
            var barre = Bloc(rt, "Barre_" + id, new Vector2(30, y), new Vector2(1020, 80), Gris);
            Texte(rt, $"{id}  {nom}", new Vector2(50, y), new Vector2(760, 80), 36, TextAnchor.MiddleLeft);
            var qui = Texte(rt, "-", new Vector2(800, y), new Vector2(230, 80), 40, TextAnchor.MiddleRight);
            lignes[id] = (barre, qui);
            y -= 95;
        }
        bilan = Texte(rt, "En attente du plan de l'optimiseur…", new Vector2(30, 60), new Vector2(1020, 50), 30, TextAnchor.MiddleLeft);
        etat = Texte(rt, "MQTT : plan/affectation", new Vector2(30, 10), new Vector2(1020, 45), 26, TextAnchor.MiddleLeft);
    }

    Image Bloc(RectTransform parent, string nom, Vector2 pos, Vector2 taille, Color c)
    {
        var go = new GameObject(nom, typeof(RectTransform), typeof(Image));
        Placer((RectTransform)go.transform, parent, pos, taille);
        var img = go.GetComponent<Image>();
        img.color = c;
        return img;
    }

    Text Texte(RectTransform parent, string texte, Vector2 pos, Vector2 taille, int taillePolice, TextAnchor ancre)
    {
        var go = new GameObject("Texte", typeof(RectTransform), typeof(Text));
        Placer((RectTransform)go.transform, parent, pos, taille);
        var t = go.GetComponent<Text>();
        t.font = police; t.fontSize = taillePolice; t.alignment = ancre; t.color = Color.white; t.text = texte;
        return t;
    }

    // pos = coin bas-gauche, en pixels de l'écran (0,0 = en bas à gauche)
    static void Placer(RectTransform rt, RectTransform parent, Vector2 pos, Vector2 taille)
    {
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.zero;
        rt.anchoredPosition = pos;
        rt.sizeDelta = taille;
    }
}
