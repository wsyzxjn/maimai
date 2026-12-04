using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Maimai.CrossPlatform.Content
{
    public sealed class ContentProviderConfig
    {
        public const string DefaultServer = "http://127.0.0.1:4178";
        public string BaseUrl { get; }
        public string CacheDirectory { get; }
        public string ApiToken { get; }
        public ContentProviderConfig(string baseUrl, string cacheDirectory = null, string apiToken = null)
        {
            var uri = new Uri(baseUrl, UriKind.Absolute);
            if (uri.Scheme != "http" && uri.Scheme != "https") throw new ArgumentException("Expected an HTTP content server URL.");
            BaseUrl = uri.AbsoluteUri.TrimEnd('/');
            CacheDirectory = cacheDirectory;
            ApiToken = apiToken ?? "";
        }
        internal void Configure(UnityEngine.Networking.UnityWebRequest request)
        {
            if (ApiToken.Length > 0 && request.url.StartsWith(BaseUrl + "/v1/", StringComparison.Ordinal))
                request.SetRequestHeader("Authorization", "Bearer " + ApiToken);
        }
        internal static string TokenOverride()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return null;
#else
            const string prefix = "--api-token=";
            return Environment.GetCommandLineArgs().LastOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length)
                ?? Environment.GetEnvironmentVariable("MAIMAI_API_TOKEN");
#endif
        }
        internal static string ServerOverride()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            const string prefix = "--content-server=";
            string argument = Environment.GetCommandLineArgs().LastOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal));
            return argument?.Substring(prefix.Length) ?? Environment.GetEnvironmentVariable("MAIMAI_CONTENT_SERVER_URL");
#else
            var page = new Uri(Application.absoluteURL);
            foreach (string parameter in page.Query.TrimStart('?').Split('&'))
                if (parameter.StartsWith("contentServer=", StringComparison.Ordinal))
                    return Uri.UnescapeDataString(parameter.Substring("contentServer=".Length));
            return null;
#endif
        }
        internal static string DefaultUrl
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return new Uri(Application.absoluteURL).GetLeftPart(UriPartial.Authority);
#else
                return DefaultServer;
#endif
            }
        }
        internal static string CacheRoot
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return null;
#else
                return Environment.GetEnvironmentVariable("MAIMAI_CONTENT_CACHE") ?? Path.Combine(Application.persistentDataPath, "content-cache");
#endif
            }
        }
        public static ContentProviderConfig FromEnvironment() => new ContentProviderConfig(ServerOverride() ?? DefaultUrl, CacheRoot, TokenOverride());
    }

    public readonly struct ContentManifestEntry
    {
        public readonly string LogicalPath, PackId, ContentHash;
        public readonly long SizeBytes;
        internal ContentManifestEntry(string path, JObject entry)
        {
            LogicalPath = path;
            PackId = (string)entry?["pack"];
            ContentHash = (string)entry?["revision"];
            SizeBytes = (long?)entry?["sizeBytes"] ?? 0;
        }
    }

    public sealed class ContentManifest
    {
        public JObject Document { get; }
        public string Version => (string)Document["version"];
        public string Adapter => (string)Document["adapter"];
        public string ApiVersion => (string)Document["apiVersion"];
        public int SongCount => (int)Document["songCount"];
        public JArray Capabilities => (JArray)Document["capabilities"];
        public string Revision => (string)Document["revision"];
        public string TablesArchive => Document["archives"]?["tables-xml.pack"] != null ? "tables-xml.pack"
            : Document["archives"]?["tables-xml.zip"] != null ? "tables-xml.zip" : null;
        public IEnumerable<ContentManifestEntry> Entries(string category)
        {
            if (Document[category] is JObject entries)
                foreach (var item in entries.Properties())
                    yield return new ContentManifestEntry(item.Name, item.Value as JObject);
        }
        private ContentManifest(JObject value) => Document = value;
        public static ContentManifest Parse(string json) => new ContentManifest(JObject.Parse(json));
    }

    public readonly struct AudioCueInfo
    {
        public readonly int CueId, PreviewStartMs, PreviewEndMs, DurationMs;
        public readonly string CueName;
        internal AudioCueInfo(int id, JObject cue)
        {
            CueId = id;
            CueName = (string)cue["cueName"];
            PreviewStartMs = (int?)cue["previewStartMs"] ?? 0;
            PreviewEndMs = (int?)cue["previewEndMs"] ?? 0;
            DurationMs = (int?)cue["durationMs"] ?? 0;
        }
    }

    public sealed class AudioCueIndex
    {
        private readonly Dictionary<string, Dictionary<int, AudioCueInfo>> banks = new Dictionary<string, Dictionary<int, AudioCueInfo>>(StringComparer.OrdinalIgnoreCase);
        public bool TryGet(string bank, int cueId, out AudioCueInfo info)
        {
            info = default;
            return bank != null && banks.TryGetValue(bank, out var cues) && cues.TryGetValue(cueId, out info);
        }
        public static AudioCueIndex Parse(string json)
        {
            var root = JObject.Parse(json);
            var index = new AudioCueIndex();
            foreach (var bank in root.Properties())
            {
                var cues = new Dictionary<int, AudioCueInfo>();
                foreach (var entry in ((JObject)bank.Value).Properties())
                {
                    int id = int.Parse(entry.Name, CultureInfo.InvariantCulture);
                    cues.Add(id, new AudioCueInfo(id, (JObject)entry.Value));
                }
                index.banks.Add(bank.Name, cues);
            }
            return index;
        }
    }
}
