using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Share
{
    /// <summary>
    /// Songs of shared playlists that the listener doesn't have yet. When they import one later, it goes
    /// into its playlist by itself. Saved as share.json in Puck/MusicPlayer.
    /// </summary>
    public class PendingSongs
    {
        public class Entry
        {
            [JsonProperty("playlist")]
            public string Playlist { get; set; }

            /// <summary>Where in the shared playlist the song was, so it lands in about the right place.</summary>
            [JsonProperty("position")]
            public int Position { get; set; }

            [JsonProperty("song")]
            public SharedSong Song { get; set; }
        }

        private class FileContents
        {
            [JsonProperty("version")]
            public int Version { get; set; } = 1;

            [JsonProperty("pending")]
            public List<Entry> Pending { get; set; } = new List<Entry>();
        }

        /// <summary>Kept short so a share code with thousands of songs can't grow the file forever.</summary>
        public const int MaxEntries = 5000;

        private readonly List<Entry> entries = new List<Entry>();

        public IReadOnlyList<Entry> Entries => entries;

        public event Action Changed;

        public List<Entry> For(string playlist)
        {
            return entries.FindAll(e => string.Equals(e.Playlist, playlist, StringComparison.OrdinalIgnoreCase));
        }

        public void Add(string playlist, int position, SharedSong song)
        {
            if (song == null || string.IsNullOrEmpty(playlist) || entries.Count >= MaxEntries)
            {
                return;
            }
            string key = SongKey.Of(song.Artist, song.Name) ?? SongKey.OfId(song.Id);
            if (entries.Exists(e => string.Equals(e.Playlist, playlist, StringComparison.OrdinalIgnoreCase)
                && (SongKey.Of(e.Song.Artist, e.Song.Name) ?? SongKey.OfId(e.Song.Id)) == key))
            {
                return;
            }
            entries.Add(new Entry { Playlist = playlist, Position = position, Song = song });
            Changed?.Invoke();
        }

        /// <summary>Forgets every pending song of a playlist, e.g. when it's deleted.</summary>
        public void Forget(string playlist)
        {
            if (entries.RemoveAll(e => string.Equals(e.Playlist, playlist, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                Changed?.Invoke();
            }
        }

        public void Rename(string from, string to)
        {
            bool changed = false;
            foreach (Entry entry in entries)
            {
                if (string.Equals(entry.Playlist, from, StringComparison.OrdinalIgnoreCase))
                {
                    entry.Playlist = to;
                    changed = true;
                }
            }
            if (changed)
            {
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// Takes out every pending song the listener now has. <paramref name="add"/> gets the playlist, the
        /// song's position in the shared playlist and the listener's song id; it returns false if the
        /// playlist is gone, which drops the entry too.
        /// </summary>
        public int Resolve(LibraryMatcher matcher, Func<string, int, string, bool> add)
        {
            int resolved = 0;
            List<Entry> done = new List<Entry>();
            foreach (Entry entry in entries)
            {
                LocalSong local = matcher.Find(entry.Song);
                if (local == null)
                {
                    continue;
                }
                done.Add(entry);
                if (add(entry.Playlist, entry.Position, local.Id))
                {
                    resolved++;
                }
            }
            if (done.Count > 0)
            {
                entries.RemoveAll(done.Contains);
                Changed?.Invoke();
            }
            return resolved;
        }

        public void Load(string path, Action<string> warn)
        {
            entries.Clear();
            try
            {
                if (File.Exists(path))
                {
                    FileContents contents = JsonConvert.DeserializeObject<FileContents>(File.ReadAllText(path));
                    foreach (Entry entry in contents?.Pending ?? new List<Entry>())
                    {
                        if (entry?.Song != null && !string.IsNullOrEmpty(entry.Playlist) && entries.Count < MaxEntries)
                        {
                            entries.Add(entry);
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is JsonException || e is UnauthorizedAccessException)
            {
                warn?.Invoke("Could not read " + path + ": " + e.Message);
            }
        }

        public void Save(string path)
        {
            string json = JsonConvert.SerializeObject(new FileContents { Pending = entries }, Formatting.Indented);
            Player.Core.JsonFiles.WriteAtomically(path, json);
        }
    }
}
