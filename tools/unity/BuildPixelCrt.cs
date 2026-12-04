// Builds plugin/BattleOptionsPlugin/Shaders/pixel-crt.bundle (the CRT Filter's shader) for the
// Pixel Remasters' Unity 2019.4.26f1. In an empty 2019.4.26f1 project: copy PixelCrt.shader into
// Assets/ and this file into Assets/Editor/, then
//   Unity.exe -batchmode -nographics -quit -projectPath <project> -executeMethod BuildPixelCrt.Build
// and copy Build/pixel-crt.bundle back next to the shader. Exits non-zero on a shader error.
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

internal static class BuildPixelCrt
{
    const string ShaderPath = "Assets/PixelCrt.shader";

    public static void Build()
    {
        // D3D11 on Windows and on the Steam Deck (Proton/DXVK); Vulkan and GL core for forced launches
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
            new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLCore });
        AssetDatabase.ImportAsset(ShaderPath, ImportAssetOptions.ForceUpdate);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        if (shader == null) Fail("can't load " + ShaderPath);
        var messages = ShaderUtil.GetShaderMessages(shader);
        foreach (var m in messages) Debug.Log($"[pixelcrt] {m.severity}: {m.message} ({m.file}:{m.line}, {m.platform})");
        if (messages.Any(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)) Fail("shader errors");
        Directory.CreateDirectory("Build");
        var bundle = new AssetBundleBuild { assetBundleName = "pixel-crt.bundle", assetNames = new[] { ShaderPath } };
        if (BuildPipeline.BuildAssetBundles("Build", new[] { bundle },
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle,
                BuildTarget.StandaloneWindows64) == null)
            Fail("BuildAssetBundles failed");
        Debug.Log("[pixelcrt] built Build/pixel-crt.bundle with " + Application.unityVersion);
    }

    static void Fail(string why)
    {
        Debug.LogError("[pixelcrt] " + why);
        EditorApplication.Exit(1);
    }
}
