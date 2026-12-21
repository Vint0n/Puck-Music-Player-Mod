using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PuckMusicPlayer.Import
{
    /// <summary>
    /// Watches Puck/MusicPlayer/Import/ and imports every mp3 or ogg dropped there into
    /// Puck/Music/ on a background thread. Puck's own Music folder watcher then loads the
    /// new songs, so nothing here touches the game's state.
    ///
    /// Files that fail are moved to Import/Failed/ so they aren't retried forever.
    /// </summary>
    public sealed class ImportService : IDisposable
    {
        private static readonly TimeSpan StableFor = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        private readonly Logger log;
        private readonly SongImporter importer;
        private readonly object gate = new object();

        private FileSystemWatcher watcher;
        private Worker worker;

        public ImportService(Logger log, string modDirectory, string musicDirectory)
        {
            this.log = log;
            ImportDirectory = Path.Combine(modDirectory, "Import");
            FailedDirectory = Path.Combine(ImportDirectory, "Failed");
            MusicDirectory = musicDirectory;
            StagingDirectory = Path.Combine(modDirectory, ".staging");
            importer = new SongImporter(musicDirectory, StagingDirectory, GameAudioDecoder.Open,
                new SongInfoLookup(SharedFetcher), () => ImportSettings.LookUpOnline);
        }

        /// <summary>One fetcher for every lookup, so the per-service rate limits hold across them.</summary>
        private static readonly GameWebFetcher SharedFetcher = new GameWebFetcher();

        private static readonly Lazy<SongRemover> SharedRemover = new Lazy<SongRemover>(
            () => new SongRemover(ResolveMusicDirectory(), Path.Combine(Plugin.ModDirectory, "Removed")),
            LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>Removes songs into MusicPlayer/Removed, where they can be restored for a week.</summary>
        public static SongRemover Remover => SharedRemover.Value;

        /// <summary>
        /// Removes a song, logging what happened. Never throws. A song whose file is open
        /// (it's playing) is moved as soon as the game lets go of it.
        /// </summary>
        public static RemoveOutcome RemoveSong(string songId)
        {
            try
            {
                RemoveOutcome outcome = Remover.Remove(songId);
                switch (outcome)
                {
                    case RemoveOutcome.Removed:
                        Plugin.Log.Info("Removed \"" + songId + "\" (it can be restored for " + SongRemover.KeepFor.TotalDays + " days)");
                        break;
                    case RemoveOutcome.Pending:
                        Plugin.Log.Info("\"" + songId + "\" is in use; it will be removed once it stops playing");
                        break;
                    default:
                        Plugin.Log.Warning("Can't remove \"" + songId + "\": its folder is gone");
                        break;
                }
                return outcome;
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Removing \"" + songId + "\" failed", e);
                return RemoveOutcome.NotFound;
            }
        }

        /// <summary>Puts a removed song back. Returns its id, or null. Never throws.</summary>
        public static string RestoreSong(string binName)
        {
            try
            {
                string id = Remover.Restore(binName);
                if (id != null) Plugin.Log.Info("Restored \"" + id + "\"");
                return id;
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Restoring \"" + binName + "\" failed", e);
                return null;
            }
        }

        /// <summary>Deletes removed songs for good: one, or all when binName is null. Never throws.</summary>
        public static void DeleteRemovedForGood(string binName)
        {
            try
            {
                if (binName == null) Remover.PurgeAll();
                else Remover.Purge(binName);
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Deleting removed songs failed", e);
            }
        }

        private static void RetryRemovals()
        {
            if (!SharedRemover.IsValueCreated && !File.Exists(Path.Combine(Plugin.ModDirectory, "Removed", "pending.txt"))) return;
            try
            {
                int done = Remover.RetryPending();
                if (done > 0) Plugin.Log.Info("Removed " + done + " song(s) that were playing");
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Removing songs failed", e);
            }
        }

        private static void PurgeOldRemovals()
        {
            try
            {
                int purged = Remover.PurgeRemovedBefore(DateTime.UtcNow - SongRemover.KeepFor);
                if (purged > 0) Plugin.Log.Info("Deleted " + purged + " song(s) removed over a week ago");
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Cleaning up removed songs failed", e);
            }
        }

        /// <summary>Puck/MusicPlayer/Import: where players drop their mp3s.</summary>
        public static string ImportFolderPath => Path.Combine(Plugin.ModDirectory, "Import");

        /// <summary>
        /// Opens the import folder in the system file browser, creating it first if needed.
        /// For buttons: call on the main thread. Never throws; problems go to the log.
        /// </summary>
        public static void OpenImportFolder()
        {
            try
            {
                string path = ImportFolderPath;
                Directory.CreateDirectory(path);
                if (UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WindowsPlayer)
                {
                    // Explorer copes with spaces and brackets ("Program Files (x86)") that file:// URLs trip on.
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
                }
                else
                {
                    UnityEngine.Application.OpenURL(new Uri(path + Path.DirectorySeparatorChar).AbsoluteUri);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not open the import folder: " + e.Message);
            }
        }

        // ---------------------------------------------------------------- Existing songs

        private static int fillingLibrary;

        /// <summary>True while <see cref="FindMissingInfoForLibrary"/> is running.</summary>
        public static bool IsFindingMissingInfo => Volatile.Read(ref fillingLibrary) == 1;

        /// <summary>
        /// For every song in the Music folder without a cover or a link, looks them up online and
        /// saves what it finds, on a background thread. Results show up in <see cref="RecentImports"/>.
        /// iTunes allows about 20 requests a minute, so a big library takes a while.
        /// Returns false if a run is already going.
        /// </summary>
        public static bool FindMissingInfoForLibrary(string musicDirectory)
        {
            if (Interlocked.CompareExchange(ref fillingLibrary, 1, 0) != 0) return false;
            var thread = new Thread(() =>
            {
                int updated = 0, checkedCount = 0;
                try
                {
                    var lookup = new SongInfoLookup(SharedFetcher);
                    foreach (string folder in Directory.GetDirectories(musicDirectory).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    {
                        if (folder.EndsWith(Path.DirectorySeparatorChar + ".staging", StringComparison.Ordinal)) continue;
                        checkedCount++;
                        try
                        {
                            string message = FillMissingInfo(lookup, folder);
                            if (message != null)
                            {
                                updated++;
                                Record(Path.GetFileName(folder), true, message);
                            }
                        }
                        catch (Exception e)
                        {
                            Record(Path.GetFileName(folder), false, "Couldn't update: " + e.Message);
                        }
                    }
                    Record("Music folder", true, $"Checked {checkedCount} songs, added covers or links to {updated}.");
                }
                catch (Exception e)
                {
                    Record("Music folder", false, "Stopped looking up songs: " + e.Message);
                }
                finally
                {
                    Volatile.Write(ref fillingLibrary, 0);
                    Interlocked.Increment(ref recordsVersion);
                }
            })
            { IsBackground = true, Name = "PuckMusicPlayer Lookup" };
            Interlocked.Increment(ref recordsVersion);
            thread.Start();
            return true;
        }

        /// <summary>Adds a missing cover and link to one song folder. Returns what changed, or null.</summary>
        private static string FillMissingInfo(SongInfoLookup lookup, string folder)
        {
            string[] files = Directory.GetFiles(folder);
            bool hasCover = files.Any(IsCoverFile);
            string jsonPath = SongFolder.JsonPath(folder);
            string json = jsonPath != null ? File.ReadAllText(jsonPath) : string.Empty;
            bool hasLink = !string.IsNullOrEmpty(SongFolder.ReadField(json, "link"));
            string artist = SongFolder.ReadField(json, "artist");
            string title = SongFolder.ReadField(json, "name");
            if (hasCover && hasLink && !string.IsNullOrWhiteSpace(artist)) return null;
            var changes = new List<string>();
            if (string.IsNullOrWhiteSpace(artist))
            {
                // No artist: the name was probably a whole "Artist – Title" file name that
                // couldn't be split when it was imported. Split it now, and keep the result.
                SongFolder.GuessFromFileName((string.IsNullOrWhiteSpace(title) ? Path.GetFileName(folder) : title) + ".mp3",
                    out string guessedArtist, out string guessedTitle);
                if (!string.IsNullOrWhiteSpace(guessedArtist))
                {
                    artist = guessedArtist;
                    title = guessedTitle;
                    SongFolder.SetField(folder, "artist", artist);
                    SongFolder.SetField(folder, "name", title);
                    changes.Add("artist");
                }
                else if (string.IsNullOrWhiteSpace(title))
                {
                    title = guessedTitle;
                }
            }

            SongInfo info = lookup.Find(artist, title, wantCover: !hasCover, wantLink: !hasLink);
            if (info == null) return changes.Count > 0 ? "Added " + changes[0] : null; // no artist or title to go on

            if (!hasCover && info.CoverData != null)
            {
                File.WriteAllBytes(Path.Combine(folder, "cover" + info.CoverExtension), info.CoverData);
                changes.Add("cover from " + info.Source);
            }
            if (!hasLink && info.SpotifyLink != null)
            {
                // Renames the json, so Puck reloads the song. A new cover file alone does that too.
                SongFolder.SetField(folder, "link", info.SpotifyLink);
                changes.Add("Spotify link");
            }
            return changes.Count > 0 ? "Added " + string.Join(" and ", changes) : null;
        }

        private static bool IsCoverFile(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- Recent imports

        public sealed class ImportRecord
        {
            public DateTime Time { get; set; }

            public string FileName { get; set; }

            public bool Succeeded { get; set; }

            /// <summary>One line for the player panel, e.g. "Imported as beke - 001deeper: drop 1:02.2, cover from iTunes, Spotify link".</summary>
            public string Message { get; set; }
        }

        private const int MaxRecords = 20;
        private static readonly LinkedList<ImportRecord> Records = new LinkedList<ImportRecord>();
        private static int recordsVersion;

        /// <summary>Bumped whenever <see cref="RecentImports"/> changes, so a panel can redraw only then.</summary>
        public static int RecentImportsVersion => Volatile.Read(ref recordsVersion);

        /// <summary>The latest imports and failures, newest first. Safe from any thread.</summary>
        public static List<ImportRecord> RecentImports()
        {
            lock (Records)
            {
                return new List<ImportRecord>(Records);
            }
        }

        private static void Record(string fileName, bool succeeded, string message)
        {
            lock (Records)
            {
                Records.AddFirst(new ImportRecord { Time = DateTime.Now, FileName = fileName, Succeeded = succeeded, Message = message });
                while (Records.Count > MaxRecords) Records.RemoveLast();
            }
            Interlocked.Increment(ref recordsVersion);
        }

        /// <summary>The file being imported right now, or null. Safe from any thread.</summary>
        public static string CurrentlyImporting => Volatile.Read(ref currentlyImporting);

        private static string currentlyImporting;

        private static string Describe(ImportResult result)
        {
            var parts = new List<string>
            {
                result.DropSeconds.HasValue ? "drop " + SongFolder.FormatDrop(result.DropSeconds.Value) : "no drop found",
                result.HasCover ? "cover from " + result.CoverSource : "no cover",
            };
            if (result.Link != null) parts.Add("Spotify link");
            return "Imported as \"" + result.SongId + "\": " + string.Join(", ", parts);
        }

        private string StagingDirectory { get; }

        public string ImportDirectory { get; }

        public string FailedDirectory { get; }

        public string MusicDirectory { get; }

        /// <summary>Raised on the import thread after each song is imported.</summary>
        public event Action<ImportResult> Imported;

        /// <summary>The game's Music folder, honouring Puck's --musicPath argument.</summary>
        public static string ResolveMusicDirectory()
        {
            string path = CommandLineUtils.GetCommandLineArgument("--musicPath") ?? "./Music";
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception)
            {
                return Path.GetFullPath("./Music");
            }
        }

        /// <summary>
        /// Finds the biggest drop in any song file Puck can play, using the game's decoders.
        /// Slow (a few seconds per song): call it off the main thread.
        /// </summary>
        public static double? DetectDrop(string audioPath)
        {
            return new SongImporter(".", ".", GameAudioDecoder.Open).DetectDrop(audioPath);
        }

        /// <summary>
        /// Detects and saves the drop for a song folder in Puck/Music. Returns it, or null if
        /// none was found, in which case the song's current drop is left as it is.
        /// Slow: call it off the main thread.
        /// </summary>
        public static double? RedetectDrop(string songFolder)
        {
            string audio = Directory.GetFiles(songFolder)
                .Where(SongImporter.IsAudioFile)
                .OrderBy(f => f, StringComparer.Ordinal)
                .FirstOrDefault() ?? throw new FileNotFoundException("No mp3 or ogg in " + songFolder);
            double? drop = DetectDrop(audio);
            if (drop.HasValue) SongFolder.SetDrop(songFolder, drop);
            return drop;
        }

        public void Start()
        {
            lock (gate)
            {
                if (worker != null) return;
                Directory.CreateDirectory(ImportDirectory);
                CleanStaging();
                // Each start gets its own worker, so a worker still finishing an import
                // after Stop() never runs alongside a new one.
                worker = new Worker(this);
                StartWatcher(worker);
                worker.Start();
            }
            log.Info("Importing songs dropped in " + ImportDirectory + " into " + MusicDirectory);
        }

        public void Stop()
        {
            lock (gate)
            {
                if (watcher != null)
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.Dispose();
                    watcher = null;
                }
                // An import in progress finishes on its own thread; it never leaves a
                // partial song behind, and the worker exits right after it.
                worker?.Stop();
                worker = null;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>Removes half-built songs left behind if the game closed during an import.</summary>
        private void CleanStaging()
        {
            try
            {
                if (!Directory.Exists(StagingDirectory)) return;
                foreach (string folder in Directory.GetDirectories(StagingDirectory))
                {
                    // Recent ones may belong to an import still finishing after a quick restart.
                    if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > TimeSpan.FromMinutes(10))
                    {
                        Directory.Delete(folder, recursive: true);
                    }
                }
            }
            catch (Exception e)
            {
                log.Warning("Could not clean " + StagingDirectory + ": " + e.Message);
            }
        }

        private void StartWatcher(Worker owner)
        {
            try
            {
                watcher = new FileSystemWatcher(ImportDirectory)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    IncludeSubdirectories = false,
                };
                watcher.Created += (sender, e) => owner.Wake();
                watcher.Changed += (sender, e) => owner.Wake();
                watcher.Renamed += (sender, e) => owner.Wake();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception e)
            {
                // Polling still picks files up, just a little slower.
                log.Warning("Could not watch " + ImportDirectory + ": " + e.Message);
            }
        }

        /// <summary>One run of the import loop, on its own background thread.</summary>
        private sealed class Worker
        {
            private readonly ImportService service;
            private readonly AutoResetEvent wake = new AutoResetEvent(false);
            private readonly Dictionary<string, FileSnapshot> seen = new Dictionary<string, FileSnapshot>(StringComparer.OrdinalIgnoreCase);

            // Imported or failed files that couldn't be moved out of the way, so this run doesn't retry them.
            private readonly HashSet<FileSnapshot> done = new HashSet<FileSnapshot>();

            private volatile bool stopping;

            public Worker(ImportService service)
            {
                this.service = service;
            }

            private Logger Log => service.log;

            public void Start()
            {
                new Thread(Run) { IsBackground = true, Name = "PuckMusicPlayer Import" }.Start();
            }

            public void Wake()
            {
                if (stopping) return;
                try { wake.Set(); } catch (ObjectDisposedException) { }
            }

            public void Stop()
            {
                stopping = true;
                try { wake.Set(); } catch (ObjectDisposedException) { }
            }

            private void Run()
            {
                try
                {
                    PurgeOldRemovals();
                    while (!stopping)
                    {
                        RetryRemovals();
                        try
                        {
                            ScanOnce();
                        }
                        catch (Exception e)
                        {
                            Log.Exception("Import scan failed", e);
                        }
                        // Polling as well as watching: watchers miss events on some drives,
                        // and a file still being copied needs another look once it stops growing.
                        wake.WaitOne(PollInterval);
                    }
                }
                catch (Exception e)
                {
                    // Never let an exception escape a background thread: it can take the game down.
                    try { Log.Exception("Importer stopped", e); } catch { }
                }
                finally
                {
                    wake.Close();
                }
            }

            private void ScanOnce()
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(service.ImportDirectory);
                }
                catch (DirectoryNotFoundException)
                {
                    Directory.CreateDirectory(service.ImportDirectory);
                    return;
                }

                var present = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
                foreach (string gone in seen.Keys.Where(f => !present.Contains(f)).ToList())
                {
                    seen.Remove(gone);
                }
                done.RemoveWhere(d => !present.Contains(d.Path));

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    if (stopping) return;
                    if (!SongImporter.IsAudioFile(file) || !IsReady(file, out FileSnapshot snapshot)) continue;
                    if (done.Contains(snapshot)) continue;
                    ImportOne(file, snapshot);
                }
            }

            /// <summary>A file is ready once its size and time haven't changed for a second and nothing else has it open.</summary>
            private bool IsReady(string file, out FileSnapshot now)
            {
                try
                {
                    var info = new FileInfo(file);
                    now = new FileSnapshot(file, info.Length, info.LastWriteTimeUtc);
                }
                catch (IOException)
                {
                    now = default(FileSnapshot);
                    return false;
                }

                DateTime time = DateTime.UtcNow;
                if (!seen.TryGetValue(file, out FileSnapshot before) || !before.Equals(now))
                {
                    seen[file] = now.At(time);
                    return false;
                }
                if (time - before.CheckedAt < StableFor || now.Length == 0)
                {
                    return false;
                }

                try
                {
                    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                    return true;
                }
                catch (IOException)
                {
                    return false; // still being written by another program
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            }

            private void ImportOne(string file, FileSnapshot snapshot)
            {
                string name = Path.GetFileName(file);
                Log.Info("Importing " + name);
                ImportResult result;
                Volatile.Write(ref currentlyImporting, name);
                Interlocked.Increment(ref recordsVersion);
                try
                {
                    result = service.importer.Import(file);
                }
                catch (Exception e)
                {
                    Log.Error("Could not import " + name + ": " + e.Message);
                    Record(name, false, "Couldn't import: " + e.Message + " (moved to Import/Failed)");
                    MoveToFailed(file, snapshot, e.Message);
                    return;
                }
                finally
                {
                    Volatile.Write(ref currentlyImporting, null);
                    Interlocked.Increment(ref recordsVersion);
                }

                seen.Remove(file);
                PuckMusicPlayer.Player.Audio.SoundSystem.RecordLoudness(result.AudioPath, result.Lufs, result.PeakDb);
                string summary = Describe(result);
                Log.Info(name + ": " + summary);
                Record(name, true, summary);
                if (File.Exists(file))
                {
                    Log.Warning("Could not remove " + name + " from the import folder after importing it");
                    MoveToFailed(file, snapshot, "Imported as \"" + result.SongId + "\", but the original could not be removed. You can delete this file.");
                }

                try
                {
                    service.Imported?.Invoke(result);
                }
                catch (Exception e)
                {
                    Log.Exception("Imported handler failed", e);
                }
            }

            private void MoveToFailed(string file, FileSnapshot snapshot, string reason)
            {
                seen.Remove(file);
                try
                {
                    Directory.CreateDirectory(service.FailedDirectory);
                    string target = Path.Combine(service.FailedDirectory, Path.GetFileName(file));
                    if (File.Exists(target))
                    {
                        target = Path.Combine(service.FailedDirectory,
                            Path.GetFileNameWithoutExtension(file) + "-" + DateTime.Now.ToString("yyyyMMddHHmmss") + Path.GetExtension(file));
                    }
                    File.Move(file, target);
                    File.WriteAllText(target + ".txt", reason + Environment.NewLine);
                }
                catch (Exception e)
                {
                    // Remember it so this run doesn't try the same file again and again.
                    done.Add(snapshot);
                    Log.Error("Could not move " + Path.GetFileName(file) + " to " + service.FailedDirectory + ": " + e.Message);
                }
            }
        }

        private readonly struct FileSnapshot : IEquatable<FileSnapshot>
        {
            public FileSnapshot(string path, long length, DateTime written, DateTime checkedAt = default(DateTime))
            {
                Path = path;
                Length = length;
                Written = written;
                CheckedAt = checkedAt;
            }

            public string Path { get; }

            public long Length { get; }

            public DateTime Written { get; }

            /// <summary>When this state was first seen. Not part of equality.</summary>
            public DateTime CheckedAt { get; }

            public FileSnapshot At(DateTime time) => new FileSnapshot(Path, Length, Written, time);

            public bool Equals(FileSnapshot other) =>
                string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) && Length == other.Length && Written == other.Written;

            public override bool Equals(object obj) => obj is FileSnapshot other && Equals(other);

            public override int GetHashCode() =>
                ((Path == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Path)) * 397) ^ Length.GetHashCode() ^ Written.GetHashCode();
        }
    }

    /// <summary>Decodes with the game's own mp3 (NLayer) and ogg (NVorbis) readers.</summary>
    internal sealed class GameAudioDecoder : IAudioDecoder
    {
        private readonly AudioReader reader;
        private float[] pending;
        private int pendingOffset;

        private GameAudioDecoder(AudioReader reader)
        {
            this.reader = reader;
        }

        public int SampleRate => reader.SampleRate;

        public int Channels => reader.Channels;

        public static IAudioDecoder Open(string path)
        {
            AudioReader reader = AudioUtils.Open(path);
            if (reader == null) return null;
            if (!reader.IsValid)
            {
                reader.Dispose();
                return null;
            }
            return new GameAudioDecoder(reader);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (pending == null || pendingOffset >= pending.Length)
            {
                if (reader.IsComplete) return 0;
                // ReadChunk reuses its array, so it's only read until the next call.
                pending = reader.ReadChunk().Samples;
                pendingOffset = 0;
                if (pending == null || pending.Length == 0) return 0;
            }
            int n = Math.Min(count, pending.Length - pendingOffset);
            Array.Copy(pending, pendingOffset, buffer, offset, n);
            pendingOffset += n;
            return n;
        }

        public void Dispose()
        {
            reader.Dispose();
        }
    }
}
