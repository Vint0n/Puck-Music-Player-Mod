using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Share
{
    /// <summary>
    /// A song pack: one zip with a playlist and its songs, to send to a friend any way you like.
    ///
    /// <code>
    /// puck-music-pack.json        {"version":1,"playlist":{"name":...,"songs":[...]}}
    /// Artist - Title/song.mp3     each song folder as it is in Puck/Music
    /// Artist - Title/song.json
    /// Artist - Title/cover.jpg
    /// </code>
    ///
    /// Installing also takes zips people made themselves: any folder in the zip with one mp3 or ogg in it
    /// is a song folder, and loose mp3s go to the import folder like any other dropped file.
    /// </summary>
    public static class SongPack
    {
        public const string ManifestName = "puck-music-pack.json";

        public const string FileSuffix = " (Puck Music).zip";

        /// <summary>The playlist's own cover image, at the top of the zip, plus ".png" or ".jpg".</summary>
        public const string CoverEntryStem = "playlist-cover";

        /// <summary>Most songs one pack may hold, so a bad zip can't flood the Music folder.</summary>
        public const int MaxSongs = 2000;

        public const long MaxSongBytes = 200L * 1024 * 1024;

        private class Manifest
        {
            [JsonProperty("version")]
            public int Version { get; set; } = 1;

            [JsonProperty("playlist")]
            public SharedPlaylist Playlist { get; set; }
        }

        /// <summary>
        /// Writes a pack of <paramref name="songs"/> (folders in Puck/Music) to <paramref name="zipPath"/>.
        /// Returns how many songs went in: folders without audio are left out.
        /// </summary>
        public static int Write(string zipPath, string playlistName, IEnumerable<LocalSong> songs, string coverSong = null, string coverImage = null)
        {
            SharedPlaylist playlist = new SharedPlaylist { Name = playlistName };
            string partial = zipPath + ".part";
            int count = 0;
            try
            {
                using (FileStream file = File.Create(partial))
                using (ZipWriter zip = new ZipWriter(file))
                {
                    HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (LocalSong song in songs)
                    {
                        if (song?.Folder == null || !Directory.Exists(song.Folder) || !used.Add(song.Id))
                        {
                            continue;
                        }
                        SongFiles files = SongFiles.In(song.Folder);
                        if (files.Audio == null)
                        {
                            continue;
                        }
                        string folder = song.Id + "/";
                        zip.AddFile(folder + "song" + Path.GetExtension(files.Audio).ToLowerInvariant(), files.Audio);
                        if (files.Json != null && new FileInfo(files.Json).Length <= SongInstaller.MaxJsonBytes)
                        {
                            zip.AddFile(folder + "song.json", files.Json);
                        }
                        if (files.Cover != null)
                        {
                            zip.AddFile(folder + SongInstaller.CoverName(files.Cover), files.Cover);
                        }
                        playlist.Songs.Add(files.Describe(song.Id, includeSize: true));
                        count++;
                    }
                    if (coverImage != null && File.Exists(coverImage) && new FileInfo(coverImage).Length <= PlaylistCoverRules.MaxBytes)
                    {
                        zip.AddFile(CoverEntryStem + PlaylistCoverRules.Extension(coverImage), coverImage);
                        playlist.CoverImageSize = new FileInfo(coverImage).Length;
                    }
                    else if (coverSong != null && used.Contains(coverSong))
                    {
                        playlist.CoverSong = coverSong;
                    }
                    zip.AddText(ManifestName, JsonConvert.SerializeObject(new Manifest { Playlist = playlist }, Formatting.Indented));
                }
                if (File.Exists(zipPath))
                {
                    File.Delete(zipPath);
                }
                File.Move(partial, zipPath);
                return count;
            }
            catch
            {
                SongInstaller.TryDelete(partial);
                throw;
            }
        }

        /// <summary>A file name for a pack of <paramref name="playlistName"/>, safe on Windows.</summary>
        public static string FileName(string playlistName)
        {
            return Import.SongFolder.BaseName(null, string.IsNullOrWhiteSpace(playlistName) ? "Songs" : playlistName, null) + FileSuffix;
        }

        /// <summary>True if a zip looks like it has songs in it (a manifest, or any mp3 or ogg).</summary>
        public static bool LooksLikeSongs(string zipPath)
        {
            using (ZipReader zip = ZipReader.Open(zipPath))
            {
                return zip.Entries.Any(e => e.Name == ManifestName || (!e.IsDirectory && SongInstaller.IsAudio(e.Name)));
            }
        }

        /// <summary>
        /// Adds the songs in a zip to Puck/Music. Songs the listener already has are not added twice.
        /// Loose mp3s and oggs (not in a song folder) are put in <paramref name="importDirectory"/> for the importer.
        /// </summary>
        public static PackResult Install(string zipPath, SongInstaller installer, LibraryMatcher matcher, string importDirectory)
        {
            PackResult result = new PackResult();
            using (ZipReader zip = ZipReader.Open(zipPath))
            {
                List<ZipEntry> files = zip.Entries.Where(e => !e.IsDirectory && IsSafe(e.Name)).ToList();
                Manifest manifest = ReadManifest(zip, files);

                // A song folder is a folder with exactly one audio file directly in it.
                Dictionary<string, List<ZipEntry>> byFolder = new Dictionary<string, List<ZipEntry>>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipEntry entry in files)
                {
                    string folder = FolderOf(entry.Name);
                    if (!byFolder.TryGetValue(folder, out List<ZipEntry> list))
                    {
                        byFolder[folder] = list = new List<ZipEntry>();
                    }
                    list.Add(entry);
                }

                // Folder in the zip -> the listener's song id.
                Dictionary<string, string> ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, List<ZipEntry>> folder in byFolder.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                {
                    List<ZipEntry> audio = folder.Value.Where(e => SongInstaller.IsAudio(e.Name)).ToList();
                    if (audio.Count == 0)
                    {
                        continue;
                    }
                    if (folder.Key.Length == 0 || audio.Count > 1)
                    {
                        ExtractLoose(zip, folder.Value, audio, importDirectory, result);
                        continue;
                    }
                    if (result.Added + result.AlreadyHad >= MaxSongs)
                    {
                        result.Problems.Add("Stopped after " + MaxSongs + " songs.");
                        break;
                    }
                    try
                    {
                        ids[folder.Key] = InstallFolder(zip, folder.Key, folder.Value, audio[0], installer, matcher, result);
                    }
                    catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
                    {
                        result.Problems.Add(LastSegment(folder.Key) + ": " + e.Message);
                    }
                }

                if (manifest?.Playlist != null)
                {
                    result.PlaylistName = manifest.Playlist.Name;
                    string coverSong = manifest.Playlist.CoverSong;
                    if (coverSong != null)
                    {
                        result.CoverSongId = ids.TryGetValue(coverSong, out string local) ? local
                            : matcher.Find(manifest.Playlist.Songs?.Find(s => s?.Id == coverSong))?.Id;
                    }
                    ZipEntry cover = files.FirstOrDefault(e => e.Name.IndexOf('/') < 0
                        && Path.GetFileNameWithoutExtension(e.Name) == CoverEntryStem
                        && PlaylistCoverRules.IsImageName(e.Name) && e.Size <= PlaylistCoverRules.MaxBytes);
                    if (cover != null)
                    {
                        string folder = installer.NewStagingFolder();
                        string path = Path.Combine(folder, CoverEntryStem + PlaylistCoverRules.Extension(cover.Name));
                        try
                        {
                            zip.ExtractToFile(cover, path);
                            result.CoverImagePath = path;
                        }
                        catch (Exception e) when (e is IOException || e is InvalidDataException)
                        {
                            SongInstaller.TryDeleteDirectory(folder);
                            result.Problems.Add("playlist cover: " + e.Message);
                        }
                    }
                    foreach (SharedSong song in manifest.Playlist.Songs ?? new List<SharedSong>())
                    {
                        string id = song?.Id != null && ids.TryGetValue(song.Id, out string local) ? local : matcher.Find(song)?.Id;
                        if (id != null && !result.SongIds.Contains(id))
                        {
                            result.SongIds.Add(id);
                        }
                    }
                }
                else
                {
                    result.SongIds.AddRange(ids.Values.Distinct());
                }
            }
            return result;
        }

        private static string InstallFolder(ZipReader zip, string folder, List<ZipEntry> entries, ZipEntry audio, SongInstaller installer, LibraryMatcher matcher, PackResult result)
        {
            if (audio.Size > MaxSongBytes)
            {
                throw new InvalidDataException("the audio file is over " + (MaxSongBytes >> 20) + " MB");
            }
            ZipEntry json = entries.Where(e => string.Equals(Path.GetExtension(e.Name), ".json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Name, StringComparer.Ordinal).FirstOrDefault();
            ZipEntry cover = entries.Where(e => SongInstaller.IsImage(e.Name) && e.Size <= SongInstaller.MaxCoverBytes)
                .OrderBy(e => e.Name, StringComparer.Ordinal).FirstOrDefault();

            string staged = installer.NewStagingFolder();
            try
            {
                if (json != null && json.Size <= SongInstaller.MaxJsonBytes)
                {
                    zip.ExtractToFile(json, Path.Combine(staged, "song.json"));
                }
                SongInstaller.ReadJson(Path.Combine(staged, "song.json"), out string artist, out string name, out _);
                string wanted = LastSegment(folder);
                LocalSong existing = matcher.Find(new SharedSong { Id = wanted, Artist = artist, Name = name });
                if (existing != null)
                {
                    result.AlreadyHad++;
                    return existing.Id;
                }

                zip.ExtractToFile(audio, Path.Combine(staged, "song" + Path.GetExtension(audio.Name).ToLowerInvariant()));
                if (cover != null)
                {
                    zip.ExtractToFile(cover, Path.Combine(staged, SongInstaller.CoverName(cover.Name)));
                }
                string id = installer.Install(staged, wanted);
                matcher.Add(new LocalSong(id, artist, name, Path.Combine(installer.MusicDirectory, id)));
                result.Added++;
                return id;
            }
            finally
            {
                SongInstaller.TryDeleteDirectory(staged);
            }
        }

        private static void ExtractLoose(ZipReader zip, List<ZipEntry> entries, List<ZipEntry> audio, string importDirectory, PackResult result)
        {
            Directory.CreateDirectory(importDirectory);
            foreach (ZipEntry entry in audio)
            {
                if (entry.Size > MaxSongBytes)
                {
                    result.Problems.Add(Path.GetFileName(entry.Name) + ": over " + (MaxSongBytes >> 20) + " MB");
                    continue;
                }
                string stem = Path.GetFileNameWithoutExtension(entry.Name);
                string target = FreePath(importDirectory, Import.SongFolder.BaseName(null, stem, null), Path.GetExtension(entry.Name).ToLowerInvariant());
                // Extract next to it under a temporary name, so the importer never sees half a file.
                string partial = target + ".part";
                try
                {
                    // An image with the same name is the song's cover, as with files dropped in directly.
                    ZipEntry image = entries.FirstOrDefault(e => SongInstaller.IsImage(e.Name)
                        && string.Equals(Path.GetFileNameWithoutExtension(e.Name), stem, StringComparison.OrdinalIgnoreCase)
                        && e.Size <= SongInstaller.MaxCoverBytes);
                    if (image != null)
                    {
                        zip.ExtractToFile(image, Path.ChangeExtension(target, Path.GetExtension(image.Name).ToLowerInvariant()));
                    }
                    zip.ExtractToFile(entry, partial);
                    File.Move(partial, target);
                    result.SentToImporter++;
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
                {
                    SongInstaller.TryDelete(partial);
                    result.Problems.Add(Path.GetFileName(entry.Name) + ": " + e.Message);
                }
            }
        }

        private static Manifest ReadManifest(ZipReader zip, List<ZipEntry> files)
        {
            ZipEntry entry = files.FirstOrDefault(e => e.Name == ManifestName);
            if (entry == null)
            {
                return null;
            }
            try
            {
                return JsonConvert.DeserializeObject<Manifest>(zip.ReadText(entry));
            }
            catch (Exception e) when (e is JsonException || e is InvalidDataException)
            {
                return null;
            }
        }

        private static string FreePath(string directory, string stem, string extension)
        {
            string path = Path.Combine(directory, stem + extension);
            for (int n = 2; File.Exists(path) || File.Exists(path + ".part"); n++)
            {
                path = Path.Combine(directory, stem + " (" + n + ")" + extension);
            }
            return path;
        }

        /// <summary>Entries that would land outside the folder they're extracted to are ignored.</summary>
        private static bool IsSafe(string name)
        {
            if (name.Length == 0 || name.StartsWith("/", StringComparison.Ordinal) || name.Contains(":"))
            {
                return false;
            }
            foreach (string part in name.Split('/'))
            {
                if (part == ".." || part == ".")
                {
                    return false;
                }
            }
            // Mac zips carry a shadow copy of every file under __MACOSX.
            return !name.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase);
        }

        private static string FolderOf(string name)
        {
            int slash = name.LastIndexOf('/');
            return slash < 0 ? string.Empty : name.Substring(0, slash);
        }

        private static string LastSegment(string folder)
        {
            int slash = folder.LastIndexOf('/');
            return slash < 0 ? folder : folder.Substring(slash + 1);
        }
    }

    public class PackResult
    {
        /// <summary>The playlist's name, when the zip is a pack made by the mod.</summary>
        public string PlaylistName { get; set; }

        /// <summary>The listener's ids for the pack's songs, in the playlist's order.</summary>
        public List<string> SongIds { get; } = new List<string>();

        public int Added { get; set; }

        public int AlreadyHad { get; set; }

        /// <summary>Loose mp3s handed to the importer.</summary>
        public int SentToImporter { get; set; }

        public List<string> Problems { get; } = new List<string>();

        /// <summary>The listener's id of the song whose cover the playlist uses, or null.</summary>
        public string CoverSongId { get; set; }

        /// <summary>The playlist's own cover, extracted to a staging folder. Call <see cref="CleanUp"/> once it's copied.</summary>
        public string CoverImagePath { get; set; }

        public void CleanUp()
        {
            if (CoverImagePath != null)
            {
                SongInstaller.TryDeleteDirectory(Path.GetDirectoryName(CoverImagePath));
                CoverImagePath = null;
            }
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
