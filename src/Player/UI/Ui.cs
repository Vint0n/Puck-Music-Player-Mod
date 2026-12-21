using System;
using PuckMusicPlayer.Player.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// Small helpers to build the panel in code. Everything is styled inline, so the panel looks the same
    /// whatever style sheets the game loads, and needs no UXML or USS assets (the mod must be one DLL).
    /// </summary>
    internal static class Ui
    {
        // The colors come from the theme (Settings, Colors) and change when it does: read them when building,
        // never copy them into static fields of your own.
        public static Color WindowColor { get; private set; }
        public static Color WindowColorOpaque { get; private set; }
        /// <summary>The page area of the window: the Secondary color.</summary>
        public static Color PanelColor { get; private set; }

        /// <summary>A faint tint for cards inside a page, so they stand out from it.</summary>
        public static Color SurfaceColor { get; private set; }

        /// <summary>True when the theme's Secondary color had to be changed to keep text readable (see <see cref="SetColors"/>).</summary>
        public static bool SecondaryAdjusted { get; private set; }
        public static Color ButtonColor { get; private set; }
        public static Color ButtonHoverColor { get; private set; }
        public static Color AccentColor { get; private set; }
        public static Color AccentHoverColor { get; private set; }

        /// <summary>Text drawn on the accent color, such as a selected button's: dark on a light accent, else white.</summary>
        public static Color OnAccentTextColor { get; private set; }
        public static Color TextColor { get; private set; }
        public static Color MutedTextColor { get; private set; }
        public static Color ErrorTextColor { get; private set; }
        public static Color TrackColor { get; private set; }

        /// <summary>White on a dark theme, black on a light one: the base of <see cref="Overlay"/>.</summary>
        private static Color Ink = Color.white;

        /// <summary>A see-through tint for hovers, dividers and cards, that shows on dark and light themes alike.</summary>
        public static Color Overlay(float alpha)
        {
            return new Color(Ink.r, Ink.g, Ink.b, alpha);
        }

        /// <summary>Raised after <see cref="ApplyTheme"/>, so views built once can rebuild in the new colors.</summary>
        public static event Action ThemeChanged;

        static Ui()
        {
            SetColors(new ThemeSettings());
        }

        public static void ApplyTheme(ThemeSettings theme)
        {
            SetColors(theme ?? new ThemeSettings());
            ThemeChanged?.Invoke();
        }

        private static void SetColors(ThemeSettings theme)
        {
            Color primary = Parse(theme.Primary, ThemeSettings.DefaultPrimary);
            Color secondary = Parse(theme.Secondary, ThemeSettings.DefaultSecondary);
            Color accent = Parse(theme.Accent, ThemeSettings.DefaultAccent);
            bool light = Brightness(primary) > 0.55f;
            // Text is one color everywhere, so Primary and Secondary must both be dark or both light. If they
            // aren't, use a shade of Primary for Secondary instead of drawing white text on white.
            SecondaryAdjusted = light != Brightness(secondary) > 0.55f;
            if (SecondaryAdjusted)
            {
                secondary = Color.Lerp(primary, light ? Color.black : Color.white, 0.07f);
            }

            WindowColorOpaque = primary;
            WindowColor = new Color(primary.r, primary.g, primary.b, 0.97f);
            PanelColor = secondary;
            TextColor = light ? new Color(0.08f, 0.09f, 0.11f, 1f) : new Color(0.95f, 0.96f, 0.98f, 1f);
            MutedTextColor = light ? new Color(0.33f, 0.35f, 0.40f, 1f) : new Color(0.66f, 0.69f, 0.75f, 1f);
            ErrorTextColor = light ? new Color(0.75f, 0.15f, 0.12f, 1f) : new Color(1f, 0.55f, 0.5f, 1f);
            Color ink = light ? Color.black : Color.white;
            Ink = ink;
            SurfaceColor = Overlay(0.05f);
            ButtonColor = new Color(ink.r, ink.g, ink.b, 0.10f);
            ButtonHoverColor = new Color(ink.r, ink.g, ink.b, 0.18f);
            TrackColor = new Color(ink.r, ink.g, ink.b, 0.15f);
            AccentColor = accent;
            AccentHoverColor = Color.Lerp(accent, Brightness(accent) > 0.7f ? Color.black : Color.white, 0.15f);
            OnAccentTextColor = Brightness(accent) > 0.6f ? new Color(0.06f, 0.07f, 0.08f, 1f) : Color.white;
        }

        private static Color Parse(string value, string fallback)
        {
            if (!ThemeSettings.TryParse(value, out float r, out float g, out float b))
            {
                ThemeSettings.TryParse(fallback, out r, out g, out b);
            }
            return new Color(r, g, b, 1f);
        }

        public static float Brightness(Color color)
        {
            return ThemeSettings.Luminance(color.r, color.g, color.b);
        }

        public static VisualElement Row()
        {
            VisualElement row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            return row;
        }

        public static VisualElement Column()
        {
            VisualElement column = new VisualElement();
            column.style.flexDirection = FlexDirection.Column;
            return column;
        }

        public static VisualElement Spacer()
        {
            VisualElement spacer = new VisualElement();
            spacer.style.flexGrow = 1;
            return spacer;
        }

        public static Label Label(string text, int size = 14, bool bold = false, bool muted = false)
        {
            Label label = new Label(text);
            label.style.fontSize = size;
            label.style.color = muted ? MutedTextColor : TextColor;
            label.style.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
            label.style.marginLeft = 0;
            label.style.marginRight = 0;
            label.style.paddingLeft = 0;
            label.style.paddingRight = 0;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            label.pickingMode = PickingMode.Ignore;
            return label;
        }

        /// <summary>A flat button. <paramref name="selected"/> paints it in the accent color.</summary>
        public static Button Button(string text, Action onClick, bool selected = false, int size = 13)
        {
            Button button = new Button(() => Safe(onClick)) { text = text };
            Color normal = selected ? AccentColor : ButtonColor;
            Color hover = selected ? AccentHoverColor : ButtonHoverColor;
            IStyle style = button.style;
            style.backgroundColor = normal;
            style.color = selected ? OnAccentTextColor : TextColor;
            style.fontSize = size;
            style.unityFontStyleAndWeight = FontStyle.Bold;
            style.unityTextAlign = TextAnchor.MiddleCenter;
            SetBorder(style, 0f, Color.clear);
            SetRadius(style, 4f);
            style.paddingLeft = 10;
            style.paddingRight = 10;
            style.paddingTop = 5;
            style.paddingBottom = 5;
            style.marginLeft = 0;
            style.marginRight = 6;
            style.marginTop = 0;
            style.marginBottom = 0;
            style.flexShrink = 0;
            button.RegisterCallback<PointerEnterEvent>(_ => button.style.backgroundColor = hover);
            button.RegisterCallback<PointerLeaveEvent>(_ => button.style.backgroundColor = normal);
            return button;
        }

        /// <summary>A pill of options where exactly one is selected, like a segmented control.</summary>
        public static VisualElement Segmented(params (string Label, bool Selected, Action OnClick)[] options)
        {
            VisualElement group = Row();
            group.style.backgroundColor = Overlay(0.08f);
            SetRadius(group.style, 16f);
            SetPadding(group.style, 3f);
            foreach ((string label, bool selected, Action onClick) in options)
            {
                Button button = Button(label, onClick, selected, 12);
                SetRadius(button.style, 13f);
                button.style.marginRight = 0;
                if (!selected)
                {
                    button.style.backgroundColor = Color.clear;
                    button.RegisterCallback<PointerLeaveEvent>(_ => button.style.backgroundColor = Color.clear);
                }
                group.Add(button);
            }
            return group;
        }

        /// <summary>An on/off switch. It only shows the state: the row around it handles the click.</summary>
        public static VisualElement Switch(bool on)
        {
            VisualElement track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.style.width = 40;
            track.style.height = 22;
            track.style.flexShrink = 0;
            track.style.marginLeft = 12;
            track.style.backgroundColor = on ? AccentColor : Overlay(0.2f);
            SetRadius(track.style, 11f);
            VisualElement knob = new VisualElement { pickingMode = PickingMode.Ignore };
            knob.style.position = Position.Absolute;
            knob.style.width = 16;
            knob.style.height = 16;
            knob.style.top = 3;
            knob.style.left = on ? 21 : 3;
            knob.style.backgroundColor = Color.white;
            SetRadius(knob.style, 8f);
            track.Add(knob);
            return track;
        }

        public static TextField TextField(string placeholder)
        {
            TextField field = new TextField { maxLength = Core.PlaylistStore.MaxNameLength };
            field.style.flexGrow = 1;
            field.style.marginLeft = 0;
            field.style.marginRight = 6;
            field.style.fontSize = 13;
            field.textEdition.placeholder = placeholder;
            VisualElement input = field.Q(className: TextInputBaseField<string>.inputUssClassName) ?? field;
            input.style.backgroundColor = new Color(0f, 0f, 0f, 0.35f);
            input.style.color = TextColor;
            SetBorder(input.style, 1f, Overlay(0.2f));
            SetRadius(input.style, 4f);
            input.style.paddingLeft = 6;
            input.style.paddingTop = 4;
            input.style.paddingBottom = 4;
            return field;
        }

        public static ScrollView ScrollView()
        {
            ScrollView scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            scroll.style.backgroundColor = SurfaceColor;
            SetRadius(scroll.style, 6f);
            scroll.contentContainer.style.paddingLeft = 6;
            scroll.contentContainer.style.paddingRight = 6;
            scroll.contentContainer.style.paddingTop = 6;
            scroll.contentContainer.style.paddingBottom = 6;
            return scroll;
        }

        public static void SetBorder(IStyle style, float width, Color color)
        {
            style.borderLeftWidth = width;
            style.borderRightWidth = width;
            style.borderTopWidth = width;
            style.borderBottomWidth = width;
            style.borderLeftColor = color;
            style.borderRightColor = color;
            style.borderTopColor = color;
            style.borderBottomColor = color;
        }

        public static void SetRadius(IStyle style, float radius)
        {
            style.borderTopLeftRadius = radius;
            style.borderTopRightRadius = radius;
            style.borderBottomLeftRadius = radius;
            style.borderBottomRightRadius = radius;
        }

        public static void SetPadding(IStyle style, float padding)
        {
            style.paddingLeft = padding;
            style.paddingRight = padding;
            style.paddingTop = padding;
            style.paddingBottom = padding;
        }

        public static string FormatTime(float seconds)
        {
            if (float.IsNaN(seconds) || seconds < 0f)
            {
                seconds = 0f;
            }
            int total = (int)seconds;
            return (total / 60) + ":" + (total % 60).ToString("00");
        }

        /// <summary>
        /// Shows the element's <see cref="VisualElement.tooltip"/> in a small label while the mouse is over it.
        /// UI Toolkit only draws tooltips in the Unity Editor, so in the game they need this. The text is read
        /// when the mouse arrives, so it can change after this is called.
        /// </summary>
        public static void AttachHint(VisualElement element)
        {
            Label hint = null;
            void Hide()
            {
                hint?.RemoveFromHierarchy();
                hint = null;
            }
            element.RegisterCallback<PointerEnterEvent>(_ =>
            {
                Hide();
                VisualElement root = element.panel?.visualTree;
                if (root == null || string.IsNullOrEmpty(element.tooltip))
                {
                    return;
                }
                Label label = Label(element.tooltip, 12);
                label.pickingMode = PickingMode.Ignore;
                label.style.position = Position.Absolute;
                label.style.maxWidth = 280;
                label.style.whiteSpace = WhiteSpace.Normal;
                label.style.backgroundColor = Color.Lerp(SurfaceColor, Ink, 0.08f);
                SetBorder(label.style, 1f, Overlay(0.15f));
                label.style.paddingLeft = 8;
                label.style.paddingRight = 8;
                label.style.paddingTop = 4;
                label.style.paddingBottom = 4;
                SetRadius(label.style, 6f);
                label.style.visibility = Visibility.Hidden; // Until it has a size to place it by.
                Rect anchor = element.worldBound;
                label.RegisterCallback<GeometryChangedEvent>(e =>
                {
                    Rect area = root.worldBound;
                    float width = e.newRect.width;
                    float height = e.newRect.height;
                    float left = Mathf.Clamp(anchor.center.x - width / 2f, area.xMin + 4f, Mathf.Max(area.xMin + 4f, area.xMax - width - 4f));
                    // Below the element, or above it when there's no room below.
                    float top = anchor.yMax + 6f + height <= area.yMax ? anchor.yMax + 6f : anchor.yMin - 6f - height;
                    label.style.left = left - area.xMin;
                    label.style.top = top - area.yMin;
                    label.style.visibility = Visibility.Visible;
                });
                root.Add(label);
                hint = label;
            });
            element.RegisterCallback<PointerLeaveEvent>(_ => Hide());
            element.RegisterCallback<PointerDownEvent>(_ => Hide(), TrickleDown.TrickleDown);
            element.RegisterCallback<DetachFromPanelEvent>(_ => Hide());
        }

        /// <summary>Runs a click handler, logging instead of letting an exception escape into the UI.</summary>
        public static void Safe(Action action)
        {
            try
            {
                action?.Invoke();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Music player button failed", e);
            }
        }
    }
}
