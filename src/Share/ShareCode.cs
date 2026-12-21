using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PuckMusicPlayer.Share
{
    /// <summary>
    /// A playlist as a line of text, to paste in Discord or anywhere else. It holds each song's artist, name,
    /// drop and link, never audio, so the receiver builds the playlist from songs they already have.
    ///
    /// Format: <c>PMP1-</c> followed by the compact json, deflated and in url-safe base64.
    /// <c>PMP0-</c> is the same without compression, used only if deflate isn't available.
    /// </summary>
    public static class ShareCode
    {
        public const string Prefix = "PMP";

        /// <summary>Codes over this many characters are refused, so a bad paste can't stall the game.</summary>
        public const int MaxCodeLength = 200000;

        private const int MaxJsonBytes = 1 << 20;

        private static readonly Regex Token = new Regex(@"PMP([01])-([A-Za-z0-9_\-]+)", RegexOptions.CultureInvariant);

        public static string Encode(SharedPlaylist playlist)
        {
            byte[] json = Encoding.UTF8.GetBytes(ToCompactJson(playlist));
            try
            {
                return Prefix + "1-" + Base64Url(Deflate(json));
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Deflate needs the runtime's native zlib; fall back rather than fail.
                return Prefix + "0-" + Base64Url(json);
            }
        }

        /// <summary>True if <paramref name="text"/> has a share code in it anywhere.</summary>
        public static bool Contains(string text)
        {
            return !string.IsNullOrEmpty(text) && text.Length <= MaxCodeLength && Token.IsMatch(text);
        }

        /// <summary>
        /// Reads the first share code in <paramref name="text"/>, which may have other words around it.
        /// Throws <see cref="FormatException"/> with a reason a listener can read.
        /// </summary>
        public static SharedPlaylist Decode(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new FormatException("The clipboard is empty. Copy a share code first.");
            }
            if (text.Length > MaxCodeLength)
            {
                throw new FormatException("That's too long to be a share code.");
            }
            Match match = Token.Match(text);
            if (!match.Success)
            {
                throw new FormatException("There's no share code on the clipboard. Codes start with PMP1-.");
            }
            byte[] data;
            try
            {
                data = FromBase64Url(match.Groups[2].Value);
            }
            catch (FormatException)
            {
                throw new FormatException("That share code is incomplete. Copy all of it and try again.");
            }
            byte[] json;
            try
            {
                json = match.Groups[1].Value == "1" ? Inflate(data) : data;
            }
            catch (InvalidDataException)
            {
                throw new FormatException("That share code is incomplete. Copy all of it and try again.");
            }
            catch (Exception e) when (!(e is FormatException) && !(e is OutOfMemoryException))
            {
                // Deflate needs the runtime's native zlib.
                throw new FormatException("Could not unpack the share code (" + e.GetType().Name + ").");
            }
            if (json.Length > MaxJsonBytes)
            {
                throw new FormatException("That share code is too big.");
            }
            try
            {
                return FromCompactJson(Encoding.UTF8.GetString(json));
            }
            catch (JsonException)
            {
                throw new FormatException("That share code is damaged. Copy all of it and try again.");
            }
        }

        // {"v":1,"n":"Name","c":2,"s":[["artist","name","drop","link","id"], ...]}
        // "c" is the index of the song whose cover is the playlist's cover; a code can't carry an image.
        // Trailing empty fields are left off, and so is the id when it's just "Artist - Name".
        internal static string ToCompactJson(SharedPlaylist playlist)
        {
            JArray songs = new JArray();
            foreach (SharedSong song in playlist?.Songs ?? new List<SharedSong>())
            {
                string id = song.Id;
                if (id != null && SongKey.OfId(id) == SongKey.Of(song.Artist, song.Name) && !string.IsNullOrEmpty(song.Name))
                {
                    id = null;
                }
                string name = song.Name;
                if (string.IsNullOrEmpty(name) && id == null)
                {
                    name = song.Id;
                }
                string[] fields = { song.Artist, name, song.Drop, song.Link, id };
                int count = fields.Length;
                while (count > 0 && string.IsNullOrEmpty(fields[count - 1]))
                {
                    count--;
                }
                JArray entry = new JArray();
                for (int i = 0; i < count; i++)
                {
                    entry.Add(fields[i] ?? string.Empty);
                }
                songs.Add(entry);
            }
            JObject root = new JObject
            {
                ["v"] = 1,
                ["n"] = playlist?.Name ?? string.Empty,
                ["s"] = songs,
            };
            int cover = playlist?.CoverSongIndex() ?? -1;
            if (cover >= 0)
            {
                root["c"] = cover;
            }
            return root.ToString(Formatting.None);
        }

        internal static SharedPlaylist FromCompactJson(string json)
        {
            JObject root = JObject.Parse(json);
            SharedPlaylist playlist = new SharedPlaylist { Name = SharedSong.Clean(root["n"]?.Type == JTokenType.String ? (string)root["n"] : null, 40) ?? "Shared playlist" };
            int cover = root["c"]?.Type == JTokenType.Integer ? (int)root["c"] : -1;
            if (root["s"] is JArray songs)
            {
                for (int index = 0; index < songs.Count; index++)
                {
                    JToken token = songs[index];
                    if (!(token is JArray entry))
                    {
                        continue;
                    }
                    SharedSong song = new SharedSong
                    {
                        Artist = Field(entry, 0),
                        Name = Field(entry, 1),
                        Drop = Field(entry, 2),
                        Link = Field(entry, 3),
                        Id = Field(entry, 4),
                    };
                    if (song.Id == null && song.Name != null)
                    {
                        song.Id = string.IsNullOrEmpty(song.Artist) ? song.Name : song.Artist + " - " + song.Name;
                    }
                    song.Sanitize();
                    if (song.Name != null || song.Id != null)
                    {
                        playlist.Songs.Add(song);
                        if (index == cover)
                        {
                            playlist.CoverSong = song.Id;
                        }
                    }
                }
            }
            return playlist;
        }

        private static string Field(JArray entry, int index)
        {
            if (index >= entry.Count)
            {
                return null;
            }
            string value = entry[index].Type == JTokenType.String ? (string)entry[index] : null;
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static byte[] Deflate(byte[] data)
        {
            using (MemoryStream output = new MemoryStream())
            {
                using (DeflateStream deflate = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true))
                {
                    deflate.Write(data, 0, data.Length);
                }
                return output.ToArray();
            }
        }

        private static byte[] Inflate(byte[] data)
        {
            using (MemoryStream input = new MemoryStream(data))
            using (DeflateStream inflate = new DeflateStream(input, CompressionMode.Decompress))
            using (MemoryStream output = new MemoryStream())
            {
                byte[] buffer = new byte[16384];
                int read;
                while ((read = inflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    if (output.Length > MaxJsonBytes)
                    {
                        throw new FormatException("That share code is too big.");
                    }
                }
                return output.ToArray();
            }
        }

        private static string Base64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static byte[] FromBase64Url(string text)
        {
            string base64 = text.Replace('-', '+').Replace('_', '/');
            switch (base64.Length % 4)
            {
                case 2: base64 += "=="; break;
                case 3: base64 += "="; break;
                case 1: throw new FormatException("Bad length");
            }
            return Convert.FromBase64String(base64);
        }
    }
}
