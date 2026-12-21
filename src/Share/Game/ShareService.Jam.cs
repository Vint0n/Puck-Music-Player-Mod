using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using UnityEngine;
using JamAction = PuckMusicPlayer.Player.Game.MusicController.JamAction;

namespace PuckMusicPlayer.Share.Game
{
    /// <summary>
    /// The Jam in game: ties <see cref="JamSession"/> to the music player.
    ///
    /// The Jam's shared queue replaces the active playlist while the Jam runs (<see cref="MusicController.SetJamSongs"/>),
    /// so the mini player and hotkeys work on it as usual, and the Queue page shows it. The host's player plays it
    /// normally and the session broadcasts what's playing; members' players follow (<see cref="MusicController.PlayAt"/>),
    /// and their buttons go to the host (<see cref="MusicController.Remote"/>). Add to queue adds to the shared queue.
    /// </summary>
    internal sealed partial class ShareService
    {
        private const float FollowThresholdSeconds = 1.0f;
        private const float FollowSettleSeconds = 3f;
        private const double FetchRetrySeconds = 60;
        private const double NowPlayingRetrySeconds = 15;

        private JamSession jam;
        private List<string> jamSongsSet;
        private float jamTickAt;
        private float lastFollowAt = float.NegativeInfinity;

        // Queue entry -> the listener's song id, once they have the song.
        private readonly Dictionary<int, string> jamLocalIds = new Dictionary<int, string>();
        private readonly Dictionary<int, double> jamFetchAskedAt = new Dictionary<int, double>();

        // The host's last playback message, for members, with when it arrived.
        private int followEntry = -1;
        private float followPosition;
        private bool followPlaying;
        private float followReceivedAt;
        private bool followPending;

        public JamSession Jam => jam;

        /// <summary>The listener's song id for a queue entry, or null while they don't have it.</summary>
        public string JamLocalId(int entryId) => jamLocalIds.TryGetValue(entryId, out string id) ? id : null;

        /// <summary>Queue entries the listener doesn't have yet.</summary>
        public int JamSongsMissing => jam == null || !jam.InJam ? 0 : jam.Queue.Count(e => !jamLocalIds.ContainsKey(e.Id));

        private void StartJamSession()
        {
            jam = new JamSession(transport, transport.LocalId, () => Time.unscaledTimeAsDouble, Plugin.Log.Info)
            {
                LocalName = protocol.LocalName,
            };
            jam.Changed += OnJamChanged;
            jam.Invited += invite =>
            {
                ChatNotice(invite.HostName + " invited you to a Jam: listen to one queue together. Open the music player to join.");
                OnChanged();
            };
            jam.Ended += reason =>
            {
                StopJamLocally();
                SetNotice(reason);
            };
            jam.PlaybackReceived += OnJamPlayback;
            jam.ControlRequested += OnJamControl;
            jam.FetchRequested += OnJamFetch;
            protocol.AutoAccept = transfer => jam.InJam && jam.IsMember(transfer.Peer);
            CleanLeftoverJamPlaylist();
        }

        // ---------------------------------------------------------------- Starting and leaving

        public void StartJam()
        {
            if (jam == null)
            {
                SetNotice("A Jam needs Steam.", error: true);
                return;
            }
            jam.StartHosting();
            BeginJamLocally();
            SetNotice("Jam started. Invite players below; songs you add to the Jam playlist are queued for everyone.");
        }

        public void InviteToJam(ShareTarget target)
        {
            jam?.Invite(target.SteamId);
            SetNotice("Invited " + target.Name + " to the Jam.");
        }

        public void JoinJam(JamInvite invite)
        {
            if (jam == null)
            {
                return;
            }
            if (jam.InJam)
            {
                LeaveJam();
            }
            jam.Join(invite);
            BeginJamLocally();
            SetNotice("Joined " + invite.HostName + "'s Jam.");
        }

        public void DeclineJam(JamInvite invite)
        {
            jam?.DeclineInvite(invite);
        }

        public void LeaveJam()
        {
            if (jam == null || !jam.InJam)
            {
                return;
            }
            bool hosting = jam.Role == JamRole.Host;
            jam.Leave();
            StopJamLocally();
            SetNotice(hosting ? "Jam ended." : "You left the Jam.");
        }

        private void BeginJamLocally()
        {
            jamLocalIds.Clear();
            jamFetchAskedAt.Clear();
            followEntry = -1;
            followPending = false;
            jamSongsSet = new List<string>();
            controller.JamActive = true;
            controller.JamFollowing = jam.Role == JamRole.Member;
            controller.Remote = OnLocalControl;
            controller.JamAddToQueue = AddSongToJam;
            controller.SetJamSongs(jamSongsSet);
            ResolveJamSongs();
            OpenQueueInPanel?.Invoke();
        }

        private void StopJamLocally()
        {
            controller.Remote = null;
            controller.JamAddToQueue = null;
            controller.JamActive = false;
            controller.JamFollowing = false;
            jamLocalIds.Clear();
            JamWaitingFor = null;
            if (jamSongsSet != null)
            {
                jamSongsSet = null;
                controller.SetJamSongs(null);
            }
        }

        /// <summary>Set by the panel so the service can show the Queue page.</summary>
        public Action OpenQueueInPanel { get; set; }

        /// <summary>Adds one of the listener's songs to the Jam's queue.</summary>
        private void AddSongToJam(string songId)
        {
            Song song = controller.FindSong(songId);
            if (song?.AudioFilePath == null || jam == null || !jam.InJam)
            {
                return;
            }
            SharedSong shared = SongFiles.In(Path.GetDirectoryName(song.AudioFilePath)).Describe(songId, includeSize: true);
            shared.Artist = shared.Artist ?? (string.IsNullOrEmpty(song.Artist) ? null : song.Artist);
            shared.Name = shared.Name ?? song.Name;
            jam.Add(new[] { shared });
            SetNotice("Added " + MusicController.DisplayName(song) + " to the Jam queue.");
        }

        public void PlayJamEntry(int entryId)
        {
            if (jam == null || !jam.InJam)
            {
                return;
            }
            if (jam.Role == JamRole.Member)
            {
                jam.RequestControl(JamControl.PlayEntry, 0f, entryId);
            }
            else if (jamLocalIds.TryGetValue(entryId, out string id))
            {
                controller.PlayAt(id, 0f, true);
            }
        }

        public void RemoveJamEntry(int entryId) => jam?.Remove(entryId);

        public void MoveJamEntry(int entryId, int index) => jam?.Move(entryId, index);

        /// <summary>A Jam playlist left behind by a crash is removed at the next start.</summary>
        private void CleanLeftoverJamPlaylist()
        {
            if (Settings.JamPlaylist == null)
            {
                return;
            }
            Playlist leftover = controller.Playlists.Find(Settings.JamPlaylist);
            if (leftover != null)
            {
                if (string.Equals(controller.Settings.ActivePlaylist, leftover.Name, StringComparison.OrdinalIgnoreCase))
                {
                    controller.SetActivePlaylist(PlayerSettings.BuiltInPlaylistName);
                }
                controller.Playlists.Delete(leftover);
            }
            Settings.JamPlaylist = null;
            SaveSettings();
        }

        // ---------------------------------------------------------------- Frame loop

        private void JamTick()
        {
            jam.Pump();
            if (!jam.InJam)
            {
                return;
            }
            if (Time.unscaledTime >= jamTickAt)
            {
                jamTickAt = Time.unscaledTime + 1f;
                ResolveJamSongs();
            }
            if (jam.Role == JamRole.Host)
            {
                string now = controller.NowPlaying?.Id;
                int entry = now == null ? -1 : EntryFor(now, jam.NowEntry);
                jam.SetPlayback(entry, controller.Position, controller.IsPlaying);
            }
            else
            {
                Follow();
            }
        }

        /// <summary>Matches queue entries to the listener's songs, and asks owners for the ones they don't have.</summary>
        private void ResolveJamSongs()
        {
            bool changed = false;
            LibraryMatcher matcher = null;
            double now = Time.unscaledTimeAsDouble;
            Dictionary<ulong, List<int>> fetch = new Dictionary<ulong, List<int>>();
            // Start from the song playing now, so the one everyone's hearing arrives first.
            List<JamEntry> ordered = new List<JamEntry>(jam.Queue);
            int playing = ordered.FindIndex(e => e.Id == jam.NowEntry);
            if (playing > 0)
            {
                ordered = ordered.Skip(playing).Concat(ordered.Take(playing)).ToList();
            }
            foreach (JamEntry entry in ordered)
            {
                if (jamLocalIds.TryGetValue(entry.Id, out string known) && controller.FindSong(known) != null)
                {
                    continue;
                }
                matcher = matcher ?? new LibraryMatcher(LibrarySnapshot());
                LocalSong local = entry.Owner == transport.LocalId && controller.FindSong(entry.Song.Id) != null
                    ? new LocalSong(entry.Song.Id, null, null)
                    : matcher.Find(entry.Song);
                if (local != null)
                {
                    jamLocalIds[entry.Id] = local.Id;
                    changed = true;
                    continue;
                }
                double retry = entry.Id == jam.NowEntry ? NowPlayingRetrySeconds : FetchRetrySeconds;
                if (entry.Owner != transport.LocalId && (!jamFetchAskedAt.TryGetValue(entry.Id, out double asked) || now - asked > retry)
                    && !IsOnItsWay(entry))
                {
                    jamFetchAskedAt[entry.Id] = now;
                    if (!fetch.TryGetValue(entry.Owner, out List<int> ids))
                    {
                        fetch[entry.Owner] = ids = new List<int>();
                    }
                    ids.Add(entry.Id);
                }
            }
            foreach (KeyValuePair<ulong, List<int>> ask in fetch)
            {
                jam.RequestFiles(ask.Key, ask.Value);
            }
            if (changed)
            {
                SyncJamQueue();
            }
        }

        /// <summary>True while a Jam transfer that includes this entry's song is running.</summary>
        private bool IsOnItsWay(JamEntry entry)
        {
            return protocol.Transfers.Any(t => t.IsJam && !t.IsFinished && t.Peer == entry.Owner
                && t.Playlist.Songs.Any(s => string.Equals(s.Id, entry.Song.Id, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Member: the queue entry the host is playing that the listener doesn't have yet, or null. Their music is
        /// paused until it arrives, then it starts at the host's position.
        /// </summary>
        public JamEntry JamWaitingFor { get; private set; }

        /// <summary>Makes the player's queue match the shared queue (the songs the listener has, in queue order).</summary>
        private void SyncJamQueue()
        {
            if (jamSongsSet == null)
            {
                return;
            }
            List<string> wanted = new List<string>();
            foreach (JamEntry entry in jam.Queue)
            {
                if (jamLocalIds.TryGetValue(entry.Id, out string id) && !wanted.Contains(id))
                {
                    wanted.Add(id);
                }
            }
            if (jamSongsSet.SequenceEqual(wanted))
            {
                return;
            }
            jamSongsSet = wanted;
            controller.SetJamSongs(wanted);
        }

        private void OnJamChanged()
        {
            if (jam.InJam)
            {
                ResolveJamSongs();
                SyncJamQueue();
            }
            OnChanged();
        }

        private int EntryFor(string localId, int preferred)
        {
            if (preferred >= 0 && jamLocalIds.TryGetValue(preferred, out string id) && id == localId)
            {
                return preferred;
            }
            foreach (JamEntry entry in jam.Queue)
            {
                if (jamLocalIds.TryGetValue(entry.Id, out string candidate) && string.Equals(candidate, localId, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.Id;
                }
            }
            return -1;
        }

        // ---------------------------------------------------------------- Following the host

        private void OnJamPlayback(int entry, float position, bool playing)
        {
            followEntry = entry;
            followPlaying = playing;
            followPosition = position + (float)transport.OneWaySeconds(jam.Host);
            followReceivedAt = Time.unscaledTime;
            followPending = true;
        }

        /// <summary>Member: brings the player in line with the host's last playback message.</summary>
        private void Follow()
        {
            if (!followPending || controller.IsLoadingSong)
            {
                return;
            }
            if (followEntry < 0)
            {
                followPending = false;
                JamWaitingFor = null;
                controller.FollowPlayState(false);
                return;
            }
            if (!jamLocalIds.TryGetValue(followEntry, out string id) || controller.FindSong(id) == null)
            {
                // The host moved on to a song the listener doesn't have yet. Don't stay on the old song: pause, fetch
                // the new one first, and start it at the host's position once it's here.
                JamEntry waiting = jam.Entry(followEntry);
                if (JamWaitingFor != waiting)
                {
                    JamWaitingFor = waiting;
                    if (controller.IsPlaying)
                    {
                        controller.FollowPlayState(false);
                    }
                    jamTickAt = 0f;
                    OnChanged();
                }
                return;
            }
            if (JamWaitingFor != null)
            {
                JamWaitingFor = null;
                OnChanged();
            }
            followPending = false;
            float target = followPosition + (followPlaying ? Time.unscaledTime - followReceivedAt : 0f);
            Song now = controller.NowPlaying;
            if (now == null || now.Id != id)
            {
                controller.PlayAt(id, target, followPlaying);
                lastFollowAt = Time.unscaledTime;
                return;
            }
            if (controller.IsPlaying != followPlaying)
            {
                controller.FollowPlayState(followPlaying);
            }
            // Right after a seek the position isn't settled yet; the next message (2 s) checks again.
            if (Time.unscaledTime - lastFollowAt >= FollowSettleSeconds && Mathf.Abs(controller.Position - target) > FollowThresholdSeconds)
            {
                controller.PlayAt(id, target, followPlaying);
                lastFollowAt = Time.unscaledTime;
            }
        }

        /// <summary>
        /// The listener pressed a button. Members send it to the host. Anyone picking another playlist is told to
        /// leave the Jam first, since the Jam playlist is what plays.
        /// </summary>
        private bool OnLocalControl(JamAction action, float position, string playlist, string songId)
        {
            if (jam == null || !jam.InJam)
            {
                return false;
            }
            if (action == JamAction.SetPlaylist)
            {
                SetNotice("You're in a Jam, so the Jam's queue is playing. Use Add to queue to add songs, or leave the Jam.");
                return true;
            }
            if (action == JamAction.PlaySong)
            {
                // Picking a song plays it for everyone if it's queued, and queues it if not.
                int entry = EntryFor(songId, -1);
                if (entry >= 0)
                {
                    PlayJamEntry(entry);
                }
                else
                {
                    AddSongToJam(songId);
                }
                return true;
            }
            if (jam.Role == JamRole.Host)
            {
                return false;
            }
            switch (action)
            {
                case JamAction.TogglePlay:
                    jam.RequestControl(JamControl.TogglePlay);
                    break;
                case JamAction.Next:
                    jam.RequestControl(JamControl.Next);
                    break;
                case JamAction.Previous:
                    jam.RequestControl(JamControl.Previous);
                    break;
                case JamAction.Seek:
                    jam.RequestControl(JamControl.Seek, position);
                    break;
            }
            return true;
        }

        /// <summary>Host: a member pressed a button.</summary>
        private void OnJamControl(ulong member, JamControl control, float position, int entry)
        {
            switch (control)
            {
                case JamControl.TogglePlay:
                    controller.TogglePlayPause();
                    break;
                case JamControl.Next:
                    controller.Next();
                    break;
                case JamControl.Previous:
                    controller.Previous();
                    break;
                case JamControl.Seek:
                    controller.Seek(position);
                    break;
                case JamControl.PlayEntry:
                    PlayJamEntry(entry);
                    break;
            }
        }

        /// <summary>Another member needs songs the listener queued: send them, without asking.</summary>
        private void OnJamFetch(ulong member, List<JamEntry> entries)
        {
            SharedPlaylist playlist = new SharedPlaylist { Name = "Jam songs" };
            List<string> folders = new List<string>();
            foreach (JamEntry entry in entries)
            {
                Song song = controller.FindSong(entry.Song.Id);
                if (song?.AudioFilePath == null)
                {
                    continue;
                }
                string folder = Path.GetDirectoryName(song.AudioFilePath);
                SharedSong described = SongFiles.In(folder).Describe(song.Id, includeSize: true);
                described.Artist = described.Artist ?? entry.Song.Artist;
                described.Name = described.Name ?? entry.Song.Name;
                playlist.Songs.Add(described);
                folders.Add(folder);
            }
            if (playlist.Songs.Count > 0)
            {
                protocol.Offer(member, playlist, folders, null, jam: true);
            }
        }

        /// <summary>Jam songs arrived: they're matched to queue entries once Puck has loaded them.</summary>
        private void OnJamSongsReceived(Transfer transfer)
        {
            dismissed.Add(transfer);
            jamTickAt = 0f;
            Plugin.Log.Info("Got " + transfer.SongsDone + " Jam songs from " + transfer.PeerName);
            OnChanged();
        }
    }
}
