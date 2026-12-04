using System;
using System.Collections.Generic;
using UnityEngine;

namespace Maimai.CrossPlatform.Audio
{
    public sealed class DspClockSilentSoundBackend : ISoundBackend
    {
        private const int MusicPlayerId = 2;
        private const long DefaultMusicDurationMs = 180000;
        // Voice and effect completion also gates menus. Use a short silent placeholder there.
        private const long DefaultEffectDurationMs = 1000;

        private sealed class Channel
        {
            public SoundChannelStatus Status;
            public PlaybackClock Clock;
            public int SheetId;
            public int CueIndex;
            public long DurationMs;
        }

        private readonly Func<double> clock;
        private readonly Dictionary<int, Dictionary<int, long>> sheets = new Dictionary<int, Dictionary<int, long>>();
        private Channel[] channels = Array.Empty<Channel>();
        private bool analyzerReady;
        private bool analyzerAttached;
        public float MasterVolume { get; private set; } = 1f;

        public DspClockSilentSoundBackend(Func<double> clock = null)
        {
            this.clock = clock ?? (() => AudioSettings.dspTime);
        }

        public void Initialize(SoundInitOptions options)
        {
            Terminate();
            channels = new Channel[options.PlayerCount];
            for (int i = 0; i < channels.Length; i++) channels[i] = new Channel();
        }

        public void Terminate()
        {
            channels = Array.Empty<Channel>();
            sheets.Clear();
            DisposeAnalyzer();
            ResetMasterVolume();
        }

        private Channel Find(int id) => (uint)id < (uint)channels.Length ? channels[id] : null;

        public bool LoadCueSheet(int id, string filePath)
        {
            UnloadCueSheet(id);
            sheets.Add(id, new Dictionary<int, long>());
            return true;
        }

        public void UnloadCueSheet(int id)
        {
            if (!sheets.Remove(id)) return;
            foreach (var channel in channels)
                if (channel.SheetId == id) channel.Status = SoundChannelStatus.Stop;
        }

        public void UnloadCueSheetAll()
        {
            StopAll();
            sheets.Clear();
        }

        public void SetCueDurationMs(int cueSheetId, int cueIndex, long durationMs)
        {
            if (durationMs <= 0 || !sheets.TryGetValue(cueSheetId, out var durations)) return;
            durations[cueIndex] = durationMs;
            foreach (var channel in channels)
                if (channel.Status == SoundChannelStatus.Playing && channel.SheetId == cueSheetId && channel.CueIndex == cueIndex)
                    channel.DurationMs = durationMs;
        }

        public void Play(SoundPlayRequest request)
        {
            var channel = Find(request.PlayerId);
            if (channel == null || !sheets.TryGetValue(request.CueSheetId, out var durations)) return;
            channel.SheetId = request.CueSheetId;
            channel.CueIndex = request.CueIndex;
            channel.DurationMs = durations.TryGetValue(request.CueIndex, out long duration) ? duration :
                (request.PlayerId == MusicPlayerId ? DefaultMusicDurationMs : DefaultEffectDurationMs);
            channel.Status = SoundChannelStatus.Playing;
            channel.Clock.Set(clock(), Math.Max(0L, request.StartTimeMs), !request.Prepare);
        }

        private static double Position(Channel channel, double now)
        {
            double position = channel.Clock.Position(now);
            if (channel.Status == SoundChannelStatus.Playing && channel.Clock.Running && position >= channel.DurationMs)
            {
                channel.Status = SoundChannelStatus.PlayEnd;
                channel.Clock.Set(now, channel.DurationMs, false);
                return channel.DurationMs;
            }
            return position;
        }

        public void Execute()
        {
            double now = clock();
            foreach (var channel in channels)
                if (channel.Status == SoundChannelStatus.Playing) Position(channel, now);
        }

        public SoundChannelStatus GetStatus(int playerId)
        {
            var channel = Find(playerId);
            if (channel == null) return SoundChannelStatus.Stop;
            if (channel.Status == SoundChannelStatus.Playing) Position(channel, clock());
            return channel.Status;
        }

        public bool IsPlaying(int playerId) => GetStatus(playerId) == SoundChannelStatus.Playing;
        public bool IsPlayEnd(int playerId) => GetStatus(playerId) == SoundChannelStatus.PlayEnd;

        public long GetPlayTiming(int playerId)
        {
            var channel = Find(playerId);
            return channel == null || channel.Status == SoundChannelStatus.Stop ? -1L : (long)Position(channel, clock());
        }

        public void CompleteTrack(int playerId)
        {
            var channel = Find(playerId);
            if (channel == null || channel.Status != SoundChannelStatus.Playing) return;
            double now = clock();
            channel.Clock.Set(now, Math.Min(channel.Clock.Position(now), channel.DurationMs), false);
            channel.Status = SoundChannelStatus.PlayEnd;
        }

        public void Pause(int playerId, bool onOff)
        {
            var channel = Find(playerId);
            if (channel == null || channel.Status != SoundChannelStatus.Playing) return;
            double now = clock();
            double position = Position(channel, now);
            if (channel.Status == SoundChannelStatus.Playing) channel.Clock.Set(now, position, !onOff);
        }

        public void Seek(int playerId, long seekMsec)
        {
            var channel = Find(playerId);
            if (GetStatus(playerId) == SoundChannelStatus.Playing)
                channel.Clock.Set(clock(), Math.Max(0L, seekMsec), channel.Clock.Running);
        }

        public void Stop(int playerId, bool forceStop = false)
        {
            var channel = Find(playerId);
            if (channel != null) channel.Status = SoundChannelStatus.Stop;
        }

        public void StopAll()
        {
            foreach (var channel in channels) channel.Status = SoundChannelStatus.Stop;
        }

        // The silent transport has no signal chain. Keep the publicly observable master gain.
        public float Adjust0_1(float volume) => Math.Max(0f, Math.Min(volume, 1f));
        public void SetMasterVolume(float volume) => MasterVolume = volume;
        public void ResetMasterVolume() => MasterVolume = 1f;
        public void SetVolume(int playerId, float volume) { }
        public void SetHeadPhoneVolume(int targetId, float volume) { }
        public void SetAisac(int playerId, int aisacId, float value) { }
        public void SetAisacAll(int aisacId, float value) { }
        public void ClearAisac(int playerId, int aisacId) { }
        public void ClearAisacAll(int playerId) { }

        public void InitalizeAnalyzer() => analyzerReady = true;
        public void DisposeAnalyzer() { analyzerReady = false; analyzerAttached = false; }
        public bool AttachAnalyzerToExPlayer() => analyzerAttached = analyzerReady && Find(MusicPlayerId) != null;
        public bool DetachAnalyzerFromExPlayer() => analyzerAttached = false;
        public bool AnalyzerAttached() => analyzerAttached;
        public void UpdateAnalyzer() { }
        public float GetLevelData(int index) => -60f;
    }
}
