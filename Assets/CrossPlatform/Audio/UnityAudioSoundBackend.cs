using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using DB;
using MAI2.Util;
using Mai2.Mai2Cue;
using Manager;
using Maimai.CrossPlatform.Content;
using UnityEngine;

namespace Maimai.CrossPlatform.Audio
{
    public sealed class UnityAudioSoundBackend : ISoundBackend
    {
        private const int Music = 2;
        private sealed class Sheet
        {
            internal string Bank;
            internal readonly Dictionary<int, long> DurationHints = new Dictionary<int, long>();
        }
        private sealed class Channel
        {
            internal int Id;
            internal AudioSource Source;
            internal ContentResult<AudioClip> Clip;
            internal AudioClip PendingClip;
            internal SoundChannelStatus Status;
            internal Sheet Sheet;
            internal int Cue, Target;
            internal double PreviewLoadAt, Duration, Deadline, ScheduledAt, StartedAtRealtime;
            internal bool WantsPlay, Scheduled, SilentRunning, ObservedPlaying, ExactDuration, SuppressedDuplicate, Loop;
            internal PlaybackClock Clock;
            internal bool SmoothClockActive;
            internal double SmoothClockMs;
            internal long SmoothLastTicks;
            internal int LastObservedTimeSamples;
            internal float Gain = 1, CueGain = 1;
            internal readonly Dictionary<int, float> Aisac = new Dictionary<int, float>();
            internal double Position(double dsp) => Clock.Position(SilentRunning ? dsp : Math.Max(ScheduledAt, dsp));
        }
        private static readonly int[] CoreGameSeCues =
        {
            (int)Cue.SE_GAME_ANSWER,
            (int)Cue.SE_GAME_CLICK,
            (int)Cue.SE_GAME_NORMAL,
            (int)Cue.SE_GAME_PERFECT,
            (int)Cue.SE_GAME_GREAT,
            (int)Cue.SE_GAME_GOOD,
            (int)Cue.SE_GAME_BREAK_01_000001,
            (int)Cue.SE_GAME_BREAK_02_000001,
            (int)Cue.SE_GAME_CHEER,
            (int)Cue.SE_GAME_EXTAP_000001,
            (int)Cue.SE_GAME_SLIDE_000001,
            (int)Cue.SE_GAME_BREAKSLIDE,
            (int)Cue.SE_GAME_CHEER_BREAKSLIDE,
            (int)Cue.SE_GAME_SCR_TOUCH_PERFECT,
            (int)Cue.SE_GAME_SCR_TOUCH_GREAT,
            (int)Cue.SE_GAME_SCR_TOUCH_GOOD,
            (int)Cue.SE_GAME_SCR_TOUCH_CENTER,
            (int)Cue.SE_GAME_TOUCH_HOLD_PERFECT,
            (int)Cue.SE_GAME_TOUCH_HOLD_GREAT,
            (int)Cue.SE_GAME_TOUCH_HOLD_GOOD,
            (int)Cue.SE_GAME_TOUCH_HOLD_MISS,
        };
        private readonly IContentProvider provider;
        private readonly double loadWait, lead;
        private readonly Dictionary<int, Sheet> sheets = new Dictionary<int, Sheet>();
        private readonly float[] headphones = { 1f, 1f };
        private readonly float[] spectrum = new float[128];
        private bool analyzerReady, attached;
        private GameObject host;
        private Channel[] channels = Array.Empty<Channel>();
        public float MasterVolume { get; private set; } = 1;
        internal float OutputLatencyMs { get; private set; } = 25f;

        public UnityAudioSoundBackend(IContentProvider provider = null, double loadWaitSeconds = .5, double scheduleLeadSeconds = .02)
        {
            this.provider = provider ?? ContentProviderRegistry.Current ?? throw new InvalidOperationException("Install a content provider first.");
            loadWait = Math.Max(0, loadWaitSeconds);
            lead = Math.Max(0, scheduleLeadSeconds);
        }
        public void Initialize(SoundInitOptions options)
        {
            Terminate();
            // The cabinet scene disables its listener because CRI supplied its own mixer.
            if (Camera.main && Camera.main.TryGetComponent<AudioListener>(out var listener)) listener.enabled = true;
            host = new GameObject("maimai audio channels");
            UnityEngine.Object.DontDestroyOnLoad(host);
            channels = new Channel[options.PlayerCount];
            for (int i = 0; i < channels.Length; i++) channels[i] = new Channel { Id = i };
            RefreshOutputLatency();
        }
        private void RefreshOutputLatency()
        {
            AudioSettings.GetDSPBufferSize(out int bufferLength, out int numBuffers);
            int sampleRate = AudioSettings.outputSampleRate;
            if (sampleRate <= 0 || bufferLength <= 0 || numBuffers <= 0)
            {
                OutputLatencyMs = 25f;
                return;
            }
            double dspMs = bufferLength * (double)numBuffers * 1000d / sampleRate;
#if UNITY_WEBGL && !UNITY_EDITOR
            double halMs = 0d;
#else
            double halMs = 10d;
#endif
            OutputLatencyMs = (float)Math.Max(0d, Math.Min(80d, dspMs + halMs));
        }
        public void Terminate()
        {
            UnloadCueSheetAll();
            if (host) UnityEngine.Object.Destroy(host);
            host = null;
            channels = Array.Empty<Channel>();
            DisposeAnalyzer();
            MasterVolume = headphones[0] = headphones[1] = 1;
        }
        internal float MusicStartOffsetMs => (float)Math.Min(0, (AudioSettings.dspTime - (Find(Music)?.ScheduledAt ?? 0)) * 1000);

        internal double MusicSampleMs => Find(Music)?.Source is AudioSource source && source.clip && source.isPlaying
            ? source.timeSamples * 1000d / source.clip.frequency : -1;

        internal bool TryGetMusicClockMs(out double musicMs)
        {
            var c = Find(Music);
            if (c == null || c.Status != SoundChannelStatus.Playing || !c.WantsPlay)
            {
                musicMs = 0;
                return false;
            }
            Update(c);
            if (c.Status != SoundChannelStatus.Playing || !c.Clock.Running)
            {
                musicMs = 0;
                return false;
            }
            long ticks = Stopwatch.GetTimestamp();
            if (!c.SmoothClockActive)
            {
                double dspNow = AudioSettings.dspTime;
                c.SmoothClockMs = !c.SilentRunning && c.Scheduled && dspNow < c.ScheduledAt
                    ? (dspNow - c.ScheduledAt) * 1000d
                    : c.Position(dspNow);
                c.SmoothLastTicks = ticks;
                c.SmoothClockActive = true;
            }
            else
            {
                double deltaMs = (ticks - c.SmoothLastTicks) * 1000d / Stopwatch.Frequency;
                c.SmoothLastTicks = ticks;
                if (deltaMs > 0d && deltaMs < 250d)
                    c.SmoothClockMs += deltaMs;
            }
            // Presented chart time follows samples leaving the speakers rather than the mixer write cursor.
            musicMs = c.SmoothClockMs - OutputLatencyMs;
            return true;
        }

        private Channel Find(int id) => (uint)id < (uint)channels.Length ? channels[id] : null;
        private static bool IsLoopingPlayer(int id)
        {
            int local = id >= 42 && id < 75 ? id - 35 : id;
            return local == (int)SoundManager.PlayerID.Bgm ||
                   local == (int)SoundManager.PlayerID.LoopSe ||
                   local == (int)SoundManager.PlayerID.LoopSe2 ||
                   local == (int)SoundManager.PlayerID.TouchHoldLoop;
        }
        public bool LoadCueSheet(int id, string filePath)
        {
            UnloadCueSheet(id);
            string bank = Path.GetFileNameWithoutExtension(filePath?.Replace('\\', '/'));
            if (string.IsNullOrEmpty(bank)) return false;
            sheets[id] = new Sheet { Bank = bank };
            if (id == 1) RefreshOutputLatency();
            return true;
        }
        private void PrewarmGameSe()
        {
            if (!sheets.TryGetValue(0, out var defaultSheet) || string.IsNullOrEmpty(defaultSheet.Bank))
                return;
            for (int index = 0; index < CoreGameSeCues.Length; index++)
                provider.LoadAudioClipAsync(defaultSheet.Bank, CoreGameSeCues[index]);
            for (int player = 0; player < 2; player++)
            {
                var userData = Singleton<UserDataManager>.Instance?.GetUserData(player);
                var option = userData?.Option;
                if (option == null) continue;
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.TapSe.GetTapCriticalCue());
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.TapSe.GetTapPerfectCue());
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.TapSe.GetTapGreatCue());
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.TapSe.GetTapGoodCue());
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.BreakSe.GetBreakGoodCue());
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.BreakSe.GetBreakBadCue());
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.SlideSe.GetSlideCue());
                provider.LoadAudioClipAsync(defaultSheet.Bank, (int)option.ExSe.GetExCue());
            }
        }
        public void UnloadCueSheet(int id)
        {
            if (!sheets.TryGetValue(id, out var sheet)) return;
            foreach (var c in channels) if (c.Sheet == sheet) Reset(c);
            sheets.Remove(id);
        }
        public void UnloadCueSheetAll() { StopAll(); sheets.Clear(); }
        public void SetCueDurationMs(int cueSheetId, int cueIndex, long durationMs)
        {
            if (durationMs <= 0 || !sheets.TryGetValue(cueSheetId, out var sheet)) return;
            sheet.DurationHints[cueIndex] = durationMs;
            foreach (var c in channels)
                if (c.Sheet == sheet && c.Cue == cueIndex && !c.ExactDuration) c.Duration = durationMs;
        }
        private static bool IsPreview(Channel c) => c.Cue == 1 && c.Sheet?.Bank.StartsWith("music", StringComparison.OrdinalIgnoreCase) == true;
        public void Play(SoundPlayRequest request)
        {
            var c = Find(request.PlayerId);
            if (c == null || !sheets.TryGetValue(request.CueSheetId, out var sheet)) return;
            Reset(c);
            if (!c.Source)
            {
                c.Source = host.AddComponent<AudioSource>();
                c.Source.playOnAwake = false;
                c.Source.priority = request.PlayerId == Music ? 0 : 128;
            }
            c.Sheet = sheet;
            c.Cue = request.CueIndex;
            c.Target = request.SpeakerTarget;
            c.Loop = IsLoopingPlayer(request.PlayerId);
            c.Source.loop = c.Loop;
            c.CueGain = request.Volume < 0 ? 1 : Adjust0_1(request.Volume);
            c.StartedAtRealtime = Time.realtimeSinceStartupAsDouble;
            c.SuppressedDuplicate = IsDuplicateSidePlayback(c);
            ApplyVolume(c);
            c.Duration = sheet.DurationHints.TryGetValue(c.Cue, out var hint) ? hint : request.PlayerId == Music ? 180000 : 1000;
            c.ExactDuration = false;
            if (provider.TryGetAudioCueInfo(sheet.Bank, c.Cue, out var info))
            {
                if (info.DurationMs > 0) { c.Duration = info.DurationMs; c.ExactDuration = true; }
                // The service trims preview cue one. Its local clock and first sample both start at zero.
                if (IsPreview(c) && info.PreviewEndMs > info.PreviewStartMs && info.PreviewStartMs >= 0)
                {
                    c.Duration = info.PreviewEndMs - info.PreviewStartMs;
                    c.ExactDuration = true;
                }
            }
            if (IsPreview(c) && provider.Mode == ContentBackendMode.HttpAssetService)
            {
                if (provider.TryGetCachedAudioClip(sheet.Bank, c.Cue, out var cached)) c.PendingClip = cached;
                else c.PreviewLoadAt = c.StartedAtRealtime + .25d;
            }
            else
            {
                c.Clip = provider.LoadAudioClipAsync(sheet.Bank, c.Cue);
                if (request.CueSheetId == 1 && c.Cue == 0)
                {
#if UNITY_WEBGL && !UNITY_EDITOR
                    if (provider is HttpContentProvider http)
                        http.ReleaseSongPreviews(clip => Array.Exists(channels, channel => channel != null &&
                            (channel.Source && channel.Source.clip == clip || channel.PendingClip == clip || channel.Clip?.Value == clip)));
#endif
                    PrewarmGameSe();
                }
            }
            c.Status = SoundChannelStatus.Playing;
            c.WantsPlay = !request.Prepare;
            c.Deadline = Math.Max(c.PreviewLoadAt, Time.realtimeSinceStartupAsDouble) + (request.Prepare ? Math.Max(loadWait, 15d) : loadWait);
            c.Clock.Set(AudioSettings.dspTime, Math.Max(0, request.StartTimeMs), false);
            Update(c);
        }
        private void Update(Channel c)
        {
            if (c.Status != SoundChannelStatus.Playing) return;
            if (c.PreviewLoadAt > 0)
            {
                if (Time.realtimeSinceStartupAsDouble < c.PreviewLoadAt) return;
                c.PreviewLoadAt = 0;
                c.Clip = provider.LoadAudioClipAsync(c.Sheet.Bank, c.Cue);
            }
            double now = AudioSettings.dspTime;
            if (c.Clip != null && c.Clip.IsDone)
            {
                var clip = c.Clip.Value;
                if (!clip && !c.Clip.IsCanceled && MediaTrace.Enabled) UnityEngine.Debug.LogWarning($"Audio load {c.Sheet.Bank}/{c.Cue}: {c.Clip.Error}");
                c.Clip = null;
                if (clip) c.PendingClip = clip;
            }
            if (c.PendingClip && !c.Source.clip)
            {
                var clip = c.PendingClip;
                if (clip.loadState == AudioDataLoadState.Failed)
                {
                    c.PendingClip = null;
                }
                else if (clip.loadState != AudioDataLoadState.Loading)
                {
                    bool hasMetadata = clip.samples > 0 && clip.frequency > 0;
#if UNITY_WEBGL && !UNITY_EDITOR
                    bool attachNow = hasMetadata || Time.realtimeSinceStartupAsDouble >= c.Deadline;
#else
                    bool attachNow = hasMetadata;
#endif
                    if (attachNow)
                    {
                        c.Source.clip = clip;
                        c.Source.loop = c.Loop;
                        c.PendingClip = null;
                        if (hasMetadata)
                        {
                            double available = 1000d * clip.samples / clip.frequency;
                            c.Duration = c.ExactDuration ? Math.Min(c.Duration, available) : available;
                            c.Duration = Math.Max(0, c.Duration);
                            c.ExactDuration = true;
                        }
                    }
                }
            }
            if (!c.WantsPlay) return;
            // A failed or slow decode cannot hold the game clock. A late clip joins at the current sample.
            if (!c.Clock.Running && ((c.Clip == null && c.PendingClip == null) || Time.realtimeSinceStartupAsDouble >= c.Deadline))
                c.Clock.Set(now, c.Position(now), true);
            if (!c.Clock.Running) return;
            double position = c.Position(now);
            if (!c.Loop && position >= c.Duration && !(c.Scheduled && c.ObservedPlaying)) { Finish(c, c.Duration); return; }
            if (c.Source.clip && !c.Scheduled)
            {
                bool useScheduleLead = c.Id == Music;
                double channelLead = useScheduleLead ? lead : 0d;
                double start = now + channelLead;
                // For a late decode preserve the running timeline through the scheduling lead.
                double offset = position + (c.SilentRunning ? channelLead * 1000 : 0);
                if (c.Loop && c.Duration > 0) offset %= c.Duration;
                else if (!c.Loop && offset >= c.Duration) return;
                var clip = c.Source.clip;
                if (offset > 1d && clip.samples > 0 && clip.frequency > 0)
                {
                    int targetSample = (int)Math.Min(clip.samples - 1, Math.Max(0, offset * clip.frequency / 1000d));
                    if (targetSample > 0)
                        c.Source.timeSamples = targetSample;
                }
                if (useScheduleLead)
                    c.Source.PlayScheduled(start);
                else
                    c.Source.Play();
                c.ScheduledAt = start;
                if (!c.SilentRunning) c.Clock.Set(start, position, true);
                c.Scheduled = true;
            }
            if (!c.Scheduled) c.SilentRunning = true;
            if (c.Scheduled && now >= c.ScheduledAt)
            {
                if (c.Source.isPlaying)
                {
                    if (c.Id == Music && c.Source.clip && c.Source.clip.frequency > 0)
                    {
                        int timeSamples = c.Source.timeSamples;
                        double sampleMs = timeSamples * 1000d / c.Source.clip.frequency;
                        if (!c.ObservedPlaying)
                        {
                            c.Clock.Set(now, sampleMs, true);
                            c.SmoothClockMs = sampleMs;
                            c.SmoothLastTicks = Stopwatch.GetTimestamp();
                            c.SmoothClockActive = true;
                            c.LastObservedTimeSamples = timeSamples;
                            if (MediaTrace.Enabled)
                                UnityEngine.Debug.Log($"Audio playing {c.Sheet.Bank}/{c.Cue} scheduledDSP={c.ScheduledAt:F4} durationMs={c.Duration:F0} sample={c.Source.timeSamples} sampleMs={sampleMs:F1} gain={c.Source.volume:F3}");
                        }
                        else if (timeSamples != c.LastObservedTimeSamples)
                        {
                            c.LastObservedTimeSamples = timeSamples;
                            c.Clock.Set(now, sampleMs, true);
                            if (c.SmoothClockActive)
                            {
                                long ticks = Stopwatch.GetTimestamp();
                                double deltaMs = (ticks - c.SmoothLastTicks) * 1000d / Stopwatch.Frequency;
                                c.SmoothLastTicks = ticks;
                                if (deltaMs > 0d && deltaMs < 250d)
                                    c.SmoothClockMs += deltaMs;
                                double drift = sampleMs - c.SmoothClockMs;
                                if (Math.Abs(drift) > 40d)
                                    c.SmoothClockMs = sampleMs;
                                else
                                    c.SmoothClockMs += drift * 0.08d;
                            }
                        }
                    }
                    else if (!c.ObservedPlaying && MediaTrace.Enabled)
                    {
                        UnityEngine.Debug.Log($"Audio playing {c.Sheet.Bank}/{c.Cue} scheduledDSP={c.ScheduledAt:F4} durationMs={c.Duration:F0} sample={c.Source.timeSamples} gain={c.Source.volume:F3}");
                    }
                    c.ObservedPlaying = true;
                }
                else if (c.ObservedPlaying && !c.Loop) Finish(c, c.Duration);
            }
        }
        private static void HaltSource(Channel c)
        {
            if (c.Source) c.Source.Stop();
            c.Scheduled = c.ObservedPlaying = c.SilentRunning = false;
            c.SmoothClockActive = false;
            c.LastObservedTimeSamples = -1;
            c.ScheduledAt = 0;
        }
        private void Reset(Channel c)
        {
            if (c.Clip != null && !c.Clip.IsDone && IsPreview(c)) provider.CancelAudioClip(c.Sheet.Bank, c.Cue);
            c.PreviewLoadAt = 0;
            HaltSource(c);
            if (c.Source)
            {
                c.Source.clip = null;
                c.Source.loop = false;
            }
            c.Status = SoundChannelStatus.Stop;
            c.Sheet = null;
            c.Clip = null;
            c.PendingClip = null;
            c.Clock = default;
            c.SuppressedDuplicate = false;
            c.Loop = false;
        }
        private static void Finish(Channel c, double position)
        {
            if (MediaTrace.Enabled && c.Sheet?.Bank.StartsWith("music", StringComparison.OrdinalIgnoreCase) == true) UnityEngine.Debug.Log($"Music end {c.Sheet.Bank}/{c.Cue} source={c.ObservedPlaying} positionMs={position:F1} durationMs={c.Duration:F1}");
            HaltSource(c);
            c.Clock.Set(0, position, false);
            c.Status = SoundChannelStatus.PlayEnd;
            c.Source.clip = null;
            c.Clip = null;
        }
        public void CompleteTrack(int id)
        {
            var c = Find(id);
            if (c?.Status == SoundChannelStatus.Playing && c.PreviewLoadAt == 0 && !c.Source.clip && c.Clip == null) Finish(c, Math.Min(c.Duration, c.Position(AudioSettings.dspTime)));
        }
        public void Execute() { foreach (var c in channels) Update(c); }
        // The prepare gate also opens on failure or deadline so callers can start a silent transport.
        public bool IsChannelClipReady(int id)
        {
            var c = Find(id);
            if (c?.Status != SoundChannelStatus.Playing) return false;
            Update(c);
            return c.Status == SoundChannelStatus.Playing && c.PreviewLoadAt == 0 && (c.Source.clip || (c.Clip == null && c.PendingClip == null) || Time.realtimeSinceStartupAsDouble >= c.Deadline);
        }
        public void Pause(int id, bool paused)
        {
            var c = Find(id);
            if (c?.Status != SoundChannelStatus.Playing || c.WantsPlay == !paused) return;
            if (paused)
            {
                double now = AudioSettings.dspTime;
                c.Clock.Set(now, c.Position(now), false);
                HaltSource(c);
            }
            c.WantsPlay = !paused;
            Update(c);
        }
        public void Seek(int id, long msec)
        {
            var c = Find(id);
            if (c?.Status != SoundChannelStatus.Playing) return;
            HaltSource(c);
            c.Clock.Set(AudioSettings.dspTime, Math.Max(0, msec), false);
            Update(c);
        }
        public void Stop(int id, bool forceStop = false) { var c = Find(id); if (c != null) Reset(c); }
        public void StopAll() { foreach (var c in channels) Reset(c); }
        public SoundChannelStatus GetStatus(int id) { var c = Find(id); if (c == null) return SoundChannelStatus.Stop; Update(c); return c.Status; }
        public bool IsPlaying(int id) => GetStatus(id) == SoundChannelStatus.Playing;
        public bool IsPlayEnd(int id) => GetStatus(id) == SoundChannelStatus.PlayEnd;
        public long GetPlayTiming(int id) => GetStatus(id) == SoundChannelStatus.Stop ? -1 : (long)Find(id).Position(AudioSettings.dspTime);

        public float Adjust0_1(float gain) => Mathf.Clamp01(gain);
        private bool IsDuplicateSidePlayback(Channel candidate)
        {
            // SDEZ emits common BGM/SE/Voice to both 1P (target 0) and 2P (target 1) speakers simultaneously.
            // On a single stereo output, suppress the identical second side so it doesn't double (+6 dB) or comb-filter.
            if (candidate.Target != 1 || candidate.Sheet == null) return false;
            double now = candidate.StartedAtRealtime;
            for (int index = 0; index < channels.Length; index++)
            {
                var other = channels[index];
                if (other == candidate || other.Status != SoundChannelStatus.Playing || other.SuppressedDuplicate)
                    continue;
                if (other.Target == 0 && other.Sheet == candidate.Sheet && other.Cue == candidate.Cue &&
                    Math.Abs(now - other.StartedAtRealtime) < 0.06d)
                    return true;
            }
            return false;
        }
        private void ApplyVolume(Channel c)
        {
            if (!c.Source) return;
            if (c.SuppressedDuplicate)
            {
                c.Source.volume = 0f;
                return;
            }
            var gain = MasterVolume * c.Gain * c.CueGain;
            foreach (var amount in c.Aisac.Values) gain *= amount;
            c.Source.volume = Adjust0_1(gain);
        }
        public void SetVolume(int id, float volume) { var c = Find(id); if (c != null) { c.Gain = Adjust0_1(volume); ApplyVolume(c); } }
        public void SetMasterVolume(float volume) { MasterVolume = Adjust0_1(volume); foreach (var c in channels) ApplyVolume(c); }
        public void ResetMasterVolume() => SetMasterVolume(1);
        public void SetHeadPhoneVolume(int id, float volume)
        {
            if ((uint)id >= headphones.Length) return;
            headphones[id] = Adjust0_1(volume);
            foreach (var c in channels) if (c.Target == id || c.Target == 2) ApplyVolume(c);
        }
        public void SetAisac(int id, int control, float value) { var c = Find(id); if (c != null) { c.Aisac[control] = Adjust0_1(value); ApplyVolume(c); } }
        public void SetAisacAll(int control, float value) { for (int i = 0; i < channels.Length; i++) SetAisac(i, control, value); }
        public void ClearAisac(int id, int control) { var c = Find(id); if (c != null && c.Aisac.Remove(control)) ApplyVolume(c); }
        public void ClearAisacAll(int id) { var c = Find(id); if (c != null) { c.Aisac.Clear(); ApplyVolume(c); } }
        public void InitalizeAnalyzer() => analyzerReady = true;
        public void DisposeAnalyzer() { analyzerReady = attached = false; Array.Clear(spectrum, 0, spectrum.Length); }
        public bool AttachAnalyzerToExPlayer() => attached = analyzerReady && Find(Music) != null;
        public bool DetachAnalyzerFromExPlayer() { attached = false; return false; }
        public bool AnalyzerAttached() => attached;
        public void UpdateAnalyzer()
        {
            if (!attached) return;
            var source = Find(Music)?.Source;
            if (!source || !source.isPlaying)
            {
                source = null;
                foreach (var c in channels) if (c.Source && c.Source.isPlaying) { source = c.Source; break; }
            }
            if (source) source.GetSpectrumData(spectrum, 0, FFTWindow.BlackmanHarris);
            else Array.Clear(spectrum, 0, spectrum.Length);
        }
        public float GetLevelData(int index)
        {
            if (!attached || (uint)index >= spectrum.Length) return -60f;
            float value = spectrum[index];
            return value > .001f && !float.IsInfinity(value) ? Mathf.Clamp(20f * Mathf.Log10(value), -60f, 0f) : -60f;
        }
    }
}
