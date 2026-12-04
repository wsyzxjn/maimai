using Manager;
using UnityEngine;
using DaemonInput = AMDaemon.Input;

namespace Maimai.CrossPlatform.Controls
{
    public static class CabinetInput
    {
        private static readonly KeyCode[] Ring = { KeyCode.E, KeyCode.D, KeyCode.C, KeyCode.X, KeyCode.Z, KeyCode.A, KeyCode.Q, KeyCode.W };
        private static readonly string[] Switches = { "button_01", "button_02", "button_03", "button_04", "button_05", "button_06", "button_07", "button_08" };
        private static bool tunedPipeline;

        public static void Poll()
        {
            if (!tunedPipeline)
            {
#if !MAIMAI_USE_CRIWARE
                // Original arcade code sets maxQueuedFrames = 0 for DX11 exclusive fullscreen; allow smooth Metal/GL pipelining.
                if (QualitySettings.maxQueuedFrames == 0)
                    QualitySettings.maxQueuedFrames = 2;
#endif
                tunedPipeline = true;
            }
            CabinetViewport.Update();
            TouchOverlay.EnsureInstalled();
            if (Launcher.LauncherBootstrap.PanelOpen)
            {
                TouchInputEngine.Clear();
                for (int playerIndex = 0; playerIndex < 2; playerIndex++)
                {
                    var unit = DaemonInput.Players[playerIndex];
                    foreach (var key in Switches) unit.SetPressed(key, false);
                }
                DaemonInput.System.SetPressed("test", false);
                DaemonInput.System.SetPressed("service", false);
                return;
            }
            TouchInputEngine.Poll();
            bool start = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) ||
                         Input.GetKeyDown(KeyCode.Space) || TouchInputEngine.AdvertiseWake;
            var player0 = DaemonInput.Players[0];
            var player1 = DaemonInput.Players[1];
            int ringMask = 0;
#if UNITY_STANDALONE
            if (Content.MediaTrace.Enabled) ringMask = PlaythroughInput.Sample(ref start);
#endif
            int touchButtons0 = TouchInputEngine.GetRingButtons(0);
            int touchButtons1 = TouchInputEngine.GetRingButtons(1);
            bool guest = start && !AMDaemon.Aime.Units[0].SimulateCardTap();
            for (int index = 0; index < Ring.Length; index++)
            {
                int bit = 1 << index;
                player0.SetPressed(Switches[index],
                    Input.GetKey(Ring[index]) || ((ringMask | touchButtons0) & bit) != 0 || (index == 3 && guest));
                player1.SetPressed(Switches[index], (touchButtons1 & bit) != 0);
            }
            DaemonInput.System.SetPressed("test", Input.GetKey(KeyCode.F1));
            DaemonInput.System.SetPressed("service", Input.GetKey(KeyCode.F2));
            if (Input.GetKeyDown(KeyCode.Alpha5) || Input.GetKeyDown(KeyCode.F3)) AMDaemon.Credit.InsertCoin();
            if (Input.GetKeyDown(KeyCode.F2) && !AMDaemon.Sequence.IsTest) AMDaemon.Credit.InsertServiceCredit();
        }

        public static ulong ReadPanel(MouseTouchPanel panel)
        {
            if (panel == null || Launcher.LauncherBootstrap.PanelOpen) return 0;
            ulong flags = TouchInputEngine.GetPanelMask(panel);
#if UNITY_STANDALONE
            if (Content.MediaTrace.Enabled)
            {
                PlaythroughInput.ObservePointer(panel, flags);
                if (PlaythroughInput.TryGetDrag(panel, out Vector2 point)) flags |= HitExact(panel, point);
            }
#endif
            return flags;
        }

        private static ulong HitExact(MouseTouchPanel panel, Vector2 position)
        {
            if (Camera.main != null && Camera.main.pixelRect.Contains(position) && panel.IsInside(position, out var area) && area < InputManager.TouchPanelArea.Blank)
                return 1UL << (int)area;
            return 0;
        }
    }
}
