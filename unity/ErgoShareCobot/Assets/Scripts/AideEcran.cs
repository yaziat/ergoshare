// Usine - Lignes d'aide en haut à gauche de l'écran, lisibles même en QHD (taille selon l'écran, fond sombre).
using UnityEngine;

public static class AideEcran
{
    static GUIStyle style;

    /// Écrit la ligne n (0 = en haut). actif = surlignée en jaune.
    public static void Ligne(int n, string texte, bool actif = false)
    {
        int taille = Mathf.Max(14, Screen.height / 48);
        if (style == null) style = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = false };
        style.fontSize = taille;
        style.normal.textColor = actif ? new Color(1f, 0.85f, 0.2f) : Color.white;

        var contenu = new GUIContent(texte);
        var dim = style.CalcSize(contenu);
        float h = taille * 1.6f;
        var zone = new Rect(10, 10 + n * (h + 4), dim.x + 16, h);
        GUI.color = new Color(0, 0, 0, 0.55f);
        GUI.DrawTexture(zone, Texture2D.whiteTexture);          // fond sombre
        GUI.color = Color.white;
        GUI.Label(new Rect(zone.x + 8, zone.y + (h - dim.y) / 2, dim.x, dim.y), contenu, style);
    }
}
