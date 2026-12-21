using System;
using PuckMusicPlayer.Player.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>Settings, Colors: ready-made themes, and the primary, secondary and accent colors one by one.</summary>
    internal partial class PlayerPanel
    {
        private enum ColorRole
        {
            Primary,
            Secondary,
            Accent,
        }

        private static readonly (ColorRole Role, string Name, string Description)[] ColorRoles =
        {
            (ColorRole.Primary, "Primary", "The window and the mini player."),
            (ColorRole.Secondary, "Secondary", "The panels inside the window, like this one."),
            (ColorRole.Accent, "Accent", "Highlights: selected buttons, switches, sliders and the playing song."),
        };

        /// <summary>Color codes being typed, by role, kept across redraws until Enter applies them.</summary>
        private readonly System.Collections.Generic.Dictionary<ColorRole, string> colorDrafts =
            new System.Collections.Generic.Dictionary<ColorRole, string>();

        private void RenderColorSettings(VisualElement scroll)
        {
            ThemeSettings theme = controller.Settings.Theme;

            scroll.Add(SectionTitle("Themes"));
            VisualElement presets = Ui.Row();
            presets.style.flexWrap = Wrap.Wrap;
            foreach ((string name, string primary, string secondary, string accent) in ThemeSettings.Presets)
            {
                presets.Add(ThemePresetCard(name, primary, secondary, accent, theme.Matches(primary, secondary, accent)));
            }
            scroll.Add(presets);

            scroll.Add(SectionTitle("Your colors"));
            scroll.Add(Note("Click a swatch, or type a color code like #1ED760 and press Enter."));
            if (Ui.SecondaryAdjusted)
            {
                Label warning = Note("Primary and Secondary need to be both dark or both light, so the text stays readable. "
                    + "Until they are, a shade of Primary is used for Secondary.");
                warning.style.color = Ui.ErrorTextColor;
                scroll.Add(warning);
            }
            foreach ((ColorRole role, string name, string description) in ColorRoles)
            {
                scroll.Add(ColorRow(role, name, description, Get(theme, role)));
            }
        }

        private VisualElement ThemePresetCard(string name, string primary, string secondary, string accent, bool selected)
        {
            VisualElement card = Ui.Column();
            card.style.width = 112;
            card.style.marginRight = 8;
            card.style.marginBottom = 8;
            Ui.SetPadding(card.style, 6f);
            Ui.SetRadius(card.style, 8f);
            Ui.SetBorder(card.style, 2f, selected ? Ui.AccentColor : Ui.Overlay(0.1f));

            // A tiny picture of the player in these colors.
            VisualElement preview = new VisualElement { pickingMode = PickingMode.Ignore };
            preview.style.height = 46;
            preview.style.flexDirection = FlexDirection.Row;
            preview.style.backgroundColor = ToColor(primary);
            Ui.SetRadius(preview.style, 5f);
            Ui.SetPadding(preview.style, 5f);
            VisualElement panelPart = new VisualElement { pickingMode = PickingMode.Ignore };
            panelPart.style.flexGrow = 1;
            panelPart.style.backgroundColor = ToColor(secondary);
            panelPart.style.justifyContent = Justify.FlexEnd;
            Ui.SetRadius(panelPart.style, 3f);
            Ui.SetPadding(panelPart.style, 4f);
            VisualElement accentPart = new VisualElement { pickingMode = PickingMode.Ignore };
            accentPart.style.width = 14;
            accentPart.style.height = 14;
            accentPart.style.backgroundColor = ToColor(accent);
            Ui.SetRadius(accentPart.style, 7f);
            panelPart.Add(accentPart);
            preview.Add(panelPart);
            card.Add(preview);

            Label label = Ui.Label(name, 12, bold: selected);
            label.style.marginTop = 5;
            card.Add(label);

            card.RegisterCallback<PointerEnterEvent>(_ =>
            {
                if (!selected)
                {
                    Ui.SetBorder(card.style, 2f, Ui.Overlay(0.3f));
                }
            });
            card.RegisterCallback<PointerLeaveEvent>(_ => Ui.SetBorder(card.style, 2f, selected ? Ui.AccentColor : Ui.Overlay(0.1f)));
            card.RegisterCallback<ClickEvent>(_ => Ui.Safe(() => SetTheme(new ThemeSettings { Primary = primary, Secondary = secondary, Accent = accent })));
            return card;
        }

        private VisualElement ColorRow(ColorRole role, string name, string description, string current)
        {
            VisualElement row = SettingRow();
            row.style.flexDirection = FlexDirection.Column;
            row.style.alignItems = Align.Stretch;

            VisualElement top = Ui.Row();
            VisualElement chip = new VisualElement { pickingMode = PickingMode.Ignore };
            chip.style.width = 28;
            chip.style.height = 28;
            chip.style.flexShrink = 0;
            chip.style.marginRight = 10;
            chip.style.backgroundColor = ToColor(current);
            Ui.SetRadius(chip.style, 6f);
            Ui.SetBorder(chip.style, 1f, Ui.Overlay(0.25f));
            top.Add(chip);
            top.Add(SettingText(name, description));

            TextField hex = Ui.TextField("#RRGGBB");
            hex.name = "Color:" + role;
            hex.maxLength = 7;
            bool hasDraft = colorDrafts.TryGetValue(role, out string draft);
            hex.value = hasDraft ? draft : current;
            hex.selectAllOnFocus = !hasDraft;
            hex.RegisterValueChangedCallback(e => colorDrafts[role] = e.newValue);
            hex.style.width = 100;
            hex.style.flexShrink = 0;
            void Apply()
            {
                string clean = ThemeSettings.Clean(hex.value);
                colorDrafts.Remove(role);
                if (clean == null)
                {
                    hex.SetValueWithoutNotify(Get(controller.Settings.Theme, role));
                    return;
                }
                SetColor(role, clean);
            }
            hex.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    Ui.Safe(Apply);
                }
            });
            top.Add(hex);
            row.Add(top);

            VisualElement swatches = Ui.Row();
            swatches.style.flexWrap = Wrap.Wrap;
            swatches.style.marginTop = 8;
            foreach (string color in ThemeSettings.Swatches)
            {
                bool selected = string.Equals(ThemeSettings.Clean(color), ThemeSettings.Clean(current), StringComparison.Ordinal);
                VisualElement swatch = new VisualElement();
                swatch.style.width = 22;
                swatch.style.height = 22;
                swatch.style.marginRight = 6;
                swatch.style.marginBottom = 4;
                swatch.style.backgroundColor = ToColor(color);
                Ui.SetRadius(swatch.style, 11f);
                Ui.SetBorder(swatch.style, 2f, selected ? Ui.TextColor : Ui.Overlay(0.2f));
                swatch.tooltip = color;
                Ui.AttachHint(swatch);
                string pick = color;
                swatch.RegisterCallback<ClickEvent>(_ => Ui.Safe(() =>
                {
                    colorDrafts.Remove(role);
                    SetColor(role, pick);
                }));
                swatches.Add(swatch);
            }
            row.Add(swatches);
            return row;
        }

        private void SetColor(ColorRole role, string color)
        {
            ThemeSettings theme = controller.Settings.Theme.Copy();
            switch (role)
            {
                case ColorRole.Primary:
                    theme.Primary = color;
                    break;
                case ColorRole.Secondary:
                    theme.Secondary = color;
                    break;
                case ColorRole.Accent:
                    theme.Accent = color;
                    break;
            }
            SetTheme(theme);
        }

        private void SetTheme(ThemeSettings theme)
        {
            theme.Normalize();
            ThemeSettings current = controller.Settings.Theme;
            if (current.Matches(theme.Primary, theme.Secondary, theme.Accent))
            {
                MarkDirty();
                return;
            }
            controller.Settings.Theme = theme;
            controller.SaveSoon();
            // Rebuilds the window and the mini player in the new colors.
            Ui.ApplyTheme(theme);
        }

        private static string Get(ThemeSettings theme, ColorRole role)
        {
            return role == ColorRole.Primary ? theme.Primary : role == ColorRole.Secondary ? theme.Secondary : theme.Accent;
        }

        private static Color ToColor(string hex)
        {
            ThemeSettings.TryParse(hex, out float r, out float g, out float b);
            return new Color(r, g, b, 1f);
        }
    }
}
