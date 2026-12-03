using UnityEditor;
using UnityEngine;

internal static class BuildBattleOptionsFonts
{
    public static void Build()
    {
        var paths = new[]
        {
            "Assets/Jersey15-Regular.ttf",
            "Assets/Tiny5-Regular.ttf",
            "Assets/ff6-snes-menu.ttf",
            "Assets/finest-fantasy-facelift-euro-pixel.ttf",
            "Assets/ff4-snes-menu.ttf",
            "Assets/ff1-nes-menu.ttf",
            "Assets/ff3-nes-menu.ttf",
            "Assets/lifespring-euro-pixel.ttf",
            "Assets/final-fantasy-advance-ds.ttf",
        };
        foreach (string path in paths)
        {
            var importer = (TrueTypeFontImporter)AssetImporter.GetAtPath(path);
            importer.fontTextureCase = FontTextureCase.Dynamic;
            importer.includeFontData = true;
            importer.SaveAndReimport();
        }
        System.IO.Directory.CreateDirectory("Build");
        var bundle = new AssetBundleBuild { assetBundleName = "retro-fonts.bundle", assetNames = paths };
        if (BuildPipeline.BuildAssetBundles("Build", new[] { bundle },
            BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64) == null)
            throw new System.InvalidOperationException("Could not build the Battle Options fonts");
    }
}
