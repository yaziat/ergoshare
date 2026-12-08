// J6 - LA pièce du cycle (Etabli/Piece, dans le gabarit) : homme et cobot y travaillent chacun à son tour.
// Elle garde ce qui lui arrive : 4 vis (T2), le contrôle (voyant, T3), l'étiquette (T5).
// Neuve() = une nouvelle pièce arrive (début de T1) : plus de vis, plus d'étiquette, voyant gris.
using UnityEngine;

public class Produit : MonoBehaviour
{
    public const float HautBoitier = 0.047f;

    public readonly GameObject[] Vis = new GameObject[4];
    public GameObject EtiquetteCobot { get; private set; }     // posée par le cobot sur le couvercle
    public Transform EtiquetteOuvrier { get; private set; }    // celle du dérouleur, collée par l'ouvrier sur la face avant
    Transform etiqParent; Vector3 etiqPos; Quaternion etiqRot;
    Renderer voyant; Color voyantGris;

    void Awake()
    {
        var etabli = transform.parent;
        var matVis = etabli.Find("Bac_Vis/Vis")?.GetComponent<Renderer>().sharedMaterial;
        for (int i = 0; i < 4; i++)
        {
            Vis[i] = Creer(PrimitiveType.Cylinder, "Vis_Posee", new Vector3(0.011f, 0.002f, 0.011f), matVis);   // tête Ø 11 mm
            Vis[i].transform.localPosition = Trou(i);
        }
        EtiquetteOuvrier = etabli.Find("Derouleur_Etiquettes/Etiquette");
        if (EtiquetteOuvrier != null) { etiqParent = EtiquetteOuvrier.parent; etiqPos = EtiquetteOuvrier.localPosition; etiqRot = EtiquetteOuvrier.localRotation; }
        EtiquetteCobot = Creer(PrimitiveType.Cube, "Etiquette_Cobot", new Vector3(0.045f, 0.002f, 0.03f), EtiquetteOuvrier?.GetComponent<Renderer>().sharedMaterial);
        EtiquetteCobot.transform.localPosition = new Vector3(0.015f, HautBoitier + 0.001f, 0f);

        voyant = etabli.Find("Voyant_Controle/Lampe")?.GetComponent<Renderer>();
        if (voyant != null)
        {
            voyant.material = new Material(voyant.sharedMaterial);    // copie : la couleur change en Play seulement
            voyantGris = voyant.material.GetColor("_BaseColor");
        }
    }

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

    public void Neuve() { RetirerVis(); RetirerEtiquettes(); VoyantGris(); }

    public void RetirerVis() { foreach (var v in Vis) v.SetActive(false); }

    public void RetirerEtiquettes()
    {
        EtiquetteCobot.SetActive(false);
        if (EtiquetteOuvrier == null) return;
        EtiquetteOuvrier.SetParent(etiqParent, false);          // une étiquette neuve revient sur le dérouleur
        EtiquetteOuvrier.localPosition = etiqPos; EtiquetteOuvrier.localRotation = etiqRot;
    }

    public void Voyant(Color c, float intensite)
    {
        if (voyant == null) return;
        voyant.material.SetColor("_BaseColor", c);
        voyant.material.EnableKeyword("_EMISSION");
        voyant.material.SetColor("_EmissionColor", c * intensite);
    }

    public void VoyantVert() => Voyant(new Color(0.1f, 0.9f, 0.2f), 3f);
    public bool ControleOK => voyant != null && voyant.material.IsKeywordEnabled("_EMISSION");

    public void VoyantGris()
    {
        if (voyant == null) return;
        voyant.material.SetColor("_BaseColor", voyantGris);
        voyant.material.DisableKeyword("_EMISSION");
    }
}
