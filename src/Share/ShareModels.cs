using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Share
{
    /// <summary>A song as it travels between players: what's in its song.json, plus its audio's size and hash when files go along.</summary>
    public class SharedSong
    {
        /// <summary>The sender's folder name for the song (its id in their Music folder).</summary>
        [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
        public string Id { get; set; }

        [JsonProperty("artist", NullValueHandling = NullValueHandling.Ignore)]
        public string Artist { get; set; }

        [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
        public string Name { get; set; }

        [JsonProperty("link", NullValueHandling = NullValueHandling.Ignore)]
        public string Link { get; set; }

        /// <summary>The drop as Puck writes it ("1:02.2"), or null.</summary>
        [JsonProperty("drop", NullValueHandling = NullValueHandling.Ignore)]
        public string Drop { get; set; }

        /// <summary>Size of the audio file in bytes. Only set when the files can be sent.</summary>
        [JsonProperty("size", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long Size { get; set; }

        /// <summary>
        /// Tidies a song that came from another player: no control characters or rich-text brackets in the
        /// text the panel shows, sane lengths, and only http(s) links.
        /// </summary>
        public void Sanitize()
        {
            Id = Clean(Id, 200);
            Artist = Clean(Artist, 200);
            Name = Clean(Name, 200);
            Drop = Clean(Drop, 16);
            Uri uri;
            if (Link != null && (Link.Length > 500 || !Uri.TryCreate(Link, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            {
                Link = null;
            }
            if (Size < 0)
            {
                Size = 0;
            }
        }

        public static string Clean(string text, int max)
        {
            if (text == null)
            {
                return null;
            }
            StringBuilder sb = new StringBuilder(Math.Min(text.Length, max));
            foreach (char c in text.Trim())
            {
                if (sb.Length >= max) break;
                if (!char.IsControl(c) && c != '<' && c != '>') sb.Append(c);
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        /// <summary>"Artist - Name", or the id, for lists.</summary>
        [JsonIgnore]
        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Name))
                {
                    return string.IsNullOrWhiteSpace(Artist) ? Name : Artist + " - " + Name;
                }
                return Id ?? "Unknown song";
            }
        }
    }

    /// <summary>A playlist as it travels between players.</summary>
    public class SharedPlaylist
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("songs")]
        public List<SharedSong> Songs { get; set; } = new List<SharedSong>();

        /// <summary>The sender's id of the song whose cover is the playlist's cover, or null.</summary>
        [JsonProperty("coverSong", NullValueHandling = NullValueHandling.Ignore)]
        public string CoverSong { get; set; }

        /// <summary>Size of the playlist's own cover image, when one goes along (packs and direct sends).</summary>
        [JsonProperty("coverImageSize", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long CoverImageSize { get; set; }

        /// <summary>The cover song as an index into <see cref="Songs"/>, or -1.</summary>
        public int CoverSongIndex()
        {
            if (string.IsNullOrEmpty(CoverSong))
            {
                return -1;
            }
            return Songs.FindIndex(s => string.Equals(s.Id, CoverSong, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Limits for a playlist's own cover image, the same as the player's.</summary>
    public static class PlaylistCoverRules
    {
        public const long MaxBytes = 4L * 1024 * 1024;

        public static bool IsImageName(string path)
        {
            string extension = System.IO.Path.GetExtension(path ?? string.Empty);
            return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>".png" or ".jpg".</summary>
        public static string Extension(string path)
        {
            return string.Equals(System.IO.Path.GetExtension(path ?? string.Empty), ".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        }
    }

    /// <summary>A song in the listener's own Music folder.</summary>
    public class LocalSong
    {
        public LocalSong(string id, string artist, string name, string folder = null)
        {
            Id = id;
            Artist = artist;
            Name = name;
            Folder = folder;
        }

        /// <summary>The folder name, which is Puck's song id.</summary>
        public string Id { get; }

        public string Artist { get; }

        /// <summary>The song's name from its json, or null if it has none.</summary>
        public string Name { get; }

        /// <summary>Full path of the song's folder, when known.</summary>
        public string Folder { get; }
    }

    /// <summary>Loose comparison of songs between two players' libraries.</summary>
    public static class SongKey
    {
        /// <summary>
        /// Lower-case letters and digits of artist and name, so "Beke - 001Deeper" and "beke – 001deeper" match.
        /// Returns null when there's nothing to compare.
        /// </summary>
        public static string Of(string artist, string name)
        {
            string a = Normalize(artist);
            string n = Normalize(name);
            if (n.Length == 0)
            {
                return null;
            }
            return a + "|" + n;
        }

        /// <summary>The key of a bare folder name like "Artist - Title".</summary>
        public static string OfId(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }
            int split = id.IndexOf(" - ", StringComparison.Ordinal);
            return split > 0 ? Of(id.Substring(0, split), id.Substring(split + 3)) : Of(null, id);
        }

        public static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            string decomposed = value.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
                if (category == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }
            return sb.ToString();
        }
    }
}
