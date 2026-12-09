// J6 - Le flux des pièces en DÉCALÉ (pour tenir le takt) : homme et cobot travaillent EN MÊME TEMPS, chacun à son gabarit.
// À chaque plan (plan/affectation, mode normal ou fatigue) on recalcule les rôles :
//   amont = celui qui a T1 : pièce neuve de SON bac -> SON gabarit -> ses tâches -> TAMPON
//   aval  = l'autre        : TAMPON -> SON gabarit -> ses tâches -> SA sortie
// (si l'aval n'a aucune tâche sur la pièce, l'amont la met directement dans SA sortie).
// T4 (le carton) ne touche pas la pièce : chacun le fait dans son cycle.
// Flux sait où est chaque pièce ; OuvrierTravail et CobotObjets lui demandent.
using System;
using System.Collections.Generic;
using UnityEngine;

public class Flux : MonoBehaviour
{
    public const string Homme = "homme", Cobot = "cobot";
    static readonly string[] TachesPiece = { "T1", "T2", "T3", "T5" };   // dans cet ordre sur la pièce

    [Tooltip("Le lien MQTT de la scène (trouvé tout seul si vide)")]
    public MqttLink lien;

    // ---------- Le plan, vu par le flux ----------
    public bool PlanRecu { get; private set; }
    public string Amont { get; private set; }                 // qui a T1
    public bool ViaTampon { get; private set; }               // l'aval a des tâches sur la pièce
    readonly Dictionary<string, string> affectation = new Dictionary<string, string>();
    public event Action NouveauPlan;                          // tout repart de zéro (pièces, voyants)

    public string Qui(string tache) => affectation.TryGetValue(tache, out var q) ? q : null;
    public List<string> TachesPieceDe(string qui)
    {
        var l = new List<string>();
        foreach (var t in TachesPiece) if (Qui(t) == qui) l.Add(t);
        return l;
    }
    public bool EstAmont(string qui) => Amont == qui;
    public bool AUnRole(string qui) => EstAmont(qui) || (ViaTampon && TachesPieceDe(qui).Count > 0);

    // ---------- Les lieux ----------
    public Transform PlaceOuvrier, PlaceCobot, PlaceTampon, SortieOuvrier, SortieCobot;
    public Transform Place(string qui) => qui == Homme ? PlaceOuvrier : PlaceCobot;
    public Transform Sortie(string qui) => qui == Homme ? SortieOuvrier : SortieCobot;
    public Transform StockOuvrier, StockCobot;                // la pièce du bac que l'on remplace par une pièce neuve
    public Transform Stock(string qui) => qui == Homme ? StockOuvrier : StockCobot;

    // ---------- Les pièces ----------
    readonly List<Produit> reserve = new List<Produit>();
    readonly Dictionary<string, Produit> auPoste = new Dictionary<string, Produit>();
    readonly Dictionary<string, Produit> enMain = new Dictionary<string, Produit>();
    readonly Dictionary<string, Queue<Produit>> sorties = new Dictionary<string, Queue<Produit>>();
    public Produit AuTampon { get; private set; }
    public Produit AuPoste(string qui) => auPoste.TryGetValue(qui, out var p) ? p : null;

    // ---------- Les voyants du contrôle (un par gabarit) ----------
    readonly Dictionary<string, (Renderer r, Color gris)> voyants = new Dictionary<string, (Renderer, Color)>();

    void Awake()
    {
        Transform T(string chemin) => transform.Find(chemin);
        PlaceOuvrier = T("Gabarit/Place"); PlaceCobot = T("Gabarit_Cobot/Place"); PlaceTampon = T("Tampon/Place");
        SortieOuvrier = T("Sortie_Ouvrier/Place"); SortieCobot = T("Sortie_Cobot/Place");
        var poste = transform.parent;
        StockOuvrier = poste.Find("Bac_Bas_Ouvrier/Bac/Piece_Stock");
        var bac = poste.Find("Bac_Bas_T1");
        int n = 0;
        if (bac != null) foreach (Transform t in bac) if (t.name == "Piece" && n++ == 4) StockCobot = t;   // celle que vise la pose bac_bas
        foreach (Transform t in transform)
            if (t.name == "Piece" || t.name.StartsWith("Piece_")) { var p = t.GetComponent<Produit>(); if (p != null) reserve.Add(p); }
        Voyant(Homme, T("Voyant_Controle/Lampe")); Voyant(Cobot, T("Voyant_Cobot/Lampe"));
        sorties[Homme] = new Queue<Produit>(); sorties[Cobot] = new Queue<Produit>();
    }

    void Voyant(string qui, Transform lampe)
    {
        var r = lampe != null ? lampe.GetComponent<Renderer>() : null;
        if (r == null) return;
        r.material = new Material(r.sharedMaterial);          // copie : la couleur change en Play seulement
        voyants[qui] = (r, r.material.GetColor("_BaseColor"));
    }

    void Start()
    {
        if (lien == null) lien = FindAnyObjectByType<MqttLink>();
        if (lien != null) lien.MessageRecu += Recevoir;
    }

    void OnDestroy() { if (lien != null) lien.MessageRecu -= Recevoir; }

    void Recevoir(string topic, string texte)
    {
        if (topic != "plan/affectation") return;
        var plan = EcranIHM.LirePlan(texte);
        if (plan == null || !plan.affectation.TryGetValue("T1", out var amont)) return;
        affectation.Clear();
        foreach (var kv in plan.affectation) affectation[kv.Key] = kv.Value;
        Amont = amont;
        string aval = amont == Homme ? Cobot : Homme;
        ViaTampon = TachesPieceDe(aval).Count > 0;
        PlanRecu = true;
        Reinitialiser();
        Debug.Log($"Flux : amont = {Amont}, aval = {aval}, " + (ViaTampon ? "la pièce passe par le tampon" : "l'amont fait toute la pièce"));
        NouveauPlan?.Invoke();
    }

    // Nouveau plan : plus aucune pièce en cours, voyants gris, bacs pleins
    void Reinitialiser()
    {
        foreach (var p in reserve) { p.transform.SetParent(transform, true); p.gameObject.SetActive(false); }
        auPoste.Clear(); enMain.Clear(); AuTampon = null;
        foreach (var q in sorties.Values) q.Clear();
        foreach (var qui in new[] { Homme, Cobot }) VoyantGris(qui);
        RemplirBacs();
    }

    // La pièce prise dans un bac est remplacée (le bac reste plein, comme sur une vraie ligne)
    void RemplirBacs()
    {
        if (StockOuvrier != null) StockOuvrier.gameObject.SetActive(true);
        if (StockCobot != null) StockCobot.gameObject.SetActive(true);
    }

    // ---------- Les mouvements de pièces (appelés par l'ouvrier et le cobot) ----------
    // T1 : une pièce neuve apparaît à la place de la pièce du bac (qui est cachée : c'est elle qu'on prend)
    public Produit Neuve(string qui)
    {
        var p = reserve.Find(x => !x.gameObject.activeSelf);
        if (p == null) p = RecyclerUneSortie();
        if (p == null) return null;
        var stock = Stock(qui);
        p.transform.SetParent(stock.parent, false);
        p.transform.localPosition = stock.localPosition; p.transform.localRotation = stock.localRotation;
        p.gameObject.SetActive(true);
        p.Neuve();
        stock.gameObject.SetActive(false);
        enMain[qui] = p;
        return p;
    }

    Produit RecyclerUneSortie()
    {
        foreach (var q in sorties.Values)
            if (q.Count > 0) { var p = q.Dequeue(); p.gameObject.SetActive(false); return p; }
        return null;
    }

    public Produit EnMain(string qui) => enMain.TryGetValue(qui, out var p) ? p : null;

    // Prendre la pièce de son gabarit, ou du tampon
    public Produit PrendreAuPoste(string qui) { var p = AuPoste(qui); auPoste.Remove(qui); if (p != null) enMain[qui] = p; return p; }
    public Produit PrendreAuTampon(string qui) { var p = AuTampon; AuTampon = null; if (p != null) enMain[qui] = p; return p; }

    // Poser ce qu'on tient : sur son gabarit, au tampon, dans sa sortie (le cobot glisse la pièce ; l'ouvrier la pose lui-même)
    public void PoserAuPoste(string qui) { var p = Lacher(qui); if (p != null) { auPoste[qui] = p; Caler(p, Place(qui)); } }
    public void PoserAuTampon(string qui) { var p = Lacher(qui); if (p != null) { AuTampon = p; Caler(p, PlaceTampon); } }
    public void PoserEnSortie(string qui)
    {
        var p = Lacher(qui);
        if (p == null) return;
        var q = sorties[qui];
        if (q.Count >= 2) q.Dequeue().gameObject.SetActive(false);          // le bac est vidé par la logistique
        Caler(p, Sortie(qui));
        p.transform.position += Vector3.up * Produit.HautBoitier * q.Count;   // empilées
        q.Enqueue(p);
    }

    Produit Lacher(string qui) { var p = EnMain(qui); enMain.Remove(qui); RemplirBacs(); return p; }

    public static void Caler(Produit p, Transform place)
    {
        p.transform.SetParent(place.parent, true);
        p.transform.SetPositionAndRotation(place.position, place.rotation);
    }

    // ---------- Voyants ----------
    public void VoyantGris(string qui)
    {
        if (!voyants.TryGetValue(qui, out var v)) return;
        v.r.material.SetColor("_BaseColor", v.gris);
        v.r.material.DisableKeyword("_EMISSION");
    }

    public void Voyant(string qui, Color c, float intensite)
    {
        if (!voyants.TryGetValue(qui, out var v)) return;
        v.r.material.SetColor("_BaseColor", c);
        v.r.material.EnableKeyword("_EMISSION");
        v.r.material.SetColor("_EmissionColor", c * intensite);
    }

    public void VoyantVert(string qui) => Voyant(qui, new Color(0.1f, 0.9f, 0.2f), 3f);
}
