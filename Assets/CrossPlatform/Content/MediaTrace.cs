using System;
using Manager;
using Maimai.CrossPlatform.Audio;
using UnityEngine;

namespace Maimai.CrossPlatform.Content
{
    internal static class MediaTrace
    {
#if UNITY_STANDALONE
        internal static readonly bool Enabled = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MAIMAI_E2E_SCREENSHOTS"));
#else
        internal static bool Enabled => false;
#endif
        internal static readonly bool LogStages = Enabled || Array.IndexOf(Environment.GetCommandLineArgs(), "--smoke-seconds") >= 0;

        private static double next;
        private static float[] mixBuffer;
        internal static float OutputRms()
        {
            mixBuffer ??= new float[1024];
            AudioListener.GetOutputData(mixBuffer, 0);
            float squares = 0;
            foreach (float value in mixBuffer) squares += value * value;
            return Mathf.Sqrt(squares / mixBuffer.Length);
        }
        internal static void Sample(MovieController movie)
        {
            if (!Enabled || Time.unscaledTimeAsDouble < next || !(SoundBackendRegistry.Current is UnityAudioSoundBackend audio)) return;
            next = Time.unscaledTimeAsDouble + 1;
            UnityEngine.Debug.Log($"Media sync chartMs={NotesManager.GetCurrentMsec():F1} audioSampleMs={audio.MusicSampleMs:F1} dspMediaMs={audio.GetPlayTiming(2)} videoMs={movie.GetTime(0)} mixRms={OutputRms():F6}");
        }
    }
}
