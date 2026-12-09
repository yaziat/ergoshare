// J6 - Une pièce (boîtier alu) qui circule : bac -> gabarit -> tampon -> gabarit -> sortie (voir Flux).
// Elle garde ce qui lui arrive : 4 vis (T2) et son étiquette (T5 : sur le couvercle par le cobot, sur la face avant par l'ouvrier).
// Neuve() = elle sort du bac : plus de vis, plus d'étiquette.
using UnityEngine;

public class Produit : MonoBehaviour
{
    public const float HautBoitier = 0.047f;

    public readonly GameObject[] Vis = new GameObject[4];
    public GameObject EtiquetteCobot { get; private set; }     // couvercle (posée par le cobot)
    public GameObject EtiquetteAvant { get; private set; }     // face avant (collée par l'ouvrier)

    void Awake()
    {
        var etabli = GameObject.Find("Poste_ErgoShare/Etabli")?.transform;
        var matVis = etabli != null ? etabli.Find("Bac_Vis/Vis")?.GetComponent<Renderer>().sharedMaterial : null;
        var matEtiq = etabli != null ? etabli.Find("Derouleur_Etiquettes/Etiquette")?.GetComponent<Renderer>().sharedMaterial : null;
        for (int i = 0; i < 4; i++)
        {
            Vis[i] = Creer(PrimitiveType.Cylinder, "Vis_Posee", new Vector3(0.011f, 0.002f, 0.011f), matVis);   // tête Ø 11 mm
            Vis[i].transform.localPosition = Trou(i);
        }
        EtiquetteCobot = Creer(PrimitiveType.Cube, "Etiquette_Cobot", new Vector3(0.045f, 0.002f, 0.03f), matEtiq);
        EtiquetteCobot.transform.localPosition = new Vector3(0.015f, HautBoitier + 0.001f, 0f);
        EtiquetteAvant = Creer(PrimitiveType.Cube, "Etiquette_Avant", new Vector3(0.045f, 0.002f, 0.03f), matEtiq);
        EtiquetteAvant.transform.localPosition = PosEtiquetteAvant;
        EtiquetteAvant.transform.localRotation = RotEtiquetteAvant;
    }

    // Où l'ouvrier colle l'étiquette : face avant, côté ouvrier (repère de la pièce)
    public static readonly Vector3 PosEtiquetteAvant = new Vector3(0.02f, 0.022f, -0.047f);
    public static readonly Quaternion RotEtiquetteAvant = Quaternion.Euler(90f, 0f, 0f);

    GameObject Creer(PrimitiveType type, string nom, Vector3 taille, Material mat)
    {
        var g = GameObject.CreatePrimitive(type);
        Destroy(g.GetComponent<Collider>());
        g.name = nom;
        g.transform.SetParent(transform, false);
        g.transform.localScale = taille;
        if (mat != null) g.GetComponent<Renderer>().sharedMaterial = mat;
        g.SetActive(false);
        return g;
    }

    // Trou i du couvercle, dans le repère de la pièce (tête de vis posée dessus)
    public static Vector3 Trou(int i) => new Vector3(i % 2 == 0 ? -0.045f : 0.045f, HautBoitier + 0.002f, i < 2 ? -0.03f : 0.03f);

    public void Neuve() { RetirerVis(); RetirerEtiquettes(); }
    public void RetirerVis() { foreach (var v in Vis) v.SetActive(false); }
    public void RetirerEtiquettes() { EtiquetteCobot.SetActive(false); EtiquetteAvant.SetActive(false); }
}
