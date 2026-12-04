using Manager;
using Maimai.CrossPlatform.Launcher;
using UnityEngine;
using UnityEngine.UI;

namespace Maimai.CrossPlatform.Controls
{
    internal enum TouchOverlayMode
    {
        Off = 0,
        Active = 1,
        Grid = 2
    }

    internal sealed class TouchOverlay : MonoBehaviour
    {
        private sealed class SensorMeshGraphic : MaskableGraphic
        {
            private static readonly Color32 ActiveFill = new Color32(63, 224, 213, 72);
            private static readonly Color32 ActiveEdge = new Color32(138, 245, 238, 185);
            private static readonly Color32 IdleEdge = new Color32(180, 226, 240, 56);

            private TouchOverlayMode mode;
            private ulong mask0, mask1;
            private bool dual;
            private Rect lastPixelRect;
            private readonly Vector2[] screenVertBuffer = new Vector2[16];

            internal void Refresh(TouchOverlayMode nextMode, ulong nextMask0, ulong nextMask1, bool nextDual, Camera camera)
            {
                Rect pixelRect = camera != null ? camera.pixelRect : default;
                bool changed = mode != nextMode || mask0 != nextMask0 || mask1 != nextMask1 ||
                               dual != nextDual || lastPixelRect != pixelRect;
                mode = nextMode;
                mask0 = nextMask0;
                mask1 = nextMask1;
                dual = nextDual;
                lastPixelRect = pixelRect;
                if (changed)
                    SetVerticesDirty();
            }

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                if (mode == TouchOverlayMode.Off)
                    return;
                Camera camera = Camera.main;
                if (camera == null)
                    return;

                RectTransform canvasRect = rectTransform;
                int panelCount = dual ? 2 : 1;
                float strokeWidth = Mathf.Clamp(Mathf.Min(Screen.width, Screen.height) * 0.0024f, 1.5f, 3.5f);

                for (int playerIndex = 0; playerIndex < panelCount; playerIndex++)
                {
                    var geometry = TouchPanelGeometry.For(playerIndex, InputManager.MouseTouchPanel[playerIndex]);
                    if (geometry == null || geometry.Sensors == null)
                        continue;
                    ulong activeMask = playerIndex == 0 ? mask0 : mask1;
                    if (mode == TouchOverlayMode.Active && activeMask == 0)
                        continue;

                    Transform panelTransform = geometry.Panel.transform;
                    for (int sensorIndex = 0; sensorIndex < geometry.Sensors.Length; sensorIndex++)
                    {
                        var sensor = geometry.Sensors[sensorIndex];
                        bool active = ((activeMask >> (int)sensor.Area) & 1UL) != 0;
                        if (!active && mode != TouchOverlayMode.Grid)
                            continue;

                        Vector2[] localVerts = sensor.Points;
                        int count = localVerts.Length;
                        if (count < 3 || count > screenVertBuffer.Length)
                            continue;

                        Vector2 centroid = Vector2.zero;
                        for (int vertIndex = 0; vertIndex < count; vertIndex++)
                        {
                            Vector3 world = panelTransform.TransformPoint(localVerts[vertIndex]);
                            Vector3 screen = camera.WorldToScreenPoint(world);
                            RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screen, null, out Vector2 uiPoint);
                            screenVertBuffer[vertIndex] = uiPoint;
                            centroid += uiPoint;
                        }
                        centroid /= count;

                        if (active)
                            AddFilledPolygon(vh, centroid, screenVertBuffer, count, ActiveFill);

                        AddPolygonOutline(vh, screenVertBuffer, count, strokeWidth, active ? ActiveEdge : IdleEdge);
                    }
                }
            }

            private static void AddFilledPolygon(VertexHelper vh, Vector2 center, Vector2[] verts, int count, Color32 color)
            {
                int baseIndex = vh.currentVertCount;
                vh.AddVert(center, color, Vector2.zero);
                for (int index = 0; index < count; index++)
                    vh.AddVert(verts[index], color, Vector2.zero);
                for (int index = 0; index < count; index++)
                {
                    int next = (index + 1) % count;
                    vh.AddTriangle(baseIndex, baseIndex + 1 + index, baseIndex + 1 + next);
                }
            }

            private static void AddPolygonOutline(VertexHelper vh, Vector2[] verts, int count, float thickness, Color32 color)
            {
                float half = thickness * 0.5f;
                for (int index = 0; index < count; index++)
                {
                    Vector2 start = verts[index];
                    Vector2 end = verts[(index + 1) % count];
                    Vector2 edge = end - start;
                    float length = edge.magnitude;
                    if (length <= 0.01f)
                        continue;
                    Vector2 normal = new Vector2(-edge.y, edge.x) * (half / length);
                    int baseIndex = vh.currentVertCount;
                    vh.AddVert(start - normal, color, Vector2.zero);
                    vh.AddVert(start + normal, color, Vector2.zero);
                    vh.AddVert(end + normal, color, Vector2.zero);
                    vh.AddVert(end - normal, color, Vector2.zero);
                    vh.AddTriangle(baseIndex, baseIndex + 1, baseIndex + 2);
                    vh.AddTriangle(baseIndex, baseIndex + 2, baseIndex + 3);
                }
            }
        }

        private static TouchOverlay instance;
        private SensorMeshGraphic graphic;

        internal static void EnsureInstalled()
        {
            if (instance != null)
                return;
            var host = new GameObject("Sinmai Touch Overlay");
            DontDestroyOnLoad(host);
            instance = host.AddComponent<TouchOverlay>();
        }

        private void Awake()
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 31000;

            var meshObject = new GameObject("Sensors", typeof(RectTransform));
            meshObject.transform.SetParent(transform, false);
            var rect = (RectTransform)meshObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            graphic = meshObject.AddComponent<SensorMeshGraphic>();
            graphic.raycastTarget = false;
        }

        private void LateUpdate()
        {
            if (graphic == null)
                return;
            if (LauncherBootstrap.PanelOpen)
            {
                graphic.Refresh(TouchOverlayMode.Off, 0UL, 0UL, false, null);
                return;
            }
            var mode = LauncherSettings.Active.TouchOverlay;
            if (mode == TouchOverlayMode.Off)
            {
                graphic.Refresh(TouchOverlayMode.Off, 0UL, 0UL, false, null);
                return;
            }
            graphic.Refresh(
                mode,
                TouchInputEngine.GetPanelMask(0),
                TouchInputEngine.GetPanelMask(1),
                CabinetViewport.Mode == CabinetViewport.Layout.Dual,
                Camera.main);
        }
    }
}
