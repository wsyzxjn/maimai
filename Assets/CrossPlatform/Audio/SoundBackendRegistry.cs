namespace Maimai.CrossPlatform.Audio
{
    public static class SoundBackendRegistry
    {
        // Install a replacement before SoundCtrl.Initialize, after terminating the old backend.
        public static ISoundBackend Current { get; set; } = new DspClockSilentSoundBackend();
    }
}
