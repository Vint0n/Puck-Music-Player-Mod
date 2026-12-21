using System;
using System.Globalization;

namespace PuckMusicPlayer.Player.Core
{
    /// <summary>
    /// The player's colors, as "#RRGGBB": Primary is the window, Secondary the panels and cards inside it,
    /// Accent the highlights (selected buttons, switches, the playing song).
    /// </summary>
    public class ThemeSettings
    {
        public const string DefaultPrimary = "#121419";
        public const string DefaultSecondary = "#1C1F25";
        public const string DefaultAccent = "#408CFF";

        public string Primary { get; set; } = DefaultPrimary;

        public string Secondary { get; set; } = DefaultSecondary;

        public string Accent { get; set; } = DefaultAccent;

        /// <summary>Ready-made themes: name, primary, secondary, accent.</summary>
        public static readonly (string Name, string Primary, string Secondary, string Accent)[] Presets =
        {
            ("Midnight", DefaultPrimary, DefaultSecondary, DefaultAccent),
            ("Spotify", "#121212", "#1F1F1F", "#1ED760"),
            ("Puck", "#10151C", "#1B2430", "#E8483B"),
            ("Ice", "#0E1A24", "#16283A", "#5FD3F3"),
            ("Grape", "#16121F", "#231C32", "#A970FF"),
            ("Sunset", "#1A1210", "#2A1C18", "#FF8A3D"),
            ("Gold", "#141311", "#22201B", "#F2C14E"),
            ("Paper", "#F2F2F0", "#E2E3E6", "#2F6FEB"),
        };

        /// <summary>Colors offered as one-click swatches for each role.</summary>
        public static readonly string[] Swatches =
        {
            "#0B0C0F", "#121419", "#1C1F25", "#2A2D35", "#10151C", "#1B2430", "#0E1A24", "#16121F", "#1A1210", "#F2F2F0",
            "#408CFF", "#1ED760", "#E8483B", "#5FD3F3", "#A970FF", "#FF8A3D", "#F2C14E", "#FF5FA2", "#2FD1A6", "#FFFFFF",
        };

        public ThemeSettings Copy()
        {
            return new ThemeSettings { Primary = Primary, Secondary = Secondary, Accent = Accent };
        }

        public bool Matches(string primary, string secondary, string accent)
        {
            return Same(Primary, primary) && Same(Secondary, secondary) && Same(Accent, accent);
        }

        /// <summary>Puts any unreadable color back to its default.</summary>
        public void Normalize()
        {
            Primary = Clean(Primary) ?? DefaultPrimary;
            Secondary = Clean(Secondary) ?? DefaultSecondary;
            Accent = Clean(Accent) ?? DefaultAccent;
        }

        /// <summary>"#RRGGBB" in upper case for "#rgb", "rrggbb", "#RRGGBB" and the like, or null if it isn't a color.</summary>
        public static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            string hex = value.Trim().TrimStart('#');
            if (hex.Length == 3)
            {
                hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
            }
            if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            {
                return null;
            }
            return "#" + hex.ToUpperInvariant();
        }

        /// <summary>The red, green and blue of a color, 0 to 1. False if it isn't a color.</summary>
        public static bool TryParse(string value, out float r, out float g, out float b)
        {
            r = g = b = 0f;
            string clean = Clean(value);
            if (clean == null)
            {
                return false;
            }
            int rgb = int.Parse(clean.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            r = ((rgb >> 16) & 0xFF) / 255f;
            g = ((rgb >> 8) & 0xFF) / 255f;
            b = (rgb & 0xFF) / 255f;
            return true;
        }

        /// <summary>How bright a color looks, 0 (black) to 1 (white).</summary>
        public static float Luminance(float r, float g, float b)
        {
            return 0.2126f * r + 0.7152f * g + 0.0722f * b;
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(Clean(a), Clean(b), StringComparison.Ordinal);
        }
    }
}
