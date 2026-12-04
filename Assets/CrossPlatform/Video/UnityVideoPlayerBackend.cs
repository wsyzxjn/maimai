using System;
using System.IO;
using Manager;
using Maimai.CrossPlatform.Audio;
using Maimai.CrossPlatform.Content;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace Maimai.CrossPlatform.Video
{
    // MovieBackendRegistry.Create is the per-controller replacement point for a WebGL video texture backend.
    public sealed class UnityVideoPlayerBackend : IMovieBackend
    {
        private sealed class Slot
        {
            internal VideoPlayer Player;
            internal RenderTexture Texture;
            internal Material Material;
            internal MovieSlotState State;
            internal bool Preparing, Black, Loop;
            internal int? QueuedFrame;
            internal double? QueuedSeek;
            internal double Deadline;
            internal double NextSeekAllowed;
        }
        private sealed class SyncDriver : MonoBehaviour
        {
            internal Slot Target;

            private void LateUpdate()
            {
                var s = Target;
                if (s == null || s.Black || s.State != MovieSlotState.Playing || !s.Player || !s.Player.isPlaying)
                    return;
                if (!GameManager.IsInGame)
                {
                    if (s.Player.canSetPlaybackSpeed && Math.Abs(s.Player.playbackSpeed - 1f) > 0.001f)
                        s.Player.playbackSpeed = 1f;
                    return;
                }
                if (!(SoundBackendRegistry.Current is UnityAudioSoundBackend audio) || !audio.TryGetMusicClockMs(out double musicMs) || musicMs < 0d)
                    return;
                double targetSec = musicMs / 1000d;
                if (s.Player.length > 0d && targetSec >= s.Player.length - 0.1d)
                {
                    if (s.Player.canSetPlaybackSpeed && Math.Abs(s.Player.playbackSpeed - 1f) > 0.001f)
                        s.Player.playbackSpeed = 1f;
                    return;
                }
                double driftSec = targetSec - s.Player.time;
                double absDrift = Math.Abs(driftSec);
                double now = Time.realtimeSinceStartupAsDouble;
                if (absDrift > 0.35d && s.Player.canSetTime && now >= s.NextSeekAllowed)
                {
                    s.Player.time = targetSec;
                    s.NextSeekAllowed = now + 1.5d;
                    if (s.Player.canSetPlaybackSpeed)
                        s.Player.playbackSpeed = 1f;
                }
                else if (absDrift > 0.06d && s.Player.canSetPlaybackSpeed)
                {
                    s.Player.playbackSpeed = driftSec > 0d ? 1.03f : 0.97f;
                }
                else if (s.Player.canSetPlaybackSpeed && Math.Abs(s.Player.playbackSpeed - 1f) > 0.001f)
                {
                    s.Player.playbackSpeed = 1f;
                }
            }
        }
        private readonly IContentProvider provider;
        private readonly double timeout;
        private readonly NullClockMovieBackend fallback = new NullClockMovieBackend(() => Time.realtimeSinceStartupAsDouble);
        private Slot[] slots = Array.Empty<Slot>();
        public UnityVideoPlayerBackend(IContentProvider provider = null, double prepareTimeoutSeconds = 30)
        {
            this.provider = provider ?? ContentProviderRegistry.Current ?? throw new InvalidOperationException("Install a content provider first.");
            timeout = Math.Max(0, prepareTimeoutSeconds);
        }
        public void CreateMoviePlayer(int maxNum)
        {
            Dispose();
            fallback.CreateMoviePlayer(maxNum);
            slots = new Slot[maxNum];
            for (int i = 0; i < maxNum; i++) slots[i] = new Slot();
        }
        private Slot Find(int index) => (uint)index < (uint)slots.Length ? slots[index] : null;
        public static string MovieKey(string path) => Path.GetFileNameWithoutExtension(path?.Replace('\\', '/'));
        public void SetMusicMovie(int slot, string path) => Prepare(slot, path, false);
        public void SetMovieFile(int slot, string path) => Prepare(slot, path, false);
        public void SetSpecialMovieFile(int slot, string path) => Prepare(slot, path, true);
        public bool SetCommercialMovieFile(int slot, string path) => Prepare(slot, path, false);
        private bool Prepare(int index, string path, bool audio)
        {
            var s = Find(index);
            if (s == null) return false;
            ReleasePlayer(s);
            string key = MovieKey(path);
            fallback.SetMovieFile(index, string.IsNullOrEmpty(key) ? "dummy" : key);
            fallback.SetLoop(index, s.Loop);
            s.State = MovieSlotState.Stop;
            s.Black = false;
            s.QueuedFrame = null;
            s.QueuedSeek = null;
            s.Preparing = true;
            s.Deadline = Time.realtimeSinceStartupAsDouble + timeout;
            try
            {
                var resolved = provider.ResolveVideoAsync(key);
                if (resolved.IsSuccess && resolved.Value.IsFallbackDummy && resolved.Value.UrlOrPath == null)
                {
                    s.Black = true;
                    s.Preparing = false;
                    return true;
                }
                var host = new GameObject("maimai movie " + index);
                Object.DontDestroyOnLoad(host);
                var player = s.Player = host.AddComponent<VideoPlayer>();
                if (index == 0)
                    host.AddComponent<SyncDriver>().Target = s;
                player.playOnAwake = false;
                player.isLooping = s.Loop;
                player.audioOutputMode = audio ? VideoAudioOutputMode.Direct : VideoAudioOutputMode.None;
                player.skipOnDrop = true;
                if (player.canSetTimeUpdateMode) player.timeUpdateMode = VideoTimeUpdateMode.GameTime;
                player.source = VideoSource.Url;
                player.renderMode = VideoRenderMode.RenderTexture;
                player.prepareCompleted += p => { if (p == s.Player && s.Preparing) Ready(index, s); };
                player.errorReceived += (p, message) => { if (p == s.Player) Black(index, s, message); };
                player.loopPointReached += p => { if (p == s.Player && !s.Loop) s.State = MovieSlotState.PlayEnd; };
                _ = Load();
                async System.Threading.Tasks.Task Load()
                {
                    await resolved.Completion;
                    if (s.Player != player || !player || !s.Preparing) return;
                    try
                    {
                        player.url = resolved.RequireValue().UrlOrPath;
                        player.Prepare();
                    }
                    catch (Exception ex) { Black(index, s, ex.Message); }
                }
            }
            catch (Exception ex) { Black(index, s, ex.Message); }
            return true;
        }
        private void Ready(int index, Slot s)
        {
            try
            {
                var p = s.Player;
                int width = (int)p.width, height = (int)p.height;
                if (width <= 0 || height <= 0) throw new InvalidDataException("Video has no frame dimensions");
                s.Texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
                if (!s.Texture.Create()) throw new InvalidOperationException("Could not allocate video texture");
                p.targetTexture = s.Texture;
                GetMaterial(index).mainTexture = s.Texture;
                s.Preparing = false;
                s.State = MovieSlotState.ReadyForRendering;
                if (MediaTrace.Enabled) UnityEngine.Debug.Log($"Movie ready {p.url.Split('?')[0]} {width}x{height} fps={p.frameRate:F3}");
                ApplyQueued(index, s);
            }
            catch (Exception ex) { Black(index, s, ex.Message); }
        }
        private void Black(int index, Slot s, string reason)
        {
            UnityEngine.Debug.LogWarning("Movie slot " + index + " using black placeholder: " + reason);
            ReleasePlayer(s);
            s.Black = true;
            s.Preparing = false;
            ApplyQueued(index, s);
        }
        private void ApplyQueued(int index, Slot s)
        {
            if (s.QueuedSeek.HasValue) SetSeekFrame(index, s.QueuedSeek.Value);
            else if (s.QueuedFrame.HasValue) Play(index, s.QueuedFrame.Value);
            s.QueuedSeek = null;
            s.QueuedFrame = null;
        }
        private void Poll(int index, Slot s)
        {
            if (!s.Preparing) return;
            if (s.Player && s.Player.isPrepared) Ready(index, s);
            else if (Time.realtimeSinceStartupAsDouble >= s.Deadline) Black(index, s, "prepare timed out");
        }
        public MovieSlotState GetState(int index)
        {
            var s = Find(index);
            if (s == null) return MovieSlotState.Stop;
            Poll(index, s);
            return s.Black ? fallback.GetState(index) : s.State;
        }
        public bool IsMoviePrepare(int index) => GetState(index) == MovieSlotState.ReadyForRendering;
        public bool IsMoviePlaying(int index) { var state = GetState(index); return state == MovieSlotState.Playing || state == MovieSlotState.Paused; }
        public bool IsEnd(int index) => GetState(index) == MovieSlotState.PlayEnd;
        public void Play(int index, int frame = 2)
        {
            var s = Find(index);
            if (s == null) return;
            if (s.Preparing) { s.QueuedFrame = frame; s.QueuedSeek = null; Poll(index, s); return; }
            fallback.Play(index, frame);
            if (!s.Player || s.Black) return;
            if (s.Player.canSetTime) s.Player.frame = Math.Max(0, frame);
            s.Player.Play();
            s.State = MovieSlotState.Playing;
        }
        public void Pause(int index, bool pauseFlag)
        {
            var s = Find(index);
            if (s == null || !IsMoviePlaying(index)) return;
            fallback.Pause(index, pauseFlag);
            if (s.Black) return;
            if (pauseFlag) s.Player.Pause(); else s.Player.Play();
            s.State = pauseFlag ? MovieSlotState.Paused : MovieSlotState.Playing;
        }
        public void SetSeekFrame(int index, double msec)
        {
            var s = Find(index);
            if (s == null) return;
            if (s.Preparing) { s.QueuedSeek = msec; s.QueuedFrame = null; Poll(index, s); return; }
            fallback.SetSeekFrame(index, msec);
            if (s.Black || !s.Player) return;
            s.Player.Pause();
            if (s.Player.canSetTime) s.Player.time = Math.Max(0, Math.Min(s.Player.length, msec / 1000));
            s.State = MovieSlotState.Paused;
        }
        public void Stop(int index)
        {
            var s = Find(index);
            if (s == null) return;
            fallback.Stop(index);
            s.QueuedFrame = null;
            s.QueuedSeek = null;
            if (s.Preparing) ReleasePlayer(s);
            else if (s.Player) { s.Player.Pause(); if (s.Player.canSetTime) s.Player.time = 0; }
            s.Preparing = false;
            s.State = MovieSlotState.Stop;
        }
        public void SetLoop(int index, bool loop)
        {
            var s = Find(index);
            if (s == null) return;
            s.Loop = loop;
            fallback.SetLoop(index, loop);
            if (s.Player) s.Player.isLooping = loop;
        }
        public ulong GetTime(int index) => Find(index)?.Black == true ? fallback.GetTime(index) : (ulong)Math.Max(0, (Find(index)?.Player?.time ?? 0) * 1000);
        public long GetFrame(int index) => Find(index)?.Black == true ? fallback.GetFrame(index) : Math.Max(0, Find(index)?.Player?.frame ?? 0);
        public uint GetMovieWidth(int index) => Find(index)?.Texture is RenderTexture tex ? (uint)tex.width : 1080u;
        public uint GetMovieHeight(int index) => Find(index)?.Texture is RenderTexture tex ? (uint)tex.height : 1080u;
        public Material GetMaterial(int index)
        {
            var s = Find(index);
            if (s == null) return null;
            if (!s.Material)
            {
                var shader = Resources.Load<Shader>("MovieSprite");
                s.Material = shader ? new Material(shader) : new Material(Canvas.GetDefaultCanvasMaterial());
                s.Material.mainTexture = Texture2D.blackTexture;
            }
            return s.Material;
        }
        private static void ReleasePlayer(Slot s)
        {
            if (s.Material) s.Material.mainTexture = Texture2D.blackTexture;
            var player = s.Player;
            s.Player = null;
            if (player) { player.Stop(); player.targetTexture = null; Object.Destroy(player.gameObject); }
            if (s.Texture) { s.Texture.Release(); Object.Destroy(s.Texture); s.Texture = null; }
        }
        public void Dispose()
        {
            foreach (var s in slots) { ReleasePlayer(s); if (s.Material) Object.Destroy(s.Material); }
            slots = Array.Empty<Slot>();
            fallback.Dispose();
        }
    }
}
