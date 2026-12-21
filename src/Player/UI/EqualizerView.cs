using System;
using PuckMusicPlayer.Player.Audio;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The equalizer graph, like Spotify's: the actual response curve from 60 Hz to 15 kHz,
    /// filled underneath, with a dot per band that you drag up or down (±12 dB).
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

        /// <summary>
        /// The x axis is evenly spaced by band, like Spotify's, so between two bands the
        /// frequency is interpolated on a log scale.
        /// </summary>
        private static double XToFrequency(float x, Rect r)
        {
            float width = Plot(r, out float left, out _, out _, out _);
            float position = Mathf.Clamp((x - left) / Math.Max(1f, width), 0f, 1f) * (EqualizerCurve.BandCount - 1);
            int band = Math.Min(EqualizerCurve.BandCount - 2, (int)position);
            double fraction = position - band;
            double lo = Math.Log(EqualizerCurve.Frequencies[band]);
            double hi = Math.Log(EqualizerCurve.Frequencies[band + 1]);
            return Math.Exp(lo + (hi - lo) * fraction);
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

                // The real response, sampled across the width (any rate works for drawing).
                EqualizerCurve curve = EqualizerCurve.Create(48000, bands);
                int samples = Math.Max(24, (int)((right - left) / 4));
                var points = new Vector2[samples + 1];
                for (int i = 0; i <= samples; i++)
                {
                    float x = left + (right - left) * i / samples;
                    points[i] = new Vector2(x, GainY((float)curve.ResponseDb(XToFrequency(x, r)), r));
                }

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

        // ---------------------------------------------------------------- Dragging

        private int BandNear(Vector2 local, float reach)
        {
            Rect r = contentRect;
            float[] bands = getBands() ?? new float[EqualizerCurve.BandCount];
            int best = -1;
            float bestDistance = reach;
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
            int band = BandNear(e.localPosition, 30f);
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
            int near = BandNear(e.localPosition, 30f);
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
