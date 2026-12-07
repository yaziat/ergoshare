// J5 - Réglages d'import automatiques pour l'ouvrier Mixamo (dossier Assets/Personnages).
// Rig Humanoid pour le modèle et ses animations, animations en boucle, pas de déplacement du corps.
using UnityEditor;

public class ImportOuvrier : AssetPostprocessor
{
    bool EstPersonnage => assetPath.Replace('\\', '/').Contains("Assets/Personnages/");

    void OnPreprocessModel()
    {
        if (!EstPersonnage) return;
        var mi = (ModelImporter)assetImporter;
        mi.animationType = ModelImporterAnimationType.Human;          // squelette humain standard
        mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
        mi.importAnimation = assetPath.Contains("@");                 // Ouvrier@Xxx.fbx = une animation
    }

    void OnPreprocessTexture()
    {
        if (EstPersonnage && assetPath.Contains("Normal"))
            ((TextureImporter)assetImporter).textureType = TextureImporterType.NormalMap;   // relief de la peau / des vêtements
    }

    /// Sort les textures cachées dans Ouvrier.fbx (une seule fois), puis le réimporte pour que ses matériaux les trouvent.
    internal static void PreparerTextures()
    {
        const string fbx = "Assets/Personnages/Ouvrier/Ouvrier.fbx", dossier = "Assets/Personnages/Ouvrier/Textures";
        if (AssetDatabase.IsValidFolder(dossier)) return;
        if (!(AssetImporter.GetAtPath(fbx) is ModelImporter mi)) return;
        AssetDatabase.CreateFolder("Assets/Personnages/Ouvrier", "Textures");
        mi.ExtractTextures(dossier);
        AssetDatabase.Refresh();
        AssetDatabase.ImportAsset(fbx, ImportAssetOptions.ForceUpdate);
    }

    void OnPreprocessAnimation()
    {
        if (!EstPersonnage || !assetPath.Contains("@")) return;
        var mi = (ModelImporter)assetImporter;
        var clips = mi.defaultClipAnimations;
        foreach (var c in clips)
        {
            c.loopTime = true;                                        // le geste se répète
            c.lockRootRotation = true;  c.keepOriginalOrientation = true;
            c.lockRootHeightY = true;   c.keepOriginalPositionY = true;
            c.lockRootPositionXZ = true; c.keepOriginalPositionXZ = true; // il reste à son poste
        }
        mi.clipAnimations = clips;
    }
}
