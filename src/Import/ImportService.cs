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
            importer = new SongImporter(musicDirectory, StagingDirectory, GameAudioDecoder.Open);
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
                    while (!stopping)
                    {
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
                try
                {
                    result = service.importer.Import(file);
                }
                catch (Exception e)
                {
                    Log.Error("Could not import " + name + ": " + e.Message);
                    MoveToFailed(file, snapshot, e.Message);
                    return;
                }

                seen.Remove(file);
                string drop = result.DropSeconds.HasValue ? SongFolder.FormatDrop(result.DropSeconds.Value) : "none found";
                Log.Info($"Imported {name} as \"{result.SongId}\" (drop {drop}, cover {(result.HasCover ? "yes" : "no")})");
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
