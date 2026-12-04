using System;
using Maimai.CrossPlatform.Audio;
using UnityEngine;

namespace Maimai.CrossPlatform.Video
{
    public sealed class NullClockMovieBackend : IMovieBackend
    {
        private sealed class Slot
        {
            public MovieSlotState State;
            public PlaybackClock Clock;
            public bool HasSource;
            public bool Loop;
        }

        private readonly Func<double> clock;
        private readonly Func<Material> createMaterial;
        private readonly long durationMs;
        private readonly double fps;
        private Slot[] slots = Array.Empty<Slot>();
        private Material blackMaterial;

        public NullClockMovieBackend() : this(() => AudioSettings.dspTime, createMaterial: CreateBlackMaterial) { }

        // A clock-only instance is usable outside Unity. Any material returned by the factory is owned here.
        public NullClockMovieBackend(Func<double> clock, long durationMs = 5000, double framesPerSecond = 30,
            Func<Material> createMaterial = null)
        {
            this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
            if (durationMs <= 0) throw new ArgumentOutOfRangeException(nameof(durationMs));
            if (!(framesPerSecond > 0) || double.IsInfinity(framesPerSecond))
                throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
            this.durationMs = durationMs;
            fps = framesPerSecond;
            this.createMaterial = createMaterial;
        }

        public void CreateMoviePlayer(int maxNum)
        {
            slots = new Slot[maxNum];
            for (int i = 0; i < slots.Length; i++) slots[i] = new Slot();
        }

        public void Dispose()
        {
            slots = Array.Empty<Slot>();
            if (!ReferenceEquals(blackMaterial, null))
            {
                UnityEngine.Object.Destroy(blackMaterial);
                blackMaterial = null;
            }
        }

        private Slot Find(int slot) => (uint)slot < (uint)slots.Length ? slots[slot] : null;

        private bool Prepare(int index, string path)
        {
            var slot = Find(index);
            if (slot == null || string.IsNullOrEmpty(path)) return false;
            slot.HasSource = true;
            slot.Clock = default;
            slot.State = MovieSlotState.ReadyForRendering;
            return true;
        }

        public void SetMusicMovie(int slot, string path) => Prepare(slot, path);
        public void SetMovieFile(int slot, string path) => Prepare(slot, path);
        public void SetSpecialMovieFile(int slot, string path) => Prepare(slot, path);
        public bool SetCommercialMovieFile(int slot, string path) => Prepare(slot, path);

        private double Position(Slot slot, double now)
        {
            double position = slot.Clock.Position(now);
            if (slot.State != MovieSlotState.Playing || position < durationMs) return position;
            if (slot.Loop) return position % durationMs;
            slot.State = MovieSlotState.PlayEnd;
            slot.Clock.Set(now, durationMs, false);
            return durationMs;
        }

        public MovieSlotState GetState(int index)
        {
            var slot = Find(index);
            if (slot == null) return MovieSlotState.Stop;
            if (slot.State == MovieSlotState.Playing) Position(slot, clock());
            return slot.State;
        }

        public bool IsMoviePrepare(int slot) => GetState(slot) == MovieSlotState.ReadyForRendering;
        public bool IsMoviePlaying(int slot)
        {
            var state = GetState(slot);
            return state == MovieSlotState.Playing || state == MovieSlotState.Paused;
        }
        public bool IsEnd(int slot) => GetState(slot) == MovieSlotState.PlayEnd;

        public void Play(int index, int frame = 2)
        {
            var slot = Find(index);
            if (slot == null || !slot.HasSource) return;
            slot.Clock.Set(clock(), Math.Max(0, frame) * 1000d / fps, true);
            slot.State = MovieSlotState.Playing;
        }

        public void Pause(int index, bool pauseFlag)
        {
            var slot = Find(index);
            if (slot == null) return;
            double now = clock();
            double position = Position(slot, now);
            if (slot.State != MovieSlotState.Playing && slot.State != MovieSlotState.Paused) return;
            slot.Clock.Set(now, position, !pauseFlag);
            slot.State = pauseFlag ? MovieSlotState.Paused : MovieSlotState.Playing;
        }

        public void Stop(int index)
        {
            var slot = Find(index);
            if (slot == null) return;
            slot.Clock = default;
            slot.State = MovieSlotState.Stop;
        }

        public void SetSeekFrame(int index, double msec)
        {
            var slot = Find(index);
            if (slot == null || !slot.HasSource) return;
            double position = Math.Max(0, Math.Min(msec, durationMs));
            long frame = FrameAt(position);
            slot.Clock.Set(clock(), frame * 1000d / fps, false);
            slot.State = MovieSlotState.Paused;
        }

        private long FrameAt(double positionMs)
        {
            long lastFrame = (long)Math.Ceiling(durationMs * fps / 1000d) - 1;
            long frame = (long)(positionMs * fps / 1000d);
            // Use the same frame-start conversion as Play/Seek on a fractional frame boundary.
            if ((frame + 1) * 1000d / fps <= positionMs) frame++;
            return Math.Min(frame, lastFrame);
        }

        public ulong GetTime(int index)
        {
            var slot = Find(index);
            return slot == null ? 0UL : (ulong)Position(slot, clock());
        }

        public long GetFrame(int index)
        {
            var slot = Find(index);
            return slot == null ? 0L : FrameAt(Position(slot, clock()));
        }

        public uint GetMovieWidth(int slot) => Find(slot) == null ? 0u : 1080u;
        public uint GetMovieHeight(int slot) => Find(slot) == null ? 0u : 1080u;

        public void SetLoop(int index, bool loop)
        {
            var slot = Find(index);
            if (slot == null || slot.Loop == loop) return;
            double now = clock();
            double position = Position(slot, now);
            slot.Clock.Set(now, position, slot.State == MovieSlotState.Playing);
            slot.Loop = loop;
        }

        private static Material CreateBlackMaterial()
        {
#if UNITY_5_3_OR_NEWER
            // Reuse the engine's default UI material; no runtime shader-name lookup or custom shader asset.
            return new Material(Canvas.GetDefaultCanvasMaterial()) { color = Color.black };
#else
            return null;
#endif
        }

        public Material GetMaterial(int slot)
        {
            if (Find(slot) == null) return null;
            return blackMaterial ?? (blackMaterial = createMaterial?.Invoke());
        }
    }
}
