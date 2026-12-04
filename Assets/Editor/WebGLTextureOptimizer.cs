using System;
using System.IO;
using UnityEditor;

// Apply the WebGL override on import without rewriting recovered texture .meta files.
internal sealed class WebGLTextureOptimizer : AssetPostprocessor
{
    public override uint GetVersion() => 2;

    private void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith("Assets/Resources/", StringComparison.Ordinal) &&
            !assetPath.StartsWith("Assets/Texture2D/", StringComparison.Ordinal)) return;
        string name = Path.GetFileNameWithoutExtension(assetPath);
        if (name.IndexOf("SDF", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.StartsWith("SEGA_NewRodinN", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("SEGA_MaruGothicDB", StringComparison.OrdinalIgnoreCase)) return;

        if (context.selectedBuildTarget != BuildTarget.WebGL) return;
        var importer = (TextureImporter)assetImporter;
        if (importer.npotScale != TextureImporterNPOTScale.None) return;
        importer.GetSourceTextureWidthAndHeight(out int width, out int height);
        if (width <= 0 || height <= 0 || width % 4 != 0 || height % 4 != 0) return;

        var settings = importer.GetPlatformTextureSettings("WebGL");
        if (!settings.overridden)
        {
            settings = importer.GetDefaultPlatformTextureSettings();
            settings.name = "WebGL";
        }
        settings.overridden = true;
        settings.format = TextureImporterFormat.Automatic;
        settings.textureCompression = TextureImporterCompression.Compressed;
        settings.crunchedCompression = true;
        settings.compressionQuality = 65;
        importer.SetPlatformTextureSettings(settings);
        EditorUtility.ClearDirty(importer);
    }
}
