// J6 - Récepteur du cobot : exécute les ordres de cobot/cmd sur le bras (Arm), puis répond « fini » sur cobot/etat.
// Actions « attendre_piece » / « attendre_place » : le bras reste sur sa pose tant que le tampon n'est pas prêt.
// Pour un vrai cobot, SEUL ce fichier change : il parlerait au contrôleur du robot au lieu de bouger Arm.
using System;
using UnityEngine;

[RequireComponent(typeof(Arm))]
public class RecepteurCobot : MonoBehaviour
{
    [Tooltip("Le lien MQTT de la scène (trouvé tout seul si vide)")]
    public MqttLink lien;
    [Tooltip("Vitesse des axes quand l'ordre demande speed = 1 (degrés / s)")]
    public float vitesseMax = 90f;

    // Même forme que le JSON du contrôleur : {"seq", "ts", "task", "action", "target", "speed", "duree"}
    // duree = temps du geste sur la pose (s) : le contrôleur le calcule pour que chaque tâche dure son d_c
    [Serializable] class Ordre { public long seq; public double ts; public string task; public string action; public float[] target; public float speed; public float duree; }
    [Serializable] class Etat { public long seq; public string etat; public string task; }

    Arm arm;
    CobotObjets objets;                              // les vrais objets qu'il manipule (peut manquer)
    OrderVerifier verif;                             // J7 : vérifie chaque ordre avant de bouger
    ZoneSecurite zone;                               // J7 : ralentit / arrête le bras près de l'opérateur
    Ordre enCours;                                   // null = le bras attend un ordre
    float finTravail = -1f;                          // < 0 : pas encore arrivé ; sinon heure de fin du geste
    readonly float[] courant = new float[6];

    void Start()
    {
        arm = GetComponent<Arm>();
        objets = GetComponent<CobotObjets>();
        verif = GetComponent<OrderVerifier>();
        zone = GetComponent<ZoneSecurite>();
        if (lien == null) lien = FindAnyObjectByType<MqttLink>();
        lien.MessageRecu += Recevoir;
        Application.runInBackground = true;          // le bras continue même quand on clique dans le terminal
    }

    void OnDestroy()
    {
        if (lien != null) lien.MessageRecu -= Recevoir;
    }

    // Ne jamais croire un message : JSON valide, 6 angles, vitesse entre 0 et 1, angles ramenés dans les limites.
    void Recevoir(string topic, string texte)
    {
        if (topic != "cobot/cmd") return;
        if (verif != null && !verif.Verifier(texte, out _))
        {
            enCours = null;                          // ordre refusé : le bras s'arrête là où il est
            finTravail = -1f;
            return;
        }
        Ordre o;
        try { o = JsonUtility.FromJson<Ordre>(texte); }
        catch (Exception) { Debug.LogWarning("Cobot : ordre refusé (pas du JSON)"); return; }
        if (o == null || o.target == null || o.target.Length != 6 || o.speed <= 0f || o.speed > 1f || o.duree < 0f || o.duree > 120f)
        {
            Debug.LogWarning("Cobot : ordre refusé (format)");
            return;
        }
        for (int i = 0; i < 6; i++)
            o.target[i] = Mathf.Clamp(o.target[i], -arm.limites[i], arm.limites[i]);   // jamais au-delà des limites
        enCours = o;
        finTravail = -1f;
        if (objets != null) objets.Debut(o.task, o.action);   // ses objets se préparent (pièce neuve, carton)
        arm.clavier = false;                         // piloté par MQTT : le clavier ne commande plus ce bras
        Debug.Log($"Cobot : ordre {o.seq} = {o.task} {o.action}");
    }

    void Update()
    {
        // J7 mode sûr (attaque détectée) : il abandonne sa tâche et se replie en pose sûre, loin de l'ouvrier
        if (verif != null && verif.modeSur)
        {
            enCours = null;
            finTravail = -1f;
            float lent = vitesseMax * 0.3f * (zone != null ? zone.facteur : 1f) * Time.deltaTime;
            for (int i = 0; i < 6; i++) courant[i] = Mathf.MoveTowards(arm.angles[i], verif.poseSure[i], lent);
            arm.AllerVers(courant);
            return;
        }
        if (enCours == null) return;
        float facteur = zone != null ? zone.facteur : 1f;                 // 1 = normal, < 1 = ralenti, 0 = arrêt
        float pas = vitesseMax * enCours.speed * facteur * Time.deltaTime;
        bool arrive = true;
        for (int i = 0; i < 6; i++)
        {
            courant[i] = Mathf.MoveTowards(arm.angles[i], enCours.target[i], pas);   // chaque axe avance vers sa cible
            if (courant[i] != enCours.target[i]) arrive = false;
        }
        arm.AllerVers(courant);
        if (!arrive) return;

        // Arrivé sur la pose : il attend que le tampon soit prêt, puis fait son geste (prendre, visser…) avant de dire « fini »
        if (finTravail < 0f)
        {
            if (objets != null && !objets.PeutAgir(enCours.action)) return;
            float geste = objets != null ? objets.Arrivee(enCours.task, enCours.action, enCours.duree) : 0f;
            finTravail = Time.time + Mathf.Max(geste, enCours.duree);
        }
        if (zone != null && zone.Arrete) finTravail += Time.deltaTime;   // arrêt de protection : le geste attend aussi
        if (Time.time < finTravail) return;

        var etat = new Etat { seq = enCours.seq, etat = "fini", task = enCours.task };
        lien.Publier("cobot/etat", JsonUtility.ToJson(etat));   // le contrôleur peut envoyer l'ordre suivant
        enCours = null;
        finTravail = -1f;
    }
}
