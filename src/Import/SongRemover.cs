using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PuckMusicPlayer.Import
{
    /// <summary>What happened when a song was removed.</summary>
    public enum RemoveOutcome
    {
        /// <summary>The song's folder is now in the removed-songs bin.</summary>
        Removed,

        /// <summary>A file is still open (the song is playing). It is moved once the file is free.</summary>
        Pending,

        /// <summary>There is no such song folder.</summary>
        NotFound,
    }

    /// <summary>A song in the removed-songs bin.</summary>
    public sealed class RemovedSong
    {
        internal RemovedSong(string binName, string songId, string artist, string title, DateTime removedUtc)
        {
            BinName = binName;
            SongId = songId;
            Artist = artist;
            Title = title;
            RemovedUtc = removedUtc;
        }

        /// <summary>The folder name inside the bin, which identifies the entry.</summary>
        public string BinName { get; }

        /// <summary>The song's id (Music folder name) before it was removed.</summary>
        public string SongId { get; }

        public string Artist { get; }

        public string Title { get; }

        public DateTime RemovedUtc { get; }

        public string DisplayName => string.IsNullOrEmpty(Artist) ? (Title ?? SongId) : Artist + " - " + (Title ?? SongId);
    }

    /// <summary>
    /// Removes songs from the Music folder. A removed song's folder moves to a bin
    /// (MusicPlayer/Removed) where it can be restored, and is deleted for good after
    /// <see cref="KeepFor"/>, or straight away with <see cref="Purge"/>. Puck's folder watcher
    /// notices the folder going away and drops the song from the library.
    ///
    /// The game keeps the playing song's audio file open, and Windows won't move an open
    /// file, so removing the playing song is queued and retried until the file is free.
    /// The queue is saved, so a removal survives quitting the game while the song plays.
    /// </summary>
    public sealed class SongRemover
    {
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);

        private const string MarkerName = "removed.txt";
        private const string PendingName = "pending.txt";

        private readonly object gate = new object();
        private readonly string musicDirectory;
        private readonly string binDirectory;
        private readonly List<string> pending = new List<string>();
        private int version;

        public SongRemover(string musicDirectory, string binDirectory)
        {
            this.musicDirectory = Path.GetFullPath(musicDirectory);
            this.binDirectory = Path.GetFullPath(binDirectory);
            LoadPending();
        }

        /// <summary>Goes up whenever the bin or the pending list changes.</summary>
        public int Version
        {
            get { lock (gate) return version; }
        }

        public string BinDirectory => binDirectory;

        /// <summary>Song ids waiting for their files to be closed.</summary>
        public IReadOnlyList<string> Pending
        {
            get { lock (gate) return pending.ToList(); }
        }

        public bool IsPending(string songId)
        {
            lock (gate) return pending.Contains(songId, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Moves a song's folder to the bin, or queues it when a file is in use.</summary>
        public RemoveOutcome Remove(string songId)
        {
            if (!IsSafeName(songId)) return RemoveOutcome.NotFound;
            lock (gate)
            {
                string folder = Path.Combine(musicDirectory, songId);
                if (!Directory.Exists(folder))
                {
                    if (pending.RemoveAll(id => string.Equals(id, songId, StringComparison.OrdinalIgnoreCase)) > 0) SavePending();
                    return RemoveOutcome.NotFound;
                }
                if (TryMoveToBin(songId))
                {
                    return RemoveOutcome.Removed;
                }
                if (!pending.Contains(songId, StringComparer.OrdinalIgnoreCase))
                {
                    pending.Add(songId);
                    SavePending();
                }
                version++;
                return RemoveOutcome.Pending;
            }
        }

        /// <summary>Stops a queued removal that hasn't happened yet.</summary>
        public bool CancelPending(string songId)
        {
            lock (gate)
            {
                if (pending.RemoveAll(id => string.Equals(id, songId, StringComparison.OrdinalIgnoreCase)) == 0) return false;
                SavePending();
                version++;
                return true;
            }
        }

        /// <summary>Tries the queued removals again. Returns how many went through.</summary>
        public int RetryPending()
        {
            lock (gate)
            {
                if (pending.Count == 0) return 0;
                int done = 0;
                foreach (string songId in pending.ToList())
                {
                    if (!Directory.Exists(Path.Combine(musicDirectory, songId)) || TryMoveToBin(songId))
                    {
                        pending.Remove(songId);
                        done++;
                    }
                }
                if (done > 0)
                {
                    SavePending();
                    version++;
                }
                return done;
            }
        }

        /// <summary>The songs in the bin, most recently removed first.</summary>
        public List<RemovedSong> List()
        {
            var result = new List<RemovedSong>();
            if (!Directory.Exists(binDirectory)) return result;
            foreach (string folder in Directory.GetDirectories(binDirectory))
            {
                RemovedSong entry = ReadEntry(folder);
                if (entry != null) result.Add(entry);
            }
            result.Sort((a, b) => b.RemovedUtc.CompareTo(a.RemovedUtc));
            return result;
        }

        /// <summary>
        /// Moves a song back into the Music folder, under its old id when that's free.
        /// Returns the id it got, or null when the entry is gone.
        /// </summary>
        public string Restore(string binName)
        {
            if (!IsSafeName(binName)) return null;
            lock (gate)
            {
                string folder = Path.Combine(binDirectory, binName);
                RemovedSong entry = ReadEntry(folder);
                if (entry == null) return null;

                Directory.CreateDirectory(musicDirectory);
                string songId = SongFolder.UniqueName(musicDirectory, entry.SongId);
                string marker = Path.Combine(folder, MarkerName);
                string markerText = File.Exists(marker) ? File.ReadAllText(marker) : null;
                if (markerText != null) File.Delete(marker);
                try
                {
                    MoveDirectory(folder, Path.Combine(musicDirectory, songId));
                }
                catch
                {
                    if (markerText != null) TryWrite(marker, markerText);
                    throw;
                }
                version++;
                return songId;
            }
        }

        /// <summary>Deletes a song in the bin for good.</summary>
        public bool Purge(string binName)
        {
            if (!IsSafeName(binName)) return false;
            lock (gate)
            {
                string folder = Path.Combine(binDirectory, binName);
                if (!Directory.Exists(folder)) return false;
                Directory.Delete(folder, true);
                version++;
                return true;
            }
        }

        /// <summary>Deletes every song in the bin for good. Returns how many.</summary>
        public int PurgeAll()
        {
            return PurgeRemovedBefore(DateTime.MaxValue);
        }

        /// <summary>Deletes the bin's songs removed before <paramref name="cutoffUtc"/>.</summary>
        public int PurgeRemovedBefore(DateTime cutoffUtc)
        {
            int count = 0;
            foreach (RemovedSong entry in List())
            {
                if (entry.RemovedUtc >= cutoffUtc) continue;
                try
                {
                    if (Purge(entry.BinName)) count++;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return count;
        }

        // ---------------------------------------------------------------- Internals

        private bool TryMoveToBin(string songId)
        {
            string folder = Path.Combine(musicDirectory, songId);
            if (InUse(folder)) return false;

            Directory.CreateDirectory(binDirectory);
            string binName = SongFolder.UniqueName(binDirectory, songId);
            string target = Path.Combine(binDirectory, binName);
            try
            {
                MoveDirectory(folder, target);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            TryWrite(Path.Combine(target, MarkerName),
                songId + "\n" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\n");
            version++;
            return true;
        }

        /// <summary>True when any file in the folder is open elsewhere.</summary>
        private static bool InUse(string folder)
        {
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                try
                {
                    using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                    }
                }
                catch (FileNotFoundException)
                {
                }
                catch (IOException)
                {
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    // Read-only files can't be opened for writing but can still be moved.
                }
            }
            return false;
        }

        /// <summary>
        /// Directory.Move, falling back to copy-then-delete across drives. A copy whose
        /// source can't be deleted is undone, so the song is never left in both places.
        /// </summary>
        private static void MoveDirectory(string source, string target)
        {
            if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(source, target);
                return;
            }
            CopyDirectory(source, target);
            try
            {
                Directory.Delete(source, true);
            }
            catch
            {
                if (Directory.Exists(source))
                {
                    try
                    {
                        // Put back whatever was already deleted, then drop the copy.
                        CopyDirectory(target, source, overwrite: false);
                        Directory.Delete(target, true);
                    }
                    catch
                    {
                    }
                }
                throw;
            }
        }

        private static void CopyDirectory(string source, string target, bool overwrite = true)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
            {
                string to = Path.Combine(target, Path.GetFileName(file));
                if (overwrite || !File.Exists(to)) File.Copy(file, to, overwrite);
            }
            foreach (string sub in Directory.GetDirectories(source))
            {
                CopyDirectory(sub, Path.Combine(target, Path.GetFileName(sub)), overwrite);
            }
        }

        private static RemovedSong ReadEntry(string folder)
        {
            if (!Directory.Exists(folder)) return null;
            string marker = Path.Combine(folder, MarkerName);
            string binName = Path.GetFileName(folder);
            string songId = binName;
            DateTime removed = Directory.GetLastWriteTimeUtc(folder);
            // The marker can be missing if writing it failed; the folder's name and time still do.
            try
            {
                string[] lines = File.Exists(marker) ? File.ReadAllLines(marker) : new string[0];
                if (lines.Length > 0 && IsSafeName(lines[0].Trim())) songId = lines[0].Trim();
                if (lines.Length > 1 && DateTime.TryParse(lines[1].Trim(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed))
                {
                    removed = parsed;
                }
            }
            catch (IOException)
            {
            }

            string artist = null, title = null;
            try
            {
                string json = SongFolder.JsonPath(folder);
                if (json != null)
                {
                    string text = File.ReadAllText(json);
                    artist = SongFolder.ReadField(text, "artist");
                    title = SongFolder.ReadField(text, "name");
                }
            }
            catch (IOException)
            {
            }
            return new RemovedSong(binName, songId, artist, title, removed);
        }

        /// <summary>A single folder name: no separators, no "." or "..".</summary>
        private static bool IsSafeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..") return false;
            return name.IndexOfAny(new[] { '/', '\\', ':' }) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }

        private void LoadPending()
        {
            string path = Path.Combine(binDirectory, PendingName);
            try
            {
                if (!File.Exists(path)) return;
                foreach (string line in File.ReadAllLines(path))
                {
                    string id = line.Trim();
                    if (IsSafeName(id) && !pending.Contains(id, StringComparer.OrdinalIgnoreCase)) pending.Add(id);
                }
            }
            catch (IOException)
            {
            }
        }

        private void SavePending()
        {
            string path = Path.Combine(binDirectory, PendingName);
            try
            {
                if (pending.Count == 0)
                {
                    if (File.Exists(path)) File.Delete(path);
                    return;
                }
                Directory.CreateDirectory(binDirectory);
                File.WriteAllLines(path, pending);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void TryWrite(string path, string text)
        {
            try
            {
                File.WriteAllText(path, text);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
