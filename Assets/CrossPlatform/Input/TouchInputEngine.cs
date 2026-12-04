using Manager;
using Maimai.CrossPlatform.Launcher;
using Monitor;
using UnityEngine;

namespace Maimai.CrossPlatform.Controls
{
    internal static class TouchInputEngine
    {
        private struct FingerSlot
        {
            internal bool Active;
            internal bool SeenThisFrame;
            internal bool StartedOnUi;
            internal int FingerId;
            internal Vector2 LastScreenPos;
        }

        private const int MaxFingers = 20;
        private const float FastLiftSweepThresholdPx = 24f;

        private static readonly FingerSlot[] Fingers = new FingerSlot[MaxFingers];
        private static readonly ulong[] PanelMasks = new ulong[2];
        private static readonly int[] RingButtonMasks = new int[2];
        private static readonly TouchPanelGeometry[] FrameGeometries = new TouchPanelGeometry[2];

        private static bool mouseWasDown;
        private static bool mouseStartedOnUi;
        private static Vector2 lastMousePos;
        private static bool initialized;

        internal static bool AdvertiseWake { get; private set; }

        internal static ulong GetPanelMask(int playerIndex)
        {
            return (uint)playerIndex < PanelMasks.Length ? PanelMasks[playerIndex] : 0UL;
        }

        internal static ulong GetPanelMask(MouseTouchPanel panel)
        {
            if (panel == null || LauncherBootstrap.PanelOpen)
                return 0UL;
            for (int index = 0; index < 2; index++)
            {
                if (InputManager.MouseTouchPanel[index] == panel)
                    return PanelMasks[index];
            }
            return 0UL;
        }

        internal static int GetRingButtons(int playerIndex)
        {
            return (uint)playerIndex < RingButtonMasks.Length ? RingButtonMasks[playerIndex] : 0;
        }

        internal static void Clear()
        {
            PanelMasks[0] = 0UL;
            PanelMasks[1] = 0UL;
            RingButtonMasks[0] = 0;
            RingButtonMasks[1] = 0;
            AdvertiseWake = false;
            mouseWasDown = false;
            mouseStartedOnUi = false;
            for (int index = 0; index < MaxFingers; index++)
                Fingers[index].Active = false;
        }

        internal static void Poll()
        {
            if (!initialized)
            {
                Input.multiTouchEnabled = true;
                initialized = true;
            }

            PanelMasks[0] = 0UL;
            PanelMasks[1] = 0UL;
            RingButtonMasks[0] = 0;
            RingButtonMasks[1] = 0;
            AdvertiseWake = false;

            if (LauncherBootstrap.PanelOpen)
            {
                Clear();
                return;
            }

            Camera camera = Camera.main;
            if (camera == null)
                return;

            bool dualLayout = CabinetViewport.Mode == CabinetViewport.Layout.Dual;
            int activePanelCount = dualLayout ? 2 : 1;
            FrameGeometries[0] = TouchPanelGeometry.For(0, InputManager.MouseTouchPanel[0]);
            FrameGeometries[1] = dualLayout ? TouchPanelGeometry.For(1, InputManager.MouseTouchPanel[1]) : null;

            bool inGameplay = GameManager.IsInGame;
            float baseRadius = Mathf.Clamp(LauncherSettings.Active.TouchRadius, 16, 56);
            float worldPerPixel = ComputeWorldPerPixel(camera, dualLayout);
            bool freshNonUiTap = false;

            for (int slotIndex = 0; slotIndex < MaxFingers; slotIndex++)
                Fingers[slotIndex].SeenThisFrame = false;

            int touchCount = Input.touchCount;
            for (int touchIndex = 0; touchIndex < touchCount; touchIndex++)
            {
                Touch touch = Input.GetTouch(touchIndex);
                int slotIndex = FindFingerSlot(touch.fingerId);
                bool wasTracked = slotIndex >= 0;

                if (touch.phase == TouchPhase.Canceled)
                {
                    if (wasTracked)
                        Fingers[slotIndex].Active = false;
                    continue;
                }

                if (touch.phase == TouchPhase.Ended)
                {
                    if (!wasTracked)
                    {
                        if (!IsPointerOverOverlayUi(touch.position))
                        {
                            freshNonUiTap = true;
                            float radius = ComputeTouchRadius(baseRadius, touch.radius, worldPerPixel);
                            SamplePointer(camera, FrameGeometries, activePanelCount, dualLayout, inGameplay, touch.position, false, default, radius, true);
                        }
                    }
                    else
                    {
                        var slot = Fingers[slotIndex];
                        Fingers[slotIndex].Active = false;
                        if (!slot.StartedOnUi && inGameplay &&
                            Vector2.Distance(slot.LastScreenPos, touch.position) > FastLiftSweepThresholdPx)
                        {
                            float radius = ComputeTouchRadius(baseRadius, touch.radius, worldPerPixel);
                            SamplePointer(camera, FrameGeometries, activePanelCount, dualLayout, true, touch.position, true, slot.LastScreenPos, radius, false);
                        }
                    }
                    continue;
                }

                if (!wasTracked || touch.phase == TouchPhase.Began)
                {
                    if (!wasTracked)
                        slotIndex = AllocateFingerSlot(touch.fingerId);
                    bool overUi = IsPointerOverOverlayUi(touch.position);
                    Fingers[slotIndex] = new FingerSlot
                    {
                        Active = true,
                        SeenThisFrame = true,
                        StartedOnUi = overUi,
                        FingerId = touch.fingerId,
                        LastScreenPos = touch.position
                    };
                    if (!overUi)
                    {
                        freshNonUiTap = true;
                        float radius = ComputeTouchRadius(baseRadius, touch.radius, worldPerPixel);
                        SamplePointer(camera, FrameGeometries, activePanelCount, dualLayout, inGameplay, touch.position, false, default, radius, true);
                    }
                }
                else
                {
                    Vector2 previousPos = Fingers[slotIndex].LastScreenPos;
                    Fingers[slotIndex].SeenThisFrame = true;
                    Fingers[slotIndex].LastScreenPos = touch.position;
                    if (!Fingers[slotIndex].StartedOnUi)
                    {
                        float radius = ComputeTouchRadius(baseRadius, touch.radius, worldPerPixel);
                        SamplePointer(camera, FrameGeometries, activePanelCount, dualLayout, inGameplay, touch.position, inGameplay, previousPos, radius, true);
                    }
                }
            }

            for (int slotIndex = 0; slotIndex < MaxFingers; slotIndex++)
            {
                if (Fingers[slotIndex].Active && !Fingers[slotIndex].SeenThisFrame)
                    Fingers[slotIndex].Active = false;
            }

            if (touchCount > 0)
            {
                mouseWasDown = false;
                mouseStartedOnUi = false;
            }
            else
            {
                bool mouseHeld = Input.GetMouseButton(0);
                bool mouseTappedThisFrame = Input.GetMouseButtonDown(0);
                if (mouseHeld || mouseTappedThisFrame)
                {
                    Vector2 mousePos = Input.mousePosition;
                    if (!mouseWasDown)
                    {
                        mouseStartedOnUi = IsPointerOverOverlayUi(mousePos);
                        mouseWasDown = mouseHeld;
                        lastMousePos = mousePos;
                        if (!mouseStartedOnUi)
                        {
                            freshNonUiTap = true;
                            float radius = Mathf.Min(baseRadius, 24f);
                            SamplePointer(camera, FrameGeometries, activePanelCount, dualLayout, inGameplay, mousePos, false, default, radius, true);
                        }
                    }
                    else
                    {
                        Vector2 previousPos = lastMousePos;
                        lastMousePos = mousePos;
                        mouseWasDown = mouseHeld;
                        if (!mouseStartedOnUi)
                        {
                            float radius = Mathf.Min(baseRadius, 24f);
                            SamplePointer(camera, FrameGeometries, activePanelCount, dualLayout, inGameplay, mousePos, inGameplay, previousPos, radius, true);
                        }
                    }
                }
                else
                {
                    mouseWasDown = false;
                    mouseStartedOnUi = false;
                }
            }

            if (freshNonUiTap && !inGameplay && RingButtonMasks[0] == 0 && RingButtonMasks[1] == 0 && IsAdvertiseActive())
                AdvertiseWake = true;
        }

        private static void SamplePointer(
            Camera camera,
            TouchPanelGeometry[] geometries,
            int activePanelCount,
            bool dualLayout,
            bool inGameplay,
            Vector2 screenPos,
            bool sweepFromPrevious,
            Vector2 previousScreenPos,
            float fingerRadius,
            bool includeSweepStart)
        {
            if (!dualLayout && CabinetViewport.Mode == CabinetViewport.Layout.Full &&
                CabinetViewport.UpperPixelRect.Contains(screenPos))
            {
                return;
            }

            for (int playerIndex = 0; playerIndex < activePanelCount; playerIndex++)
            {
                var geometry = geometries[playerIndex];
                if (geometry == null)
                    continue;
                if (!geometry.TryScreenToLocal(camera, screenPos, out Vector2 localPos))
                    continue;

                if (inGameplay)
                {
                    ulong mask;
                    if (sweepFromPrevious && geometry.TryScreenToLocal(camera, previousScreenPos, out Vector2 prevLocal))
                        mask = geometry.SampleSegmentGameplay(prevLocal, localPos, fingerRadius, true, dualLayout, includeSweepStart);
                    else
                        mask = geometry.SampleGameplay(localPos, fingerRadius, true, dualLayout);
                    PanelMasks[playerIndex] |= mask;
                }
                else
                {
                    ulong mask = geometry.SampleMenu(localPos, fingerRadius, dualLayout, out int ringButton);
                    PanelMasks[playerIndex] |= mask;
                    if (ringButton >= 0)
                        RingButtonMasks[playerIndex] |= 1 << ringButton;
                }
            }
        }

        private static float ComputeWorldPerPixel(Camera camera, bool dualLayout)
        {
            float rectHeight = camera.pixelRect.height;
            if (rectHeight <= 1f)
                return 1f;
            return (dualLayout ? 1920f : 1080f) / rectHeight;
        }

        private static float ComputeTouchRadius(float baseRadius, float hardwareRadiusPx, float worldPerPixel)
        {
            if (hardwareRadiusPx <= 1f)
                return baseRadius;
            float hardwareWorldRadius = hardwareRadiusPx * worldPerPixel;
            return Mathf.Clamp(Mathf.Max(baseRadius, hardwareWorldRadius * 0.75f), baseRadius, baseRadius * 1.45f);
        }

        private static bool IsPointerOverOverlayUi(Vector2 screenPos)
        {
            return LauncherUI.IsScreenPointOverCornerButton(screenPos);
        }

        private static bool IsAdvertiseActive()
        {
            if (GameManager.IsAdvDemo)
                return true;
            return Object.FindAnyObjectByType<AdvertiseMonitor>() != null;
        }

        private static int FindFingerSlot(int fingerId)
        {
            for (int index = 0; index < MaxFingers; index++)
            {
                if (Fingers[index].Active && Fingers[index].FingerId == fingerId)
                    return index;
            }
            return -1;
        }

        private static int AllocateFingerSlot(int fingerId)
        {
            for (int index = 0; index < MaxFingers; index++)
            {
                if (!Fingers[index].Active)
                    return index;
            }
            return 0;
        }
    }
}
