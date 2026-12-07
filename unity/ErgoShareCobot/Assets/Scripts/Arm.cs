// J5 - Pilote les 6 axes du cobot UR5e au clavier.
// Au J6, les ordres MQTT (vérifiés) remplaceront le clavier : ils appelleront AllerVers().
using UnityEngine;
using UnityEngine.InputSystem;

public class Arm : MonoBehaviour
{
    [Tooltip("Les 6 moteurs, de la base (J1) au poignet (J6)")]
    public Transform[] moteurs = new Transform[6];

    [Tooltip("Angle de chaque axe, en degrés (modifiable aussi dans l'Inspector)")]
    public float[] angles = { 0, -110, 100, -80, -90, 0 };

    [Tooltip("Limites de sécurité de chaque axe, en degrés (± valeur)")]
    public float[] limites = { 360, 360, 180, 360, 360, 360 };

    public float vitesse = 45f;   // degrés par seconde
    [Tooltip("Décoché = ce bras ne lit pas le clavier (robots de fond de l'usine)")]
    public bool clavier = true;
    int axe = 0;                  // axe choisi : 0 = J1 … 5 = J6

    static readonly string[] noms = { "J1 Base", "J2 Epaule", "J3 Coude", "J4 Poignet 1", "J5 Poignet 2", "J6 Poignet 3" };
    static readonly Key[] touches = { Key.Numpad1, Key.Numpad2, Key.Numpad3, Key.Numpad4, Key.Numpad5, Key.Numpad6 };

    void Start() => Appliquer();

    void Update()
    {
        var k = Keyboard.current;
        if (!clavier || k == null) return;

        // 1) Choisir l'axe : touches 1 à 6 du pavé numérique
        for (int i = 0; i < touches.Length; i++)
            if (k[touches[i]].wasPressedThisFrame) axe = i;

        // 2) Tourner l'axe choisi : flèches gauche / droite
        float sens = (k.rightArrowKey.isPressed ? 1f : 0f) - (k.leftArrowKey.isPressed ? 1f : 0f);
        if (sens != 0f)
        {
            angles[axe] = Mathf.Clamp(angles[axe] + sens * vitesse * Time.deltaTime, -limites[axe], limites[axe]);
            Appliquer();
        }
    }

    /// Place le bras sur des angles donnés (servira au J6 pour les ordres MQTT).
    public void AllerVers(float[] cibles)
    {
        for (int i = 0; i < angles.Length && i < cibles.Length; i++)
            angles[i] = Mathf.Clamp(cibles[i], -limites[i], limites[i]);   // jamais au-delà des limites
        Appliquer();
    }

    public void Appliquer()
    {
        for (int i = 0; i < moteurs.Length && i < angles.Length; i++)
            if (moteurs[i] != null)
                moteurs[i].localRotation = Quaternion.AngleAxis(-angles[i], Vector3.up);
    }

    void OnValidate() => Appliquer();   // changer un angle dans l'Inspector fait bouger le bras

    void OnGUI()
    {
        if (!clavier) return;
        GUI.Label(new Rect(10, 10, 600, 25), $"Axe choisi : {noms[axe]} = {angles[axe]:0} deg   (pavé 1-6 = axe, flèches = tourner)");
    }
}
