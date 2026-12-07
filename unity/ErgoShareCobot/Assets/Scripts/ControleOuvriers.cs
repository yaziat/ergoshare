// Usine - Piloter les ouvriers au clavier, en vue 3e personne (la caméra suit l'ouvrier choisi).
// Clic gauche sur un ouvrier = le prendre · Tab = ouvrier suivant · Échap = retour à la caméra libre
// Z / S = avancer / reculer · Q / D = tourner · Maj = marcher vite
// (Touches physiques : sur AZERTY, Key.W = Z et Key.A = Q.) Les flèches et le pavé restent au cobot.
using UnityEngine;
using UnityEngine.InputSystem;

public class ControleOuvriers : MonoBehaviour
{
    [Tooltip("Les ouvriers pilotables (un CharacterController chacun)")]
    public CharacterController[] ouvriers;
    [Tooltip("Animator Repos <-> Marcher, piloté par le paramètre float « Vitesse »")]
    public RuntimeAnimatorController controleurPilote;

    public float vitesseMarche = 1.3f;      // m/s, marche normale
    public float vitesseRotation = 110f;    // degrés / s
    public Vector3 decalageCamera = new Vector3(0f, 2.1f, -3.0f);   // derrière et au-dessus de l'ouvrier

    int choisi = -1;                        // -1 = caméra libre
    RuntimeAnimatorController[] controleursInitiaux;
    Vector3[] departs;
    float vy;                               // vitesse verticale (gravité)
    CameraLibre camLibre;

    void Start()
    {
        camLibre = GetComponent<CameraLibre>();
        controleursInitiaux = new RuntimeAnimatorController[ouvriers.Length];
        departs = new Vector3[ouvriers.Length];
        for (int i = 0; i < ouvriers.Length; i++)
        {
            controleursInitiaux[i] = ouvriers[i].GetComponent<Animator>().runtimeAnimatorController;
            departs[i] = ouvriers[i].transform.position;
        }
    }

    void Update()
    {
        var k = Keyboard.current;
        var m = Mouse.current;
        if (k == null || ouvriers.Length == 0) return;
        if (k.tabKey.wasPressedThisFrame) Choisir(choisi + 1 < ouvriers.Length ? choisi + 1 : -1);
        if (k.escapeKey.wasPressedThisFrame) Choisir(-1);                       // Échap = caméra libre
        if (m != null && m.leftButton.wasPressedThisFrame) CliquerOuvrier(m.position.ReadValue());
        if (choisi < 0) return;

        var cc = ouvriers[choisi];
        float avance = (k.wKey.isPressed ? 1f : 0f) - (k.sKey.isPressed ? 1f : 0f);
        float tourne = (k.dKey.isPressed ? 1f : 0f) - (k.aKey.isPressed ? 1f : 0f);
        float allure = avance * (k.leftShiftKey.isPressed ? 1.8f : 1f) * (avance < 0 ? 0.6f : 1f);  // recule plus lentement

        cc.transform.Rotate(0f, tourne * vitesseRotation * Time.deltaTime, 0f);
        vy = cc.isGrounded ? -1f : vy - 9.81f * Time.deltaTime;
        cc.Move((cc.transform.forward * allure * vitesseMarche + Vector3.up * vy) * Time.deltaTime);   // bloqué par les machines, clôtures, murs

        // « Vitesse » règle l'animation : 0 = repos, 1 = marche, 1,8 = vite, négatif = marche à reculons
        cc.GetComponent<Animator>().SetFloat("Vitesse", allure, 0.1f, Time.deltaTime);
    }

    void LateUpdate()
    {
        if (choisi < 0) return;
        var t = ouvriers[choisi].transform;
        var cible = t.position + t.rotation * decalageCamera;
        transform.position = Vector3.Lerp(transform.position, cible, 1f - Mathf.Exp(-6f * Time.deltaTime));
        transform.LookAt(t.position + Vector3.up * 1.4f);
    }

    // Clic gauche sur un ouvrier = le prendre (son CharacterController sert de cible au rayon)
    void CliquerOuvrier(Vector2 ecran)
    {
        var cam = GetComponent<Camera>();
        if (cam == null || !Physics.Raycast(cam.ScreenPointToRay(ecran), out var hit, 200f)) return;
        int i = System.Array.IndexOf(ouvriers, hit.collider as CharacterController);
        if (i >= 0 && i != choisi) Choisir(i);
    }

    void Choisir(int i)
    {
        if (choisi >= 0) Relacher(choisi);
        choisi = i;
        if (camLibre != null) camLibre.enabled = choisi < 0;
        if (choisi < 0) return;
        var anim = ouvriers[choisi].GetComponent<Animator>();
        anim.runtimeAnimatorController = controleurPilote;
        anim.SetFloat("Vitesse", 0f);
    }

    // Relâché : il reprend son geste s'il est resté à son poste, sinon il attend (repos) là où on l'a laissé
    void Relacher(int i)
    {
        var anim = ouvriers[i].GetComponent<Animator>();
        bool aSonPoste = Vector3.Distance(ouvriers[i].transform.position, departs[i]) < 0.4f;
        if (aSonPoste) anim.runtimeAnimatorController = controleursInitiaux[i];
        else anim.SetFloat("Vitesse", 0f);
    }

    void OnGUI()
    {
        string texte = choisi < 0
            ? "Ouvriers : CLIQUE sur un ouvrier (ou Tab) pour le piloter"
            : $"Ouvrier piloté : {ouvriers[choisi].name}   Z/S = avancer/reculer, Q/D = tourner, Maj = vite, Tab = suivant, Échap = caméra libre";
        AideEcran.Ligne(2, texte, choisi >= 0);
    }
}
