using Manager;
using UnityEngine;

namespace Maimai.CrossPlatform.Controls
{
    internal static class CabinetViewport
    {
        internal enum Layout { Full, Circle, Dual }
        internal static Layout Mode { get; private set; }
        internal static Rect UpperPixelRect { get; private set; }
        private static int width, height;
        private static Rect lastSafeArea;
        private static Camera activeCamera, upper;

        internal static void Select(Layout layout)
        {
            Mode = layout;
            width = -1;
        }

        internal static void Update()
        {
            Camera camera = Camera.main;
            var panel = InputManager.MouseTouchPanel[0];
            if (!camera || !panel) return;
            bool toggle = Input.GetKeyDown(KeyCode.F6);
#if UNITY_STANDALONE
            toggle |= PlaythroughInput.ToggleView;
#endif
            Rect safeArea = Screen.safeArea;
            if (safeArea.width <= 0 || safeArea.height <= 0)
                safeArea = new Rect(0, 0, Screen.width, Screen.height);
            if (!toggle && activeCamera == camera && width == Screen.width && height == Screen.height && lastSafeArea == safeArea) return;
            if (toggle) Mode = (Layout)(((int)Mode + 1) % 3);
            if (activeCamera != camera)
            {
                var background = new GameObject("Cabinet letterbox").AddComponent<Camera>();
                background.transform.SetParent(camera.transform, false);
                background.depth = camera.depth - 1;
                background.cullingMask = 0;
                background.clearFlags = CameraClearFlags.SolidColor;
                background.backgroundColor = Color.black;
                upper = new GameObject("1P upper monitor").AddComponent<Camera>();
                upper.CopyFrom(camera);
                upper.transform.SetParent(camera.transform, false);
                upper.depth = camera.depth + 1;
                activeCamera = camera;
            }
            width = Screen.width;
            height = Screen.height;
            lastSafeArea = safeArea;
            bool dual = Mode == Layout.Dual;
            bool full = Mode == Layout.Full;
            float worldWidth = dual ? 2160 : 1080;
            float lowerHeight = dual ? 1920 : 1080;
            float totalHeight = lowerHeight + (full ? 450 : 0);
            float scale = Mathf.Min(safeArea.width / worldWidth, safeArea.height / totalHeight);
            var frame = new Rect(safeArea.x + (safeArea.width - worldWidth * scale) / 2,
                safeArea.y + (safeArea.height - totalHeight * scale) / 2, worldWidth * scale, lowerHeight * scale);
            var center = dual ? Vector3.zero : panel.transform.position;
            camera.transform.position = new Vector3(center.x, center.y, camera.transform.position.z);
            camera.pixelRect = frame;
            camera.aspect = worldWidth / lowerHeight;
            camera.orthographicSize = lowerHeight / 2;
            upper.enabled = full;
            if (full)
            {
                upper.transform.position = new Vector3(center.x, 960 - 225, camera.transform.position.z);
                UpperPixelRect = new Rect(frame.x, frame.yMax, frame.width, 450 * scale);
                upper.pixelRect = UpperPixelRect;
                upper.aspect = 1080f / 450;
                upper.orthographicSize = 225;
            }
            else
            {
                UpperPixelRect = default;
            }
            Shader.SetGlobalFloat("_CabinetSingleView", dual ? 0 : 1);
#if UNITY_STANDALONE
            PlaythroughInput.CheckPanels(dual);
#endif
        }
    }
}
