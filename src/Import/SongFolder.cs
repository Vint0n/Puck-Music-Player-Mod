using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PuckMusicPlayer.Import
{
    /// <summary>Naming and song.json rules for a song folder in Puck/Music.</summary>
    public static class SongFolder
    {
        /// <summary>
        /// The folder name is the song id that servers send to clients as a
        /// FixedString64Bytes, which holds at most 61 UTF-8 bytes.
        /// </summary>
        public const int MaxIdBytes = 61;

        private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars()
            .Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' })
            .Distinct()
            .ToArray();

        /// <summary>
        /// "Artist - Title" from tags, else the file name. Makes it safe as a Windows folder
        /// name and short enough to sync. Never returns an empty string.
        /// </summary>
        public static string BaseName(string artist, string title, string sourceFileName)
        {
            string name;
            if (!string.IsNullOrWhiteSpace(title))
            {
                name = string.IsNullOrWhiteSpace(artist) ? title : artist + " - " + title;
            }
            else
            {
                name = Path.GetFileNameWithoutExtension(sourceFileName ?? string.Empty);
            }

            name = Sanitize(name);
            if (name.Length == 0) name = "Song";
            return TruncateUtf8(name, MaxIdBytes);
        }

        /// <summary>
        /// Returns a folder name that doesn't exist in <paramref name="musicDirectory"/> yet,
        /// adding " (2)", " (3)", ... when needed, still within the byte limit.
        /// </summary>
        public static string UniqueName(string musicDirectory, string baseName)
        {
            if (!Exists(musicDirectory, baseName)) return baseName;
            for (int n = 2; n < 10000; n++)
            {
                string suffix = " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
                string candidate = TruncateUtf8(baseName, MaxIdBytes - Encoding.UTF8.GetByteCount(suffix)).TrimEnd(' ', '.') + suffix;
                if (!Exists(musicDirectory, candidate)) return candidate;
            }
            throw new IOException("Could not find a free folder name for " + baseName);
        }

        /// <summary>Splits "Artist - Title" file names, for files without tags.</summary>
        public static void GuessFromFileName(string fileName, out string artist, out string title)
        {
            string name = CleanDownloadName(Path.GetFileNameWithoutExtension(fileName ?? string.Empty));
            int split = name.IndexOf(" - ", StringComparison.Ordinal);
            if (split > 0 && split < name.Length - 3)
            {
                artist = name.Substring(0, split).Trim();
                title = name.Substring(split + 3).Trim();
            }
            else
            {
                artist = null;
                title = name.Length > 0 ? name : null;
            }
        }

        private static readonly Regex BitrateSuffix = new Regex(@"[\s_-]*\(?\d{2,3}\s?k(bps)?\)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex VideoNoise = new Regex(
            @"\s*[\(\[]\s*(official\s+)?(music\s+|lyrics?\s+)?(video|audio|visuali[sz]er|lyrics?)(\s+video)?\s*[\)\]]"
            + @"|\s*[\(\[]\s*(hd|hq|4k)\s*[\)\]]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex TrailingVideoWords = new Regex(
            @"(\s+|\s*[-|]\s*)((official\s+)?(music\s+)?video|official\s+audio|lyrics?(\s+video)?|lyric\s+video|visuali[sz]er|audio|hd|hq|4k)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex LongDash = new Regex(@"\s*[\u2012\u2013\u2014\u2015\u2212]\s*", RegexOptions.CultureInvariant);

        /// <summary>
        /// Tidies names of files downloaded from video sites, so "Kesha - Die Young Lyrics_320k"
        /// becomes "Kesha - Die Young": drops a bitrate suffix ("_320k", "128kbps"),
        /// "(Official Video)" style brackets, and trailing "Lyrics", "Lyric Video", "Official Audio"...
        /// Underscores between words become spaces, and an en or em dash between artist and title a hyphen.
        /// </summary>
        public static string CleanDownloadName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            string cleaned = name.Trim();
            cleaned = BitrateSuffix.Replace(cleaned, string.Empty);
            cleaned = VideoNoise.Replace(cleaned, string.Empty);
            cleaned = cleaned.Replace('_', ' ').Trim();
            // "Artist – Title" with an en or em dash (or a minus sign) is still "Artist - Title".
            cleaned = LongDash.Replace(cleaned, " - ");
            // Several trailing words can stack up: "Lyrics Official Video".
            for (int i = 0; i < 3; i++)
            {
                string next = TrailingVideoWords.Replace(cleaned, string.Empty).Trim();
                if (next == cleaned || next.Length == 0) break;
                cleaned = next;
            }
            cleaned = string.Join(" ", cleaned.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            return cleaned.Length > 0 ? cleaned : name.Trim();
        }

        /// <summary>Seconds as Puck's drop format, "m:ss.f" (e.g. 62.23 -> "1:02.2").</summary>
        public static string FormatDrop(double seconds)
        {
            double tenths = Math.Round(Math.Max(0, seconds) * 10);
            int minutes = (int)(tenths / 600);
            double rest = (tenths - minutes * 600) / 10;
            return minutes.ToString(CultureInfo.InvariantCulture) + ":" + rest.ToString("00.0", CultureInfo.InvariantCulture);
        }

        /// <summary>The song.json text, in the same shape as Puck's own songs.</summary>
        public static string Json(string artist, string name, string link, double? dropSeconds)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            bool first = true;
            AppendField(sb, "artist", artist, ref first);
            AppendField(sb, "name", name, ref first);
            AppendField(sb, "link", link, ref first);
            AppendField(sb, "drop", dropSeconds.HasValue ? FormatDrop(dropSeconds.Value) : null, ref first);
            sb.Append("\n}\n");
            return sb.ToString();
        }

        /// <summary>
        /// Sets (or with null, removes) the drop in a song folder's json, keeping every other field.
        /// The json is written under a new file name and the old one deleted, because Puck only
        /// reloads a song when one of its file paths changes. Returns the new json path.
        /// </summary>
        public static string SetDrop(string songFolder, double? dropSeconds)
        {
            return SetField(songFolder, "drop", dropSeconds.HasValue ? FormatDrop(dropSeconds.Value) : null);
        }

        /// <summary>Like <see cref="SetDrop"/>, for any string field ("link", "name", ...).</summary>
        public static string SetField(string songFolder, string key, string value)
        {
            string current = JsonPath(songFolder);
            string json = current != null
                ? WithField(File.ReadAllText(current), key, value)
                : WithField(Json(null, Path.GetFileName(songFolder), null, null), key, value);

            string next = current != null && string.Equals(Path.GetFileName(current), "song.json", StringComparison.OrdinalIgnoreCase)
                ? "info.json"
                : "song.json";
            string nextPath = Path.Combine(songFolder, next);
            File.WriteAllText(nextPath, json);
            if (current != null && !string.Equals(current, nextPath, StringComparison.OrdinalIgnoreCase)) File.Delete(current);
            return nextPath;
        }

        /// <summary>The json Puck reads for a song folder (the first .json by name), or null.</summary>
        public static string JsonPath(string songFolder)
        {
            return Directory.GetFiles(songFolder)
                .Where(f => string.Equals(Path.GetExtension(f), ".json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        /// <summary>Reads one string field from song json text, or null.</summary>
        public static string ReadField(string json, string key)
        {
            Match match = FieldPattern(key).Match(json ?? string.Empty);
            if (!match.Success || !match.Groups[1].Value.StartsWith("\"", StringComparison.Ordinal)) return null;
            string quoted = match.Groups[1].Value;
            return Regex.Unescape(quoted.Substring(1, quoted.Length - 2));
        }

        private static Regex FieldPattern(string key)
        {
            return new Regex("\"" + Regex.Escape(key) + "\"\\s*:\\s*(\"(?:[^\"\\\\]|\\\\.)*\"|null|-?[0-9.]+)", RegexOptions.CultureInvariant);
        }

        /// <summary>Returns <paramref name="json"/> with its "drop" field set, replaced or removed.</summary>
        public static string WithDrop(string json, double? dropSeconds)
        {
            return WithField(json, "drop", dropSeconds.HasValue ? FormatDrop(dropSeconds.Value) : null);
        }

        /// <summary>Returns <paramref name="json"/> with a string field set, replaced, or (with null) removed.</summary>
        public static string WithField(string json, string key, string value)
        {
            Match match = FieldPattern(key).Match(json);
            if (value != null)
            {
                string field = "\"" + key + "\": \"" + EscapeJson(value) + "\"";
                if (match.Success) return json.Substring(0, match.Index) + field + json.Substring(match.Index + match.Length);

                int close = json.LastIndexOf('}');
                if (close < 0) throw new InvalidDataException("song json has no closing brace");
                int last = close - 1;
                while (last >= 0 && char.IsWhiteSpace(json[last])) last--;
                bool empty = last >= 0 && json[last] == '{';
                return json.Substring(0, last + 1) + (empty ? "\n    " : ",\n    ") + field + "\n" + json.Substring(close);
            }

            if (!match.Success) return json;
            // Remove the field together with one neighbouring comma.
            int start = match.Index, end = match.Index + match.Length;
            int after = end;
            while (after < json.Length && char.IsWhiteSpace(json[after])) after++;
            if (after < json.Length && json[after] == ',')
            {
                end = after + 1;
                while (end < json.Length && char.IsWhiteSpace(json[end]) && json[end] != '\n') end++;
                if (end < json.Length && json[end] == '\n') end++;
                while (start > 0 && (json[start - 1] == ' ' || json[start - 1] == '\t')) start--;
            }
            else
            {
                int before = start - 1;
                while (before >= 0 && char.IsWhiteSpace(json[before])) before--;
                if (before >= 0 && json[before] == ',') start = before;
            }
            return json.Substring(0, start) + json.Substring(end);
        }

        private static void AppendField(StringBuilder sb, string key, string value, ref bool first)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (!first) sb.Append(",\n");
            first = false;
            sb.Append("    \"").Append(key).Append("\": \"").Append(EscapeJson(value)).Append('"');
        }

        private static string EscapeJson(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static bool Exists(string directory, string name)
        {
            string path = Path.Combine(directory, name);
            return Directory.Exists(path) || File.Exists(path);
        }

        private static string Sanitize(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (char.IsControl(c) || Array.IndexOf(InvalidChars, c) >= 0) sb.Append(' ');
                else sb.Append(c);
            }
            // Collapse runs of spaces; Windows also rejects names ending in a dot or space.
            string collapsed = string.Join(" ", sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            collapsed = collapsed.TrimEnd('.', ' ').TrimStart(' ');
            if (IsReservedWindowsName(collapsed)) collapsed = "_" + collapsed;
            return collapsed;
        }

        private static bool IsReservedWindowsName(string name)
        {
            string stem = name.Split('.')[0].ToUpperInvariant();
            switch (stem)
            {
                case "CON": case "PRN": case "AUX": case "NUL":
                case "COM1": case "COM2": case "COM3": case "COM4": case "COM5": case "COM6": case "COM7": case "COM8": case "COM9":
                case "LPT1": case "LPT2": case "LPT3": case "LPT4": case "LPT5": case "LPT6": case "LPT7": case "LPT8": case "LPT9":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Cuts a string to at most <paramref name="maxBytes"/> UTF-8 bytes without splitting a character.</summary>
        public static string TruncateUtf8(string value, int maxBytes)
        {
            if (Encoding.UTF8.GetByteCount(value) <= maxBytes) return value;
            var sb = new StringBuilder();
            int bytes = 0;
            var e = StringInfo.GetTextElementEnumerator(value);
            while (e.MoveNext())
            {
                string element = e.GetTextElement();
                int size = Encoding.UTF8.GetByteCount(element);
                if (bytes + size > maxBytes) break;
                sb.Append(element);
                bytes += size;
            }
            return sb.ToString().TrimEnd(' ', '.', '-').TrimEnd();
        }
    }
}
