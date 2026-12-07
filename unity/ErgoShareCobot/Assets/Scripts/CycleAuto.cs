// Usine - Fait tourner un cobot de fond en boucle (prendre / poser) avec Arm.AllerVers().
// Même chemin que les ordres MQTT du J6 : on donne 6 angles, le bras s'y place (dans ses limites).
using UnityEngine;

[RequireComponent(typeof(Arm))]
public class CycleAuto : MonoBehaviour
{
    public float dureeEtape = 1.8f;   // secondes entre deux poses
    public float decalage = 0f;       // pour que les robots ne bougent pas tous en même temps

    [Tooltip("Poses successives : 6 angles (J1..J6) par pose")]
    public float[] poses =
    {
          0, -110, 100,  -80, -90,  0,   // attente
         35,  -80,  95, -105, -90,  0,   // descend sur le convoyeur
         35, -105,  95,  -80, -90,  0,   // remonte avec la pièce
        -35, -105,  95,  -80, -90, 90,   // tourne
        -35,  -80,  95, -105, -90, 90,   // pose
    };

    Arm arm;
    readonly float[] courant = new float[6];

    void Start()
    {
        arm = GetComponent<Arm>();
        arm.clavier = false;              // ce bras n'écoute pas le clavier
    }

    void Update()
    {
        int n = poses.Length / 6;
        if (n < 2) return;
        float t = (Time.time + decalage) / dureeEtape;
        int i = (int)t % n, j = (i + 1) % n;
        float a = Mathf.SmoothStep(0f, 1f, t - Mathf.Floor(t));
        for (int k = 0; k < 6; k++) courant[k] = Mathf.Lerp(poses[i * 6 + k], poses[j * 6 + k], a);
        arm.AllerVers(courant);
    }
}
