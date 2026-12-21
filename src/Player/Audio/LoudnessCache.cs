using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Player.Audio
{
    /// <summary>A song's measured loudness.</summary>
    public sealed class SongLoudness
    {
        [JsonProperty("size")]
        public long Size { get; set; }

        [JsonProperty("modified")]
        public long ModifiedTicks { get; set; }

        /// <summary>Integrated loudness in LUFS, or null for silence.</summary>
        [JsonProperty("lufs")]
        public double? Lufs { get; set; }

        /// <summary>Sample peak in dBFS, or null for silence.</summary>
        [JsonProperty("peak")]
        public double? PeakDb { get; set; }
    }

    /// <summary>
    /// Measured loudness per audio file, saved in Puck/MusicPlayer/loudness.json so each song
    /// is measured once. Keyed by the audio file's full path; an entry counts only while the
    /// file's size and modified time still match. Thread-safe.
    /// </summary>
    public sealed class LoudnessCache
    {
        private readonly object gate = new object();
        private readonly string path;
        private Dictionary<string, SongLoudness> entries;
        private bool dirty;

        public LoudnessCache(string path)
        {
            this.path = path;
        }

        /// <summary>The cached loudness of an audio file, or null when it hasn't been measured (or changed since).</summary>
        public SongLoudness Get(string audioFile)
        {
            if (string.IsNullOrEmpty(audioFile)) return null;
            FileInfo info;
            try
            {
                info = new FileInfo(audioFile);
                if (!info.Exists) return null;
            }
            catch (Exception)
            {
                return null;
            }
            lock (gate)
            {
                Load();
                return entries.TryGetValue(Key(audioFile), out SongLoudness entry)
                    && entry.Size == info.Length && entry.ModifiedTicks == info.LastWriteTimeUtc.Ticks
                    ? entry
                    : null;
            }
        }

        public void Set(string audioFile, double? lufs, double? peakDb)
        {
            var info = new FileInfo(audioFile);
            lock (gate)
            {
                Load();
                entries[Key(audioFile)] = new SongLoudness
                {
                    Size = info.Length,
                    ModifiedTicks = info.LastWriteTimeUtc.Ticks,
                    Lufs = lufs.HasValue ? Math.Round(lufs.Value, 2) : (double?)null,
                    PeakDb = peakDb.HasValue ? Math.Round(peakDb.Value, 2) : (double?)null,
                };
                dirty = true;
            }
        }

        /// <summary>Drops entries for files that no longer exist.</summary>
        public int Prune()
        {
            lock (gate)
            {
                Load();
                var gone = new List<string>();
                foreach (string key in entries.Keys)
                {
                    if (!File.Exists(key)) gone.Add(key);
                }
                foreach (string key in gone) entries.Remove(key);
                if (gone.Count > 0) dirty = true;
                return gone.Count;
            }
        }

        /// <summary>Writes changes to disk, if there are any.</summary>
        public void Save()
        {
            lock (gate)
            {
                if (!dirty || entries == null) return;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonConvert.SerializeObject(entries, Formatting.Indented));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
                dirty = false;
            }
        }

        private void Load()
        {
            if (entries != null) return;
            try
            {
                if (File.Exists(path))
                {
                    var loaded = JsonConvert.DeserializeObject<Dictionary<string, SongLoudness>>(File.ReadAllText(path));
                    if (loaded != null)
                    {
                        entries = new Dictionary<string, SongLoudness>(StringComparer.OrdinalIgnoreCase);
                        foreach (var pair in loaded)
                        {
                            if (pair.Value != null) entries[pair.Key] = pair.Value;
                        }
                        return;
                    }
                }
            }
            catch (Exception)
            {
                // Measured again as needed.
            }
            entries = new Dictionary<string, SongLoudness>(StringComparer.OrdinalIgnoreCase);
        }

        private static string Key(string audioFile) => Path.GetFullPath(audioFile);
    }
}
