// Usine - Visiter l'usine : clic droit maintenu + souris = regarder, Z Q S D = avancer, A / E = descendre / monter.
// (Touches physiques : sur un clavier AZERTY, Key.W est la touche Z.) Les flèches restent au cobot.
using UnityEngine;
using UnityEngine.InputSystem;

public class CameraLibre : MonoBehaviour
{
    public float vitesse = 3f;
    public float sensibilite = 0.15f;
    float lacet, tangage;

    void OnEnable()   // aussi au retour de la vue « ouvrier » : repartir de l'angle actuel
    {
        var e = transform.eulerAngles;
        lacet = e.y;
        tangage = e.x > 180 ? e.x - 360 : e.x;
    }

    void Update()
    {
        var m = Mouse.current; var k = Keyboard.current;
        if (m == null || k == null || !m.rightButton.isPressed) return;

        var d = m.delta.ReadValue();
        lacet += d.x * sensibilite;
        tangage = Mathf.Clamp(tangage - d.y * sensibilite, -80f, 80f);
        transform.rotation = Quaternion.Euler(tangage, lacet, 0);

        var dir = Vector3.zero;
        if (k.wKey.isPressed) dir += Vector3.forward;
        if (k.sKey.isPressed) dir += Vector3.back;
        if (k.aKey.isPressed) dir += Vector3.left;
        if (k.dKey.isPressed) dir += Vector3.right;
        if (k.eKey.isPressed) dir += Vector3.up;
        if (k.qKey.isPressed) dir += Vector3.down;
        float v = vitesse * (k.leftShiftKey.isPressed ? 3f : 1f);
        transform.Translate(dir * v * Time.deltaTime, Space.Self);
    }

    void OnGUI()
    {
        if (!enabled) return;
        AideEcran.Ligne(1, "Caméra libre : clic droit maintenu + souris, Z Q S D = se déplacer, A / E = descendre / monter");
    }
}
