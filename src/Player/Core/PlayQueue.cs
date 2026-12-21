using System;
using System.Collections.Generic;

namespace PuckMusicPlayer.Player.Core
{
    public enum LoopMode
    {
        /// <summary>Stop when the playlist runs out.</summary>
        Off,
        /// <summary>Start the playlist again when it runs out.</summary>
        All,
        /// <summary>Repeat the current song.</summary>
        One,
    }

    /// <summary>
    /// The play order of one playlist: which song is current, what comes next, shuffle and loop.
    /// Pure logic with no Unity or game types, so it can be unit tested.
    /// </summary>
    public class PlayQueue
    {
        private readonly Random random;

        /// <summary>The playlist's songs, in playlist order.</summary>
        private List<string> songs = new List<string>();

        /// <summary>The play order: <see cref="songs"/> as is, or shuffled.</summary>
        private List<string> order = new List<string>();

        private int index = -1;

        private bool shuffle;

        /// <summary>Songs the listener queued by hand ("Next in queue"), played before the rest of the playlist.</summary>
        private readonly List<string> upNext = new List<string>();

        /// <summary>A song from <see cref="upNext"/> that is playing now, or null when the playlist's song is.</summary>
        private string manualCurrent;

        public PlayQueue(Random random = null)
        {
            this.random = random ?? new Random();
        }

        public LoopMode Loop { get; set; } = LoopMode.All;

        public bool Shuffle
        {
            get => shuffle;
            set
            {
                if (shuffle == value)
                {
                    return;
                }
                shuffle = value;
                RebuildOrder(OrderCurrent);
            }
        }

        /// <summary>The song that is playing, or null.</summary>
        public string Current => manualCurrent ?? OrderCurrent;

        /// <summary>The playlist's song at the play position, ignoring a queued song playing in between.</summary>
        private string OrderCurrent => index >= 0 && index < order.Count ? order[index] : null;

        /// <summary>True while a song queued by hand is playing.</summary>
        public bool IsPlayingQueued => manualCurrent != null;

        /// <summary>Songs queued by hand, in the order they'll play.</summary>
        public IReadOnlyList<string> UpNext => upNext;

        /// <summary>The playlist's songs still to come after the current one, in play order (shuffled when shuffle is on).</summary>
        public List<string> Upcoming
        {
            get
            {
                int from = Math.Max(index + 1, 0);
                return from >= order.Count ? new List<string>() : order.GetRange(from, order.Count - from);
            }
        }

        /// <summary>Queues a song to play after the current one and any already queued.</summary>
        public void Enqueue(string songId)
        {
            if (!string.IsNullOrEmpty(songId))
            {
                upNext.Add(songId);
            }
        }

        public bool RemoveUpNext(int position)
        {
            if (position < 0 || position >= upNext.Count)
            {
                return false;
            }
            upNext.RemoveAt(position);
            return true;
        }

        public bool MoveUpNext(int from, int to)
        {
            return Move(upNext, from, to);
        }

        public void ClearUpNext()
        {
            upNext.Clear();
        }

        /// <summary>Reorders the playlist's upcoming songs; positions count from the song after the current one.</summary>
        public bool MoveUpcoming(int from, int to)
        {
            int start = Math.Max(index + 1, 0);
            if (from < 0 || to < 0 || start + from >= order.Count || start + to >= order.Count)
            {
                return false;
            }
            return Move(order, start + from, start + to);
        }

        /// <summary>Skips a song in the playlist's upcoming songs for this round (it comes back next loop).</summary>
        public bool RemoveUpcoming(int position)
        {
            int start = Math.Max(index + 1, 0);
            if (position < 0 || start + position >= order.Count)
            {
                return false;
            }
            order.RemoveAt(start + position);
            return true;
        }

        private static bool Move(List<string> list, int from, int to)
        {
            if (from < 0 || from >= list.Count || to < 0 || to >= list.Count || from == to)
            {
                return false;
            }
            string id = list[from];
            list.RemoveAt(from);
            list.Insert(to, id);
            return true;
        }

        public int Count => order.Count;

        public IReadOnlyList<string> Order => order;

        public bool IsEmpty => order.Count == 0;

        /// <summary>
        /// Replaces the playlist. The current song stays current if it is still in the list,
        /// so editing the playing playlist doesn't interrupt the music.
        /// </summary>
        public void SetSongs(IEnumerable<string> songIds)
        {
            string current = OrderCurrent;
            songs = new List<string>();
            HashSet<string> seen = new HashSet<string>();
            foreach (string id in songIds)
            {
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                {
                    songs.Add(id);
                }
            }
            if (shuffle && current != null && songs.Contains(current))
            {
                // Keep the shuffled order the listener already has, and only fold in the changes.
                List<string> kept = order.FindAll(seen.Contains);
                List<string> added = songs.FindAll(id => !kept.Contains(id));
                ShuffleInPlace(added);
                int at = kept.IndexOf(current) + 1;
                kept.InsertRange(at, added);
                order = kept;
                index = order.IndexOf(current);
                return;
            }
            if (current != null && !seen.Contains(current))
            {
                // The current song was removed: carry on with the song that would have come after it.
                string successor = null;
                for (int offset = 1; offset < order.Count && successor == null; offset++)
                {
                    string id = order[(index + offset) % order.Count];
                    if (seen.Contains(id))
                    {
                        successor = id;
                    }
                }
                RebuildOrder(null);
                if (successor != null)
                {
                    if (shuffle)
                    {
                        order.Remove(successor);
                        order.Insert(0, successor);
                        index = -1;
                    }
                    else
                    {
                        index = order.IndexOf(successor) - 1;
                    }
                }
                return;
            }
            RebuildOrder(current);
        }

        /// <summary>Makes a song current, for example when the listener picks it from a list.</summary>
        public bool Select(string songId)
        {
            int at = order.IndexOf(songId);
            if (at < 0)
            {
                return false;
            }
            manualCurrent = null;
            if (shuffle)
            {
                // Picking a song starts a new shuffle from that song.
                RebuildOrder(songId);
            }
            else
            {
                index = at;
            }
            return true;
        }

        /// <summary>
        /// Makes a song current without reshuffling: in shuffle the song is moved to just after the
        /// current one, so the rest of the shuffled order is kept. Used for goal drops.
        /// </summary>
        public bool JumpTo(string songId)
        {
            int at = order.IndexOf(songId);
            if (at < 0)
            {
                return false;
            }
            manualCurrent = null;
            if (!shuffle || index < 0 || index >= order.Count)
            {
                index = at;
                return true;
            }
            if (at != index)
            {
                order.RemoveAt(at);
                if (at < index)
                {
                    index--;
                }
                order.Insert(index + 1, songId);
                index++;
            }
            return true;
        }

        /// <summary>
        /// Moves to the next song and returns it, or null when playback should stop.
        /// <paramref name="songEnded"/> is true when the song finished by itself, false when the listener skipped.
        /// </summary>
        public string Next(bool songEnded)
        {
            if (order.Count == 0 && upNext.Count == 0 && (manualCurrent == null || !songEnded || Loop != LoopMode.One))
            {
                index = -1;
                manualCurrent = null;
                return null;
            }
            if (songEnded && Loop == LoopMode.One && Current != null)
            {
                return Current;
            }
            if (upNext.Count > 0)
            {
                // Songs queued by hand come first; the playlist carries on from where it was afterwards.
                manualCurrent = upNext[0];
                upNext.RemoveAt(0);
                return manualCurrent;
            }
            manualCurrent = null;
            if (index + 1 < order.Count)
            {
                index++;
                return Current;
            }
            // Past the end of the playlist.
            if (songEnded && Loop == LoopMode.Off)
            {
                index = order.Count;
                return null;
            }
            string last = Current;
            if (shuffle)
            {
                StartNewShuffleRound(last);
            }
            index = 0;
            return Current;
        }

        /// <summary>Moves to the previous song and returns it.</summary>
        public string Previous()
        {
            if (manualCurrent != null)
            {
                // Back from a queued song to the playlist's song before it.
                manualCurrent = null;
                if (OrderCurrent != null)
                {
                    return OrderCurrent;
                }
            }
            if (order.Count == 0)
            {
                index = -1;
                return null;
            }
            if (index > 0)
            {
                index = Math.Min(index - 1, order.Count - 1);
            }
            else if (Loop != LoopMode.Off)
            {
                index = order.Count - 1;
            }
            else
            {
                index = 0;
            }
            return Current;
        }

        /// <summary>
        /// Finds the first song from the current one onwards that matches, wrapping around,
        /// without changing the queue. Used to find a song with a drop for goal music.
        /// </summary>
        public string FindFromCurrent(Func<string, bool> match, bool includeCurrent)
        {
            if (order.Count == 0)
            {
                return null;
            }
            if (Current == null)
            {
                includeCurrent = true;
            }
            int start = Math.Max(index, 0);
            for (int offset = includeCurrent ? 0 : 1; offset < order.Count; offset++)
            {
                string id = order[(start + offset) % order.Count];
                if (match(id))
                {
                    return id;
                }
            }
            return null;
        }

        private void RebuildOrder(string keepCurrent)
        {
            order = new List<string>(songs);
            if (shuffle)
            {
                ShuffleInPlace(order);
                if (keepCurrent != null)
                {
                    int at = order.IndexOf(keepCurrent);
                    if (at > 0)
                    {
                        order.RemoveAt(at);
                        order.Insert(0, keepCurrent);
                    }
                }
            }
            index = keepCurrent != null ? order.IndexOf(keepCurrent) : -1;
        }

        private void StartNewShuffleRound(string last)
        {
            order = new List<string>(songs);
            ShuffleInPlace(order);
            // Don't play the same song twice in a row across rounds.
            if (order.Count > 1 && order[0] == last)
            {
                int swap = 1 + random.Next(order.Count - 1);
                (order[0], order[swap]) = (order[swap], order[0]);
            }
        }

        private void ShuffleInPlace(List<string> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
    }
}
