#if UNITY_STANDALONE || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maimai.CrossPlatform.Core;
using Maimai.CrossPlatform.Media;
using System.Text;
using System.Diagnostics;
using UnityEngine;

namespace Maimai.CrossPlatform.Content
{
    public sealed class LocalDirectoryContentProvider : HttpContentProvider
    {
        private readonly string dataRoot, optionRoot, mediaRoot;
        private readonly bool useMediaProxy;
        private readonly Dictionary<string, string> files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Task<CriAudioBank>> banks = new Dictionary<string, Task<CriAudioBank>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> media = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public override ContentBackendMode Mode => ContentBackendMode.LocalSdezDirectory;

        // Converted media follows the server layout: audio/{bank}/{cue}.{ext}, movie/{key}.{ext}, image/{path}.png.
        public LocalDirectoryContentProvider(ContentProviderConfig config, string dataRoot = null, string optionRoot = null,
            string mediaRoot = null, bool useMediaProxy = false) : base(config)
        {
            this.dataRoot = dataRoot ?? CrossPlatformPaths.DataRoot;
            this.optionRoot = optionRoot ?? (string.IsNullOrEmpty(CrossPlatformPaths.OptionRoot) ? Path.Combine(this.dataRoot, "opt") : CrossPlatformPaths.OptionRoot);
            this.mediaRoot = mediaRoot ?? config.CacheDirectory;
            this.useMediaProxy = useMediaProxy;
        }
        private static IEnumerable<string> Packs(string root, string pattern) => Directory.Exists(root)
            ? Directory.EnumerateDirectories(root, pattern).Where(p => Path.GetFileName(p).Skip(1).All(char.IsDigit)).OrderBy(p => p, StringComparer.Ordinal)
            : Enumerable.Empty<string>();
        internal static IEnumerable<string> OrderedPacks(string dataRoot, string optionRoot)
        {
            var options = Packs(dataRoot, "N???").Concat(Packs(optionRoot, "N???")).Distinct()
                .OrderBy(Path.GetFileName, StringComparer.Ordinal);
            return Packs(dataRoot, "A???").Concat(options);
        }
        protected override async Task Initialize()
        {
            if (!Directory.Exists(dataRoot)) throw new DirectoryNotFoundException(dataRoot);
            foreach (var file in Directory.EnumerateFiles(dataRoot, "*.xml")) files[Path.GetFileName(file)] = file;
            if (Directory.Exists(Path.Combine(dataRoot, "Table")))
                foreach (var file in Directory.EnumerateFiles(Path.Combine(dataRoot, "Table"), "*", SearchOption.AllDirectories))
                    files[Logical(Path.GetRelativePath(dataRoot, file))] = file;
            int count = 0;
            foreach (string pack in OrderedPacks(dataRoot, optionRoot))
            {
                foreach (string path in Directory.EnumerateFiles(pack, "*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(path);
                    if (ext.Equals(".xml", StringComparison.OrdinalIgnoreCase) || ext.Equals(".ma2", StringComparison.OrdinalIgnoreCase))
                        files[Logical(Path.GetRelativePath(pack, path))] = path;
                    else if (ext.Equals(".awb", StringComparison.OrdinalIgnoreCase) || ext.Equals(".acb", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dat", StringComparison.OrdinalIgnoreCase))
                    {
                        string relative = Logical(Path.GetRelativePath(pack, path));
                        if (relative.StartsWith("SoundData/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("MovieData/", StringComparison.OrdinalIgnoreCase))
                            media[Path.GetFileName(relative)] = path;
                    }
                    if (++count % 256 == 0) { await Task.Yield(); CheckActive(); }
                }
            }
            InitProgress = .9f;
            if (!useMediaProxy) return;
            string index = LocalMedia("packs/audio-cue-index.json");
            string revisionFile = DiskPath(Config.BaseUrl + "/v1/revision.txt");
            if (File.Exists(revisionFile)) Revision = File.ReadAllText(revisionFile);
            if (useMediaProxy)
            {
                try
                {
                    await LoadManifest();
                    if (revisionFile != null)
                    {
                        Directory.CreateDirectory(Config.CacheDirectory);
                        File.WriteAllText(revisionFile, Revision);
                    }
                    await LoadCueIndex(index);
                    return;
                }
                catch (Exception e) when (!disposed) { UnityEngine.Debug.LogWarning("Media proxy unavailable: " + e.Message); }
            }
            string cachedIndex = DiskPath(CueIndexUrl);
            if (index == null && File.Exists(cachedIndex)) index = new Uri(cachedIndex).AbsoluteUri;
            if (index != null) await LoadCueIndex(index);
        }
        public override IReadOnlyList<string> EnumerateLogicalFiles(string dir, string pattern) => ListFiles(files.Keys, dir, pattern);
        public override bool TryReadTextImmediate(string path, out string text)
        {
            text = null;
            if (!files.TryGetValue(Logical(path), out string file) || !File.Exists(file)) return false;
            text = File.ReadAllText(file);
            return true;
        }
        protected override string BytesUrl(string path) => files.TryGetValue(Logical(path), out string file)
            ? new Uri(Path.GetFullPath(file)).AbsoluteUri : throw new FileNotFoundException("Unknown local resource", path);
        private string LocalMedia(string relative)
        {
            if (mediaRoot == null) return null;
            string path = Path.Combine(mediaRoot, relative);
            return File.Exists(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : null;
        }
        private string ResolveMedia(string stem, string preferred, string[] alternatives, Func<string> proxy)
        {
            foreach (var ext in new[] { preferred }.Concat(alternatives))
            {
                string found = LocalMedia(stem + "." + ext);
                if (found != null) return found;
            }
            string url = proxy();
            string cached = DiskPath(url);
            if (File.Exists(cached)) return new Uri(cached).AbsoluteUri;
            if (useMediaProxy) return url;
            throw new FileNotFoundException("No local converted media", stem);
        }
        public override void CancelAudioClip(string bank, int cueId) { }
        protected override async Task<AudioClip> DecodeAudioClip(string bank, int cueId)
        {
            Segment(bank);
            if (Manifest != null || !media.TryGetValue(bank + ".acb", out var acb)) return await base.DecodeAudioClip(bank, cueId);
            if (!banks.TryGetValue(bank, out var loading))
            {
                media.TryGetValue(bank + ".awb", out var awb);
                banks[bank] = loading = Task.Run(() => new CriAudioBank(acb, awb));
            }
            var sheet = await loading;
            var timer = Stopwatch.StartNew();
            var pcm = await Task.Run(() => CriAudioBank.ReadSamples(sheet.Get(cueId)));
            CheckActive();
            var clip = AudioClip.Create(bank + "/" + cueId, pcm.Samples.Length / pcm.Channels, pcm.Channels, pcm.Rate, false);
            if (!clip.SetData(pcm.Samples, 0))
            {
                UnityEngine.Object.Destroy(clip);
                throw new InvalidDataException("Could not set audio samples for " + bank);
            }
            if (MediaTrace.Enabled) UnityEngine.Debug.Log($"Local PCM {clip.name} frames={clip.samples} rate={clip.frequency} loadMs={timer.ElapsedMilliseconds}");
            return clip;
        }
        public override ContentResult<VideoSourceDescriptor> ResolveVideoAsync(string key)
        {
            if (Manifest != null || !media.TryGetValue(key + ".dat", out var source)) return base.ResolveVideoAsync(key);
            return Fetch("video:" + key, async () =>
            {
                var file = new FileInfo(source);
                string identity = $"{file.FullName}\n{file.Length}\n{file.LastWriteTimeUtc.Ticks}";
                string folder = Path.Combine(Config.CacheDirectory, "vp09");
                string target = Path.Combine(folder, Hash(Encoding.UTF8.GetBytes(identity)) + ".mp4");
                bool hit = File.Exists(target);
                var timer = Stopwatch.StartNew();
                if (!hit) await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        CriMovie.Remux(source, temp);
                        File.Move(temp, target);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                });
                CheckActive();
                CriMovie.EnableDecoder();
                if (MediaTrace.Enabled) UnityEngine.Debug.Log($"Local movie {key} cached={hit} resolveMs={timer.ElapsedMilliseconds}");
                return new VideoSourceDescriptor(new Uri(target).AbsoluteUri, false, key.Equals("dummy", StringComparison.OrdinalIgnoreCase));
            });
        }
        public override string GetAudioUrl(string bank, int cueId, string format = null)
        {
            Segment(bank);
            return ResolveMedia($"audio/{bank}/{cueId}", AudioFormat(format), format == null ? new[] { "wav", "mp3", "m4a" } : Array.Empty<string>(),
                () => base.GetAudioUrl(bank, cueId, format));
        }
        public override string GetMovieUrl(string key, string format = null)
        {
            Segment(key);
            return ResolveMedia("movie/" + key, MovieFormat(format), format == null ? new[] { "webm" } : Array.Empty<string>(), () => base.GetMovieUrl(key, format));
        }
        protected override string ImageUrl(string path)
        {
            string normalized = Path.ChangeExtension(Logical(path), ".png").ToLowerInvariant();
            foreach (string segment in normalized.Split('/')) Segment(segment);
            return LocalMedia("image/" + normalized) ?? (useMediaProxy ? base.ImageUrl(path) : throw new FileNotFoundException("Missing local image", path));
        }
        public override void Dispose() { files.Clear(); media.Clear(); banks.Clear(); base.Dispose(); }
    }
}
#endif
