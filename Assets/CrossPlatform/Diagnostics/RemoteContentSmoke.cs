#if UNITY_STANDALONE
using System;
using System.Collections;
using System.Linq;
using Maimai.CrossPlatform.Content;
using Manager;
using UnityEngine;

namespace Maimai.CrossPlatform.Diagnostics
{
    internal static class RemoteContentSmoke
    {
        internal static IEnumerator Run(AssetManager assets)
        {
            var provider = ContentProviderRegistry.Current;
            var images = provider.Manifest.Entries("images").GroupBy(e => e.LogicalPath.Split('/')[0]);
            int categories = 0;
            foreach (var category in images)
            {
                var key = category.First().LogicalPath + ".png";
                var immediate = assets.LoadAsset<Texture2D>(key);
                var sprite = assets.LoadAsset<Sprite>(key);
                var result = provider.LoadTextureAsync(key);
                yield return result;
                var uv = UnityEngine.Sprites.DataUtility.GetOuterUV(sprite);
                if (uv.z < .99f || uv.w < .99f) throw new InvalidOperationException("Cropped remote sprite: " + key);
                if (!result.IsSuccess || !immediate || immediate != result.Value || immediate.width <= 2 || immediate.height <= 2)
                    throw new InvalidOperationException("Remote texture did not fill in place: " + key + " " + result.Error);
                UnityEngine.Debug.Log($"Remote PNG {key} {immediate.width}x{immediate.height} sameReference=True spriteUV={UnityEngine.Sprites.DataUtility.GetOuterUV(sprite)}");
                categories++;
            }
            var charts = provider.Manifest.Document["charts"];
            string left = provider.Manifest.Entries("charts").Select(e => e.LogicalPath)
                .First(k => k.EndsWith("_l", StringComparison.OrdinalIgnoreCase) && charts[k.Substring(0, k.Length - 1) + "r"] != null);
            foreach (string side in new[] {"L", "R"})
            {
                string path = left.Substring(0, left.Length - 1) + side + ".ma2";
                var request = provider.LoadTextAsync(path);
                yield return request;
                var record = new NotesRecord();
                if (!request.IsSuccess || !record.load(path)) throw new InvalidOperationException("Remote chart failed: " + path);
                UnityEngine.Debug.Log($"Remote chart {path} MA2 records={record.getList().Count}");
            }
            foreach (var template in new[] {assets.GetIslandPrefab(1), assets.GetNaviCharaPrefab(1), assets.GetSpecialEffectPrefab("ChangeScreen_Blackout")})
            {
                if (!template) throw new InvalidOperationException("Missing remote prefab fallback");
                var instance = UnityEngine.Object.Instantiate(template);
                UnityEngine.Debug.Log("Instantiated remote fallback: " + instance.name);
                UnityEngine.Object.Destroy(instance);
            }
            UnityEngine.Debug.Log($"Remote content audit passed categories={categories} buddySides=2 prefabFallbacks=3");
        }
    }
}
#endif
