using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Maimai.CrossPlatform.Core
{
    // OptionDataManager resolves package priority before returning a physical bundle path.
    public sealed class DesktopAssetBundles
    {
        private readonly Func<string, string> resolve;
        private readonly Dictionary<string, AssetBundle> cache = new Dictionary<string, AssetBundle>();
        private readonly AssetBundleManifest manifest;

        public DesktopAssetBundles(Func<string, string> resolve)
        {
            this.resolve = resolve;
            var bundle = Open("AssetBundleImages");
            if (bundle != null) manifest = bundle.LoadAsset<AssetBundleManifest>("assetbundlemanifest");
            if (manifest == null) UnityEngine.Debug.LogWarning($"AssetBundle manifest unavailable under {CrossPlatformPaths.DataRoot}");
        }

        public string[] Names => manifest == null ? Array.Empty<string>() : manifest.GetAllAssetBundles();

        public AssetBundle ForAsset(string assetPath)
        {
            string name = Path.ChangeExtension(assetPath, ".ab").ToLowerInvariant();
            if (cache.TryGetValue(name, out var bundle)) return bundle;
            if (manifest != null)
                foreach (var dependency in manifest.GetAllDependencies(name)) Open(dependency);
            return Open(name);
        }

        private AssetBundle Open(string name)
        {
            if (!cache.TryGetValue(name, out var bundle))
            {
                string path = resolve(name);
                bundle = File.Exists(path) ? AssetBundle.LoadFromFile(path) : null;
                cache[name] = bundle;
            }
            return bundle;
        }
    }
}
