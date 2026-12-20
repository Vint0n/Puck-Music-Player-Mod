using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace PuckMusicPlayer.Import
{
    /// <summary>Fetches a URL. Returns null when the request fails.</summary>
    public interface IWebFetcher
    {
        byte[] Get(string url);
    }

    public sealed class SongInfo
    {
        /// <summary>Cover image bytes (jpg or png), or null.</summary>
        public byte[] CoverData { get; set; }

        public string CoverExtension { get; set; }

        /// <summary>A Spotify search link for the song (its artist and title).</summary>
        public string SpotifyLink { get; set; }

        /// <summary>Where the match came from, for the log: "iTunes", "Deezer" or null.</summary>
        public string Source { get; set; }
    }

    /// <summary>
    /// Finds a cover and a Spotify link for a song from its artist and title, using services
    /// that need no account or key: iTunes Search for the track's cover art (600x600), with
    /// Deezer search as a fallback. Only a result whose title and artist both match is used:
    /// a wrong cover is worse than none.
    ///
    /// The link is a Spotify search for the song, which opens Spotify on it in one click.
    /// Linking the exact track needs Spotify's own API, which requires an account and key
    /// (song.link's free API, which could translate links, was shut down).
    /// </summary>
    public sealed class SongInfoLookup
    {
        private readonly IWebFetcher web;

        public SongInfoLookup(IWebFetcher web)
        {
            this.web = web ?? throw new ArgumentNullException(nameof(web));
        }

        /// <summary>
        /// Looks the song up. Never throws for network or parse problems; returns what it found.
        /// Returns null without asking anything when artist or title is missing.
        /// </summary>
        public SongInfo Find(string artist, string title, bool wantCover = true, bool wantLink = true)
        {
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title)) return null;
            if (!wantCover && !wantLink) return null;

            var info = new SongInfo();
            if (wantCover)
            {
                Match match = SafeMatch(() => FindOnItunes(artist, title)) ?? SafeMatch(() => FindOnDeezer(artist, title));
                if (match?.CoverUrl != null)
                {
                    byte[] image = web.Get(match.CoverUrl);
                    string extension = Id3Reader.ImageExtension(image);
                    if (extension != null)
                    {
                        info.CoverData = image;
                        info.CoverExtension = extension;
                        info.Source = match.Source;
                    }
                }
            }
            if (wantLink)
            {
                info.SpotifyLink = SpotifySearchLink(artist, title);
            }
            return info;
        }

        public static string SpotifySearchLink(string artist, string title)
        {
            return "https://open.spotify.com/search/" + Uri.EscapeDataString(CleanTitle(artist + " " + title));
        }

        private sealed class Match
        {
            public string Source;
            public string CoverUrl;
        }

        private Match FindOnItunes(string artist, string title)
        {
            string url = "https://itunes.apple.com/search?media=music&entity=song&limit=10&term=" + Uri.EscapeDataString(artist + " " + CleanTitle(title));
            JObject json = GetJson(url);
            if (json?["results"] is JArray results)
            {
                foreach (JToken result in results)
                {
                    if (!Matches(artist, title, (string)result["artistName"], (string)result["trackName"])) continue;
                    string artwork = (string)result["artworkUrl100"];
                    return new Match
                    {
                        Source = "iTunes",
                        // iTunes serves any size by rewriting the size in the file name.
                        CoverUrl = artwork != null ? Regex.Replace(artwork, @"/\d+x\d+(bb)?\.(jpg|png)$", "/600x600bb.jpg") : null,
                    };
                }
            }
            return null;
        }

        private Match FindOnDeezer(string artist, string title)
        {
            string url = "https://api.deezer.com/search?limit=10&q=" + Uri.EscapeDataString("artist:\"" + artist + "\" track:\"" + CleanTitle(title) + "\"");
            JObject json = GetJson(url);
            if (json?["data"] is JArray results)
            {
                foreach (JToken result in results)
                {
                    if (!Matches(artist, title, (string)result["artist"]?["name"], (string)result["title"])) continue;
                    return new Match
                    {
                        Source = "Deezer",
                        CoverUrl = (string)result["album"]?["cover_xl"] ?? (string)result["album"]?["cover_big"],
                    };
                }
            }
            return null;
        }

        private JObject GetJson(string url)
        {
            byte[] bytes = web.Get(url);
            if (bytes == null || bytes.Length == 0) return null;
            return JObject.Parse(Encoding.UTF8.GetString(bytes));
        }

        private static Match SafeMatch(Func<Match> find)
        {
            try { return find(); }
            catch (Exception) { return null; } // bad json or an unexpected shape: treat as not found
        }

        /// <summary>
        /// True when a search result is the same song: same title (ignoring "(feat. ...)",
        /// "- Remastered" and punctuation) and an artist that overlaps with ours.
        /// </summary>
        public static bool Matches(string artist, string title, string foundArtist, string foundTitle)
        {
            if (string.IsNullOrWhiteSpace(foundArtist) || string.IsNullOrWhiteSpace(foundTitle)) return false;
            if (Normalize(CleanTitle(title)) != Normalize(CleanTitle(foundTitle))) return false;

            var ours = ArtistNames(artist);
            var theirs = ArtistNames(foundArtist);
            return ours.Overlaps(theirs) || Normalize(artist) == Normalize(foundArtist);
        }

        /// <summary>Drops "(feat. X)", "[Official Video]", " - Remastered 2011" style suffixes.</summary>
        public static string CleanTitle(string title)
        {
            if (title == null) return string.Empty;
            string cleaned = Regex.Replace(title, @"\s*[\(\[][^\)\]]*(feat\.?|ft\.?|featuring|official|video|audio|lyrics?|remaster(ed)?|hq|hd)[^\)\]]*[\)\]]", string.Empty, RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned, @"\s+-\s+(\d{4}\s+)?remaster(ed)?(\s+\d{4})?\s*$", string.Empty, RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned, @"\s+(feat\.?|ft\.?|featuring)\s+.*$", string.Empty, RegexOptions.IgnoreCase);
            return cleaned.Trim();
        }

        private static HashSet<string> ArtistNames(string artist)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string part in Regex.Split(artist ?? string.Empty, @"\s*(?:,|&|\band\b|\bx\b|\bfeat\.?|\bft\.?|\bfeaturing\b|/|;)\s*", RegexOptions.IgnoreCase))
            {
                string name = Normalize(part);
                if (name.Length > 0) names.Add(name);
            }
            return names;
        }

        /// <summary>Lowercase letters and digits only, accents removed.</summary>
        public static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string decomposed = value.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }
    }
}
