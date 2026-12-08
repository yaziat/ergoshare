// J6 - Le cobot manipule les vrais objets pendant SES tâches : la pièce du cycle (gabarit partagé), son bac, son carton.
// RecepteurCobot l'appelle : Debut() quand un ordre arrive, Arrivee() quand le bras est sur la pose.
// Arrivee() renvoie le temps de travail (visser, contrôler, étiqueter) : « fini » n'est envoyé qu'après.
using UnityEngine;

[RequireComponent(typeof(Arm))]
public class CobotObjets : MonoBehaviour
{
    // Un objet et sa place de départ (repère de son parent)
    class Objet
    {
        public Transform t, parent; public Vector3 pos; public Quaternion rot;
        public Objet(Transform t) { this.t = t; parent = t.parent; pos = t.localPosition; rot = t.localRotation; }
        public void Remettre() { t.SetParent(parent, false); t.localPosition = pos; t.localRotation = rot; }
    }

    const float DureeVisser = 5f, DureeInspecter = 3f, DureeEtiqueter = 2f, DureePoser = 0.4f;

    Arm arm;
    Produit produit;                     // LA pièce du cycle, dans le gabarit de l'ouvrier
    Objet piece, carton;                 // sa place dans le gabarit ; Carton_Cobot sur son support
    Transform pieceBac, emplacement;     // la pièce du bac que vise bac_bas ; la place libre de l'étagère haute
    bool pret;

    string derniereTache, derniereAction;
    string travail; float debut, duree;              // geste en cours sur la pose (visser, inspecter, …)
    Transform aPoser; Vector3 dePos, versPos; Quaternion deRot, versRot;

    void Start()
    {
        arm = GetComponent<Arm>();
        var poste = transform.parent;
        Transform T(string chemin) => poste != null ? poste.Find(chemin) : null;
        var tp = T("Etabli/Piece"); var tc = T("Carton_Cobot");
        emplacement = T("Etagere_Haute/Emplacement");
        var bac = T("Bac_Bas_T1");
        produit = tp != null ? tp.GetComponent<Produit>() : null;
        if (produit == null || tc == null || emplacement == null || bac == null)
        {
            Debug.LogWarning("Cobot : objets du poste introuvables (reconstruis la scène Usine).");
            return;
        }
        int n = 0;
        foreach (Transform t in bac) if (t.name == "Piece" && n++ == 4) pieceBac = t;   // celle que vise la pose bac_bas
        piece = new Objet(tp); carton = new Objet(tc);
        pret = true;
    }

    Transform Pince => arm.moteurs[5];

    // Un ordre arrive. Premier geste d'une tâche (la précédente a fini par « degager ») : on prépare ses objets.
    public void Debut(string tache, string action)
    {
        if (!pret || action == "attendre") { derniereTache = tache; derniereAction = action; return; }
        bool nouvelle = tache != derniereTache || derniereAction == "degager" || derniereAction == "attendre";
        derniereTache = tache; derniereAction = action;
        if (!nouvelle) return;
        switch (tache)
        {
            case "T1":                                       // une pièce neuve attend dans le bac du cobot
                produit.Neuve();
                piece.Remettre();
                if (pieceBac != null)
                {
                    pieceBac.gameObject.SetActive(false);
                    piece.t.SetParent(pieceBac.parent, false);
                    piece.t.localPosition = pieceBac.localPosition;
                    piece.t.localRotation = pieceBac.localRotation;
                }
                break;
            case "T2": produit.RetirerVis(); break;
            case "T3": produit.VoyantGris(); break;
            case "T4": carton.Remettre(); break;
            case "T5": produit.RetirerEtiquettes(); break;
        }
    }

    // Le bras est sur la pose : on fait le geste. Renvoie les secondes de travail avant « fini ».
    public float Arrivee(string tache, string action)
    {
        if (!pret) return 0f;
        travail = null; aPoser = null;
        switch ((tache, action))
        {
            case ("T1", "prendre"):   piece.t.SetParent(Pince, true); return 0.2f;   // la pince serre la pièce
            case ("T1", "deposer"):   return Poser(piece.t, piece.parent, piece.parent.TransformPoint(piece.pos), piece.parent.rotation * piece.rot);
            case ("T4", "prendre"):   carton.t.SetParent(Pince, true); return 0.2f;
            case ("T4", "poser"):     return Poser(carton.t, emplacement.parent, emplacement.position + Vector3.up * 0.001f, emplacement.rotation);
            case ("T2", "visser"):    return Commencer("visser", DureeVisser);
            case ("T3", "inspecter"): return Commencer("inspecter", DureeInspecter);
            case ("T5", "etiqueter"): return Commencer("etiqueter", DureeEtiqueter);
        }
        return 0f;
    }

    float Commencer(string geste, float d) { travail = geste; debut = Time.time; duree = d; return d; }

    // Lâcher un objet à sa place, en glissant doucement (la pince le tient 2 à 3 cm plus haut)
    float Poser(Transform t, Transform nouveauParent, Vector3 pos, Quaternion rot)
    {
        aPoser = t; dePos = t.position; deRot = t.rotation; versPos = pos; versRot = rot;
        t.SetParent(nouveauParent, true);
        return Commencer("poser", DureePoser);
    }

    void Update()
    {
        if (!pret || travail == null) return;
        float f = Mathf.Clamp01((Time.time - debut) / duree);
        switch (travail)
        {
            case "poser":
                float s = Mathf.SmoothStep(0f, 1f, f);
                aPoser.SetPositionAndRotation(Vector3.Lerp(dePos, versPos, s), Quaternion.Slerp(deRot, versRot, s));
                break;
            case "visser":                                   // les 4 vis, l'une après l'autre : elles descendent en tournant
                for (int i = 0; i < 4; i++)
                {
                    float u = Mathf.Clamp01(f * 4f - i);
                    var v = produit.Vis[i];
                    v.SetActive(f * 4f >= i);
                    v.transform.localPosition = Produit.Trou(i) + Vector3.up * 0.012f * (1f - u);
                    v.transform.localRotation = Quaternion.Euler(0f, u * 1080f, 0f);
                }
                break;
            case "inspecter":                                // la caméra de la pince analyse : voyant orange qui clignote, puis vert
                if (f < 1f)
                {
                    if (Mathf.Repeat(f * 6f, 1f) < 0.5f) produit.Voyant(new Color(1f, 0.55f, 0.05f), 2f);
                    else produit.VoyantGris();
                }
                else produit.VoyantVert();
                break;
            case "etiqueter":                                // l'étiquette se déroule sur le couvercle
                var e = produit.EtiquetteCobot;
                e.SetActive(true);
                e.transform.localScale = new Vector3(0.045f * Mathf.Max(0.05f, f), 0.002f, 0.03f);
                e.transform.localPosition = new Vector3(0.015f - 0.0225f * (1f - f), Produit.HautBoitier + 0.001f, 0f);
                break;
        }
        if (f >= 1f) travail = null;
    }
}
