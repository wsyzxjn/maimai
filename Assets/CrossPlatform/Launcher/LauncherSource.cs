using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Threading.Tasks;
using System.Diagnostics;
using Maimai.CrossPlatform.Content;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Maimai.CrossPlatform.Launcher
{
    internal static class LauncherSource
    {
#if UNITY_STANDALONE || UNITY_EDITOR
        internal static string InspectLocal(LauncherSettings settings)
        {
            var input = settings.DataRoot?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(input))
                throw new IOException("请选择包含 A000 的 SDEZ 数据目录");
            var root =
                new[] { "", "StreamingAssets", "Sinmai_Data/StreamingAssets", "Package/Sinmai_Data/StreamingAssets" }
                    .Select(s => Path.GetFullPath(Path.Combine(input, s)))
                    .FirstOrDefault(p => File.Exists(Path.Combine(p, "A000", "DataConfig.xml")));
            if (root == null)
                throw new IOException("未找到 A000/DataConfig.xml，请选择 StreamingAssets 或发行包目录");
            var opt = settings.OptionRoot?.Trim().Trim('"');
            if (!string.IsNullOrEmpty(opt) && !Directory.Exists(opt))
                throw new IOException("增量曲包目录不存在");
            var packs = LocalDirectoryContentProvider
                            .OrderedPacks(root, string.IsNullOrEmpty(opt) ? Path.Combine(root, "opt") : opt)
                            .ToArray();
            var xml = packs.Select(p => Path.Combine(p, "DataConfig.xml")).Last(File.Exists);
            var version = XDocument.Load(xml).Root?.Element("version");
            string Number(string part) => (int?)version?.Element(part) is int n
                                              ? n.ToString()
                                              : throw new InvalidDataException("DataConfig.xml 缺少版本号");
            var songs = 0;
            var audio = 0;
            var video = 0;
            foreach (var pack in packs)
            {
                int Count(string dir, string pattern) =>
                    Directory.Exists(Path.Combine(pack, dir))
                        ? Directory.EnumerateFiles(Path.Combine(pack, dir), pattern, SearchOption.AllDirectories)
                              .Count()
                        : 0;
                songs += Count("music", "Music.xml");
                audio += Count("SoundData", "*.acb") + Count("SoundData", "*.awb");
                video += Count("MovieData", "*.dat");
            }
            if (songs == 0)
                throw new IOException("数据包中没有找到 Music.xml");
            settings.DataRoot = root.Replace('\\', '/');
            settings.OptionRoot = opt ?? "";
            return $"SDEZ {Number("major")}.{Number("minor")}.{Number("release")}  ·  {string.Join(" / ", packs.Select(Path.GetFileName))}\n曲目 XML {songs:N0}    音频 {audio:N0}    视频 {video:N0}";
        }
#endif
        internal static async Task<string> Inspect(LauncherSettings settings)
        {
#if UNITY_STANDALONE || UNITY_EDITOR
            if (settings.Mode == SourceMode.LocalDirectory)
                return await Task.Run(() => InspectLocal(settings));
#endif
            var config = new ContentProviderConfig(settings.ContentServerUrl.Trim(), apiToken: settings.ApiToken);
            var url = config.BaseUrl;
            var timer = Stopwatch.StartNew();
            async Task<string> Get(string path)
            {
                using var request = UnityWebRequest.Get(url + path);
                config.Configure(request);
                request.timeout = 15;
                await request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                    throw new IOException(path + "  " + request.error);
                return request.downloadHandler.text;
            }
            var health = JObject.Parse(await Get("/v1/health"));
            long latency = timer.ElapsedMilliseconds;
            if ((bool?)health["ok"] != true || (string)health["apiVersion"] != "1.0")
                throw new IOException("资源服务尚未就绪");
            var manifest = ContentManifest.Parse(await Get("/v1/manifest.json"));
            if (!(manifest.Document["charts"] is JObject charts) || charts.Count == 0 ||
                string.IsNullOrEmpty(manifest.Version) || manifest.TablesArchive == null ||
                manifest.Document["archives"]?["slide-table.zip"] == null)
                throw new IOException("资源清单缺少曲谱或数据归档");
            settings.ContentServerUrl = url;
            if (manifest.Adapter != (string)health["adapter"] || manifest.ApiVersion != (string)health["apiVersion"] ||
                !JToken.DeepEquals(manifest.Capabilities, health["capabilities"]) || manifest.Capabilities == null)
                throw new IOException("服务状态与资源清单不一致");
            return $"已连接 {manifest.Adapter} · API v{manifest.ApiVersion} · SDEZ {manifest.Version}\n曲目 {manifest.SongCount:N0} · {latency} ms\n{string.Join(" · ", manifest.Capabilities.Values<string>())}";
        }
    }
}
