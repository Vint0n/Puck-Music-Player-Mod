using System;
using System.Collections.Generic;

namespace PuckMusicPlayer.Share
{
    /// <summary>
    /// Finds a shared song in the listener's library. Folder names usually match between players, since the
    /// importer names songs "Artist - Title", but files tagged a little differently still match by artist and title.
    /// </summary>
    public class LibraryMatcher
    {
        private readonly Dictionary<string, LocalSong> byId = new Dictionary<string, LocalSong>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LocalSong> byKey = new Dictionary<string, LocalSong>(StringComparer.Ordinal);

        public LibraryMatcher(IEnumerable<LocalSong> library)
        {
            foreach (LocalSong song in library ?? Array.Empty<LocalSong>())
            {
                Add(song);
            }
        }

        public void Add(LocalSong song)
        {
            if (song == null || string.IsNullOrEmpty(song.Id))
            {
                return;
            }
            if (!byId.ContainsKey(song.Id))
            {
                byId[song.Id] = song;
            }
            // A song is known both by its tags and by its folder name.
            foreach (string key in new[] { SongKey.Of(song.Artist, song.Name), SongKey.OfId(song.Id) })
            {
                if (key != null && !byKey.ContainsKey(key))
                {
                    byKey[key] = song;
                }
            }
        }

        /// <summary>The listener's copy of <paramref name="song"/>, or null if they don't have it.</summary>
        public LocalSong Find(SharedSong song)
        {
            if (song == null)
            {
                return null;
            }
            if (!string.IsNullOrEmpty(song.Id) && byId.TryGetValue(song.Id, out LocalSong exact))
            {
                return exact;
            }
            foreach (string key in new[] { SongKey.Of(song.Artist, song.Name), SongKey.OfId(song.Id) })
            {
                if (key != null && byKey.TryGetValue(key, out LocalSong loose))
                {
                    return loose;
                }
            }
            return null;
        }
    }

    /// <summary>What a shared playlist looks like against the listener's library.</summary>
    public class MatchResult
    {
        /// <summary>The listener's song ids, in the playlist's order, for the songs they have.</summary>
        public List<string> FoundIds { get; } = new List<string>();

        /// <summary>The songs they don't have.</summary>
        public List<SharedSong> Missing { get; } = new List<SharedSong>();

        public static MatchResult Of(SharedPlaylist playlist, LibraryMatcher matcher)
        {
            MatchResult result = new MatchResult();
            foreach (SharedSong song in playlist?.Songs ?? new List<SharedSong>())
            {
                LocalSong local = matcher.Find(song);
                if (local == null)
                {
                    result.Missing.Add(song);
                }
                else if (!result.FoundIds.Contains(local.Id))
                {
                    result.FoundIds.Add(local.Id);
                }
            }
            return result;
        }
    }
}
