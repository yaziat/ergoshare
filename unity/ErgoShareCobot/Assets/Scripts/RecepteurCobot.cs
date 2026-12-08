// J6 - Récepteur du cobot : exécute les ordres de cobot/cmd sur le bras (Arm), puis répond « fini » sur cobot/etat.
// Ordre « attendre » (tâche de l'homme) : le bras reste replié pendant « duree » s, et l'ouvrier de la scène travaille.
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
    [Serializable] class Ordre { public long seq; public double ts; public string task; public string action; public float[] target; public float speed; public float duree; }
    [Serializable] class Etat { public long seq; public string etat; public string task; }

    Arm arm;
    CobotObjets objets;                              // étape 3 : les vrais objets qu'il manipule (peut manquer)
    Ordre enCours;                                   // null = le bras attend un ordre
    float finTravail = -1f;                          // < 0 : pas encore arrivé ; sinon heure de fin du geste
    readonly float[] courant = new float[6];

    /// Le cobot est replié : c'est au tour de l'homme (tâche, durée en s). L'ouvrier de la scène l'écoute.
    public event Action<string, float> TravailHomme;

    void Start()
    {
        arm = GetComponent<Arm>();
        objets = GetComponent<CobotObjets>();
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
        if (objets != null) objets.Debut(o.task, o.action);   // début d'une tâche : ses objets reviennent à leur place
        arm.clavier = false;                         // piloté par MQTT : le clavier ne commande plus ce bras
        Debug.Log($"Cobot : ordre {o.seq} = {o.task} {o.action}");
    }

    void Update()
    {
        if (enCours == null) return;
        float pas = vitesseMax * enCours.speed * Time.deltaTime;
        bool arrive = true;
        for (int i = 0; i < 6; i++)
        {
            courant[i] = Mathf.MoveTowards(arm.angles[i], enCours.target[i], pas);   // chaque axe avance vers sa cible
            if (courant[i] != enCours.target[i]) arrive = false;
        }
        arm.AllerVers(courant);
        if (!arrive) return;

        // Arrivé sur la pose : il fait son geste (prendre, visser, contrôler…) avant de dire « fini »
        if (finTravail < 0f)
        {
            float geste = 0f;
            if (enCours.action == "attendre") { geste = enCours.duree; TravailHomme?.Invoke(enCours.task, enCours.duree); }
            else if (objets != null) geste = objets.Arrivee(enCours.task, enCours.action);
            finTravail = Time.time + geste;
        }
        if (Time.time < finTravail) return;

        var etat = new Etat { seq = enCours.seq, etat = "fini", task = enCours.task };
        lien.Publier("cobot/etat", JsonUtility.ToJson(etat));   // le contrôleur peut envoyer l'ordre suivant
        enCours = null;
        finTravail = -1f;
    }
}
