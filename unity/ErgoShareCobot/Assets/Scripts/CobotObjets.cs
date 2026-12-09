// J6 - Le cobot manipule les vrais objets, EN MÊME TEMPS que l'ouvrier, dans SA zone (voir Flux) :
// la pièce de SON gabarit, son bac, le tampon, sa sortie, son carton.
// RecepteurCobot l'appelle : Debut() quand un ordre arrive ; PeutAgir() tant que le tampon n'est pas prêt
// (il attend, comme un vrai robot attend son capteur de présence) ; Arrivee() quand le bras est sur la pose :
// elle renvoie le temps du geste (visser, contrôler, étiqueter) ; « fini » n'est envoyé qu'après.
using UnityEngine;

[RequireComponent(typeof(Arm))]
public class CobotObjets : MonoBehaviour
{
    const string Moi = Flux.Cobot;
    const float DureeVisser = 5f, DureeInspecter = 3f, DureeEtiqueter = 2f, DureePoser = 0.4f;

    Arm arm;
    Flux flux;
    Transform carton, cartonParent, emplacement; Vector3 cartonPos; Quaternion cartonRot;
    bool pret;
    bool planChange;                                  // un nouveau plan est arrivé pendant l'ordre en cours

    string travail; float debut, duree;              // geste en cours sur la pose
    Transform aPoser; Vector3 dePos, versPos; Quaternion deRot, versRot;

    void Start()
    {
        arm = GetComponent<Arm>();
        var poste = transform.parent;
        flux = poste != null ? poste.GetComponentInChildren<Flux>() : null;
        carton = poste != null ? poste.Find("Carton_Cobot") : null;
        emplacement = poste != null ? poste.Find("Etagere_Haute/Emplacement") : null;
        if (flux == null || carton == null || emplacement == null)
        {
            Debug.LogWarning("Cobot : objets du poste introuvables (reconstruis la scène Usine).");
            return;
        }
        cartonParent = carton.parent; cartonPos = carton.localPosition; cartonRot = carton.localRotation;
        flux.NouveauPlan += () => { travail = null; RemettreCarton(); planChange = true; };
        pret = true;
    }

    void RemettreCarton() { carton.SetParent(cartonParent, false); carton.localPosition = cartonPos; carton.localRotation = cartonRot; }

    Transform Pince => arm.moteurs[5];
    Produit MaPiece => flux.AuPoste(Moi);

    // Un ordre arrive : on prépare les objets du geste
    public void Debut(string tache, string action)
    {
        if (!pret) return;
        planChange = false;
        if (tache == "T1" && action == "approcher" && flux.EnMain(Moi) == null) flux.Neuve(Moi);   // une pièce neuve dans son bac
        if (tache == "T4" && action == "approcher") RemettreCarton();
    }

    // Le tampon est-il prêt ? (sinon le bras attend sur sa pose, sans répondre « fini »)
    public bool PeutAgir(string action)
    {
        if (!pret || planChange) return true;             // nouveau plan : on n'attend plus l'ancien tampon
        if (action == "attendre_piece") return flux.AuTampon != null;
        if (action == "attendre_place") return flux.AuTampon == null;
        return true;
    }

    // Le bras est sur la pose : on fait le geste. Renvoie les secondes de travail avant « fini ».
    public float Arrivee(string tache, string action, float duree = 0f)
    {
        if (!pret) return 0f;
        travail = null; aPoser = null;
        switch (action)
        {
            case "prendre_bac":     return Saisir(flux.EnMain(Moi));
            case "prendre_gabarit": return Saisir(flux.PrendreAuPoste(Moi));
            case "prendre_tampon":  return Saisir(flux.PrendreAuTampon(Moi));
            case "deposer_gabarit": return Deposer(() => flux.PoserAuPoste(Moi));
            case "deposer_tampon":  return Deposer(() => flux.PoserAuTampon(Moi));
            case "deposer_sortie":  return Deposer(() => flux.PoserEnSortie(Moi));
            case "prendre_carton":  carton.SetParent(Pince, true); return 0.2f;
            case "poser_carton":    return Glisser(carton, emplacement.parent, emplacement.position + Vector3.up * 0.001f, emplacement.rotation);
            // Gestes de travail : ils durent le temps demandé par le contrôleur (d_c de la tâche), jamais moins que l'animation
            case "visser":          if (MaPiece != null) MaPiece.RetirerVis(); return Commencer("visser", Mathf.Max(DureeVisser, duree));
            case "inspecter":       flux.VoyantGris(Moi); return Commencer("inspecter", Mathf.Max(DureeInspecter, duree));
            case "etiqueter":       if (MaPiece != null) MaPiece.EtiquetteCobot.SetActive(false); return Commencer("etiqueter", Mathf.Max(DureeEtiqueter, duree));
        }
        return 0f;
    }

    float Saisir(Produit p)
    {
        if (p != null)
        {
            Vector3 bout = Pince.TransformPoint(0f, 0.12f, 0f), dessus = p.transform.position + Vector3.up * Produit.HautBoitier;
            Debug.Log($"Cobot : saisit {p.name}, pince à {Vector3.Distance(bout, dessus) * 100f:0} cm du dessus de la pièce");   // mesure
            p.transform.SetParent(Pince, true);                     // la pince serre la pièce
        }
        return 0.2f;
    }

    // Lâcher la pièce : Flux la range à sa place exacte, on la fait glisser depuis la pince jusque-là
    float Deposer(System.Action ranger)
    {
        var p = flux.EnMain(Moi);
        if (p == null) return 0f;
        Vector3 pos = p.transform.position; Quaternion rot = p.transform.rotation;
        ranger();
        return Glisser(p.transform, p.transform.parent, p.transform.position, p.transform.rotation, pos, rot);
    }

    float Glisser(Transform t, Transform nouveauParent, Vector3 pos, Quaternion rot) => Glisser(t, nouveauParent, pos, rot, t.position, t.rotation);

    float Glisser(Transform t, Transform nouveauParent, Vector3 pos, Quaternion rot, Vector3 depuis, Quaternion depuisRot)
    {
        t.SetParent(nouveauParent, true);
        aPoser = t; dePos = depuis; deRot = depuisRot; versPos = pos; versRot = rot;
        t.SetPositionAndRotation(depuis, depuisRot);
        return Commencer("poser", DureePoser);
    }

    float Commencer(string geste, float d) { travail = geste; debut = Time.time; duree = d; return d; }

    void Update()
    {
        if (!pret || travail == null) return;
        float f = Mathf.Clamp01((Time.time - debut) / duree);
        var piece = MaPiece;
        switch (travail)
        {
            case "poser":
                float s = Mathf.SmoothStep(0f, 1f, f);
                aPoser.SetPositionAndRotation(Vector3.Lerp(dePos, versPos, s), Quaternion.Slerp(deRot, versRot, s));
                break;
            case "visser":                                   // les 4 vis, l'une après l'autre : elles descendent en tournant
                if (piece == null) break;
                for (int i = 0; i < 4; i++)
                {
                    float u = Mathf.Clamp01(f * 4f - i);
                    var v = piece.Vis[i];
                    v.SetActive(f * 4f >= i);
                    v.transform.localPosition = Produit.Trou(i) + Vector3.up * 0.012f * (1f - u);
                    v.transform.localRotation = Quaternion.Euler(0f, u * 1080f, 0f);
                }
                break;
            case "inspecter":                                // la caméra de la pince analyse : voyant orange qui clignote, puis vert
                if (f < 1f)
                {
                    if (Mathf.Repeat(f * 6f, 1f) < 0.5f) flux.Voyant(Moi, new Color(1f, 0.55f, 0.05f), 2f);
                    else flux.VoyantGris(Moi);
                }
                else flux.VoyantVert(Moi);
                break;
            case "etiqueter":                                // l'étiquette se déroule sur le couvercle
                if (piece == null) break;
                var e = piece.EtiquetteCobot;
                e.SetActive(true);
                e.transform.localScale = new Vector3(0.045f * Mathf.Max(0.05f, f), 0.002f, 0.03f);
                e.transform.localPosition = new Vector3(0.015f - 0.0225f * (1f - f), Produit.HautBoitier + 0.001f, 0f);
                break;
        }
        if (f >= 1f) travail = null;
    }
}
