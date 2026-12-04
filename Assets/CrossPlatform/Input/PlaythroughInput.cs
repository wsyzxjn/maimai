#if UNITY_STANDALONE
using System;
using System.IO;
using MAI2.Util;
using Manager;
using Maimai.CrossPlatform.Audio;
using UnityEngine;

namespace Maimai.CrossPlatform.Controls
{
    // Optional cabinet switch driver. Observes process startup and the real score, never writes either.
    internal static class PlaythroughInput
    {
        private static string directory, process;
        private static double entered, nextReport;
        private static bool captured, navigating;
        private static int previousBeat;
        private static double nextSnapshot;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            directory = Environment.GetEnvironmentVariable("MAIMAI_E2E_SCREENSHOTS");
            if (string.IsNullOrEmpty(directory)) return;
            Directory.CreateDirectory(directory);
            Application.logMessageReceived += Observe;
        }

        private static void Observe(string message, string stack, LogType type)
        {
            if (!message.StartsWith("Starting ", StringComparison.Ordinal)) return;
            string name = message.Substring(9);
            if (name == "FadeProcess" || name == "CommonProcess" || name == "GenericProcess") return;
            process = name;
            entered = Time.realtimeSinceStartupAsDouble;
            previousBeat = -1;
            nextReport = 0;
            captured = false;
            if (name == "AdvertiseProcess") navigating = true;
        }

        private static ulong lastPointer;
        private static double nextSpectrum;
        private static bool singleCaptured;
        private static int selectViewStep;
        private static readonly bool captureEffects = Environment.GetEnvironmentVariable("MAIMAI_E2E_EFFECT_FRAMES") == "1";
        private static long nextBurst;
        private static int burstFrames;
        private static readonly bool testCard = Environment.GetEnvironmentVariable("MAIMAI_E2E_LOCAL_AIME") == "1";
        internal static bool LocalCardTap => testCard && directory != null && process == "EntryProcess" && Time.realtimeSinceStartupAsDouble - entered >= 3;
        internal static bool ToggleView { get; private set; }

        internal static bool TryGetDrag(MouseTouchPanel panel, out Vector2 point)
        {
            point = default;
            if (process != "GameProcess" || panel != InputManager.MouseTouchPanel[0]) return false;
            // A continuous pointer sweep independent of chart, note timing, and judgement.
            float time = (float)(Time.realtimeSinceStartupAsDouble - entered);
            float angle = time * 12;
            float radius = Mathf.PingPong(time * 480, 450);
            var local = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            point = Camera.main.WorldToScreenPoint(panel.transform.TransformPoint(local));
            return true;
        }

        internal static void ObservePointer(MouseTouchPanel panel, ulong flags)
        {
            if (string.IsNullOrEmpty(directory) || panel != InputManager.MouseTouchPanel[0] || flags == lastPointer) return;
            UnityEngine.Debug.Log($"E2E pointer mask={flags:X} screen={Input.mousePosition}");
            lastPointer = flags;
        }

        internal static void CheckPanels(bool dual)
        {
            if (string.IsNullOrEmpty(directory)) return;
            var camera = Camera.main;
            for (int i = 0; i < (dual ? 2 : 1); i++)
            {
                var panel = InputManager.MouseTouchPanel[i];
                int matched = 0;
                foreach (var button in panel.GetComponentsInChildren<MeshButton>())
                {
                    var graphic = (CustomGraphic)button.targetGraphic;
                    Vector2 local = Vector2.zero;
                    foreach (var vertex in graphic.vertex) local += vertex;
                    var point = camera.WorldToScreenPoint(graphic.transform.TransformPoint(local / graphic.vertex.Count));
                    if (camera.pixelRect.Contains(point) && panel.IsInside(point, out var area) && area == button.GetTouchPanelArea) matched++;
                }
                UnityEngine.Debug.Log($"E2E viewport {Screen.width}x{Screen.height} layout={CabinetViewport.Mode} P{i + 1} region centers={matched}/34");
            }
        }

        internal static int Sample(ref bool start)
        {
            ToggleView = false;
            if (!navigating || process == null) return 0;
            double now = Time.realtimeSinceStartupAsDouble;
            double age = now - entered;
            if (now >= nextSnapshot)
            {
                ScreenCapture.CaptureScreenshot(Path.Combine(directory, "progress.png"));
                nextSnapshot = now + 12;
            }
            if (process == "MusicSelectProcess" && now >= nextSpectrum && SoundBackendRegistry.Current is UnityAudioSoundBackend audio && audio.MusicSampleMs >= 0)
            {
                audio.UpdateAnalyzer();
                float peak = -60;
                for (int bin = 1; bin < 32; bin++) peak = Mathf.Max(peak, audio.GetLevelData(bin));
                UnityEngine.Debug.Log($"Preview spectrum sampleMs={audio.MusicSampleMs:F0} peakDb={peak:F2} mixRms={Maimai.CrossPlatform.Content.MediaTrace.OutputRms():F6} attached={audio.AnalyzerAttached()}");
                nextSpectrum = now + .3;
            }
            string shot = null;
            if (age >= 3)
            {
                if (process == "AdvertiseProcess") shot = "advertise";
                if (process == "MusicSelectProcess" && age >= 6.5) shot = "music_select";
                if (process == "ResultProcess" && age >= 12) shot = "result";
            }
            if (process == "MusicSelectProcess" && captured && selectViewStep < 3)
            {
                ToggleView = true;
                if (++selectViewStep == 1) ScreenCapture.CaptureScreenshot(Path.Combine(directory, "music_select_circle.png"));
                if (selectViewStep == 2) ScreenCapture.CaptureScreenshot(Path.Combine(directory, "music_select_dual.png"));
            }
            if (process == "GameProcess")
            {
                long musicTime = SoundBackendRegistry.Current.GetPlayTiming(2);
                if (captureEffects && musicTime > 0 && CabinetViewport.Mode == CabinetViewport.Layout.Full)
                {
                    if (musicTime >= nextBurst)
                    {
                        nextBurst = musicTime + 1000;
                        burstFrames = 3;
                    }
                    if (burstFrames > 0)
                    {
                        ScreenCapture.CaptureScreenshot(Path.Combine(directory, $"frame_{musicTime:D6}_{Time.frameCount}.png"));
                        burstFrames--;
                    }
                }
                if (musicTime >= 12000 && !singleCaptured)
                {
                    ScreenCapture.CaptureScreenshot(Path.Combine(directory, "gameplay_1p.png"));
                    singleCaptured = true;
                }
                if (musicTime >= 14500 && !captured)
                {
                    ToggleView = true;
                    if (CabinetViewport.Mode == CabinetViewport.Layout.Circle) shot = "gameplay";
                }
                if (musicTime >= 17000 && captured && CabinetViewport.Mode == CabinetViewport.Layout.Dual) ToggleView = true;
                if (age >= nextReport && GameManager.MusicTrackNumber > 0)
                {
                    var score = Singleton<GamePlayManager>.Instance.GetGameScore(0);
                    uint touchMiss = score?.GetJudgeNum(NoteScore.EScoreType.Touch, NoteJudge.JudgeBox.Miss) ?? 0;
                    uint touchHits = 0;
                    if (score != null)
                        for (var box = NoteJudge.JudgeBox.Good; box < NoteJudge.JudgeBox.End; box++)
                            touchHits += score.GetJudgeNum(NoteScore.EScoreType.Touch, box);
                    UnityEngine.Debug.Log($"E2E song={GameManager.SelectMusicID[0]} dsp={AudioSettings.dspTime:F2} musicMs={musicTime} chartMs={NotesManager.GetCurrentMsec():F0} dx={score?.GetDeluxeScoreAll()} perfect={score?.PerfectNum} great={score?.GreatNum} good={score?.GoodNum} miss={score?.MissNum} auto={GameManager.AutoPlay} touchHits={touchHits} touchMiss={touchMiss}");
                    nextReport = age + 10;
                }
            }
            if (!captured && shot != null)
            {
                ScreenCapture.CaptureScreenshot(Path.Combine(directory, shot + ".png"));
                captured = true;
            }
            if (process == "ResultProcess")
            {
                if (age >= 16) Application.Quit();
                return 0;
            }
            if (process == "GameProcess") return ((int)(age * 6) % 2 == 0) ? 0x55 : 0xaa;
            if (age < 4) return 0;
            int beat = (int)(age / 1.2);
            if (process == "AdvertiseProcess" && beat != previousBeat) start = true;
            previousBeat = beat;
            bool decline = process == "PhotoShootProcess" || process == "TutorialSelectProces";
            return age % 1.2 < 0.25 ? 1 << (decline ? 4 : 3) : 0;
        }
    }
}
#endif
