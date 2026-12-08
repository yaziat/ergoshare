// J6 - L'ouvrier travaille sur les VRAIS objets du poste : il exécute en boucle SES tâches du plan
// (plan/affectation = « homme »), chacune pendant sa durée d_h.
// Chaque tâche est une chorégraphie : selon l'avancement f (0 → 1), on calcule où sont les objets
// (boîtier, visseuse, vis, carton, étiquette) et où vont ses mains, son regard et son buste (IK Humanoid).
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

    // Cibles calculées par la chorégraphie, puis valeurs lissées appliquées par l'IK
    Vector3 cibleD, cibleG, cibleRegard; float ciblePenche, cibleAccroupi;
    Vector3 mainD, mainG, regard; float penche, accroupi; bool init;

    // ---------- Objets du poste (trouvés par leur nom sous Poste_ErgoShare) ----------
    class Objet
    {
        public Transform t, parent; public Vector3 pos; public Quaternion rot;
        public Objet(Transform t) { this.t = t; parent = t.parent; pos = t.position; rot = t.rotation; }
        public void Remettre() { t.SetParent(parent, true); t.SetPositionAndRotation(pos, rot); }
    }
    Objet piece, visseuse, stock, carton, etiquette;
    Transform zoneEntree, emplacement, loupe;
    Renderer voyant; Color voyantGris;
    readonly GameObject[] vis = new GameObject[4];
    bool pret;

    static readonly Vector3 PointeVisseuse = new Vector3(0f, 0.15f, 0.15f);    // bout de l'embout (repère de la visseuse)
    static readonly Quaternion VisseuseVerticale = Quaternion.Euler(90f, 0f, 0f); // embout vers le bas
    const float HautBoitier = 0.047f, CentreBoitier = 0.0235f;

    void Start()
    {
        anim = GetComponent<Animator>();
        controleurTravail = anim.runtimeAnimatorController;
        if (lien == null) lien = FindAnyObjectByType<MqttLink>();
        if (lien != null) lien.MessageRecu += Recevoir;
        TrouverObjets();
    }

    void OnDestroy()
    {
        if (lien != null) lien.MessageRecu -= Recevoir;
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
        var tp = T("Etabli/Piece"); var tv = T("Etabli/Visseuse"); var ts = T("Bac_Bas_Ouvrier/Bac/Piece_Stock");
        var tc = T("Etabli/Carton_T4"); var te = T("Etabli/Derouleur_Etiquettes/Etiquette");
        zoneEntree = T("Etabli/Zone_Entree"); emplacement = T("Etagere_Ouvrier/Emplacement");
        loupe = T("Etabli/Lampe_Loupe/Tete");
        var tl = T("Etabli/Voyant_Controle/Lampe");
        if (tp == null || tv == null || ts == null || tc == null || te == null || zoneEntree == null || emplacement == null || loupe == null || tl == null) return;

        piece = new Objet(tp); visseuse = new Objet(tv); stock = new Objet(ts); carton = new Objet(tc); etiquette = new Objet(te);
        voyant = tl.GetComponent<Renderer>();
        voyant.material = new Material(voyant.sharedMaterial);          // copie : on change sa couleur en Play seulement
        voyantGris = voyant.material.GetColor("_BaseColor");

        // 4 têtes de vis, cachées : elles apparaissent quand il visse (T2)
        var matVis = T("Etabli/Bac_Vis/Vis")?.GetComponent<Renderer>().sharedMaterial;
        for (int i = 0; i < 4; i++)
        {
            var v = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Destroy(v.GetComponent<Collider>());
            v.name = "Vis_Posee";
            v.transform.SetParent(tp, false);
            v.transform.localScale = new Vector3(0.011f, 0.002f, 0.011f);    // tête : Ø 11 mm, 4 mm
            if (matVis != null) v.GetComponent<Renderer>().sharedMaterial = matVis;
            v.SetActive(false);
            vis[i] = v;
        }
        pret = true;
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
        ToutRemettre();
        courante = mesTaches.Count > 0 ? 0 : -1;
        if (courante >= 0) Debuter(mesTaches[0]);
    }

    bool Pilote => anim.runtimeAnimatorController != controleurTravail;   // pris au clavier (Tab) : il ne travaille plus

    void Update()
    {
        bool travaille = courante >= 0 && !Pilote && pret;
        poids = Mathf.MoveTowards(poids, travaille ? 1f : 0f, 2f * Time.deltaTime);
        if (!travaille) return;

        int tache = mesTaches[courante];
        float s = (Time.time - debut) * acceleration;
        if (s >= durees[tache])
        {
            courante = (courante + 1) % mesTaches.Count;   // tâche suivante, puis on recommence le cycle
            tache = mesTaches[courante];
            Debuter(tache);
            s = 0f;
        }
        Choregraphie(tache, Mathf.Clamp01(s / durees[tache]));
    }

    // Début d'une tâche : ses objets reviennent à leur place de départ
    void Debuter(int tache)
    {
        debut = Time.time;
        if (!pret) return;
        switch (tache)
        {
            case 0: stock.Remettre(); break;
            case 1: visseuse.Remettre(); foreach (var v in vis) v.SetActive(false); break;
            case 2: piece.Remettre(); voyant.material.SetColor("_BaseColor", voyantGris); voyant.material.DisableKeyword("_EMISSION"); break;
            case 3: carton.Remettre(); break;
            case 4: etiquette.Remettre(); break;
        }
    }

    void ToutRemettre()
    {
        if (!pret) return;
        piece.Remettre(); visseuse.Remettre(); stock.Remettre(); carton.Remettre(); etiquette.Remettre();
    }

    // ---------- La chorégraphie de chaque tâche ----------
    Vector3 L(float x, float y, float z) => transform.position + transform.rotation * new Vector3(x, y, z);   // repère de l'ouvrier (m)
    Vector3 ReposD => L(0.17f, 0.84f, 0.24f);   // mains posées sur le bord de l'établi
    Vector3 ReposG => L(-0.17f, 0.84f, 0.24f);
    static readonly Vector3 Haut = Vector3.up;

    void Choregraphie(int tache, float f)
    {
        cibleD = ReposD; cibleG = ReposG; ciblePenche = 6f; cibleAccroupi = 0f;
        cibleRegard = piece.t.position + Haut * HautBoitier;
        switch (tache)
        {
            case 0: PrendreBacBas(f); break;
            case 1: Visser(f); break;
            case 2: Controler(f); break;
            case 3: PoserCarton(f); break;
            default: Etiqueter(f); break;
        }
    }

    // T1 : s'accroupit, prend un boîtier dans le bac bas (main droite), le pose dans la zone d'entrée
    void PrendreBacBas(float f)
    {
        Vector3 a = stock.pos, b = zoneEntree.position;
        Vector3 milieu = (a + b) / 2f + Haut * 0.3f;
        Vector3 p = Chemin(f, (0.32f, a), (0.52f, milieu), (0.72f, b));
        stock.t.SetPositionAndRotation(p, stock.rot);
        Vector3 prise = p + new Vector3(0f, HautBoitier + 0.05f, -0.02f);       // main sur le dessus du boîtier
        cibleD = f < 0.3f ? Chemin(f, (0f, ReposD), (0.18f, a + Haut * 0.25f), (0.3f, prise))
               : f < 0.74f ? prise
               : Chemin(f, (0.74f, prise), (0.9f, ReposD));
        cibleG = L(-0.12f, 0.86f, 0.2f);                                          // la gauche s'appuie sur l'établi
        cibleAccroupi = Courbe(f, (0f, 0f), (0.25f, 0.3f), (0.35f, 0.3f), (0.55f, 0f));
        ciblePenche = Courbe(f, (0f, 6f), (0.25f, 22f), (0.35f, 22f), (0.6f, 10f), (0.9f, 6f));
        cibleRegard = p + Haut * 0.03f;
    }

    // T2 : prend la visseuse (main gauche), visse les 4 vis une par une, la repose (la droite tient le gabarit)
    void Visser(float f)
    {
        Vector3 Trou(int i) => piece.t.TransformPoint(i % 2 == 0 ? -0.045f : 0.045f, HautBoitier, i < 2 ? -0.03f : 0.03f);
        Vector3 PosPour(Vector3 pointe) => pointe - VisseuseVerticale * PointeVisseuse;
        const float a = 0.2f, b = 0.86f; const float seg = (b - a) / 4f;

        Vector3 pointe = Trou(0) + Haut * 0.04f;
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
                float monte = 0.012f * (1f - v);
                Placer(vis[i], Trou(i), monte, v * 1080f);
                pointe = Trou(i) + Haut * (monte + 0.006f) + Random.insideUnitSphere * 0.0015f;   // vibration
            }
            visseuse.t.SetPositionAndRotation(PosPour(pointe), VisseuseVerticale);
        }
        else
        {
            for (int j = 0; j < 4; j++) { vis[j].SetActive(true); Placer(vis[j], Trou(j), 0f, 0f); }
            float t = Mathf.SmoothStep(0f, 1f, (f - b) / (0.95f - b));
            if (t >= 1f) visseuse.Remettre();
            else visseuse.t.SetPositionAndRotation(Vector3.Lerp(PosPour(Trou(3) + Haut * 0.006f), visseuse.pos, t) + Haut * 0.08f * Mathf.Sin(Mathf.PI * t),
                                                   Quaternion.Slerp(VisseuseVerticale, visseuse.rot, t));
        }

        Vector3 poignee = visseuse.t.TransformPoint(0f, 0.12f, -0.01f);
        cibleG = f < 0.12f ? Chemin(f, (0f, ReposG), (0.12f, poignee))
               : f < 0.95f ? poignee
               : Chemin(f, (0.95f, poignee), (1f, ReposG));
        cibleD = Chemin(f, (0f, ReposD), (0.15f, piece.t.TransformPoint(0.1f, 0.06f, -0.03f)), (0.9f, piece.t.TransformPoint(0.1f, 0.06f, -0.03f)), (1f, ReposD));
        ciblePenche = Courbe(f, (0f, 6f), (0.2f, 18f), (0.86f, 18f), (1f, 6f));
        cibleRegard = f < 0.12f ? visseuse.pos : visseuse.t.TransformPoint(PointeVisseuse);
    }

    void Placer(GameObject v, Vector3 trou, float monte, float angle)
    {
        v.transform.position = trou + Haut * (monte + 0.002f);
        v.transform.rotation = piece.t.rotation * Quaternion.Euler(0f, angle, 0f);
    }

    // T3 : sort le boîtier du gabarit, le lève sous la lampe-loupe, le tourne, le repose ; le voyant passe au vert
    void Controler(float f)
    {
        Vector3 c0 = piece.pos + piece.rot * (Haut * CentreBoitier);
        Vector3 cI = loupe.position + new Vector3(0.06f, -0.17f, -0.1f);          // sous la loupe, côté ouvrier
        Vector3 c = c0; Quaternion r = piece.rot;
        if (f >= 0.15f && f < 0.35f) { float t = Mathf.SmoothStep(0f, 1f, (f - 0.15f) / 0.2f); c = Vector3.Lerp(c0, cI, t) + Haut * 0.08f * Mathf.Sin(Mathf.PI * t); }
        else if (f >= 0.35f && f < 0.75f)
        {
            float v = (f - 0.35f) / 0.4f;
            c = cI; r = piece.rot * Quaternion.Euler(22f * Mathf.Sin(2f * Mathf.PI * v), 70f * Mathf.Sin(2f * Mathf.PI * v), 0f);
        }
        else if (f >= 0.75f && f < 0.9f) { float t = Mathf.SmoothStep(0f, 1f, (f - 0.75f) / 0.15f); c = Vector3.Lerp(cI, c0, t) + Haut * 0.08f * Mathf.Sin(Mathf.PI * t); }
        piece.t.SetPositionAndRotation(c - r * (Haut * CentreBoitier), r);

        if (f >= 0.9f && !voyant.material.IsKeywordEnabled("_EMISSION"))      // contrôle OK
        {
            voyant.material.SetColor("_BaseColor", new Color(0.1f, 0.9f, 0.2f));
            voyant.material.EnableKeyword("_EMISSION");
            voyant.material.SetColor("_EmissionColor", new Color(0.1f, 1f, 0.2f) * 3f);
        }

        Vector3 cd = piece.t.TransformPoint(0.1f, 0.04f, 0f), cg = piece.t.TransformPoint(-0.1f, 0.04f, 0f);
        bool tient = f >= 0.15f && f < 0.9f;
        cibleD = tient ? cd : f < 0.15f ? Chemin(f, (0f, ReposD), (0.15f, cd)) : Chemin(f, (0.9f, cd), (1f, ReposD));
        cibleG = tient ? cg : f < 0.15f ? Chemin(f, (0f, ReposG), (0.15f, cg)) : Chemin(f, (0.9f, cg), (1f, ReposG));
        ciblePenche = Courbe(f, (0f, 6f), (0.15f, 16f), (0.35f, 12f), (0.75f, 12f), (0.9f, 16f), (1f, 6f));
        cibleRegard = c;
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
    }

    // T5 : décolle une étiquette du dérouleur (main gauche), la colle sur la face avant du boîtier, la lisse (main droite)
    void Etiqueter(float f)
    {
        Vector3 cible = piece.t.TransformPoint(0.02f, 0.022f, -0.047f);         // face avant du boîtier, côté ouvrier
        Quaternion rotCollee = piece.t.rotation * Quaternion.Euler(90f, 0f, 0f);
        Vector3 decolle = etiquette.pos + new Vector3(0f, 0.01f, -0.05f);
        if (f < 0.6f)
        {
            if (etiquette.t.parent != etiquette.parent) etiquette.t.SetParent(etiquette.parent, true);
            Vector3 p = Chemin(f, (0.18f, etiquette.pos), (0.3f, decolle), (0.5f, cible + new Vector3(0f, 0f, -0.06f)), (0.6f, cible));
            etiquette.t.SetPositionAndRotation(p, Quaternion.Slerp(etiquette.rot, rotCollee, Mathf.InverseLerp(0.3f, 0.5f, f)));
        }
        else if (etiquette.t.parent != piece.t)
        {
            etiquette.t.SetPositionAndRotation(cible, rotCollee);
            etiquette.t.SetParent(piece.t, true);                                // collée : elle suit le boîtier
        }

        Vector3 pince = etiquette.t.position + new Vector3(0f, 0.04f, -0.04f);
        cibleG = f < 0.18f ? Chemin(f, (0f, ReposG), (0.18f, pince)) : f < 0.62f ? pince : Chemin(f, (0.62f, pince), (0.8f, ReposG));
        Vector3 lisseA = cible + new Vector3(-0.04f, 0.03f, -0.05f), lisseB = cible + new Vector3(0.05f, 0.03f, -0.05f);
        cibleD = Chemin(f, (0f, ReposD), (0.55f, ReposD), (0.65f, lisseA), (0.8f, lisseB), (0.95f, ReposD));
        ciblePenche = Courbe(f, (0f, 6f), (0.18f, 14f), (0.8f, 14f), (1f, 6f));
        cibleRegard = f < 0.3f ? etiquette.pos : cible;
    }

    // ---------- IK : mains, regard, buste (penché / accroupi, pieds gardés au sol) ----------
    void OnAnimatorIK(int couche)
    {
        anim.SetIKPositionWeight(AvatarIKGoal.RightHand, poids);
        anim.SetIKPositionWeight(AvatarIKGoal.LeftHand, poids);
        anim.SetLookAtWeight(poids * 0.85f, 0.2f, 0.7f);
        if (poids <= 0f || courante < 0) { init = false; return; }

        float k = 1f - Mathf.Exp(-10f * Time.deltaTime);   // les mains suivent la cible, sans saut
        if (!init) { mainD = cibleD; mainG = cibleG; regard = cibleRegard; penche = ciblePenche; accroupi = cibleAccroupi; init = true; }
        mainD = Vector3.Lerp(mainD, cibleD, k);
        mainG = Vector3.Lerp(mainG, cibleG, k);
        regard = Vector3.Lerp(regard, cibleRegard, k);
        penche = Mathf.Lerp(penche, ciblePenche, k);
        accroupi = Mathf.Lerp(accroupi, cibleAccroupi, k);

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
        anim.SetLookAtPosition(regard);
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
        string texte = courante < 0
            ? "Ouvrier : attend le plan (plan/affectation)"
            : $"Ouvrier : {EcranIHM.Taches[mesTaches[courante]].id} {EcranIHM.Taches[mesTaches[courante]].nom}" +
              $"   ({(Time.time - debut) * acceleration:0} / {durees[mesTaches[courante]]:0} s)";
        AideEcran.Ligne(3, texte);
    }
}
