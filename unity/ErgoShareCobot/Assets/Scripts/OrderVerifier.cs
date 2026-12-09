// J7 - Vérificateur d'ordres du cobot : chaque ordre passe les barrières DANS L'ORDRE (conception §6.3).
//   1. Signature HMAC-SHA256 : sans la clé secrète, impossible de fabriquer un ordre valide   (bloque A1)
//   2. Anti-rejeu : seq toujours plus grand, ordre de moins de 2 s                          (bloque A2)
//   3. Limites : vitesse, durée, angles des axes, espace de travail                          (bloque A3)
//   4. Zone : la cible amènerait-elle le bras sur l'opérateur ? (ZoneSecurite)               (bloque A3)
// Au premier échec : ordre refusé, le cobot s'arrête, alerte publiée sur securite/alerte.
// En plus, ZoneSecurite surveille EN CONTINU pendant le mouvement (ralentit / arrête).
// Interrupteur : la HMI (seul compte autorisé par l'ACL) envoie {"commande":"protection","valeur":false} sur hmi/commande.
// Chaque changement est tracé par une alerte « protection » : désactiver la sécurité ne passe jamais inaperçu.
// Réponse à incident : 3 refus en 30 s = attaque -> MODE SÛR (bras replié en pose d'attente, TOUT est refusé,
// même les vrais ordres). Seul le superviseur en sort : {"commande":"rearmer"} sur hmi/commande.
// Principe : détecter, contenir, alerter, puis un HUMAIN décide de reprendre.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

[RequireComponent(typeof(Arm))]
public class OrderVerifier : MonoBehaviour
{
    [Tooltip("Protection active. Décoché = démonstration SANS protection : les attaques passent")]
    public bool protection = true;
    [Tooltip("Âge maximal d'un ordre, en secondes")]
    public float ageMax = 2f;
    [Tooltip("Vitesse maximale autorisée (1 = vitesse max du bras)")]
    public float vitesseMax = 1f;
    [Tooltip("Espace de travail : la base (J1) tourne seulement par le côté droit, jamais vers l'opérateur")]
    public float j1Min = 0f, j1Max = 290f;
    [Tooltip("Nombre d'ordres refusés depuis le lancement")]
    public int refus;

    [Header("Réponse à incident")]
    [Tooltip("Autant de refus en peu de temps = attaque : le cobot passe en mode sûr")]
    public int seuilAttaque = 3;
    [Tooltip("Fenêtre de temps pour compter les refus, en secondes")]
    public float fenetre = 30f;
    [Tooltip("Mode sûr : bras replié, TOUS les ordres refusés jusqu'au réarmement par la HMI")]
    public bool modeSur;
    [Tooltip("Pose sûre = pose « attente » du contrôleur : repliée au-dessus de sa zone, loin de l'ouvrier")]
    public float[] poseSure = { 57, -139, 120, -71, -90, 0 };
    readonly Queue<float> refusRecents = new Queue<float>();   // heures des derniers refus

    const string Marque = ",\"sig\":\"";              // la signature est toujours le DERNIER champ (signer.py)
    byte[] cle;                                       // clé secrète, lue dans config/hmac.key (jamais dans le code)
    long dernierSeq;                                  // anti-rejeu : plus grand numéro d'ordre déjà accepté
    MqttLink lien;
    Arm arm;
    ZoneSecurite zone;

    [Serializable] class Entete { public long seq; public double ts; public float speed; public float duree; public float[] target; }
    [Serializable] class Alerte { public string type; public string detail; public long seq; public double ts; }
    [Serializable] class Commande { public string commande; public bool valeur; }

    void Awake()
    {
        arm = GetComponent<Arm>();
        lien = FindAnyObjectByType<MqttLink>();
        zone = GetComponent<ZoneSecurite>();
        if (zone == null) zone = gameObject.AddComponent<ZoneSecurite>();   // la zone de sécurité est obligatoire
        if (lien != null)
        {
            if (Array.IndexOf(lien.abonnements, "hmi/commande") < 0)          // s'abonner à l'interrupteur de la HMI
            {
                Array.Resize(ref lien.abonnements, lien.abonnements.Length + 1);
                lien.abonnements[lien.abonnements.Length - 1] = "hmi/commande";
            }
            lien.MessageRecu += CommandeHmi;
        }
        string fichier = Path.Combine(Application.dataPath, "../../../config/hmac.key");
        try { cle = DeHex(File.ReadAllText(fichier).Trim()); }
        catch (Exception) { cle = null; }
        if (cle == null || cle.Length < 32)
        {
            cle = null;
            Debug.LogError("Sécurité : clé HMAC absente ou trop courte (config/hmac.key) : tous les ordres seront refusés");
        }
    }

    void OnDestroy()
    {
        if (lien != null) lien.MessageRecu -= CommandeHmi;
    }

    // Commandes du superviseur, depuis la HMI : interrupteur de protection, réarmement après le mode sûr
    void CommandeHmi(string topic, string texte)
    {
        if (topic != "hmi/commande") return;
        Commande c;
        try { c = JsonUtility.FromJson<Commande>(texte); } catch (Exception) { return; }
        if (c == null) return;
        if (c.commande == "rearmer") { Rearmer(); return; }
        if (c.commande != "protection") return;
        if (!System.Text.RegularExpressions.Regex.IsMatch(texte, @"""valeur""\s*:\s*(true|false)"))
            return;                                   // sans valeur claire (true / false) : on ne touche à rien
        if (c.valeur == protection) return;
        protection = c.valeur;
        string detail = protection ? "protection RÉACTIVÉE par la HMI" : "protection DÉSACTIVÉE par la HMI : les ordres ne sont plus vérifiés";
        if (protection) Debug.Log("Sécurité : " + detail); else Debug.LogWarning("Sécurité : " + detail);
        Alerter("protection", detail, 0);
    }

    // Attaque détectée : on CONTIENT (bras replié, tout refusé) et on ALERTE
    void EntrerModeSur()
    {
        modeSur = true;
        string detail = $"{refusRecents.Count} ordres refusés en moins de {fenetre:0} s : attaque probable. "
                      + "Bras replié en pose sûre, tous les ordres refusés jusqu'au réarmement par la HMI";
        Debug.LogError("Sécurité : MODE SÛR. " + detail);
        Alerter("mode_sur", detail, 0);
    }

    // Seul le superviseur (compte HMI, ACL) peut faire repartir le cobot
    void Rearmer()
    {
        if (!modeSur) return;
        modeSur = false;
        refusRecents.Clear();
        Debug.Log("Sécurité : cobot RÉARMÉ par le superviseur : il reprend les ordres");
        Alerter("rearmement", "cobot réarmé par le superviseur (HMI)", 0);
    }

    // true = ordre accepté. Sinon : raison du refus, et une alerte est publiée.
    public bool Verifier(string texte, out string raison)
    {
        raison = null;
        if (!protection)
        {
            if (!modeSur) return true;
            raison = "mode sûr";                      // même sans protection, le mode sûr attend le superviseur
            return false;
        }

        // Barrière 1 : la signature (qui a écrit l'ordre ? l'a-t-on modifié ?)
        if (!SignatureValide(texte)) return Refuser("signature", "signature absente ou fausse", 0, out raison);

        Entete o;
        try { o = JsonUtility.FromJson<Entete>(texte); } catch (Exception) { o = null; }
        if (o == null) return Refuser("format", "JSON illisible", 0, out raison);

        // Barrière 2 : l'anti-rejeu (est-ce un vieil ordre renvoyé ?)
        if (o.seq <= dernierSeq) return Refuser("rejeu", $"seq {o.seq} déjà vu (dernier accepté : {dernierSeq})", o.seq, out raison);
        double age = Maintenant() - o.ts;
        if (age > ageMax || age < -ageMax) return Refuser("rejeu", $"ordre âgé de {age:F1} s", o.seq, out raison);

        // Barrière 3 : les limites (l'ordre est-il dangereux ?)
        if (o.speed <= 0f || o.speed > vitesseMax) return Refuser("limites", $"vitesse {o.speed}", o.seq, out raison);
        if (o.duree < 0f || o.duree > 120f) return Refuser("limites", $"durée {o.duree} s", o.seq, out raison);
        if (o.target == null || o.target.Length != 6) return Refuser("limites", "il faut 6 angles", o.seq, out raison);
        for (int i = 0; i < 6; i++)
            if (Mathf.Abs(o.target[i]) > arm.limites[i])
                return Refuser("limites", $"axe J{i + 1} à {o.target[i]}° (limite ±{arm.limites[i]}°)", o.seq, out raison);
        if (o.target[0] < j1Min || o.target[0] > j1Max)
            return Refuser("limites", $"hors de l'espace de travail (J1 = {o.target[0]}°)", o.seq, out raison);

        // Barrière 4 : la zone de sécurité (sur la cible, le bras serait-il sur l'opérateur ?)
        float d = zone.DistanceSiCible(o.target, out string ou);
        if (d < zone.arret)
            return Refuser("surete", $"cible à {d * 100f:0} cm de l'opérateur ({ou})", o.seq, out raison);

        dernierSeq = o.seq;                           // ce numéro ne pourra plus resservir (accepté OU bloqué par le mode sûr)

        // Mode sûr : même un vrai ordre, bien signé, est refusé tant que le superviseur n'a pas réarmé
        if (modeSur) return Refuser("mode_sur_refus", "cobot en mode sûr : réarmement par la HMI requis", o.seq, out raison);
        return true;
    }

    // Même calcul que signer.py : HMAC-SHA256 sur le message SANS son dernier champ "sig"
    bool SignatureValide(string texte)
    {
        if (cle == null) return false;
        int i = texte.LastIndexOf(Marque, StringComparison.Ordinal);
        if (i < 0 || !texte.EndsWith("\"}", StringComparison.Ordinal)) return false;
        byte[] brut = Encoding.UTF8.GetBytes(texte.Substring(0, i) + "}");
        byte[] recue = DeHex(texte.Substring(i + Marque.Length, texte.Length - i - Marque.Length - 2));
        if (recue == null) return false;
        using (var hmac = new HMACSHA256(cle))
            return CryptographicOperations.FixedTimeEquals(hmac.ComputeHash(brut), recue);   // temps constant
    }

    bool Refuser(string type, string detail, long seq, out string raison)
    {
        refus++;
        raison = $"{type} : {detail}";
        Debug.LogWarning($"Sécurité : ordre REFUSÉ ({raison})");
        Alerter(type, detail, seq);

        // Réponse à incident : on compte les refus des 30 dernières secondes
        if (type != "mode_sur_refus")
        {
            refusRecents.Enqueue(Time.time);
            while (refusRecents.Count > 0 && Time.time - refusRecents.Peek() > fenetre) refusRecents.Dequeue();
            if (!modeSur && refusRecents.Count >= seuilAttaque) EntrerModeSur();
        }
        return false;
    }

    void Alerter(string type, string detail, long seq)
    {
        if (lien != null)
            lien.Publier("securite/alerte", JsonUtility.ToJson(new Alerte { type = type, detail = detail, seq = seq, ts = Maintenant() }));
    }

    // Même horloge que time.time() en Python : secondes depuis le 1er janvier 1970
    static double Maintenant() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    // "a3f0…" -> octets ; null si le texte n'est pas de l'hexadécimal
    static byte[] DeHex(string hex)
    {
        if (hex == null || hex.Length % 2 != 0) return null;
        var octets = new byte[hex.Length / 2];
        for (int i = 0; i < octets.Length; i++)
        {
            if (!Uri.IsHexDigit(hex[2 * i]) || !Uri.IsHexDigit(hex[2 * i + 1])) return null;
            octets[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
        }
        return octets;
    }

    // Vecteur de test PARTAGÉ avec signer.py (clé de TEST publique 00 01 … 1f, jamais la vraie) :
    // clic droit sur le composant > « Tester le vecteur partagé ». Python et C# doivent être d'accord.
    const string Vecteur = "{\"action\":\"approcher\",\"duree\":0,\"seq\":1,\"speed\":0.5,\"target\":[57,-139,120,-71,-90,0],\"task\":\"T1\",\"ts\":1700000000.5,\"sig\":\"75e4e80e5e44762ef780d69013fa8b94198138e29c14feacf1bb2d186609d53d\"}";

    [ContextMenu("Tester le vecteur partagé (signer.py)")]
    void TesterVecteur()
    {
        var vraie = cle;
        cle = new byte[32];
        for (int i = 0; i < 32; i++) cle[i] = (byte)i;
        bool intact = SignatureValide(Vecteur);
        bool modifie = SignatureValide(Vecteur.Replace("\"speed\":0.5", "\"speed\":1.0"));
        cle = vraie;
        Debug.Log($"Vecteur partagé : ordre intact -> {intact} (attendu True), ordre modifié -> {modifie} (attendu False)");
    }
}