// J6 - L'ouvrier travaille sur les VRAIS objets du poste, EN MÊME TEMPS que le cobot (travail en décalé, takt) :
// il suit SON cycle, calculé par la même règle que le contrôleur du cobot (voir Flux) :
//   amont (il a T1) : pièce de son bac bas -> son gabarit -> ses tâches -> tampon (ou sa sortie)
//   aval            : tampon -> son gabarit -> ses tâches -> sa sortie
//   + T4 (son carton) s'il l'a.  Il n'attend que le tampon ; sinon il regarde le cobot.
// Chaque tâche est une chorégraphie : selon l'avancement f (0 → 1), on calcule où sont les objets
// (pièce, visseuse, vis, carton, étiquette) et où vont ses mains, son regard et son buste (IK Humanoid).
// Besoin : « IK Pass » coché sur la couche de son Animator (fait par Construire l'usine).
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Animator))]
public class OuvrierTravail : MonoBehaviour
{
    const string Moi = Flux.Homme;
    [Tooltip("Durée homme de chaque tâche T1..T5, en secondes (d_h, comme l'optimiseur)")]
    public float[] durees = { 16f, 14f, 10f, 18f, 10f };
    [Tooltip("Durée d'un passage de pièce (tampon, sortie), en secondes")]
    public float dureePassage = 4f;

    Animator anim;
    RuntimeAnimatorController controleurTravail;      // son Animator « à son poste »
    Flux flux;
    Transform pince;                                   // bride du cobot : il la regarde quand il attend

    // Son cycle : une suite d'étapes « T1 »… « T5 », « DU_TAMPON », « VERS_TAMPON », « VERS_SORTIE »
    readonly List<string> cycle = new List<string>();
    int etape = -1;                                    // étape en cours dans le cycle (-1 = pas de plan)
    bool enCours;                                      // false = il attend de pouvoir commencer l'étape (tampon)
    float debut, duree, poids, poidsRegard;
    bool fait;                                         // l'événement de l'étape (poser, voyant) est déjà fait

    // Cibles calculées par la chorégraphie, puis valeurs lissées appliquées par l'IK
    Vector3 cibleD, cibleG, cibleRegard; float ciblePenche, cibleAccroupi;
    OuvrierMains mains;                                // doigts + texte au-dessus de la tête

    // Portée : il s'approche de l'établi, fait un pas de côté et se penche juste assez pour atteindre l'objet
    [Tooltip("Pas vers l'établi pendant le travail (m)")]
    public float avancer = 0.03f;
    [Tooltip("Pas de côté maximum vers l'objet (m)")]
    public float pasCote = 0.3f;
    Vector3 placeBase;                                 // sa place au repos (là où l'usine l'a posé)
    float hanches = 0.98f, buste = 0.48f, epaule = 0.18f, bras = 0.58f;   // mesurés sur son squelette au démarrage
    Vector3 mainD, mainG, regard; float penche, accroupi; bool init;

    // ---------- Objets du poste (trouvés par leur nom sous Poste_ErgoShare) ----------
    class Objet
    {
        public Transform t, parent; public Vector3 pos; public Quaternion rot;
        public Objet(Transform t) { this.t = t; parent = t.parent; pos = t.position; rot = t.rotation; }
        public void Remettre() { t.SetParent(parent, true); t.SetPositionAndRotation(pos, rot); }
    }
    Objet visseuse, carton, etiquette;
    Transform emplacement, loupe;
    bool pret;

    static readonly Vector3 PointeVisseuse = new Vector3(0f, 0.15f, 0.15f);    // bout de l'embout (repère de la visseuse)
    static readonly Quaternion VisseuseVerticale = Quaternion.Euler(90f, 0f, 0f); // embout vers le bas
    const float HautBoitier = Produit.HautBoitier, CentreBoitier = 0.0235f;

    // La pièce qu'il travaille (sur son gabarit) ou qu'il porte, et la place de son gabarit
    // (une fois posée au tampon ou en sortie, on garde la dernière pièce pour finir le geste)
    Produit derniere;
    Produit Piece { get { var p = flux.AuPoste(Moi) ?? flux.EnMain(Moi); if (p != null) derniere = p; return p ?? derniere; } }
    Transform P => Piece != null ? Piece.transform : null;
    Vector3 GabPos => flux.PlaceOuvrier.position;
    Quaternion GabRot => flux.PlaceOuvrier.rotation;

    void Start()
    {
        anim = GetComponent<Animator>();
        controleurTravail = anim.runtimeAnimatorController;
        placeBase = transform.position;
        Mesurer();
        mains = GetComponent<OuvrierMains>();
        if (mains == null) mains = gameObject.AddComponent<OuvrierMains>();
        var cobot = FindAnyObjectByType<RecepteurCobot>();
        if (cobot != null) pince = cobot.GetComponent<Arm>().moteurs[5];
        TrouverObjets();
    }

    void OnDestroy()
    {
        if (flux != null) flux.NouveauPlan -= PreparerCycle;
    }

    void TrouverObjets()
    {
        var poste = transform.parent;
        Transform T(string chemin)
        {
            var t = poste.Find(chemin);
            if (t == null) Debug.LogWarning($"Ouvrier : objet « {chemin} » introuvable (reconstruis l'usine).");
            return t;
        }
        flux = poste.GetComponentInChildren<Flux>();
        var recepteur = FindAnyObjectByType<RecepteurCobot>();
        armCobot = recepteur != null ? recepteur.GetComponent<Arm>() : null;
        var tv = T("Etabli/Visseuse"); var tc = T("Etabli/Carton_T4"); var te = T("Etabli/Derouleur_Etiquettes/Etiquette");
        emplacement = T("Etagere_Ouvrier/Emplacement");
        loupe = T("Etabli/Lampe_Loupe/Tete");
        if (flux == null || tv == null || tc == null || te == null || emplacement == null || loupe == null) return;
        visseuse = new Objet(tv); carton = new Objet(tc); etiquette = new Objet(te);
        flux.NouveauPlan += PreparerCycle;
        if (flux.PlanRecu) PreparerCycle();
        pret = true;
    }

    // Nouveau plan (mode normal, fatigue…) : son cycle change, tout repart de zéro
    void PreparerCycle()
    {
        cycle.Clear();
        var mes = flux.TachesPieceDe(Moi);
        var autres = flux.TachesPieceDe(Flux.Cobot);
        if (flux.EstAmont(Moi)) { cycle.AddRange(mes); cycle.Add(autres.Count > 0 ? "VERS_TAMPON" : "VERS_SORTIE"); }
        else if (mes.Count > 0) { cycle.Add("DU_TAMPON"); cycle.AddRange(mes); cycle.Add("VERS_SORTIE"); }
        if (flux.Qui("T4") == Moi) cycle.Add("T4");
        visseuse?.Remettre(); carton?.Remettre(); etiquette?.Remettre();
        derniere = null;
        etape = cycle.Count > 0 ? 0 : -1;
        enCours = false;
        Debug.Log("Ouvrier : son cycle = " + string.Join(" → ", cycle));
    }

    bool Pilote => anim.runtimeAnimatorController != controleurTravail;   // pris au clavier (Tab) : il ne travaille plus

    void Update()
    {
        if (Pilote || !pret) { poids = poidsRegard = 0f; Mains(FormeMain.Poing, 0f, FormeMain.Poing, 0f); mains.texte = null; return; }
        if (etape >= 0 && !enCours && PeutCommencer(cycle[etape])) Debuter(cycle[etape]);
        float s = Time.time - debut;
        if (enCours && s >= duree)
        {
            Choregraphie(cycle[etape], 1f);                      // dernière image : la pièce est à sa place
            enCours = false;
            etape = (etape + 1) % cycle.Count;                   // étape suivante, puis on recommence le cycle
            if (PeutCommencer(cycle[etape])) Debuter(cycle[etape]);
            s = 0f;
        }

        poids = Mathf.MoveTowards(poids, enCours ? 1f : 0f, 2f * Time.deltaTime);
        poidsRegard = Mathf.MoveTowards(poidsRegard, 1f, 2f * Time.deltaTime);
        if (enCours) Choregraphie(cycle[etape], Mathf.Clamp01(s / duree));
        else
        {
            cibleD = ReposD; cibleG = ReposG; ciblePenche = 0f; cibleAccroupi = 0f;
            Mains(FormeMain.Poing, 0f, FormeMain.Poing, 0f);
            if (pince != null) cibleRegard = pince.TransformPoint(0f, 0.12f, 0f);   // il attend : il regarde le cobot
        }

        // Il va vers l'objet : un pas en avant et de côté (doucement), puis il se penche juste ce qu'il faut
        transform.position = Vector3.MoveTowards(transform.position, placeBase + Pas(), 0.5f * Time.deltaTime);
        if (enCours) ciblePenche = Mathf.Max(ciblePenche, Mathf.Max(Pencher(cibleD, 1f), Pencher(cibleG, -1f)));
    }

    // ---------- Portée des bras ----------
    Vector3 Local(Vector3 monde, Vector3 origine) => Quaternion.Inverse(transform.rotation) * (monde - origine);   // en mètres, repère de l'ouvrier

    void Mesurer()
    {
        Transform B(HumanBodyBones b) => anim.isHuman ? anim.GetBoneTransform(b) : null;
        var h = B(HumanBodyBones.Hips); var ep = B(HumanBodyBones.RightUpperArm);
        var co = B(HumanBodyBones.RightLowerArm); var ma = B(HumanBodyBones.RightHand);
        if (h == null || ep == null || co == null || ma == null) return;
        Vector3 lh = Local(h.position, transform.position), le = Local(ep.position, transform.position);
        hanches = lh.y; buste = le.y - lh.y; epaule = Mathf.Abs(le.x - lh.x);
        bras = Vector3.Distance(ep.position, co.position) + Vector3.Distance(co.position, ma.position);
    }

    // Le pas : vers l'établi pendant le travail, et de côté si la main qui travaille vise loin de son épaule
    Vector3 Pas()
    {
        if (!enCours) return Vector3.zero;
        Vector3 d = Local(cibleD, placeBase), g = Local(cibleG, placeBase);
        Vector3 rd = Local(ReposD, transform.position), rg = Local(ReposG, transform.position);
        bool droite = (Local(cibleD, transform.position) - rd).sqrMagnitude >= (Local(cibleG, transform.position) - rg).sqrMagnitude;
        float x = droite ? d.x - epaule : g.x + epaule;                       // écart entre l'objet et l'épaule qui travaille
        float cote = Mathf.Abs(x) < 0.08f ? 0f : Mathf.Clamp(x - Mathf.Sign(x) * 0.08f, -pasCote, pasCote);
        return transform.rotation * new Vector3(cote, 0f, avancer);
    }

    // L'angle (°) dont il doit pencher le buste pour que sa main atteigne la cible (épaule → main ≤ longueur du bras)
    float Pencher(Vector3 cible, float cote)
    {
        Vector3 c = Local(cible, transform.position);
        for (float a = 0f; a <= 35f; a += 1f)
        {
            float r = a * Mathf.Deg2Rad;
            var ep = new Vector3(cote * epaule, hanches - cibleAccroupi + buste * Mathf.Cos(r), (buste - 0.12f) * Mathf.Sin(r));
            if (Vector3.Distance(ep, c) <= bras * 0.95f) return a;
        }
        return 35f;                                       // jamais plié en deux
    }

    // Ce qu'il dit faire, au-dessus de sa tête
    static readonly Dictionary<string, string> Libelles = new Dictionary<string, string>
    {
        ["T1"] = "T1 : je prends une pièce dans le bac", ["T2"] = "T2 : je visse les 4 vis",
        ["T3"] = "T3 : je contrôle la pièce", ["T4"] = "T4 : je range le carton en haut",
        ["T5"] = "T5 : je colle l'étiquette", ["DU_TAMPON"] = "Je prends la pièce du cobot",
        ["VERS_TAMPON"] = "Je passe la pièce au cobot", ["VERS_SORTIE"] = "Pièce finie : je la pose en sortie",
    };

    void LateUpdate()
    {
        if (Pilote || !pret || etape >= cycle.Count) return;   // (après une recompilation en Play, le cycle peut être vide)
        mains.texte = etape < 0 ? "J'attends le plan"
            : !enCours ? (!CobotLoinDuTampon() && cycle[etape].Contains("TAMPON") ? "J'attends que le cobot dégage le tampon"
                        : cycle[etape] == "DU_TAMPON" ? "J'attends la pièce du cobot" : "J'attends que le tampon se vide")
            : $"{Libelles[cycle[etape]]}  ({Mathf.Max(0f, duree - (Time.time - debut)):0} s)";
    }

    // Formes et serrage des deux mains (0 ouvert → 1 serré)
    void Mains(FormeMain fd, float sd, FormeMain fg, float sg, float appui = 0f)
    {
        mains.formeD = fd; mains.serreD = sd; mains.formeG = fg; mains.serreG = sg; mains.appui = appui;
    }

    // Il ne peut prendre au tampon que s'il y a une pièce, et y poser que s'il est vide
    // Au tampon : la pièce doit être là (ou la place libre) ET la pince du cobot doit être repartie (sécurité : jamais main contre pince)
    bool PeutCommencer(string e) => e == "DU_TAMPON" ? flux.AuTampon != null && CobotLoinDuTampon()
                                  : e == "VERS_TAMPON" ? flux.AuTampon == null && CobotLoinDuTampon() : true;

    Arm armCobot;
    const float DistanceTampon = 0.30f;               // l'ouvrier attend que la pince soit à plus de 30 cm du tampon
    bool CobotLoinDuTampon()
    {
        if (armCobot == null) return true;
        Vector3 pince = armCobot.moteurs[5].TransformPoint(0f, 0.12f, 0f);
        return Vector3.Distance(pince, flux.PlaceTampon.position) > DistanceTampon;
    }

    void Debuter(string e)
    {
        debut = Time.time; enCours = true; fait = false;
        int i = System.Array.FindIndex(EcranIHM.Taches, t => t.id == e);
        duree = i >= 0 ? durees[i] : dureePassage;
        switch (e)
        {
            case "T1": flux.Neuve(Moi); break;                                 // une pièce neuve dans SON bac bas
            case "T2": visseuse.Remettre(); Piece?.RetirerVis(); break;
            case "T3": flux.VoyantGris(Moi); break;
            case "T4": carton.Remettre(); break;
            case "T5": etiquette.Remettre(); Piece?.EtiquetteAvant.SetActive(false); break;
            case "DU_TAMPON": flux.PrendreAuTampon(Moi); break;
            case "VERS_TAMPON":
            case "VERS_SORTIE": flux.PrendreAuPoste(Moi); break;
        }
    }

    // ---------- La chorégraphie de chaque étape ----------
    Vector3 L(float x, float y, float z) => transform.position + transform.rotation * new Vector3(x, y, z);   // repère de l'ouvrier (m)
    Vector3 ReposD => L(0.17f, 0.84f, 0.24f);   // mains posées sur le bord de l'établi
    Vector3 ReposG => L(-0.17f, 0.84f, 0.24f);
    static readonly Vector3 Haut = Vector3.up;

    void Choregraphie(string e, float f)
    {
        cibleD = ReposD; cibleG = ReposG; ciblePenche = 6f; cibleAccroupi = 0f;
        cibleRegard = GabPos + Haut * HautBoitier;
        Mains(FormeMain.Poing, 0f, FormeMain.Poing, 0f);
        if (P == null && e != "T4") return;
        switch (e)
        {
            case "T1": PrendreBacBas(f); break;
            case "T2": Visser(f); break;
            case "T3": Controler(f); break;
            case "T4": PoserCarton(f); break;
            case "T5": Etiqueter(f); break;
            case "DU_TAMPON": Porter(f, flux.PlaceTampon, flux.PlaceOuvrier, () => flux.PoserAuPoste(Moi)); break;
            case "VERS_TAMPON": Porter(f, flux.PlaceOuvrier, flux.PlaceTampon, () => flux.PoserAuTampon(Moi)); break;
            case "VERS_SORTIE": Porter(f, flux.PlaceOuvrier, flux.SortieOuvrier, () => flux.PoserEnSortie(Moi)); break;
        }
    }

    // Passage : prend la pièce (main droite) en a, la pose en b ; Flux la range à la fin
    void Porter(float f, Transform a, Transform b, System.Action ranger)
    {
        if (!fait)
        {
            Vector3 p = Chemin(f, (0.3f, a.position), (0.5f, (a.position + b.position) / 2f + Haut * 0.1f), (0.7f, b.position));
            P.SetPositionAndRotation(p, Quaternion.Slerp(a.rotation, b.rotation, Mathf.InverseLerp(0.3f, 0.7f, f)));
            if (f >= 0.7f) { ranger(); fait = true; }
        }
        Vector3 prise = P.position + new Vector3(0f, HautBoitier + 0.05f, -0.02f);
        cibleD = f < 0.3f ? Chemin(f, (0f, ReposD), (0.3f, a.position + new Vector3(0f, HautBoitier + 0.05f, -0.02f)))
               : f < 0.72f ? prise : Chemin(f, (0.72f, prise), (0.95f, ReposD));
        ciblePenche = Courbe(f, (0f, 6f), (0.3f, 14f), (0.7f, 14f), (1f, 6f));
        cibleRegard = P.position + Haut * 0.03f;
        Mains(FormeMain.Poing, Courbe(f, (0.22f, 0f), (0.3f, 0.85f), (0.7f, 0.85f), (0.78f, 0f)), FormeMain.Poing, 0f);
    }

    // T1 : s'accroupit, prend une pièce neuve dans son bac bas (main droite), la pose dans son gabarit
    void PrendreBacBas(float f)
    {
        var stock = flux.Stock(Moi);
        Vector3 a = stock.position, b = GabPos;
        if (!fait)
        {
            Vector3 milieu = (a + b) / 2f + Haut * 0.3f;
            Vector3 p = Chemin(f, (0.32f, a), (0.52f, milieu), (0.72f, b));
            P.SetPositionAndRotation(p, Quaternion.Slerp(stock.rotation, GabRot, Mathf.InverseLerp(0.32f, 0.72f, f)));
            if (f >= 0.72f) { flux.PoserAuPoste(Moi); fait = true; }
        }
        Vector3 prise = P.position + new Vector3(0f, HautBoitier + 0.05f, -0.02f);       // main sur le dessus du boîtier
        cibleD = f < 0.3f ? Chemin(f, (0f, ReposD), (0.18f, a + Haut * 0.25f), (0.3f, a + new Vector3(0f, HautBoitier + 0.05f, -0.02f)))
               : f < 0.74f ? prise
               : Chemin(f, (0.74f, prise), (0.9f, ReposD));
        cibleG = L(-0.12f, 0.86f, 0.2f);                                          // la gauche s'appuie sur l'établi
        cibleAccroupi = Courbe(f, (0f, 0f), (0.25f, 0.3f), (0.35f, 0.3f), (0.55f, 0f));
        ciblePenche = Courbe(f, (0f, 6f), (0.25f, 22f), (0.35f, 22f), (0.6f, 10f), (0.9f, 6f));
        cibleRegard = P.position + Haut * 0.03f;
        Mains(FormeMain.Poing, Courbe(f, (0.24f, 0f), (0.32f, 0.85f), (0.72f, 0.85f), (0.8f, 0f)), FormeMain.Plat, 0.3f);   // la gauche s'appuie
    }

    // T2 : prend la visseuse (main gauche), visse les 4 vis une par une, la repose (la droite tient le gabarit)
    void Visser(float f)
    {
        Vector3 Trou(int i) => P.TransformPoint(i % 2 == 0 ? -0.045f : 0.045f, HautBoitier, i < 2 ? -0.03f : 0.03f);
        Vector3 PosPour(Vector3 pointe) => pointe - VisseuseVerticale * PointeVisseuse;
        const float a = 0.2f, b = 0.86f; const float seg = (b - a) / 4f;

        Vector3 pointe = Trou(0) + Haut * 0.04f;
        float gachette = 0f;                                                     // l'index appuie pendant que la vis descend
        if (f < 0.12f) visseuse.Remettre();
        else if (f < a)
        {
            float t = Mathf.SmoothStep(0f, 1f, (f - 0.12f) / (a - 0.12f));
            visseuse.t.SetPositionAndRotation(Vector3.Lerp(visseuse.pos, PosPour(pointe), t) + Haut * 0.08f * Mathf.Sin(Mathf.PI * t),
                                              Quaternion.Slerp(visseuse.rot, VisseuseVerticale, t));
        }
        else if (f < b)
        {
            int i = Mathf.Min(3, (int)((f - a) / seg));
            float u = (f - a - i * seg) / seg;
            Vector3 depart = i == 0 ? Trou(0) + Haut * 0.04f : Trou(i - 1) + Haut * 0.006f;
            var vis = Piece.Vis;
            for (int j = 0; j < 4; j++) vis[j].SetActive(j < i || (j == i && u >= 0.3f));
            for (int j = 0; j < i; j++) Placer(vis[j], Trou(j), 0f, 0f);
            if (u < 0.3f)
            {
                float t = Mathf.SmoothStep(0f, 1f, u / 0.3f);
                pointe = Vector3.Lerp(depart, Trou(i) + Haut * 0.02f, t) + Haut * 0.03f * Mathf.Sin(Mathf.PI * t);
            }
            else
            {
                float v = (u - 0.3f) / 0.7f;                                        // la vis descend en tournant
                gachette = Courbe(v, (0f, 0f), (0.1f, 1f), (0.9f, 1f), (1f, 0f));
                float monte = 0.012f * (1f - v);
                Placer(vis[i], Trou(i), monte, v * 1080f);
                pointe = Trou(i) + Haut * (monte + 0.006f) + Random.insideUnitSphere * 0.0015f;   // vibration
            }
            visseuse.t.SetPositionAndRotation(PosPour(pointe), VisseuseVerticale);
        }
        else
        {
            for (int j = 0; j < 4; j++) { Piece.Vis[j].SetActive(true); Placer(Piece.Vis[j], Trou(j), 0f, 0f); }
            float t = Mathf.SmoothStep(0f, 1f, (f - b) / (0.95f - b));
            if (t >= 1f) visseuse.Remettre();
            else visseuse.t.SetPositionAndRotation(Vector3.Lerp(PosPour(Trou(3) + Haut * 0.006f), visseuse.pos, t) + Haut * 0.08f * Mathf.Sin(Mathf.PI * t),
                                                   Quaternion.Slerp(VisseuseVerticale, visseuse.rot, t));
        }

        Vector3 poignee = visseuse.t.TransformPoint(0f, 0.12f, -0.01f);
        cibleG = f < 0.12f ? Chemin(f, (0f, ReposG), (0.12f, poignee))
               : f < 0.95f ? poignee
               : Chemin(f, (0.95f, poignee), (1f, ReposG));
        cibleD = Chemin(f, (0f, ReposD), (0.15f, P.TransformPoint(0.1f, 0.06f, -0.03f)), (0.9f, P.TransformPoint(0.1f, 0.06f, -0.03f)), (1f, ReposD));
        ciblePenche = Courbe(f, (0f, 6f), (0.2f, 18f), (0.86f, 18f), (1f, 6f));
        cibleRegard = f < 0.12f ? visseuse.pos : visseuse.t.TransformPoint(PointeVisseuse);
        Mains(FormeMain.Plat, Courbe(f, (0.1f, 0f), (0.15f, 0.6f), (0.9f, 0.6f), (0.95f, 0f)),          // la droite tient le gabarit
              FormeMain.Gachette, Courbe(f, (0.08f, 0f), (0.12f, 1f), (0.95f, 1f), (0.99f, 0f)), gachette);
    }

    void Placer(GameObject v, Vector3 trou, float monte, float angle)
    {
        v.transform.position = trou + Haut * (monte + 0.002f);
        v.transform.rotation = P.rotation * Quaternion.Euler(0f, angle, 0f);
    }

    // T3 : sort le boîtier du gabarit, le lève sous la lampe-loupe, le tourne, le repose ; le voyant passe au vert
    void Controler(float f)
    {
        Vector3 c0 = GabPos + GabRot * (Haut * CentreBoitier);
        Vector3 cI = loupe.position + new Vector3(0.06f, -0.17f, -0.1f);          // sous la loupe, côté ouvrier
        Vector3 c = c0; Quaternion r = GabRot;
        if (f >= 0.15f && f < 0.35f) { float t = Mathf.SmoothStep(0f, 1f, (f - 0.15f) / 0.2f); c = Vector3.Lerp(c0, cI, t) + Haut * 0.08f * Mathf.Sin(Mathf.PI * t); }
        else if (f >= 0.35f && f < 0.75f)
        {
            float v = (f - 0.35f) / 0.4f;
            c = cI; r = GabRot * Quaternion.Euler(22f * Mathf.Sin(2f * Mathf.PI * v), 70f * Mathf.Sin(2f * Mathf.PI * v), 0f);
        }
        else if (f >= 0.75f && f < 0.9f) { float t = Mathf.SmoothStep(0f, 1f, (f - 0.75f) / 0.15f); c = Vector3.Lerp(cI, c0, t) + Haut * 0.08f * Mathf.Sin(Mathf.PI * t); }
        P.SetPositionAndRotation(c - r * (Haut * CentreBoitier), r);

        if (f >= 0.9f && !fait) { flux.VoyantVert(Moi); fait = true; }      // contrôle OK

        Vector3 cd = P.TransformPoint(0.1f, 0.04f, 0f), cg = P.TransformPoint(-0.1f, 0.04f, 0f);
        bool tient = f >= 0.15f && f < 0.9f;
        cibleD = tient ? cd : f < 0.15f ? Chemin(f, (0f, ReposD), (0.15f, cd)) : Chemin(f, (0.9f, cd), (1f, ReposD));
        cibleG = tient ? cg : f < 0.15f ? Chemin(f, (0f, ReposG), (0.15f, cg)) : Chemin(f, (0.9f, cg), (1f, ReposG));
        ciblePenche = Courbe(f, (0f, 6f), (0.15f, 16f), (0.35f, 12f), (0.75f, 12f), (0.9f, 16f), (1f, 6f));
        cibleRegard = c;
        float serre = Courbe(f, (0.1f, 0f), (0.15f, 0.6f), (0.9f, 0.6f), (0.95f, 0f));        // la pièce entre les deux mains
        Mains(FormeMain.Poing, serre, FormeMain.Poing, serre);
    }

    // T4 : soulève le carton à deux mains et le pose sur l'étagère haute à sa gauche (bras au-dessus des épaules)
    void PoserCarton(float f)
    {
        Vector3 a = carton.pos, b = emplacement.position;
        Vector3 p = Chemin(f, (0.15f, a), (0.3f, a + Haut * 0.25f + new Vector3(-0.1f, 0f, -0.08f)), (0.45f, b + Haut * 0.12f), (0.55f, b));
        carton.t.SetPositionAndRotation(p, Quaternion.Slerp(carton.rot, Quaternion.Euler(0f, -25f, 0f) * carton.rot, Mathf.InverseLerp(0.3f, 0.55f, f)));
        Vector3 cd = carton.t.TransformPoint(0.11f, 0.06f, 0f), cg = carton.t.TransformPoint(-0.11f, 0.06f, 0f);
        bool tient = f >= 0.15f && f < 0.58f;
        cibleD = tient ? cd : f < 0.15f ? Chemin(f, (0f, ReposD), (0.15f, cd)) : Chemin(f, (0.58f, cd), (0.75f, ReposD));
        cibleG = tient ? cg : f < 0.15f ? Chemin(f, (0f, ReposG), (0.15f, cg)) : Chemin(f, (0.58f, cg), (0.75f, ReposG));
        ciblePenche = Courbe(f, (0f, 6f), (0.15f, 14f), (0.3f, 2f), (0.55f, -4f), (0.75f, 6f));
        cibleRegard = p + Haut * 0.05f;
        float porte = Courbe(f, (0.1f, 0f), (0.15f, 1f), (0.58f, 1f), (0.63f, 0f));             // mains à plat sous le carton
        Mains(FormeMain.Plat, porte, FormeMain.Plat, porte);
    }

    // T5 : décolle une étiquette du dérouleur (main gauche), la colle sur la face avant du boîtier, la lisse (main droite)
    void Etiqueter(float f)
    {
        Vector3 cible = P.TransformPoint(Produit.PosEtiquetteAvant);            // face avant du boîtier, côté ouvrier
        Quaternion rotCollee = P.rotation * Produit.RotEtiquetteAvant;
        Vector3 decolle = etiquette.pos + new Vector3(0f, 0.01f, -0.05f);
        if (f < 0.6f)
        {
            if (etiquette.t.parent != etiquette.parent) etiquette.t.SetParent(etiquette.parent, true);
            Vector3 p = Chemin(f, (0.18f, etiquette.pos), (0.3f, decolle), (0.5f, cible + new Vector3(0f, 0f, -0.06f)), (0.6f, cible));
            etiquette.t.SetPositionAndRotation(p, Quaternion.Slerp(etiquette.rot, rotCollee, Mathf.InverseLerp(0.3f, 0.5f, f)));
        }
        else if (!fait)
        {
            Piece.EtiquetteAvant.SetActive(true);                                // collée : elle appartient à la pièce
            etiquette.Remettre();                                                // la suivante attend sur le dérouleur
            fait = true;
        }

        Vector3 doigts = f < 0.6f ? etiquette.t.position : cible;
        Vector3 pince = doigts + new Vector3(0f, 0.04f, -0.04f);
        cibleG = f < 0.18f ? Chemin(f, (0f, ReposG), (0.18f, pince)) : f < 0.62f ? pince : Chemin(f, (0.62f, pince), (0.8f, ReposG));
        Vector3 lisseA = cible + new Vector3(-0.04f, 0.03f, -0.05f), lisseB = cible + new Vector3(0.05f, 0.03f, -0.05f);
        cibleD = Chemin(f, (0f, ReposD), (0.55f, ReposD), (0.65f, lisseA), (0.8f, lisseB), (0.95f, ReposD));
        ciblePenche = Courbe(f, (0f, 6f), (0.18f, 14f), (0.8f, 14f), (1f, 6f));
        cibleRegard = f < 0.3f ? etiquette.pos : cible;
        Mains(FormeMain.Plat, 0f,                                                               // la droite lisse, doigts tendus
              FormeMain.Pince, Courbe(f, (0.14f, 0f), (0.18f, 1f), (0.6f, 1f), (0.65f, 0f)));
    }

    // ---------- IK : mains, regard, buste (penché / accroupi, pieds gardés au sol) ----------
    void OnAnimatorIK(int couche)
    {
        anim.SetIKPositionWeight(AvatarIKGoal.RightHand, poids);
        anim.SetIKPositionWeight(AvatarIKGoal.LeftHand, poids);
        anim.SetLookAtWeight(poidsRegard * 0.85f, 0.2f, 0.7f);
        if (poidsRegard <= 0f) { init = false; return; }

        float k = 1f - Mathf.Exp(-10f * Time.deltaTime);   // les mains suivent la cible, sans saut
        if (!init) { mainD = cibleD; mainG = cibleG; regard = cibleRegard; penche = ciblePenche; accroupi = cibleAccroupi; init = true; }
        mainD = Vector3.Lerp(mainD, cibleD, k);
        mainG = Vector3.Lerp(mainG, cibleG, k);
        regard = Vector3.Lerp(regard, cibleRegard, k);
        penche = Mathf.Lerp(penche, ciblePenche, k);
        accroupi = Mathf.Lerp(accroupi, cibleAccroupi, k);

        anim.SetLookAtPosition(regard);
        if (poids <= 0f) return;                          // il regarde le cobot : bras et buste libres (animation de repos)

        // Pieds : on garde leur place animée, le buste se penche / descend par-dessus (les genoux plient)
        var pg = anim.GetIKPosition(AvatarIKGoal.LeftFoot); var rg = anim.GetIKRotation(AvatarIKGoal.LeftFoot);
        var pd = anim.GetIKPosition(AvatarIKGoal.RightFoot); var rd = anim.GetIKRotation(AvatarIKGoal.RightFoot);
        anim.bodyRotation = Quaternion.AngleAxis(penche * poids, transform.right) * anim.bodyRotation;
        anim.bodyPosition += (-transform.forward * Mathf.Sin(penche * Mathf.Deg2Rad) * 0.12f + Vector3.down * accroupi) * poids;
        foreach (var (but, pos, rot) in new[] { (AvatarIKGoal.LeftFoot, pg, rg), (AvatarIKGoal.RightFoot, pd, rd) })
        {
            anim.SetIKPositionWeight(but, poids); anim.SetIKRotationWeight(but, poids);
            anim.SetIKPosition(but, pos); anim.SetIKRotation(but, rot);
        }

        anim.SetIKPosition(AvatarIKGoal.RightHand, mainD);
        anim.SetIKPosition(AvatarIKGoal.LeftHand, mainG);
    }

    // ---------- Petits outils d'animation ----------
    // Passe par des points clés (avancement, position), avec un départ et une arrivée en douceur
    static Vector3 Chemin(float f, params (float t, Vector3 p)[] k)
    {
        if (f <= k[0].t) return k[0].p;
        for (int i = 1; i < k.Length; i++)
            if (f <= k[i].t) return Vector3.Lerp(k[i - 1].p, k[i].p, Mathf.SmoothStep(0f, 1f, (f - k[i - 1].t) / (k[i].t - k[i - 1].t)));
        return k[k.Length - 1].p;
    }

    static float Courbe(float f, params (float t, float v)[] k)
    {
        if (f <= k[0].t) return k[0].v;
        for (int i = 1; i < k.Length; i++)
            if (f <= k[i].t) return Mathf.Lerp(k[i - 1].v, k[i].v, Mathf.SmoothStep(0f, 1f, (f - k[i - 1].t) / (k[i].t - k[i - 1].t)));
        return k[k.Length - 1].v;
    }

    void OnGUI()
    {
        if (Pilote) return;
        string texte = etape < 0 ? "Ouvrier : attend le plan (plan/affectation)"
            : !enCours ? $"Ouvrier : attend le tampon pour « {cycle[etape]} » (il regarde le cobot)"
            : $"Ouvrier : {cycle[etape]}   ({Time.time - debut:0} / {duree:0} s)   cycle : {string.Join(" → ", cycle)}";
        AideEcran.Ligne(3, texte);
    }
}
