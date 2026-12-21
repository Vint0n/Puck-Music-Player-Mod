using System;
using PuckMusicPlayer.Player.Audio;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The equalizer graph, like Spotify's: a smooth curve through a dot per band, 60 Hz to
    /// 15 kHz, filled underneath. Drag a dot (or anywhere in its column) up or down, ±12 dB.
    /// </summary>
    internal sealed class EqualizerView : VisualElement
    {
        private const float LeftPad = 52f;
        private const float RightPad = 20f;
        private const float TopPad = 14f;
        private const float BottomPad = 30f;
        private const float DotRadius = 6f;

        private static readonly string[] BandLabels = { "60Hz", "150Hz", "400Hz", "1KHz", "2.4KHz", "15KHz" };

        private readonly Func<float[]> getBands;
        private readonly Action<int, float> onDrag;
        private readonly Action onDragEnd;
        private int dragging = -1;
        private int hover = -1;

        /// <param name="getBands">The current band gains, read on every repaint.</param>
        /// <param name="onDrag">A band moved while dragging: apply it right away (no saving).</param>
        /// <param name="onDragEnd">The drag ended: save.</param>
        public EqualizerView(Func<float[]> getBands, Action<int, float> onDrag, Action onDragEnd)
        {
            this.getBands = getBands;
            this.onDrag = onDrag;
            this.onDragEnd = onDragEnd;
            style.height = 230;
            style.marginTop = 8;
            generateVisualContent += Draw;

            AddLabel("+12dB", 0, TopPad - 8, TextAnchor.UpperLeft);
            AddLabel("-12dB", 0, 0, TextAnchor.LowerLeft, fromBottom: BottomPad - 8);
            for (int i = 0; i < BandLabels.Length; i++)
            {
                Label label = AddLabel(BandLabels[i], 0, 0, TextAnchor.LowerCenter, fromBottom: 2);
                label.style.width = 60;
                int band = i;
                RegisterCallback<GeometryChangedEvent>(_ => label.style.left = BandX(band, contentRect) - 30);
            }

            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());
            RegisterCallback<PointerLeaveEvent>(_ =>
            {
                if (hover >= 0)
                {
                    hover = -1;
                    MarkDirtyRepaint();
                }
            });
        }

        private Label AddLabel(string text, float left, float top, TextAnchor anchor, float fromBottom = -1)
        {
            Label label = Ui.Label(text, 12, bold: true, muted: true);
            label.style.position = Position.Absolute;
            label.style.left = left;
            if (fromBottom >= 0) label.style.bottom = fromBottom;
            else label.style.top = top;
            label.style.unityTextAlign = anchor;
            label.pickingMode = PickingMode.Ignore;
            Add(label);
            return label;
        }

        // ---------------------------------------------------------------- Geometry

        private static float Plot(Rect r, out float left, out float right, out float top, out float bottom)
        {
            left = r.xMin + LeftPad;
            right = r.xMax - RightPad;
            top = r.yMin + TopPad;
            bottom = r.yMax - BottomPad;
            return right - left;
        }

        private static float BandX(int band, Rect r)
        {
            float width = Plot(r, out float left, out _, out _, out _);
            return left + width * band / (EqualizerCurve.BandCount - 1);
        }

        private static float GainY(float db, Rect r)
        {
            Plot(r, out _, out _, out float top, out float bottom);
            float t = (EqualizerCurve.MaxGainDb - Mathf.Clamp(db, -EqualizerCurve.MaxGainDb, EqualizerCurve.MaxGainDb)) / (2 * EqualizerCurve.MaxGainDb);
            return top + (bottom - top) * t;
        }

        private static float YToGain(float y, Rect r)
        {
            Plot(r, out _, out _, out float top, out float bottom);
            float t = Mathf.Clamp01((y - top) / Math.Max(1f, bottom - top));
            return EqualizerCurve.MaxGainDb - t * 2 * EqualizerCurve.MaxGainDb;
        }

        // ---------------------------------------------------------------- Drawing

        private void Draw(MeshGenerationContext context)
        {
            Rect r = contentRect;
            if (r.width <= LeftPad + RightPad + 10 || r.height <= TopPad + BottomPad + 10) return;
            try
            {
                float[] bands = getBands() ?? new float[EqualizerCurve.BandCount];
                Painter2D p = context.painter2D;
                Plot(r, out float left, out float right, out float top, out float bottom);
                float zero = GainY(0, r);

                // Grid: a vertical line per band, and the 0 dB line.
                p.lineWidth = 1f;
                p.strokeColor = new Color(1f, 1f, 1f, 0.08f);
                for (int i = 0; i < EqualizerCurve.BandCount; i++)
                {
                    float x = BandX(i, r);
                    p.BeginPath();
                    p.MoveTo(new Vector2(x, top));
                    p.LineTo(new Vector2(x, bottom));
                    p.Stroke();
                }
                p.strokeColor = new Color(1f, 1f, 1f, 0.18f);
                p.BeginPath();
                p.MoveTo(new Vector2(left - 12, zero));
                p.LineTo(new Vector2(right + 12, zero));
                p.Stroke();

                // A smooth curve through the dots. The filters are tuned so the sound passes
                // through each dot too (EqualizerCurve), so this is what you hear.
                var dots = new Vector2[EqualizerCurve.BandCount];
                for (int i = 0; i < dots.Length; i++) dots[i] = new Vector2(BandX(i, r), GainY(bands[i], r));
                Vector2[] points = SmoothThrough(dots, 16);

                // Fill down to the bottom, then the line on top.
                p.fillColor = new Color(Ui.AccentColor.r, Ui.AccentColor.g, Ui.AccentColor.b, 0.22f);
                p.BeginPath();
                p.MoveTo(new Vector2(left, bottom));
                foreach (Vector2 point in points) p.LineTo(point);
                p.LineTo(new Vector2(right, bottom));
                p.ClosePath();
                p.Fill();

                p.strokeColor = Ui.AccentColor;
                p.lineWidth = 3f;
                p.lineJoin = LineJoin.Round;
                p.BeginPath();
                p.MoveTo(points[0]);
                for (int i = 1; i < points.Length; i++) p.LineTo(points[i]);
                p.Stroke();

                // A dot per band, at the band's own setting.
                for (int i = 0; i < EqualizerCurve.BandCount; i++)
                {
                    float radius = i == dragging || i == hover ? DotRadius + 2 : DotRadius;
                    p.fillColor = Color.white;
                    p.BeginPath();
                    p.Arc(new Vector2(BandX(i, r), GainY(bands[i], r)), radius, 0f, 360f);
                    p.Fill();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Could not draw the equalizer", e);
            }
        }

        /// <summary>
        /// Points along a monotone cubic through <paramref name="dots"/> (Fritsch-Carlson):
        /// smooth, through every dot, and never overshooting between two of them, so no
        /// spikes or dips that aren't there.
        /// </summary>
        internal static Vector2[] SmoothThrough(Vector2[] dots, int stepsPerSegment)
        {
            int n = dots.Length;
            if (n < 2) return (Vector2[])dots.Clone();
            var slopes = new float[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                float dx = dots[i + 1].x - dots[i].x;
                slopes[i] = dx != 0 ? (dots[i + 1].y - dots[i].y) / dx : 0f;
            }
            var tangents = new float[n];
            tangents[0] = slopes[0];
            tangents[n - 1] = slopes[n - 2];
            for (int i = 1; i < n - 1; i++)
            {
                tangents[i] = slopes[i - 1] * slopes[i] <= 0 ? 0f : (slopes[i - 1] + slopes[i]) / 2;
            }
            for (int i = 0; i < n - 1; i++)
            {
                if (slopes[i] == 0)
                {
                    tangents[i] = 0;
                    tangents[i + 1] = 0;
                    continue;
                }
                float a = tangents[i] / slopes[i], b = tangents[i + 1] / slopes[i];
                float h = a * a + b * b;
                if (h > 9)
                {
                    float t = 3 / Mathf.Sqrt(h);
                    tangents[i] = t * a * slopes[i];
                    tangents[i + 1] = t * b * slopes[i];
                }
            }

            var points = new Vector2[(n - 1) * stepsPerSegment + 1];
            int k = 0;
            for (int i = 0; i < n - 1; i++)
            {
                float dx = dots[i + 1].x - dots[i].x;
                for (int step = 0; step < stepsPerSegment; step++)
                {
                    float t = (float)step / stepsPerSegment;
                    float t2 = t * t, t3 = t2 * t;
                    float y = (2 * t3 - 3 * t2 + 1) * dots[i].y + (t3 - 2 * t2 + t) * dx * tangents[i]
                        + (-2 * t3 + 3 * t2) * dots[i + 1].y + (t3 - t2) * dx * tangents[i + 1];
                    points[k++] = new Vector2(dots[i].x + dx * t, y);
                }
            }
            points[k] = dots[n - 1];
            return points;
        }

        // ---------------------------------------------------------------- Dragging

        /// <summary>
        /// The band to grab: the dot under the pointer if there is one (dots can be close
        /// together on a narrow window), otherwise the band whose column the pointer is in.
        /// </summary>
        private int BandNear(Vector2 local, float reach)
        {
            Rect r = contentRect;
            float[] bands = getBands() ?? new float[EqualizerCurve.BandCount];
            int best = -1;
            float bestDistance = DotRadius + 10f;
            for (int i = 0; i < EqualizerCurve.BandCount; i++)
            {
                float distance = Vector2.Distance(local, new Vector2(BandX(i, r), GainY(bands[i], r)));
                if (distance < bestDistance)
                {
                    best = i;
                    bestDistance = distance;
                }
            }
            if (best >= 0) return best;

            // Half the gap between columns, so every point belongs to exactly one band.
            float column = Math.Min(reach, (BandX(1, r) - BandX(0, r)) / 2);
            bestDistance = column;
            for (int i = 0; i < EqualizerCurve.BandCount; i++)
            {
                float dx = Math.Abs(local.x - BandX(i, r));
                if (dx < bestDistance)
                {
                    best = i;
                    bestDistance = dx;
                }
            }
            return best;
        }

        private void OnPointerDown(PointerDownEvent e)
        {
            if (e.button != 0) return;
            // Grab the band whose column was clicked, not just its dot: easier to hit.
            int band = BandNear(e.localPosition, 40f);
            if (band < 0) return;
            dragging = band;
            this.CapturePointer(e.pointerId);
            Ui.Safe(() => onDrag(band, YToGain(e.localPosition.y, contentRect)));
            MarkDirtyRepaint();
            e.StopPropagation();
        }

        private void OnPointerMove(PointerMoveEvent e)
        {
            if (dragging >= 0 && this.HasPointerCapture(e.pointerId))
            {
                int band = dragging;
                Ui.Safe(() => onDrag(band, YToGain(e.localPosition.y, contentRect)));
                MarkDirtyRepaint();
                return;
            }
            int near = BandNear(e.localPosition, 40f);
            if (near != hover)
            {
                hover = near;
                MarkDirtyRepaint();
            }
        }

        private void OnPointerUp(PointerUpEvent e)
        {
            if (dragging < 0) return;
            if (this.HasPointerCapture(e.pointerId)) this.ReleasePointer(e.pointerId);
            EndDrag();
        }

        private void EndDrag()
        {
            if (dragging < 0) return;
            dragging = -1;
            MarkDirtyRepaint();
            Ui.Safe(onDragEnd);
        }
    }
}
