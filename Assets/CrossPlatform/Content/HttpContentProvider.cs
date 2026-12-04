using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Maimai.CrossPlatform.Content
{
    public class HttpContentProvider : IContentProvider
    {
        protected readonly ContentProviderConfig Config;
        private readonly Dictionary<string, object> pending = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<UnityWebRequest> requests = new HashSet<UnityWebRequest>();
        private readonly Dictionary<string, UnityWebRequest> audioRequests = new Dictionary<string, UnityWebRequest>(StringComparer.OrdinalIgnoreCase);
        private readonly ContentCache<AudioClip> clips = new ContentCache<AudioClip>(ContentCacheBudget.AudioMb);
        private readonly ContentCache<Texture2D> textures = new ContentCache<Texture2D>(ContentCacheBudget.TextureMb);
        private readonly ContentCache<byte[]> bytes = new ContentCache<byte[]>(16);
        private readonly Dictionary<string, byte[]> tables = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
#if UNITY_WEBGL && !UNITY_EDITOR
        internal IReadOnlyDictionary<string, byte[]> TableFiles => tables;
        internal bool HasTable(string path) => tables.ContainsKey(path);
        internal long ReleaseTable(string path)
        {
            long length = tables[path].LongLength;
            tables[path] = null;
            return length;
        }
        internal ContentResult<bool> RestoreTablesIfNeeded() => tables.ContainsValue(null)
            ? Fetch("restore-tables", async () => { await ReadArchive(Manifest.TablesArchive ?? "tables-xml.zip"); return true; })
            : ContentResult<bool>.Completed(true);

        internal void ReleaseSongPreviews(Predicate<AudioClip> inUse)
        {
            clips.RemoveWhere((key, clip) =>
            {
                if (!key.StartsWith("music", StringComparison.Ordinal) || !key.EndsWith("/1", StringComparison.Ordinal) || inUse(clip)) return false;
                UnityEngine.Object.Destroy(clip);
                return true;
            });
            Resources.UnloadUnusedAssets();
        }
#endif
        protected AudioCueIndex cues = new AudioCueIndex();
        protected string Revision { get; set; }
        private string Versioned(string url) => string.IsNullOrEmpty(Revision) ? url
            : url + (url.Contains("?") ? "&v=" : "?v=") + Uri.EscapeDataString(Revision);
        protected bool disposed;
        public ContentManifest Manifest { get; private set; }
        public virtual ContentBackendMode Mode => ContentBackendMode.HttpAssetService;
        public bool IsInitialized { get; private set; }
        public float InitProgress { get; protected set; }
        public string InitializationError { get; private set; }
        private string Api => Config.BaseUrl + "/v1/";
        public HttpContentProvider(ContentProviderConfig config)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
#if UNITY_WEBGL && !UNITY_EDITOR
            clips.Evicted += QueueUnusedAssetCleanup;
            textures.Evicted += QueueUnusedAssetCleanup;
#endif
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        private bool cleanupQueued;
        private void QueueUnusedAssetCleanup()
        {
            if (disposed || cleanupQueued) return;
            cleanupQueued = true;
            CoroutineHandler.StartStaticCoroutine(CleanupAfterEvictions());
        }
        private IEnumerator CleanupAfterEvictions()
        {
            // Batch a burst of jacket/clip loads and keep the sweep off the gameplay clock.
            yield return new WaitForSecondsRealtime(2);
            while (!disposed && Manager.GameManager.IsInGame) yield return null;
            cleanupQueued = false;
            if (!disposed) yield return Resources.UnloadUnusedAssets();
        }
#endif

        public IEnumerator InitializeAsync()
        {
            if (IsInitialized) yield break;
            var result = Fetch("init", async () => { await Initialize(); return true; });
            yield return result;
            InitializationError = result.Error;
            IsInitialized = result.IsSuccess;
            InitProgress = 1f;
        }
        protected virtual async Task Initialize()
        {
            await LoadManifest();
            InitProgress = .1f;
            await LoadCueIndex();
            InitProgress = .25f;
            foreach (string pack in new[] { Manifest.TablesArchive ?? "tables-xml.zip", "slide-table.zip" })
            {
                await ReadArchive(pack);
                InitProgress += .35f;
            }
        }
        private async Task ReadArchive(string pack)
        {
            using var stream = new MemoryStream(await ReadBytes(Versioned(Api + "packs/" + pack)), false);
            if (pack == "tables-xml.pack") await ReadTablePack(stream);
            else await ReadZip(stream);
        }
        private async Task ReadTablePack(MemoryStream stream)
        {
            using var reader = new BinaryReader(stream);
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "SMPK") throw new InvalidDataException("Invalid table pack header");
            uint count = reader.ReadUInt32();
            for (uint i = 0; i < count; i++)
            {
                string path = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16()));
                uint length = reader.ReadUInt32();
                if (length > stream.Length - stream.Position) throw new EndOfStreamException("Truncated table: " + path);
                tables[Logical(path)] = reader.ReadBytes((int)length);
                if ((i + 1) % 128 == 0) { await Task.Yield(); CheckActive(); }
            }
        }
        private async Task ReadZip(MemoryStream stream)
        {
            using var zip = new ZipArchive(stream);
            int count = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0) continue;
                using var input = entry.Open();
                using var output = new MemoryStream();
                input.CopyTo(output);
                tables[Logical(entry.FullName)] = output.ToArray();
                if (++count % 64 == 0) { await Task.Yield(); CheckActive(); }
            }
        }
        // External catalog queries use the same credentials and request lifetime as gameplay assets.
        public async Task<JObject> ListSongsAsync(string query = "", string genre = "", int limit = 50, int offset = 0)
        {
            string url = Api + "songs?q=" + Uri.EscapeDataString(query ?? "") + "&genre=" + Uri.EscapeDataString(genre ?? "")
                + $"&limit={limit}&offset={offset}";
            return JObject.Parse(Text(await ReadBytes(url, false)));
        }
        public async Task<JObject> GetSongAsync(int musicId) =>
            JObject.Parse(Text(await ReadBytes(Api + $"songs/{musicId:D6}", false)));
        protected async Task LoadManifest()
        {
            var manifest = await ReadBytes(Api + "manifest.json", false);
            Manifest = ContentManifest.Parse(Text(manifest));
            Revision = Manifest.Revision;
        }
        protected string CueIndexUrl => Versioned(Api + "packs/audio-cue-index.json");
        protected async Task LoadCueIndex(string url = null) => cues = AudioCueIndex.Parse(Text(await ReadBytes(url ?? CueIndexUrl, Revision != null)));
        protected static string Text(byte[] data)
        {
            using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, true);
            return reader.ReadToEnd();
        }
        protected static string Logical(string path) => path.Replace('\\', '/').Trim('/');
        protected static IReadOnlyList<string> ListFiles(IEnumerable<string> keys, string dir, string pattern)
        {
            string prefix = Logical(dir);
            if (prefix.Length > 0) prefix += "/";
            var match = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && match.IsMatch(Path.GetFileName(k)))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        public virtual IReadOnlyList<string> EnumerateLogicalFiles(string logicalSubDir, string fileNamePattern)
        {
            IEnumerable<string> keys = tables.Keys;
            if (Manifest != null && (fileNamePattern.Contains("*") || fileNamePattern.EndsWith(".ma2", StringComparison.OrdinalIgnoreCase)))
            {
                var charts = Manifest.Entries("charts").Where(e => e.LogicalPath.Length >= 6)
                    .Select(e => $"music/music{e.LogicalPath.Substring(0, 6)}/{e.LogicalPath.ToUpperInvariant()}.ma2");
                keys = keys.Concat(charts);
            }
            return ListFiles(keys, logicalSubDir, fileNamePattern);
        }
        public virtual bool TryReadTextImmediate(string path, out string text)
        {
            if ((tables.TryGetValue(Logical(path), out var data) && data != null) || bytes.TryGet(Logical(path).ToLowerInvariant(), out data)) { text = Text(data); return true; }
            text = null;
            return false;
        }
        private static readonly Regex Chart = new Regex(@"^(\d{6})_(\d{2}(?:_[LR])?)\.ma2$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        protected virtual string BytesUrl(string path)
        {
            var match = Chart.Match(Path.GetFileName(Logical(path)));
            if (!match.Success) throw new FileNotFoundException("Unknown logical resource", path);
            return Versioned(Api + "chart/" + match.Groups[1].Value + "/" + match.Groups[2].Value.ToUpperInvariant() + ".ma2");
        }
        private async Task<byte[]> LogicalBytes(string path)
        {
            string key = Logical(path).ToLowerInvariant();
#if UNITY_WEBGL && !UNITY_EDITOR
            if (tables.TryGetValue(key, out var prior) && prior == null)
            {
                var restore = RestoreTablesIfNeeded();
                await restore.Completion;
                restore.RequireValue();
            }
#endif
            if (tables.TryGetValue(key, out var data) || bytes.TryGet(key, out data)) return data;
            data = await ReadBytes(BytesUrl(key));
            return bytes.Add(key, data, data.LongLength);
        }
        public ContentResult<byte[]> LoadBytesAsync(string path) => Fetch("bytes:" + Logical(path), () => LogicalBytes(path));
        public ContentResult<string> LoadTextAsync(string path) => Fetch("text:" + path, async () =>
        {
            var result = LoadBytesAsync(path);
            await result.Completion;
            return Text(result.RequireValue());
        });

        protected static string Segment(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || name.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new ArgumentException("Invalid content key: " + name);
            return Uri.EscapeDataString(name);
        }
        protected static string AudioFormat(string format)
        {
#if UNITY_IOS
            const string preferred = "wav";
#elif UNITY_WEBGL
            const string preferred = "mp3";
#else
            const string preferred = "ogg";
#endif
            string ext = (format ?? preferred).TrimStart('.').ToLowerInvariant();
            if (ext != "ogg" && ext != "mp3" && ext != "wav" && ext != "m4a") throw new ArgumentException("Unsupported audio format " + ext);
            return ext;
        }
        protected static string MovieFormat(string format)
        {
            string ext = (format ?? "mp4").TrimStart('.').ToLowerInvariant();
            if (ext != "mp4" && ext != "webm") throw new ArgumentException("Unsupported movie format " + ext);
            return ext;
        }
        public virtual string GetAudioUrl(string bank, int cueId, string format = null) => Versioned(Api + $"audio/{Segment(bank)}/{cueId}.{AudioFormat(format)}");
        public virtual string GetMovieUrl(string movieKey, string format = null) => Versioned(Api + $"movie/{Segment(movieKey)}.{MovieFormat(format)}");
        public virtual ContentResult<VideoSourceDescriptor> ResolveVideoAsync(string key)
        {
            if (Manifest?.Capabilities is JArray capabilities && !capabilities.Values<string>().Contains("movie") &&
                Manifest.Document["movies"]?.HasValues != true)
                return ContentResult<VideoSourceDescriptor>.Completed(new VideoSourceDescriptor(null, false, true));
            return Fetch("movie:" + key, async () =>
            {
                string url = GetMovieUrl(key);
                if (Config.ApiToken.Length > 0 && url.StartsWith(Api, StringComparison.Ordinal))
                {
                    var json = Text(await ReadBytes(url + (url.Contains("?") ? "&" : "?") + "ticket=1", false));
                    url = new Uri(new Uri(url), (string)JObject.Parse(json)["url"]).AbsoluteUri;
                }
                return new VideoSourceDescriptor(url, false, string.Equals(key, "dummy", StringComparison.OrdinalIgnoreCase));
            });
        }
        public bool TryGetAudioCueInfo(string bank, int id, out AudioCueInfo info) => cues.TryGet(bank, id, out info);
        public bool TryGetCachedAudioClip(string bank, int cueId, out AudioClip clip) => clips.TryGet(bank.ToLowerInvariant() + "/" + cueId, out clip) && clip;
        public virtual void CancelAudioClip(string bank, int cueId)
        {
            string key = $"audio:{bank}/{cueId}";
            if (!pending.Remove(key, out var result)) return;
            ((ContentResult<AudioClip>)result).Cancel();
            if (audioRequests.Remove(key, out var request) && !request.isDone) request.Abort();
        }
        public ContentResult<AudioClip> LoadAudioClipAsync(string bank, int cueId) => Fetch($"audio:{bank}/{cueId}", async () =>
        {
            string key = bank.ToLowerInvariant() + "/" + cueId;
            if (clips.TryGet(key, out var clip) && clip) return clip;
            clip = await DecodeAudioClip(bank, cueId);
            long bytes = Math.Max(4096L, (long)Math.Max(1, clip.samples) * Math.Max(1, clip.channels) * sizeof(float));
            return clips.Add(key, clip, bytes);
        });
        protected virtual async Task<AudioClip> DecodeAudioClip(string bank, int cueId)
        {
            string url = GetAudioUrl(bank, cueId);
            var type = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant() switch
            { ".ogg" => AudioType.OGGVORBIS, ".wav" => AudioType.WAV, ".mp3" => AudioType.MPEG, _ => AudioType.ACC };
            using var request = UnityWebRequestMultimedia.GetAudioClip(await CachedUrl(url), type);
            string key = $"audio:{bank}/{cueId}";
            var result = (ContentResult<AudioClip>)pending[key];
            audioRequests[key] = request;
            try { await Send(request); }
            finally
            {
                if (audioRequests.TryGetValue(key, out var active) && active == request) audioRequests.Remove(key);
            }
            if (result.IsCanceled) throw new OperationCanceledException();
            var clip = DownloadHandlerAudioClip.GetContent(request);
            if (!clip) throw new InvalidDataException("Could not decode " + url);
#if UNITY_WEBGL && !UNITY_EDITOR
            double waitUntil = Time.realtimeSinceStartupAsDouble + 5d;
            while (clip && (clip.loadState == AudioDataLoadState.Loading || (clip.loadState == AudioDataLoadState.Loaded && clip.samples <= 0)) &&
                   Time.realtimeSinceStartupAsDouble < waitUntil)
            {
                await Task.Yield();
                CheckActive();
                if (result.IsCanceled) { UnityEngine.Object.Destroy(clip); throw new OperationCanceledException(); }
            }
            if (!clip || clip.loadState == AudioDataLoadState.Failed)
                throw new InvalidDataException("Audio decode failed for " + url);
#endif
            return clip;
        }
        protected virtual string ImageUrl(string path)
        {
            string stem = Path.ChangeExtension(Logical(path), null).ToLowerInvariant();
            return Versioned(Api + "image/" + string.Join("/", stem.Split('/').Select(Segment)) + "?fmt=png");
        }
        public bool TryGetCachedTexture(string path, out Texture2D texture) => textures.TryGet(Logical(path).ToLowerInvariant(), out texture) && texture;
#if UNITY_WEBGL && !UNITY_EDITOR
        private int imagesInFlight;
#else
        private readonly System.Threading.SemaphoreSlim imageSlots = new System.Threading.SemaphoreSlim(4);
#endif
        private readonly Dictionary<string, Texture2D> loadingTextures = new Dictionary<string, Texture2D>();
        public Texture2D RequestTexture(string path)
        {
            string key = Logical(path).ToLowerInvariant();
            if (TryGetCachedTexture(key, out var ready)) return ready;
            if (loadingTextures.TryGetValue(key, out var pendingTexture)) return pendingTexture;
            var result = LoadTextureAsync(key);
            return result.IsDone ? result.Value ?? Texture2D.grayTexture : loadingTextures[key];
        }
        public ContentResult<Texture2D> LoadTextureAsync(string path) => Fetch("texture:" + Logical(path).ToLowerInvariant(), async () =>
        {
            string key = Logical(path).ToLowerInvariant();
            if (TryGetCachedTexture(key, out var texture)) return texture;
            var image = Manifest?.Document["images"]?[Path.ChangeExtension(key, null)] as JObject;
            int width = (int?)image?["w"] ?? (int?)image?["width"] ?? 2;
            int height = (int?)image?["h"] ?? (int?)image?["height"] ?? 2;
            texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { name = key, wrapMode = TextureWrapMode.Clamp };
            texture.Apply();
            loadingTextures[key] = texture;
#if UNITY_WEBGL && !UNITY_EDITOR
            // SemaphoreSlim dispatches queued waiters to the thread pool. The Web player has one thread.
            while (imagesInFlight >= 4) await Awaitable.NextFrameAsync();
            imagesInFlight++;
#else
            await imageSlots.WaitAsync();
#endif
            try
            {
                if (!texture.LoadImage(await ReadBytes(ImageUrl(path)), true)) throw new InvalidDataException("Invalid image " + key);
                return textures.Add(key, texture, (long)texture.width * texture.height * 4);
            }
            finally
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                imagesInFlight--;
#else
                imageSlots.Release();
#endif
                loadingTextures.Remove(key);
            }
        });
        public ContentResult<Sprite> LoadSpriteAsync(string path) => Fetch("sprite:" + path, async () =>
        {
            var result = LoadTextureAsync(path);
            await result.Completion;
            var texture = result.RequireValue();
            return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f));
        });
        public ContentResult<GameObject> LoadPrefabAsync(string path) => Fetch("prefab:" + path, async () =>
        {
            string stem = Path.ChangeExtension(Logical(path), null).ToLowerInvariant();
            string url = Api + "prefab/" + Application.platform.ToString().ToLowerInvariant() + "/" + string.Join("/", stem.Split('/').Select(Segment)) + ".ab";
            using var request = UnityWebRequestAssetBundle.GetAssetBundle(await CachedUrl(Versioned(url)));
            await Send(request);
            var bundle = DownloadHandlerAssetBundle.GetContent(request);
            if (!bundle) throw new InvalidDataException("Invalid prefab bundle " + path);
            try
            {
                var load = bundle.LoadAssetAsync<GameObject>(Path.GetFileName(stem));
                await load;
                return load.asset as GameObject ?? throw new InvalidDataException("Missing prefab " + stem);
            }
            finally { bundle.Unload(false); }
        });

        protected void CheckActive() { if (disposed) throw new ObjectDisposedException(GetType().Name); }
        protected ContentResult<T> Fetch<T>(string key, Func<Task<T>> operation)
        {
            if (disposed) return ContentResult<T>.Failed("Provider disposed");
            if (pending.TryGetValue(key, out var other)) return (ContentResult<T>)other;
            var result = new ContentResult<T>();
            pending.Add(key, result);
            _ = Run();
            return result;
            async Task Run()
            {
                try { await result.Finish(operation); }
                finally { if (pending.TryGetValue(key, out var current) && current == result) pending.Remove(key); }
            }
        }
        private async Task Send(UnityWebRequest request)
        {
            CheckActive();
            requests.Add(request);
            try
            {
                Config.Configure(request);
                request.timeout = 60;
                await request.SendWebRequest();
                CheckActive();
                if (request.result != UnityWebRequest.Result.Success) throw new IOException(request.error + " " + new Uri(request.url).GetLeftPart(UriPartial.Path));
            }
            finally { requests.Remove(request); }
        }
        protected async Task<byte[]> ReadBytes(string url, bool cache = true)
        {
            using var request = UnityWebRequest.Get(cache ? await CachedUrl(url) : url);
            await Send(request);
            return request.downloadHandler.data;
        }
#if !UNITY_WEBGL || UNITY_EDITOR
        protected string DiskPath(string url)
        {
            if (Mode == ContentBackendMode.HttpAssetService || Config.CacheDirectory == null || new Uri(url).IsFile) return null;
            return Path.Combine(Config.CacheDirectory, Hash(Encoding.UTF8.GetBytes(url)) + Path.GetExtension(new Uri(url).AbsolutePath));
        }
        protected static string Hash(byte[] value)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(value)).Replace("-", "");
        }
#endif
        private async Task<string> CachedUrl(string url)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            string path = DiskPath(url);
            if (path != null && Revision != null)
            {
                if (!File.Exists(path))
                {
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        Directory.CreateDirectory(Config.CacheDirectory);
                        using var request = new UnityWebRequest(url, "GET", new DownloadHandlerFile(temp) { removeFileOnAbort = true }, null);
                        await Send(request);
                        if (!File.Exists(path)) File.Move(temp, path);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                return new Uri(path).AbsoluteUri;
            }
#else
            await Task.CompletedTask;
#endif
            return url;
        }
        public void ReleaseUnused(int targetTextureCacheBudgetMb = ContentCacheBudget.TextureMb, int targetAudioCacheBudgetMb = ContentCacheBudget.AudioMb)
        {
            textures.SetBudget(targetTextureCacheBudgetMb);
            clips.SetBudget(targetAudioCacheBudgetMb);
            Resources.UnloadUnusedAssets();
        }
        public virtual void Dispose()
        {
            disposed = true;
            foreach (var request in requests.ToArray()) request.Abort();
            Manifest = null;
            cues = new AudioCueIndex();
            IsInitialized = false;
            tables.Clear();
            bytes.SetBudget(0);
            ReleaseUnused(0, 0);
        }
    }
}
