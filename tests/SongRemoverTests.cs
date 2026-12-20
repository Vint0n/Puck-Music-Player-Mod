using System;
using System.IO;
using System.Linq;
using PuckMusicPlayer.Import;
using Xunit;

namespace PuckMusicPlayer.Tests
{
    public sealed class SongRemoverTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "remover-" + Guid.NewGuid().ToString("N"));
        private readonly string music;
        private readonly string bin;

        public SongRemoverTests()
        {
            music = Path.Combine(root, "Music");
            bin = Path.Combine(root, "MusicPlayer", "Removed");
            Directory.CreateDirectory(music);
        }

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }

        private string AddSong(string id, string artist = "Artist", string title = "Title")
        {
            string folder = Path.Combine(music, id);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "song.mp3"), new byte[] { 1, 2, 3 });
            File.WriteAllText(Path.Combine(folder, "song.json"), SongFolder.Json(artist, title, null, null));
            return folder;
        }

        [Fact]
        public void RemovesIntoTheBinAndRestores()
        {
            AddSong("Artist - Title");
            var remover = new SongRemover(music, bin);

            Assert.Equal(RemoveOutcome.Removed, remover.Remove("Artist - Title"));
            Assert.False(Directory.Exists(Path.Combine(music, "Artist - Title")));
            RemovedSong entry = Assert.Single(remover.List());
            Assert.Equal("Artist - Title", entry.SongId);
            Assert.Equal("Artist", entry.Artist);
            Assert.Equal("Title", entry.Title);
            Assert.True((DateTime.UtcNow - entry.RemovedUtc).TotalMinutes < 1);

            Assert.Equal("Artist - Title", remover.Restore(entry.BinName));
            string restored = Path.Combine(music, "Artist - Title");
            Assert.True(File.Exists(Path.Combine(restored, "song.mp3")));
            Assert.False(File.Exists(Path.Combine(restored, "removed.txt")));
            Assert.Empty(remover.List());
        }

        [Fact]
        public void RestoreUsesAFreeNameWhenTheOldOneIsTaken()
        {
            AddSong("Song");
            var remover = new SongRemover(music, bin);
            remover.Remove("Song");
            AddSong("Song");

            Assert.Equal("Song (2)", remover.Restore(remover.List()[0].BinName));
            Assert.True(Directory.Exists(Path.Combine(music, "Song")));
            Assert.True(Directory.Exists(Path.Combine(music, "Song (2)")));
        }

        [Fact]
        public void RemovingTheSameIdTwiceKeepsBothInTheBin()
        {
            var remover = new SongRemover(music, bin);
            AddSong("Song", title: "First");
            remover.Remove("Song");
            AddSong("Song", title: "Second");
            remover.Remove("Song");

            var entries = remover.List();
            Assert.Equal(2, entries.Count);
            Assert.All(entries, e => Assert.Equal("Song", e.SongId));
            Assert.Equal(new[] { "First", "Second" }, entries.Select(e => e.Title).OrderBy(t => t));
        }

        [Fact]
        public void MissingOrUnsafeIdsAreNotFound()
        {
            AddSong("Keep");
            var remover = new SongRemover(music, bin);
            Assert.Equal(RemoveOutcome.NotFound, remover.Remove("Nope"));
            Assert.Equal(RemoveOutcome.NotFound, remover.Remove(".."));
            Assert.Equal(RemoveOutcome.NotFound, remover.Remove("../Music/Keep"));
            Assert.Equal(RemoveOutcome.NotFound, remover.Remove(""));
            Assert.True(Directory.Exists(Path.Combine(music, "Keep")));
            Assert.Null(remover.Restore(".."));
            Assert.False(remover.Purge(".."));
        }

        [Fact]
        public void AnOpenFileQueuesTheRemovalUntilItIsClosed()
        {
            string folder = AddSong("Playing");
            var remover = new SongRemover(music, bin);
            using (new FileStream(Path.Combine(folder, "song.mp3"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Equal(RemoveOutcome.Pending, remover.Remove("Playing"));
                Assert.True(remover.IsPending("Playing"));
                Assert.Equal(0, remover.RetryPending());
                Assert.True(Directory.Exists(folder));
            }

            // The queue survives a restart.
            var later = new SongRemover(music, bin);
            Assert.True(later.IsPending("Playing"));
            Assert.Equal(1, later.RetryPending());
            Assert.False(Directory.Exists(folder));
            Assert.Empty(later.Pending);
            Assert.Single(later.List());
            Assert.False(new SongRemover(music, bin).IsPending("Playing"));
        }

        [Fact]
        public void CancellingAQueuedRemovalKeepsTheSong()
        {
            string folder = AddSong("Playing");
            var remover = new SongRemover(music, bin);
            using (new FileStream(Path.Combine(folder, "song.mp3"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                remover.Remove("Playing");
            }
            Assert.True(remover.CancelPending("Playing"));
            Assert.Equal(0, remover.RetryPending());
            Assert.True(Directory.Exists(folder));
        }

        [Fact]
        public void PurgesForGoodAndByAge()
        {
            AddSong("Old");
            AddSong("New");
            var remover = new SongRemover(music, bin);
            remover.Remove("Old");
            remover.Remove("New");
            string oldMarker = Path.Combine(bin, "Old", "removed.txt");
            File.WriteAllText(oldMarker, "Old\n" + DateTime.UtcNow.AddDays(-8).ToString("o") + "\n");

            Assert.Equal(1, remover.PurgeRemovedBefore(DateTime.UtcNow - SongRemover.KeepFor));
            Assert.Equal("New", Assert.Single(remover.List()).SongId);
            Assert.Equal(1, remover.PurgeAll());
            Assert.Empty(remover.List());
            Assert.Empty(Directory.GetDirectories(bin));
        }

        [Fact]
        public void ABinFolderWithoutItsMarkerIsStillListedAndRestorable()
        {
            Directory.CreateDirectory(Path.Combine(bin, "Lost"));
            File.WriteAllBytes(Path.Combine(bin, "Lost", "song.mp3"), new byte[] { 1 });
            var remover = new SongRemover(music, bin);

            RemovedSong entry = Assert.Single(remover.List());
            Assert.Equal("Lost", entry.SongId);
            Assert.Equal("Lost", remover.Restore("Lost"));
            Assert.True(File.Exists(Path.Combine(music, "Lost", "song.mp3")));
        }

        [Fact]
        public void VersionChangesWithTheBin()
        {
            AddSong("Song");
            var remover = new SongRemover(music, bin);
            int before = remover.Version;
            remover.Remove("Song");
            Assert.NotEqual(before, remover.Version);
        }
    }
}
