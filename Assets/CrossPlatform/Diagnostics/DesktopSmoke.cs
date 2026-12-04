#if UNITY_STANDALONE
using System;
using System.Collections;
using UnityEngine;

namespace Maimai.CrossPlatform.Diagnostics
{
    public static class DesktopSmoke
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Start()
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--smoke-seconds");
            if (index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out int seconds) && seconds > 0)
                CoroutineHandler.StartStaticCoroutine(Run(seconds, args));
        }

        private static IEnumerator Run(int seconds, string[] args)
        {
            double until = Time.realtimeSinceStartupAsDouble + seconds;
            while (AssetManager.Instance() == null && Time.realtimeSinceStartupAsDouble < until) yield return null;
            var assets = AssetManager.Instance();
            if (assets != null && Array.IndexOf(args, "--smoke-remote-assets") >= 0)
            {
                yield return RemoteContentSmoke.Run(assets);
                Application.Quit();
                yield break;
            }
            for (int i = 0; assets != null && i + 1 < args.Length; i++)
            {
                if (args[i] == "--smoke-texture")
                {
                    var texture = assets.LoadAsset<Texture2D>(args[++i]);
                    UnityEngine.Debug.Log(texture ? $"Smoke texture {texture.name}: {texture.width}x{texture.height}, {texture.format}" : $"Smoke texture load failed: {args[i]}");
                }
                else if (args[i] == "--smoke-prefab")
                {
                    var prefab = assets.LoadAsset<GameObject>(args[++i]);
                    UnityEngine.Debug.Log(prefab ? $"Smoke prefab {prefab.name}: {prefab.GetComponentsInChildren<Transform>(true).Length} transforms" : $"Smoke prefab load failed: {args[i]}");
                }
            }
            while (Time.realtimeSinceStartupAsDouble < until) yield return null;
            UnityEngine.Debug.Log("Smoke interval complete, quitting player");
            Application.Quit();
        }
    }
}
#endif
