using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Timeline;

public static class PlayerBuild
{
    public static void BuildMac()
    {
        bool previousRetinaSupport = PlayerSettings.macRetinaSupport;
        try
        {
            PlayerSettings.macRetinaSupport = true;
            Build(BuildTarget.StandaloneOSX, "Builds/macOS/Sinmai.app");
        }
        finally
        {
            PlayerSettings.macRetinaSupport = previousRetinaSupport;
        }
    }

    public static void BuildWindows()
    {
        Build(BuildTarget.StandaloneWindows64, "Builds/Windows/Sinmai.exe");
    }

    public static void BuildWebGL()
    {
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.WebGL, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.WebGL, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.WebGL, new[] { GraphicsDeviceType.OpenGLES3 });
        PlayerSettings.WebGL.template = "PROJECT:Sinmai";
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
        PlayerSettings.WebGL.decompressionFallback = false;
        PlayerSettings.WebGL.initialMemorySize = 512;
        PlayerSettings.WebGL.maximumMemorySize = 2048;
        PlayerSettings.defaultWebScreenWidth = 720;
        PlayerSettings.defaultWebScreenHeight = 1020;
        const string font = "Assets/CrossPlatform/Launcher/Resources/NotoSansSC-Bold.otf";
        string backup = FileUtil.GetUniqueTempPathInProject();
        var previousExceptions = PlayerSettings.WebGL.exceptionSupport;
        bool previousCaching = PlayerSettings.WebGL.dataCaching;
        try
        {
            PlayerSettings.WebGL.dataCaching = true;
            PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;
            File.Move(font, backup);
            File.Move(font + ".meta", backup + ".meta");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            const string output = "Builds/WebGL";
            var report = Build(BuildTarget.WebGL, output);
            // Bee can reuse index.html when only data changes. Stamp the final loader URL on every build.
            string index = Path.Combine(output, "index.html");
            var loader = new Regex(@"(id=""unity-loader"" src=""[^""]+\?v=)[^""]*");
            string html = File.ReadAllText(index);
            if (!loader.IsMatch(html)) throw new BuildFailedException("Missing versioned loader in WebGL template");
            File.WriteAllText(index, loader.Replace(html, match => match.Groups[1].Value + report.summary.guid, 1));
        }
        finally
        {
            PlayerSettings.WebGL.exceptionSupport = previousExceptions;
            PlayerSettings.WebGL.dataCaching = previousCaching;
            if (File.Exists(backup)) File.Move(backup, font);
            if (File.Exists(backup + ".meta")) File.Move(backup + ".meta", font + ".meta");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
    }

    public static void BuildIOS()
    {
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
        PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
        PlayerSettings.SetArchitecture(NamedBuildTarget.iOS, (int)AppleMobileArchitecture.ARM64);
        PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.iOS, "com.sega-interactive.Sinmai");
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.iOS, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.iOS, new[] { GraphicsDeviceType.Metal });
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
        Build(BuildTarget.iOS, "Builds/iOS");
    }

    private static BuildReport Build(BuildTarget target, string location)
    {
        var scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
        if (scenes.Length == 0)
            throw new BuildFailedException("No enabled scenes in Build Settings.");

        var startup = EditorSceneManager.OpenScene(scenes[0]);
        var roots = startup.GetRootGameObjects();
        var components = roots.SelectMany(root => root.GetComponentsInChildren<Transform>(true));
        int missing = components.Sum(node => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(node.gameObject));
        int entryPoints = roots.Sum(root => root.GetComponentsInChildren<Main.GameMainObject>(true).Length);
        UnityEngine.Debug.Log($"{startup.name}: {roots.Length} roots, {entryPoints} game entry point(s), {missing} missing script(s)");
        if (missing != 0 || entryPoints != 1)
            throw new BuildFailedException("Startup scene component validation failed.");

        int prefabs = 0;
        foreach (string id in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(id);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab.GetComponentsInChildren<Transform>(true).Any(node => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(node.gameObject) != 0))
                throw new BuildFailedException($"Missing script in {path}");
            prefabs++;
        }
        UnityEngine.Debug.Log($"Validated {prefabs} prefabs with 0 missing scripts.");

        int timelines = 0, clips = 0;
        foreach (string assetId in AssetDatabase.FindAssets("t:TimelineAsset", new[] { "Assets/Resources" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(assetId);
            var timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(path);
            foreach (var track in timeline.GetRootTracks())
                clips += ValidateTrack(track, path);
            timelines++;
        }
        UnityEngine.Debug.Log($"Validated {timelines} Timelines and {clips} clip asset bindings.");

        ResultTimelineAudit.Run();

        Directory.CreateDirectory(Path.GetDirectoryName(location));
        var report = BuildPipeline.BuildPlayer(scenes, location, target, BuildOptions.StrictMode);
        if (report.summary.result != BuildResult.Succeeded)
        {
            foreach (var step in report.steps)
                foreach (var message in step.messages)
                    if (message.type == LogType.Error || message.type == LogType.Exception || message.type == LogType.Assert)
                        System.Console.Error.WriteLine($"{step.name}: {message.content}");
            throw new BuildFailedException($"{target} build {report.summary.result} with {report.summary.totalErrors} errors.");
        }
        return report;
    }

    private static int ValidateTrack(TrackAsset track, string path)
    {
        if (track == null)
            throw new BuildFailedException($"Missing Timeline track in {path}");

        int count = 0;
        foreach (var clip in track.GetClips())
        {
            if (clip.asset == null)
                throw new BuildFailedException($"Missing clip asset in {path} / {track.name} at {clip.start}s");
            count++;
        }
        return count + track.GetChildTracks().Sum(child => ValidateTrack(child, path));
    }
}
