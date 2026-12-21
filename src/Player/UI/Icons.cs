using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    public enum IconKind
    {
        Play,
        Pause,
        Next,
        Previous,
        Shuffle,
        Loop,
        LoopOne,
        Link,
        Plus,
        Close,
        Menu,
        Trash,
        Folder,
        Settings,
        Music,
        Up,
        Down,
        Edit,
        Check,
        Keyboard,
        Share,
        Download,
        Volume,
        VolumeLow,
        VolumeMute,
        Image,
        Queue,
        Palette,
    }

    /// <summary>
    /// Player icons drawn as vectors with UI Toolkit's Painter2D, so they are crisp at any UI scale and need
    /// no image files (the mod must stay one DLL). Each icon is designed on a 24 x 24 grid.
    /// </summary>
    internal static class Icons
    {
        /// <summary>An element that draws one icon, filling its own size.</summary>
        public class IconElement : VisualElement
        {
            private IconKind kind;
            private Color color;

            public IconElement(IconKind kind, Color color)
            {
                this.kind = kind;
                this.color = color;
                pickingMode = PickingMode.Ignore;
                generateVisualContent += Draw;
            }

            public IconKind Kind
            {
                get => kind;
                set
                {
                    if (kind != value)
                    {
                        kind = value;
                        MarkDirtyRepaint();
                    }
                }
            }

            public Color Color
            {
                get => color;
                set
                {
                    if (color != value)
                    {
                        color = value;
                        MarkDirtyRepaint();
                    }
                }
            }

            private void Draw(MeshGenerationContext context)
            {
                Rect rect = contentRect;
                if (rect.width <= 0f || rect.height <= 0f)
                {
                    return;
                }
                try
                {
                    Icons.Draw(context.painter2D, kind, color, rect);
                }
                catch (Exception e)
                {
                    Plugin.Log.Exception("Could not draw icon " + kind, e);
                }
            }
        }

        /// <summary>
        /// A round icon button, like a media player's. <paramref name="active"/> paints the icon in the accent color
        /// (for shuffle and loop). <paramref name="primary"/> makes the big white play button.
        /// </summary>
        public static Button Button(IconKind kind, Action onClick, string tooltip = null, float size = 32f,
            bool active = false, bool primary = false)
        {
            Color iconColor = primary ? Ui.WindowColorOpaque : active ? Ui.AccentColor : Ui.TextColor;
            // The big play button is a circle in the text color, with the icon cut out in the window color.
            Color normal = primary ? Ui.TextColor : Color.clear;
            Color hover = primary ? Color.Lerp(Ui.TextColor, Ui.WindowColorOpaque, 0.12f) : Ui.ButtonHoverColor;

            Button button = new Button(() => Ui.Safe(onClick)) { text = string.Empty, tooltip = tooltip };
            Ui.AttachHint(button);
            IStyle style = button.style;
            style.width = size;
            style.height = size;
            style.minWidth = size;
            style.flexShrink = 0;
            style.backgroundColor = normal;
            Ui.SetBorder(style, 0f, Color.clear);
            Ui.SetRadius(style, size / 2f);
            Ui.SetPadding(style, 0f);
            style.marginLeft = 2;
            style.marginRight = 2;
            style.marginTop = 0;
            style.marginBottom = 0;
            style.alignItems = Align.Center;
            style.justifyContent = Justify.Center;

            IconElement icon = new IconElement(kind, iconColor);
            float iconSize = Mathf.Round(size * (primary ? 0.5f : 0.6f));
            icon.style.width = iconSize;
            icon.style.height = iconSize;
            button.Add(icon);

            if (active)
            {
                // A small dot under an active toggle, like Spotify's shuffle and repeat.
                VisualElement dot = new VisualElement { pickingMode = PickingMode.Ignore };
                dot.style.position = Position.Absolute;
                dot.style.width = 4;
                dot.style.height = 4;
                dot.style.bottom = 1;
                dot.style.left = size / 2f - 2f;
                dot.style.backgroundColor = Ui.AccentColor;
                Ui.SetRadius(dot.style, 2f);
                button.Add(dot);
            }

            button.RegisterCallback<PointerEnterEvent>(_ => button.style.backgroundColor = hover);
            button.RegisterCallback<PointerLeaveEvent>(_ => button.style.backgroundColor = normal);
            return button;
        }

        /// <summary>A plain icon, for decoration such as an empty cover.</summary>
        public static IconElement Image(IconKind kind, Color color, float size)
        {
            IconElement icon = new IconElement(kind, color);
            icon.style.width = size;
            icon.style.height = size;
            return icon;
        }

        // ---------------------------------------------------------------- Drawing

        private static void Draw(Painter2D p, IconKind kind, Color color, Rect rect)
        {
            float scale = Mathf.Min(rect.width, rect.height) / 24f;
            Vector2 origin = new Vector2(rect.x + (rect.width - 24f * scale) / 2f, rect.y + (rect.height - 24f * scale) / 2f);
            Vector2 P(float x, float y) => origin + new Vector2(x, y) * scale;

            p.fillColor = color;
            p.strokeColor = color;
            p.lineWidth = 2f * scale;
            p.lineCap = LineCap.Round;
            p.lineJoin = LineJoin.Round;

            switch (kind)
            {
                case IconKind.Play:
                    Polygon(p, P(7, 4), P(20, 12), P(7, 20));
                    break;

                case IconKind.Pause:
                    RoundRect(p, P(6, 4), P(10, 20), 1f * scale, fill: true);
                    RoundRect(p, P(14, 4), P(18, 20), 1f * scale, fill: true);
                    break;

                case IconKind.Next:
                    Polygon(p, P(5, 5), P(15, 12), P(5, 19));
                    RoundRect(p, P(16, 5), P(19, 19), 1f * scale, fill: true);
                    break;

                case IconKind.Previous:
                    Polygon(p, P(19, 5), P(9, 12), P(19, 19));
                    RoundRect(p, P(5, 5), P(8, 19), 1f * scale, fill: true);
                    break;

                case IconKind.Shuffle:
                    p.BeginPath();
                    p.MoveTo(P(3, 7));
                    p.LineTo(P(7, 7));
                    p.BezierCurveTo(P(12, 7), P(12, 17), P(17, 17));
                    p.LineTo(P(20, 17));
                    p.MoveTo(P(3, 17));
                    p.LineTo(P(7, 17));
                    p.BezierCurveTo(P(12, 17), P(12, 7), P(17, 7));
                    p.LineTo(P(20, 7));
                    p.Stroke();
                    Arrowhead(p, P(20, 7), P(17, 4), P(17, 10));
                    Arrowhead(p, P(20, 17), P(17, 14), P(17, 20));
                    break;

                case IconKind.Loop:
                case IconKind.LoopOne:
                    // A rounded loop with arrows on its top and bottom runs.
                    p.BeginPath();
                    p.MoveTo(P(14, 6));
                    p.LineTo(P(17, 6));
                    p.ArcTo(P(21, 6), P(21, 10), 4f * scale);
                    p.LineTo(P(21, 14));
                    p.ArcTo(P(21, 18), P(17, 18), 4f * scale);
                    p.LineTo(P(10, 18));
                    p.MoveTo(P(10, 18));
                    p.LineTo(P(7, 18));
                    p.ArcTo(P(3, 18), P(3, 14), 4f * scale);
                    p.LineTo(P(3, 10));
                    p.ArcTo(P(3, 6), P(7, 6), 4f * scale);
                    p.LineTo(P(14, 6));
                    p.Stroke();
                    Arrowhead(p, P(14, 6), P(11, 3), P(11, 9));
                    Arrowhead(p, P(10, 18), P(13, 15), P(13, 21));
                    if (kind == IconKind.LoopOne)
                    {
                        // A "1" in the middle.
                        p.lineWidth = 1.8f * scale;
                        p.BeginPath();
                        p.MoveTo(P(11, 10.5f));
                        p.LineTo(P(12.5f, 9.5f));
                        p.LineTo(P(12.5f, 14.5f));
                        p.Stroke();
                    }
                    break;

                case IconKind.Link:
                    p.BeginPath();
                    p.MoveTo(P(11, 5));
                    p.LineTo(P(6, 5));
                    p.ArcTo(P(4, 5), P(4, 7), 2f * scale);
                    p.LineTo(P(4, 18));
                    p.ArcTo(P(4, 20), P(6, 20), 2f * scale);
                    p.LineTo(P(17, 20));
                    p.ArcTo(P(19, 20), P(19, 18), 2f * scale);
                    p.LineTo(P(19, 13));
                    p.MoveTo(P(14, 4));
                    p.LineTo(P(20, 4));
                    p.LineTo(P(20, 10));
                    p.MoveTo(P(20, 4));
                    p.LineTo(P(11, 13));
                    p.Stroke();
                    break;

                case IconKind.Plus:
                    Lines(p, P(12, 5), P(12, 19), P(5, 12), P(19, 12));
                    break;

                case IconKind.Close:
                    Lines(p, P(6, 6), P(18, 18), P(18, 6), P(6, 18));
                    break;

                case IconKind.Menu:
                    Lines(p, P(4, 7), P(20, 7), P(4, 12), P(20, 12), P(4, 17), P(20, 17));
                    break;

                case IconKind.Trash:
                    Lines(p, P(4, 7), P(20, 7), P(10, 4), P(14, 4));
                    p.BeginPath();
                    p.MoveTo(P(6, 7));
                    p.LineTo(P(7, 19));
                    p.ArcTo(P(7.2f, 21), P(9, 21), 2f * scale);
                    p.LineTo(P(15, 21));
                    p.ArcTo(P(16.8f, 21), P(17, 19), 2f * scale);
                    p.LineTo(P(18, 7));
                    p.Stroke();
                    Lines(p, P(10, 11), P(10, 17), P(14, 11), P(14, 17));
                    break;

                case IconKind.Folder:
                    p.BeginPath();
                    p.MoveTo(P(3, 7));
                    p.LineTo(P(3, 18));
                    p.ArcTo(P(3, 20), P(5, 20), 2f * scale);
                    p.LineTo(P(19, 20));
                    p.ArcTo(P(21, 20), P(21, 18), 2f * scale);
                    p.LineTo(P(21, 9));
                    p.ArcTo(P(21, 7), P(19, 7), 2f * scale);
                    p.LineTo(P(12, 7));
                    p.LineTo(P(10, 4));
                    p.LineTo(P(5, 4));
                    p.ArcTo(P(3, 4), P(3, 6), 2f * scale);
                    p.ClosePath();
                    p.Stroke();
                    break;

                case IconKind.Settings:
                    // A gear: a ring with eight teeth.
                    p.BeginPath();
                    p.Arc(P(12, 12), 5f * scale, Angle.Degrees(0f), Angle.Degrees(360f));
                    p.Stroke();
                    p.BeginPath();
                    p.Arc(P(12, 12), 1.8f * scale, Angle.Degrees(0f), Angle.Degrees(360f));
                    p.Fill();
                    p.lineWidth = 2.6f * scale;
                    p.BeginPath();
                    for (int i = 0; i < 8; i++)
                    {
                        float angle = i * Mathf.PI / 4f;
                        Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                        p.MoveTo(P(12, 12) + direction * 6.5f * scale);
                        p.LineTo(P(12, 12) + direction * 9f * scale);
                    }
                    p.Stroke();
                    break;

                case IconKind.Music:
                    p.BeginPath();
                    p.MoveTo(P(9, 17));
                    p.LineTo(P(9, 5));
                    p.LineTo(P(19, 3));
                    p.LineTo(P(19, 15));
                    p.Stroke();
                    p.BeginPath();
                    p.Arc(P(6.5f, 17.5f), 2.8f * scale, Angle.Degrees(0f), Angle.Degrees(360f));
                    p.Fill();
                    p.BeginPath();
                    p.Arc(P(16.5f, 15.5f), 2.8f * scale, Angle.Degrees(0f), Angle.Degrees(360f));
                    p.Fill();
                    break;

                case IconKind.Up:
                    Polyline(p, P(6, 15), P(12, 9), P(18, 15));
                    break;

                case IconKind.Down:
                    Polyline(p, P(6, 9), P(12, 15), P(18, 9));
                    break;

                case IconKind.Edit:
                    p.BeginPath();
                    p.MoveTo(P(15, 5));
                    p.LineTo(P(19, 9));
                    p.LineTo(P(9, 19));
                    p.LineTo(P(4, 20));
                    p.LineTo(P(5, 15));
                    p.ClosePath();
                    p.Stroke();
                    break;

                case IconKind.Check:
                    Polyline(p, P(5, 12.5f), P(10, 17.5f), P(19, 7));
                    break;

                case IconKind.Share:
                    // An arrow up out of an open box.
                    p.BeginPath();
                    p.MoveTo(P(8, 10));
                    p.LineTo(P(6, 10));
                    p.LineTo(P(6, 20));
                    p.LineTo(P(18, 20));
                    p.LineTo(P(18, 10));
                    p.LineTo(P(16, 10));
                    p.Stroke();
                    Lines(p, P(12, 3), P(12, 14));
                    Arrowhead(p, P(12, 3), P(8.5f, 6.5f), P(15.5f, 6.5f));
                    break;

                case IconKind.Volume:
                case IconKind.VolumeLow:
                case IconKind.VolumeMute:
                    // A speaker, with sound waves or a cross.
                    Polygon(p, P(3, 9.5f), P(7, 9.5f), P(12, 5), P(12, 19), P(7, 14.5f), P(3, 14.5f));
                    if (kind == IconKind.VolumeMute)
                    {
                        Lines(p, P(16, 9.5f), P(21, 14.5f), P(21, 9.5f), P(16, 14.5f));
                        break;
                    }
                    p.BeginPath();
                    p.Arc(P(12, 12), 4f * scale, Angle.Degrees(-50f), Angle.Degrees(50f));
                    p.Stroke();
                    if (kind == IconKind.Volume)
                    {
                        p.BeginPath();
                        p.Arc(P(12, 12), 8f * scale, Angle.Degrees(-50f), Angle.Degrees(50f));
                        p.Stroke();
                    }
                    break;

                case IconKind.Image:
                    // A picture: a frame with a sun and hills.
                    RoundRect(p, P(3, 4), P(21, 20), 2f * scale, false);
                    p.BeginPath();
                    p.Arc(P(8.5f, 9.5f), 1.8f * scale, Angle.Degrees(0f), Angle.Degrees(360f));
                    p.Fill();
                    Polyline(p, P(4, 18), P(10, 12), P(14, 16), P(16.5f, 13.5f), P(20, 17));
                    break;

                case IconKind.Queue:
                    // A list with a plus: add to queue, and the queue itself.
                    Lines(p, P(3, 6), P(17, 6), P(3, 11), P(17, 11), P(3, 16), P(11, 16), P(18, 13), P(18, 21), P(14, 17), P(22, 17));
                    break;

                case IconKind.Palette:
                    // A painter's palette: a ring with dots of paint.
                    p.BeginPath();
                    p.Arc(P(12, 12), 9f * scale, Angle.Degrees(0f), Angle.Degrees(360f));
                    p.Stroke();
                    foreach (Vector2 dot in new[] { P(8, 10), P(12, 7.5f), P(16, 10), P(15, 15) })
                    {
                        p.BeginPath();
                        p.Arc(dot, 1.4f * scale, Angle.Degrees(0f), Angle.Degrees(360f));
                        p.Fill();
                    }
                    break;

                case IconKind.Download:
                    // An arrow down into a tray.
                    Lines(p, P(12, 3), P(12, 15));
                    Arrowhead(p, P(12, 15), P(7.5f, 10.5f), P(16.5f, 10.5f));
                    Polyline(p, P(4, 15), P(4, 20), P(20, 20), P(20, 15));
                    break;

                case IconKind.Keyboard:
                    RoundRect(p, P(2, 6), P(22, 18), 2f * scale, fill: false);
                    p.lineWidth = 1.6f * scale;
                    Lines(p, P(6, 10), P(6.1f, 10), P(10, 10), P(10.1f, 10), P(14, 10), P(14.1f, 10), P(18, 10), P(18.1f, 10),
                        P(8, 14), P(16, 14));
                    break;
            }
        }

        private static void Polygon(Painter2D p, params Vector2[] points)
        {
            p.BeginPath();
            p.MoveTo(points[0]);
            for (int i = 1; i < points.Length; i++)
            {
                p.LineTo(points[i]);
            }
            p.ClosePath();
            p.Fill();
            // A stroke over the fill rounds the corners.
            p.Stroke();
        }

        private static void Polyline(Painter2D p, params Vector2[] points)
        {
            p.BeginPath();
            p.MoveTo(points[0]);
            for (int i = 1; i < points.Length; i++)
            {
                p.LineTo(points[i]);
            }
            p.Stroke();
        }

        /// <summary>Strokes separate segments: points are taken in pairs.</summary>
        private static void Lines(Painter2D p, params Vector2[] points)
        {
            p.BeginPath();
            for (int i = 0; i + 1 < points.Length; i += 2)
            {
                p.MoveTo(points[i]);
                p.LineTo(points[i + 1]);
            }
            p.Stroke();
        }

        private static void Arrowhead(Painter2D p, Vector2 tip, Vector2 wingA, Vector2 wingB)
        {
            p.BeginPath();
            p.MoveTo(wingA);
            p.LineTo(tip);
            p.LineTo(wingB);
            p.Stroke();
        }

        private static void RoundRect(Painter2D p, Vector2 min, Vector2 max, float radius, bool fill)
        {
            p.BeginPath();
            p.MoveTo(new Vector2(min.x + radius, min.y));
            p.LineTo(new Vector2(max.x - radius, min.y));
            p.ArcTo(new Vector2(max.x, min.y), new Vector2(max.x, min.y + radius), radius);
            p.LineTo(new Vector2(max.x, max.y - radius));
            p.ArcTo(new Vector2(max.x, max.y), new Vector2(max.x - radius, max.y), radius);
            p.LineTo(new Vector2(min.x + radius, max.y));
            p.ArcTo(new Vector2(min.x, max.y), new Vector2(min.x, max.y - radius), radius);
            p.LineTo(new Vector2(min.x, min.y + radius));
            p.ArcTo(new Vector2(min.x, min.y), new Vector2(min.x + radius, min.y), radius);
            p.ClosePath();
            if (fill)
            {
                p.Fill();
            }
            else
            {
                p.Stroke();
            }
        }
    }
}
