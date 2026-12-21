using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PuckMusicPlayer.Import;

namespace PuckMusicPlayer.Share
{
    /// <summary>
    /// Adds a song someone shared to Puck/Music, keeping its song.json (and so its drop) and cover.
    /// Like the importer, the folder is built in a staging folder and moved in whole, so Puck never
    /// loads half a song.
    /// </summary>
    public class SongInstaller
    {
        /// <summary>Bigger song.json files than this are replaced: Puck's own are a few hundred bytes.</summary>
        public const int MaxJsonBytes = 64 * 1024;

        public const long MaxCoverBytes = 16L * 1024 * 1024;

        /// <summary>Biggest audio file accepted from another player.</summary>
        public const long MaxSongBytes = 200L * 1024 * 1024;

        private readonly string musicDirectory;
        private readonly string stagingDirectory;

        public SongInstaller(string musicDirectory, string stagingDirectory)
        {
            this.musicDirectory = musicDirectory;
            this.stagingDirectory = stagingDirectory;
        }

        public string MusicDirectory => musicDirectory;

        /// <summary>A fresh, empty folder to put a song's files in before <see cref="Install"/>.</summary>
        public string NewStagingFolder()
        {
            string folder = Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        /// <summary>
        /// Moves a staged song into Puck/Music and returns its id. <paramref name="staged"/> holds
        /// <c>song.mp3</c> or <c>song.ogg</c>, and optionally <c>song.json</c> and <c>cover.jpg</c>/<c>cover.png</c>.
        /// The folder gets the name the sender used (made safe and unique), else "Artist - Name" from the json.
        /// </summary>
        public string Install(string staged, string wantedName)
        {
            string audio = FindAudio(staged) ?? throw new InvalidDataException("The song has no mp3 or ogg");
            string json = Path.Combine(staged, "song.json");
            ReadJson(json, out string artist, out string name, out bool jsonUsable);
            if (!jsonUsable)
            {
                // Puck would skip a song with a broken json, so write a plain one instead.
                TryDelete(json);
                File.WriteAllText(json, SongFolder.Json(artist, name ?? wantedName, null, null));
            }
            foreach (string cover in new[] { "cover.jpg", "cover.png" })
            {
                string path = Path.Combine(staged, cover);
                if (File.Exists(path) && new FileInfo(path).Length > MaxCoverBytes)
                {
                    TryDelete(path);
                }
            }

            string baseName = !string.IsNullOrWhiteSpace(wantedName)
                ? SongFolder.BaseName(null, wantedName, null)
                : SongFolder.BaseName(artist, name, Path.GetFileName(audio));
            Directory.CreateDirectory(musicDirectory);
            string id = SongFolder.UniqueName(musicDirectory, baseName);
            string destination = Path.Combine(musicDirectory, id);

            if (SameRoot(staged, musicDirectory))
            {
                Directory.Move(staged, destination);
                return id;
            }

            // Directory.Move can't cross drives (Puck's --musicPath). Copy instead, audio last, so
            // until then Puck sees a folder without audio and skips it.
            Directory.CreateDirectory(destination);
            try
            {
                foreach (string file in Directory.GetFiles(staged))
                {
                    if (!string.Equals(file, audio, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
                    }
                }
                string target = Path.Combine(destination, Path.GetFileName(audio));
                File.Copy(audio, target + ".part");
                File.Move(target + ".part", target);
            }
            catch
            {
                TryDeleteDirectory(destination);
                throw;
            }
            TryDeleteDirectory(staged);
            return id;
        }

        /// <summary>The artist and name in a song.json. <paramref name="usable"/> is false if it's missing, too big or broken.</summary>
        public static void ReadJson(string path, out string artist, out string name, out bool usable)
        {
            artist = null;
            name = null;
            usable = false;
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > MaxJsonBytes)
                {
                    return;
                }
                JObject json = JObject.Parse(File.ReadAllText(path));
                artist = json["artist"]?.Type == JTokenType.String ? (string)json["artist"] : null;
                name = json["name"]?.Type == JTokenType.String ? (string)json["name"] : null;
                usable = true;
            }
            catch (Exception e) when (e is IOException || e is Newtonsoft.Json.JsonException || e is UnauthorizedAccessException)
            {
            }
        }

        public static string FindAudio(string folder)
        {
            foreach (string extension in new[] { ".mp3", ".ogg" })
            {
                string path = Path.Combine(folder, "song" + extension);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return null;
        }

        public static bool IsAudio(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".ogg", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsImage(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>"cover.jpg" or "cover.png" for an image file name.</summary>
        public static string CoverName(string path)
        {
            return string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase) ? "cover.png" : "cover.jpg";
        }

        public static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        public static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        private static bool SameRoot(string a, string b)
        {
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The files of a song folder, picked the way Puck picks them (first of each kind by name).</summary>
    public class SongFiles
    {
        public string Audio { get; private set; }

        public string Json { get; private set; }

        public string Cover { get; private set; }

        public static SongFiles In(string folder)
        {
            string[] all = Directory.GetFiles(folder);
            Array.Sort(all, StringComparer.Ordinal);
            return new SongFiles
            {
                Audio = all.FirstOrDefault(SongInstaller.IsAudio),
                Json = all.FirstOrDefault(f => string.Equals(Path.GetExtension(f), ".json", StringComparison.OrdinalIgnoreCase)),
                Cover = all.FirstOrDefault(SongInstaller.IsImage),
            };
        }

        /// <summary>The song as it's described to other players: its json's fields, and the audio's size.</summary>
        public SharedSong Describe(string id, bool includeSize)
        {
            SharedSong song = new SharedSong { Id = id };
            if (Json != null)
            {
                try
                {
                    if (new FileInfo(Json).Length <= SongInstaller.MaxJsonBytes)
                    {
                        Newtonsoft.Json.Linq.JObject json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Json));
                        song.Artist = Text(json, "artist");
                        song.Name = Text(json, "name");
                        song.Link = Text(json, "link");
                        song.Drop = Text(json, "drop");
                    }
                }
                catch (Exception e) when (e is IOException || e is JsonException)
                {
                }
            }
            if (includeSize && Audio != null)
            {
                song.Size = new FileInfo(Audio).Length;
            }
            return song;
        }

        private static string Text(Newtonsoft.Json.Linq.JObject json, string key)
        {
            Newtonsoft.Json.Linq.JToken token = json[key];
            if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null)
            {
                return null;
            }
            string value = token.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)token : token.ToString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
