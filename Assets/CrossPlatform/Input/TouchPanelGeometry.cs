using System.Collections.Generic;
using Manager;
using UnityEngine;

namespace Maimai.CrossPlatform.Controls
{
    internal sealed class TouchPanelGeometry
    {
        internal sealed class SensorPolygon
        {
            internal InputManager.TouchPanelArea Area;
            internal Vector2[] Points;
            internal float MinX, MinY, MaxX, MaxY;
        }

        private const float CircleRadius = 540f;
        private const float BezelInnerRadius = 455f;
        private const float BezelOuterRadius = 690f;

        private static readonly TouchPanelGeometry[] Cache = new TouchPanelGeometry[2];

        internal MouseTouchPanel Panel { get; private set; }
        internal RectTransform PanelRect { get; private set; }
        internal SensorPolygon[] Sensors { get; private set; }

        internal static TouchPanelGeometry For(int playerIndex, MouseTouchPanel panel)
        {
            if ((uint)playerIndex >= Cache.Length || panel == null)
                return null;
            var cached = Cache[playerIndex];
            if (cached != null && cached.Panel == panel && cached.Sensors != null && cached.Sensors.Length > 0)
                return cached;
            cached = Build(panel);
            Cache[playerIndex] = cached;
            return cached;
        }

        private static TouchPanelGeometry Build(MouseTouchPanel panel)
        {
            var panelRect = panel.transform as RectTransform;
            if (panelRect == null)
                return null;
            var buttons = panel.GetComponentsInChildren<MeshButton>(true);
            if (buttons == null || buttons.Length == 0)
                return null;

            var sensors = new List<SensorPolygon>(buttons.Length);
            for (int index = 0; index < buttons.Length; index++)
            {
                var button = buttons[index];
                if (button == null || button.GetTouchPanelArea >= InputManager.TouchPanelArea.Blank)
                    continue;
                var graphic = button.targetGraphic as CustomGraphic;
                if (graphic == null || graphic.vertex == null || graphic.vertex.Count < 3)
                    continue;

                graphic.raycastTarget = false;

                var childTransform = graphic.transform;
                var rawVerts = graphic.vertex;
                var points = new Vector2[rawVerts.Count];
                float minX = float.MaxValue, minY = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue;
                for (int vertIndex = 0; vertIndex < rawVerts.Count; vertIndex++)
                {
                    Vector3 worldPoint = childTransform.TransformPoint(rawVerts[vertIndex]);
                    Vector3 localPoint = panel.transform.InverseTransformPoint(worldPoint);
                    var point2D = new Vector2(localPoint.x, localPoint.y);
                    points[vertIndex] = point2D;
                    if (point2D.x < minX) minX = point2D.x;
                    if (point2D.y < minY) minY = point2D.y;
                    if (point2D.x > maxX) maxX = point2D.x;
                    if (point2D.y > maxY) maxY = point2D.y;
                }
                sensors.Add(new SensorPolygon
                {
                    Area = button.GetTouchPanelArea,
                    Points = points,
                    MinX = minX,
                    MinY = minY,
                    MaxX = maxX,
                    MaxY = maxY
                });
            }

            if (sensors.Count == 0)
                return null;

            return new TouchPanelGeometry
            {
                Panel = panel,
                PanelRect = panelRect,
                Sensors = sensors.ToArray()
            };
        }

        internal bool TryScreenToLocal(Camera camera, Vector2 screenPos, out Vector2 localPos)
        {
            localPos = default;
            if (camera == null || PanelRect == null)
                return false;
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(PanelRect, screenPos, camera, out localPos);
        }

        internal ulong SampleGameplay(Vector2 localPoint, float fingerRadius, bool allowOuterBezel, bool dualLayout)
        {
            if (dualLayout && (Mathf.Abs(localPoint.x) > CircleRadius || Mathf.Abs(localPoint.y) > CircleRadius))
                return 0;

            ulong mask = 0;
            float radiusSq = fingerRadius * fingerRadius;
            for (int index = 0; index < Sensors.Length; index++)
            {
                var sensor = Sensors[index];
                if (localPoint.x < sensor.MinX - fingerRadius || localPoint.x > sensor.MaxX + fingerRadius ||
                    localPoint.y < sensor.MinY - fingerRadius || localPoint.y > sensor.MaxY + fingerRadius)
                    continue;
                if (PointInPolygon(sensor.Points, localPoint) || DistanceToEdgesSquared(sensor.Points, localPoint) <= radiusSq)
                    mask |= 1UL << (int)sensor.Area;
            }

            if (allowOuterBezel && (mask & 0xFFUL) == 0 && TryResolveBezelOctant(localPoint, dualLayout, out int octant))
                mask |= 1UL << octant;

            return mask;
        }

        internal ulong SampleSegmentGameplay(Vector2 fromLocal, Vector2 toLocal, float fingerRadius, bool allowOuterBezel, bool dualLayout, bool includeStart = true)
        {
            ulong mask = SampleGameplay(toLocal, fingerRadius, allowOuterBezel, dualLayout);
            float distance = Vector2.Distance(fromLocal, toLocal);
            float stepSize = Mathf.Max(18f, fingerRadius * 0.7f);
            if (distance <= stepSize)
            {
                if (includeStart)
                    mask |= SampleGameplay(fromLocal, fingerRadius, allowOuterBezel, dualLayout);
                return mask;
            }

            int steps = Mathf.Clamp(Mathf.CeilToInt(distance / stepSize), 2, 16);
            int firstStep = includeStart ? 0 : Mathf.Max(1, steps / 3);
            for (int step = firstStep; step < steps; step++)
            {
                float t = step / (float)steps;
                Vector2 sample = Vector2.Lerp(fromLocal, toLocal, t);
                mask |= SampleGameplay(sample, fingerRadius, allowOuterBezel, dualLayout);
            }
            return mask;
        }

        internal ulong SampleMenu(Vector2 localPoint, float fingerRadius, bool dualLayout, out int ringButton)
        {
            ringButton = -1;
            if (dualLayout && (Mathf.Abs(localPoint.x) > CircleRadius || Mathf.Abs(localPoint.y) > CircleRadius))
                return 0;

            for (int index = 0; index < Sensors.Length; index++)
            {
                var sensor = Sensors[index];
                if (localPoint.x < sensor.MinX || localPoint.x > sensor.MaxX ||
                    localPoint.y < sensor.MinY || localPoint.y > sensor.MaxY)
                    continue;
                if (PointInPolygon(sensor.Points, localPoint))
                {
                    if (sensor.Area <= InputManager.TouchPanelArea.A8)
                        ringButton = (int)sensor.Area;
                    return 1UL << (int)sensor.Area;
                }
            }

            float bestDistSq = fingerRadius * fingerRadius;
            InputManager.TouchPanelArea bestArea = InputManager.TouchPanelArea.End;
            for (int index = 0; index < Sensors.Length; index++)
            {
                var sensor = Sensors[index];
                if (localPoint.x < sensor.MinX - fingerRadius || localPoint.x > sensor.MaxX + fingerRadius ||
                    localPoint.y < sensor.MinY - fingerRadius || localPoint.y > sensor.MaxY + fingerRadius)
                    continue;
                float distSq = DistanceToEdgesSquared(sensor.Points, localPoint);
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    bestArea = sensor.Area;
                }
            }

            if (bestArea < InputManager.TouchPanelArea.Blank)
            {
                if (bestArea <= InputManager.TouchPanelArea.A8)
                    ringButton = (int)bestArea;
                return 1UL << (int)bestArea;
            }

            if (TryResolveBezelOctant(localPoint, dualLayout, out int octant))
            {
                ringButton = octant;
                return 1UL << octant;
            }

            return 0;
        }

        private static bool TryResolveBezelOctant(Vector2 localPoint, bool dualLayout, out int octant)
        {
            octant = -1;
            if (dualLayout)
            {
                if (Mathf.Abs(localPoint.x) > CircleRadius || Mathf.Abs(localPoint.y) > CircleRadius)
                    return false;
            }
            else if (CabinetViewport.Mode == CabinetViewport.Layout.Full && localPoint.y > CircleRadius + 16f)
            {
                return false;
            }

            float radiusSq = localPoint.sqrMagnitude;
            if (radiusSq < BezelInnerRadius * BezelInnerRadius || radiusSq > BezelOuterRadius * BezelOuterRadius)
                return false;

            float cwDegrees = Mathf.Atan2(localPoint.x, localPoint.y) * Mathf.Rad2Deg;
            if (cwDegrees < 0f)
                cwDegrees += 360f;
            octant = Mathf.FloorToInt(cwDegrees / 45f) & 7;
            return true;
        }

        private static bool PointInPolygon(Vector2[] polygon, Vector2 point)
        {
            bool inside = false;
            int count = polygon.Length;
            Vector2 prev = polygon[count - 1];
            for (int index = 0; index < count; index++)
            {
                Vector2 curr = polygon[index];
                if (((curr.y > point.y) != (prev.y > point.y)) &&
                    (point.x - curr.x < (point.y - curr.y) * (prev.x - curr.x) / (prev.y - curr.y)))
                {
                    inside = !inside;
                }
                prev = curr;
            }
            return inside;
        }

        private static float DistanceToEdgesSquared(Vector2[] polygon, Vector2 point)
        {
            float minDistSq = float.MaxValue;
            int count = polygon.Length;
            Vector2 prev = polygon[count - 1];
            for (int index = 0; index < count; index++)
            {
                Vector2 curr = polygon[index];
                float distSq = DistancePointToSegmentSquared(point, prev, curr);
                if (distSq < minDistSq)
                    minDistSq = distSq;
                prev = curr;
            }
            return minDistSq;
        }

        private static float DistancePointToSegmentSquared(Vector2 point, Vector2 start, Vector2 end)
        {
            float dx = end.x - start.x;
            float dy = end.y - start.y;
            float lenSq = dx * dx + dy * dy;
            if (lenSq <= 1e-6f)
            {
                float px = point.x - start.x;
                float py = point.y - start.y;
                return px * px + py * py;
            }
            float t = ((point.x - start.x) * dx + (point.y - start.y) * dy) / lenSq;
            if (t < 0f) t = 0f;
            else if (t > 1f) t = 1f;
            float projX = start.x + t * dx;
            float projY = start.y + t * dy;
            float rx = point.x - projX;
            float ry = point.y - projY;
            return rx * rx + ry * ry;
        }
    }
}
