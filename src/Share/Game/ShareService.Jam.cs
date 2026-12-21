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
    /// The Jam's queue is a playlist ("Jam") that's the active playlist while the Jam runs, so the panel, mini
    /// player and hotkeys all work on it as usual. The host's player plays it normally and the session broadcasts
    /// what's playing; members' players follow (<see cref="MusicController.PlayAt"/>), and their buttons go to the
    /// host (<see cref="MusicController.Remote"/>). Songs added to or removed from the Jam playlist from the panel
    /// become adds and removes on the shared queue.
    /// </summary>
    internal sealed partial class ShareService
    {
        private const string JamPlaylistBaseName = "Jam";
        private const float FollowThresholdSeconds = 1.0f;
        private const float FollowSettleSeconds = 3f;
        private const double FetchRetrySeconds = 60;

        private JamSession jam;
        private string jamPlaylist;
        private string playlistBeforeJam;
        private bool syncingJamPlaylist;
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

        public string JamPlaylistName => jam != null && jam.InJam ? jamPlaylist : null;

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
            if (jamPlaylist == null || controller.Playlists.Find(jamPlaylist) == null)
            {
                playlistBeforeJam = controller.Settings.ActivePlaylist;
                Playlist playlist = CreatePlaylist(JamPlaylistBaseName, new List<string>());
                jamPlaylist = playlist?.Name;
                Settings.JamPlaylist = jamPlaylist;
                SaveSettings();
            }
            else
            {
                SyncJamPlaylist();
            }
            controller.JamActive = true;
            controller.JamFollowing = jam.Role == JamRole.Member;
            controller.Remote = OnLocalControl;
            controller.SetActivePlaylist(jamPlaylist);
            OpenPlaylistInPanel?.Invoke(jamPlaylist);
        }

        private void StopJamLocally()
        {
            controller.Remote = null;
            controller.JamActive = false;
            controller.JamFollowing = false;
            string playlist = jamPlaylist;
            jamPlaylist = null;
            jamLocalIds.Clear();
            if (playlist != null)
            {
                string back = playlistBeforeJam != null && (PlaylistStore.IsBuiltIn(playlistBeforeJam) || controller.Playlists.Find(playlistBeforeJam) != null)
                    ? playlistBeforeJam
                    : PlayerSettings.BuiltInPlaylistName;
                controller.SetActivePlaylist(back);
                Playlist jamList = controller.Playlists.Find(playlist);
                if (jamList != null)
                {
                    controller.Playlists.Delete(jamList);
                }
            }
            Settings.JamPlaylist = null;
            SaveSettings();
        }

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
            if (jamPlaylist == null || controller.Playlists.Find(jamPlaylist) == null)
            {
                // The listener deleted the Jam playlist: that's leaving.
                LeaveJam();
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
            foreach (JamEntry entry in jam.Queue)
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
                if (entry.Owner != transport.LocalId && (!jamFetchAskedAt.TryGetValue(entry.Id, out double asked) || now - asked > FetchRetrySeconds)
                    && !protocol.Transfers.Any(t => t.IsJam && !t.IsFinished && t.Peer == entry.Owner))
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
                SyncJamPlaylist();
            }
        }

        /// <summary>Makes the Jam playlist match the shared queue (the songs the listener has, in queue order).</summary>
        private void SyncJamPlaylist()
        {
            Playlist playlist = jamPlaylist != null ? controller.Playlists.Find(jamPlaylist) : null;
            if (playlist == null)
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
            if (playlist.Songs.SequenceEqual(wanted))
            {
                return;
            }
            syncingJamPlaylist = true;
            try
            {
                PlaylistStore store = controller.Playlists;
                foreach (string id in playlist.Songs.Where(id => !wanted.Contains(id)).ToList())
                {
                    store.RemoveSong(playlist, id);
                }
                foreach (string id in wanted)
                {
                    store.AddSong(playlist, id);
                }
                for (int target = 0; target < wanted.Count; target++)
                {
                    int at = playlist.Songs.IndexOf(wanted[target]);
                    if (at != target)
                    {
                        store.MoveSong(playlist, wanted[target], target - at);
                    }
                }
            }
            finally
            {
                syncingJamPlaylist = false;
            }
        }

        /// <summary>The listener changed the Jam playlist from the panel: turn it into queue changes.</summary>
        private void OnJamPlaylistEdited()
        {
            if (syncingJamPlaylist || jam == null || !jam.InJam)
            {
                return;
            }
            Playlist playlist = controller.Playlists.Find(jamPlaylist);
            if (playlist == null)
            {
                return;
            }
            HashSet<string> queued = new HashSet<string>(jamLocalIds.Values, StringComparer.OrdinalIgnoreCase);
            List<SharedSong> added = new List<SharedSong>();
            foreach (string id in playlist.Songs.Where(id => !queued.Contains(id)))
            {
                Song song = controller.FindSong(id);
                if (song?.AudioFilePath != null)
                {
                    SharedSong shared = SongFiles.In(Path.GetDirectoryName(song.AudioFilePath)).Describe(id, includeSize: true);
                    shared.Artist = shared.Artist ?? (string.IsNullOrEmpty(song.Artist) ? null : song.Artist);
                    shared.Name = shared.Name ?? song.Name;
                    added.Add(shared);
                }
            }
            foreach (KeyValuePair<int, string> pair in jamLocalIds.ToList())
            {
                if (!playlist.Songs.Contains(pair.Value))
                {
                    jam.Remove(pair.Key);
                }
            }
            if (added.Count > 0)
            {
                jam.Add(added);
            }
            // Put it back the way the queue has it; the host's answer brings the changes in.
            SyncJamPlaylist();
        }

        private void OnJamChanged()
        {
            if (jam.InJam)
            {
                ResolveJamSongs();
                SyncJamPlaylist();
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
                controller.FollowPlayState(false);
                return;
            }
            if (!jamLocalIds.TryGetValue(followEntry, out string id) || controller.FindSong(id) == null)
            {
                return; // still on its way; follow once it's here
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
            bool isJamPlaylist = playlist != null && string.Equals(playlist, jamPlaylist, StringComparison.OrdinalIgnoreCase);
            if ((action == JamAction.PlaySong || action == JamAction.SetPlaylist) && !isJamPlaylist)
            {
                SetNotice("You're in a Jam, so the Jam playlist is playing. Leave the Jam to play something else.");
                return true;
            }
            if (jam.Role == JamRole.Host || action == JamAction.SetPlaylist)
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
                case JamAction.PlaySong:
                    int entry = EntryFor(songId, -1);
                    if (entry >= 0)
                    {
                        jam.RequestControl(JamControl.PlayEntry, 0f, entry);
                    }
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
                    if (jamLocalIds.TryGetValue(entry, out string id))
                    {
                        controller.PlayFromPlaylist(jamPlaylist, id);
                    }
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
