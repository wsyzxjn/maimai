using System.Collections.Generic;

namespace Maimai.CrossPlatform.Audio
{
    public sealed class SoundInitOptions
    {
        public string AcfFilePath;
        public int PlayerCount = 76;
        public IEnumerable<int> SyncTimerPlayerIds;
    }

    public sealed class SoundPlayRequest
    {
        public int PlayerId;
        public int CueSheetId;
        public int CueIndex;
        public bool Prepare;
        public long StartTimeMs;
        public bool IsFader;
        public int FadeInTimeMs;
        public int FadeOutTimeMs;
        public int SpeakerTarget;
        public float Volume = -1f;
    }

    public enum SoundChannelStatus { Stop, Playing, PlayEnd }

    public interface ISoundBackend
    {
        void Initialize(SoundInitOptions options);
        void Execute();
        void Terminate();
        bool LoadCueSheet(int id, string filePath);
        void UnloadCueSheet(int id);
        void UnloadCueSheetAll();
        // Register after loading the sheet. Applies to queued and active plays of this cue.
        void SetCueDurationMs(int cueSheetId, int cueIndex, long durationMs);
        void CompleteTrack(int playerId);
        void Play(SoundPlayRequest request);
        void Stop(int playerId, bool forceStop = false);
        void StopAll();
        void Pause(int playerId, bool onOff);
        void Seek(int playerId, long seekMsec);
        long GetPlayTiming(int playerId);
        SoundChannelStatus GetStatus(int playerId);
        bool IsPlaying(int playerId);
        bool IsPlayEnd(int playerId);
        float Adjust0_1(float volume);
        float MasterVolume { get; }
        void SetVolume(int playerId, float volume);
        void SetMasterVolume(float volume);
        void ResetMasterVolume();
        void SetHeadPhoneVolume(int targetId, float volume);
        void SetAisac(int playerId, int aisacId, float value);
        void SetAisacAll(int aisacId, float value);
        void ClearAisac(int playerId, int aisacId);
        void ClearAisacAll(int playerId);
        void InitalizeAnalyzer();
        void DisposeAnalyzer();
        bool AttachAnalyzerToExPlayer();
        bool DetachAnalyzerFromExPlayer();
        bool AnalyzerAttached();
        void UpdateAnalyzer();
        float GetLevelData(int index);
    }
}
