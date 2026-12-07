// Usine - Fait avancer les cartons posés sur le convoyeur (enfants de cet objet), en boucle.
using UnityEngine;

public class Convoyeur : MonoBehaviour
{
    public float vitesse = 0.35f;   // m/s
    public float debut = -7f;       // x local où le carton réapparaît
    public float fin = 7f;          // x local où il quitte le tapis

    void Update()
    {
        foreach (Transform carton in transform)
        {
            var p = carton.localPosition;
            p.x += vitesse * Time.deltaTime;
            if (p.x > fin) p.x -= fin - debut;
            carton.localPosition = p;
        }
    }
}
