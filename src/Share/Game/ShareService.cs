using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using PuckMusicPlayer.Import;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using Steamworks;
using UnityEngine;

namespace PuckMusicPlayer.Share.Game
{
    /// <summary>Who may send the listener playlists in game. Saved as share-settings.json.</summary>
    public class ShareSettings
    {
        [JsonProperty("allowIncoming")]
        public bool AllowIncoming { get; set; } = true;

        [JsonProperty("friendsOnly")]
        public bool FriendsOnly { get; set; }

        /// <summary>The Jam playlist while a Jam runs, so a crash doesn't leave it behind.</summary>
        [JsonProperty("jamPlaylist", NullValueHandling = NullValueHandling.Ignore)]
        public string JamPlaylist { get; set; }
    }

    /// <summary>Another player the listener can send to: they have the mod and are in the server or a Steam friend in Puck.</summary>
    public class ShareTarget
    {
        public ulong SteamId;
        public string Name;
        public bool IsFriend;
        public bool InServer;
    }

    /// <summary>
    /// Sharing in game: sending playlists and songs straight to other players over Steam, and the Jam.
    /// Lives on the music player's GameObject, so it goes away with it.
    /// </summary>
    internal sealed partial class ShareService : MonoBehaviour
    {
        private const float DiscoverySeconds = 10f;
        private const double HelloAgainSeconds = 60;
        private const float ResolveSeconds = 3f;
        private const float ProgressRedrawSeconds = 0.5f;
        private const int MaxOffersPerPeer = 3;

        public static ShareService Instance { get; private set; }

        private MusicController controller;
        private ShareProtocol protocol;
        private SteamShareTransport transport;
        private SongInstaller installer;
        private readonly PendingSongs pending = new PendingSongs();
        private readonly ConcurrentQueue<Action> mainThread = new ConcurrentQueue<Action>();
        private readonly Dictionary<ulong, double> helloSent = new Dictionary<ulong, double>();
        private readonly HashSet<ulong> lostPeers = new HashSet<ulong>();
        private List<ShareTarget> candidates = new List<ShareTarget>();
        private float nextDiscovery;
        private float nextResolve;
        private float nextProgressRedraw;
        private int resolvedLibraryCount = -1;

        public ShareSettings Settings { get; private set; } = new ShareSettings();

        /// <summary>Raised on the main thread when anything the panel shows changes.</summary>
        public event Action Changed;

        /// <summary>A short message for the panel, e.g. "Share code copied".</summary>
        public string Notice { get; private set; }

        public bool NoticeIsError { get; private set; }

        /// <summary>Songs of a received playlist that the listener didn't take and doesn't have yet.</summary>
        public PendingSongs Pending => pending;

        /// <summary>True when Steam is up and direct sending works.</summary>
        public bool CanSendDirect => transport != null;

        public IReadOnlyList<Transfer> Transfers => protocol?.Transfers ?? (IReadOnlyList<Transfer>)Array.Empty<Transfer>();

        public static string Folder => PuckMusicPlayer.Player.PlayerModule.Folder;

        private static string StagingFolder => Path.Combine(Folder, ".share-staging");

        private static string PendingPath => Path.Combine(Folder, "share.json");

        private static string SettingsPath => Path.Combine(Folder, "share-settings.json");

        public static ShareService Create(GameObject host, MusicController controller)
        {
            ShareService service = host.AddComponent<ShareService>();
            service.controller = controller;
            service.Load();
            Instance = service;
            return service;
        }

        private void Load()
        {
            installer = new SongInstaller(ImportService.ResolveMusicDirectory(), StagingFolder);
            CleanStaging();
            pending.Load(PendingPath, Plugin.Log.Warning);
            pending.Changed += SavePending;
            try
            {
                if (File.Exists(SettingsPath))
                {
                    Settings = JsonConvert.DeserializeObject<ShareSettings>(File.ReadAllText(SettingsPath)) ?? new ShareSettings();
                }
            }
            catch (Exception e) when (e is IOException || e is JsonException)
            {
                Plugin.Log.Warning("Could not read " + SettingsPath + ": " + e.Message);
            }
            controller.Playlists.Changed += OnPlaylistsChanged;
        }

        private void OnDestroy()
        {
            try
            {
                // Tell the others; the Jam playlist is cleaned up at the next start (the player has saved already).
                jam?.Leave();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Could not leave the Jam cleanly", e);
            }
            protocol?.Shutdown();
            transport?.Dispose();
            transport = null;
            if (controller != null)
            {
                controller.Playlists.Changed -= OnPlaylistsChanged;
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        public void SaveSettings()
        {
            try
            {
                JsonFiles.WriteAtomically(SettingsPath, JsonConvert.SerializeObject(Settings, Formatting.Indented));
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not save " + SettingsPath + ": " + e.Message);
            }
            OnChanged();
        }

        // ---------------------------------------------------------------- Frame loop

        private void Update()
        {
            while (mainThread.TryDequeue(out Action action))
            {
                Run(action);
            }
            if (transport == null)
            {
                TryStartDirect();
            }
            if (transport != null)
            {
                Run(transport.Poll);
                Run(protocol.Pump);
                Run(JamTick);
                if (lostPeers.Count > 0)
                {
                    List<ulong> lost = lostPeers.ToList();
                    lostPeers.Clear();
                    foreach (ulong peer in lost)
                    {
                        foreach (Transfer transfer in protocol.Transfers.Where(t => t.Peer == peer && !t.IsFinished).ToList())
                        {
                            protocol.Cancel(transfer, "The connection was lost");
                        }
                    }
                }
                if (Time.unscaledTime >= nextDiscovery)
                {
                    nextDiscovery = Time.unscaledTime + DiscoverySeconds;
                    Run(Discover);
                }
                if (Time.unscaledTime >= nextProgressRedraw && protocol.Transfers.Any(t => t.State == TransferState.Sending))
                {
                    nextProgressRedraw = Time.unscaledTime + ProgressRedrawSeconds;
                    OnChanged();
                }
            }
            if (Time.unscaledTime >= nextResolve)
            {
                nextResolve = Time.unscaledTime + ResolveSeconds;
                Run(ResolvePending);
            }
        }

        private void TryStartDirect()
        {
            // Steam starts a moment after the game; try again until it's up.
            if (!enabledDirect || Time.frameCount % 120 != 0)
            {
                return;
            }
            try
            {
                transport = SteamShareTransport.TryCreate();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Could not start sharing over Steam", e);
                transport = null;
                enabledDirect = false;
            }
            if (transport == null)
            {
                return;
            }
            transport.ShouldAccept = ShouldAccept;
            transport.MessageReceived += (peer, data) =>
            {
                if (JamSession.IsJamMessage(data))
                {
                    jam.Receive(peer, data);
                }
                else
                {
                    protocol.Receive(peer, data);
                }
            };
            transport.PeerLost += (peer, reason) => lostPeers.Add(peer);
            protocol = new ShareProtocol(transport, installer, CurrentLibrary, () => Time.unscaledTimeAsDouble, Plugin.Log.Info)
            {
                LocalName = SafeSteam(() => SteamFriends.GetPersonaName(), "Player"),
            };
            protocol.Offered += OnOffered;
            protocol.Changed += OnTransferChanged;
            protocol.Received += OnReceived;
            StartJamSession();
            Plugin.Log.Info("Sharing with other players over Steam is ready");
        }

        private bool enabledDirect = true;

        private bool ShouldAccept(ulong peer)
        {
            if (!Settings.AllowIncoming)
            {
                return false;
            }
            // Jam members (some may not be friends or in the server) talk to each other for songs.
            if (jam != null && (jam.IsMember(peer) || jam.Invites.Any(i => i.Host == peer)))
            {
                return true;
            }
            bool friend = SafeSteam(() => SteamFriends.HasFriend(new CSteamID(peer), EFriendFlags.k_EFriendFlagImmediate), false);
            if (friend)
            {
                return true;
            }
            return !Settings.FriendsOnly && PlayerRegistry.GetPlayerBySteamId(peer.ToString()) != null;
        }

        /// <summary>Says hello to everyone we might share with, to find out who has the mod.</summary>
        private void Discover()
        {
            List<ShareTarget> found = new List<ShareTarget>();
            ulong me = transport.LocalId;
            foreach (global::Player player in PlayerRegistry.GetPlayers())
            {
                if (player == null || player.IsLocalPlayer || player.IsBot || !ulong.TryParse(player.SteamId, out ulong id) || id == 0 || id == me)
                {
                    continue;
                }
                found.Add(new ShareTarget { SteamId = id, Name = player.Username, InServer = true });
            }
            int friends = SafeSteam(() => SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate), 0);
            AppId_t app = SafeSteam(() => SteamUtils.GetAppID(), AppId_t.Invalid);
            for (int i = 0; i < friends; i++)
            {
                CSteamID friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (!SteamFriends.GetFriendGamePlayed(friend, out FriendGameInfo_t game) || game.m_gameID.AppID() != app)
                {
                    continue;
                }
                ShareTarget existing = found.Find(t => t.SteamId == friend.m_SteamID);
                if (existing != null)
                {
                    existing.IsFriend = true;
                }
                else
                {
                    found.Add(new ShareTarget { SteamId = friend.m_SteamID, Name = SteamFriends.GetFriendPersonaName(friend), IsFriend = true });
                }
            }
            candidates = found;

            double now = Time.unscaledTimeAsDouble;
            foreach (ShareTarget target in found)
            {
                if (protocol.HasMod(target.SteamId))
                {
                    continue;
                }
                if (helloSent.TryGetValue(target.SteamId, out double sent) && now - sent < HelloAgainSeconds)
                {
                    continue;
                }
                helloSent[target.SteamId] = now;
                protocol.SayHello(target.SteamId);
            }
        }

        /// <summary>Players to offer in the send list: those known to have the mod, in the server first.</summary>
        public List<ShareTarget> Targets()
        {
            if (protocol == null)
            {
                return new List<ShareTarget>();
            }
            return candidates.Where(t => protocol.HasMod(t.SteamId))
                .OrderByDescending(t => t.InServer)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // ---------------------------------------------------------------- Library

        private List<LocalSong> LibrarySnapshot()
        {
            List<LocalSong> songs = new List<LocalSong>();
            foreach (Song song in controller.LibrarySongs())
            {
                string folder = song.AudioFilePath != null ? Path.GetDirectoryName(song.AudioFilePath) : null;
                songs.Add(new LocalSong(song.Id, song.Artist, song.Config?.name, folder));
            }
            return songs;
        }

        private LibraryMatcher CurrentLibrary()
        {
            return new LibraryMatcher(LibrarySnapshot());
        }

        /// <summary>A playlist as it's shared, with each song's json fields (and its audio size, for sending).</summary>
        private SharedPlaylist Describe(string playlistName, out List<string> folders, out long bytes)
        {
            SharedPlaylist shared = new SharedPlaylist { Name = playlistName };
            folders = new List<string>();
            bytes = 0;
            foreach (string id in controller.SongIdsOf(playlistName))
            {
                Song song = controller.FindSong(id);
                if (song?.AudioFilePath == null)
                {
                    continue;
                }
                string folder = Path.GetDirectoryName(song.AudioFilePath);
                SharedSong described = SongFiles.In(folder).Describe(id, includeSize: true);
                described.Artist = described.Artist ?? NullIfEmpty(song.Artist);
                described.Name = described.Name ?? song.Name;
                shared.Songs.Add(described);
                folders.Add(folder);
                bytes += described.Size;
            }
            Playlist playlist = controller.Playlists.Find(playlistName);
            // Only a song that's in the shared list can be the cover; CoverSongIndex() finds it.
            shared.CoverSong = playlist?.CoverSong;
            return shared;
        }

        /// <summary>The playlist's own cover image, or null if it has none (or it's the built-in playlist).</summary>
        private string CoverImageOf(string playlistName)
        {
            Playlist playlist = controller.Playlists.Find(playlistName);
            return playlist?.CoverImage != null ? PlaylistCovers.PathOf(playlist.CoverImage) : null;
        }

        /// <summary>Gives a new playlist the cover it was shared with: an image, else a song's cover.</summary>
        private void ApplyCover(Playlist playlist, string imagePath, string songId)
        {
            if (imagePath != null && File.Exists(imagePath))
            {
                string file = PlaylistCovers.Import(imagePath, out string error);
                if (file != null)
                {
                    controller.Playlists.SetCoverImage(playlist, file);
                    return;
                }
                Plugin.Log.Warning("Could not use the shared playlist cover: " + error);
            }
            if (songId != null && playlist.Songs.Contains(songId))
            {
                controller.Playlists.SetCoverSong(playlist, songId);
            }
        }

        /// <summary>Set by the panel so the service can show a new playlist.</summary>
        public Action<string> OpenPlaylistInPanel { get; set; }

        // ---------------------------------------------------------------- Sending in game

        public void Send(ShareTarget target, string playlistName)
        {
            if (protocol == null)
            {
                SetNotice("Sending in game needs Steam.", error: true);
                return;
            }
            SharedPlaylist shared = Describe(playlistName, out List<string> folders, out _);
            if (shared.Songs.Count == 0)
            {
                SetNotice("This playlist has no songs to send yet.", error: true);
                return;
            }
            if (shared.Songs.Count > ShareProtocol.MaxOfferSongs)
            {
                SetNotice("Playlists over " + ShareProtocol.MaxOfferSongs + " songs are too big to send. Export a song pack instead.", error: true);
                return;
            }
            protocol.Offer(target.SteamId, shared, folders, CoverImageOf(playlistName));
            SetNotice("Offered \"" + playlistName + "\" to " + target.Name + ". Waiting for them to accept...");
        }

        /// <summary>For an incoming offer: which songs the listener is missing, and how big they are.</summary>
        public List<int> MissingSongs(Transfer offer, out long bytes)
        {
            LibraryMatcher matcher = CurrentLibrary();
            List<int> missing = new List<int>();
            bytes = 0;
            for (int i = 0; i < offer.Playlist.Songs.Count; i++)
            {
                if (matcher.Find(offer.Playlist.Songs[i]) == null)
                {
                    missing.Add(i);
                    bytes += Math.Max(0, offer.Playlist.Songs[i].Size);
                }
            }
            return missing;
        }

        public void Accept(Transfer offer, bool withSongs)
        {
            protocol?.Accept(offer, withSongs ? MissingSongs(offer, out _) : new List<int>());
        }

        public void Decline(Transfer offer)
        {
            protocol?.Decline(offer);
        }

        public void Cancel(Transfer transfer)
        {
            protocol?.Cancel(transfer);
        }

        public void Dismiss(Transfer transfer)
        {
            if (transfer.IsFinished)
            {
                dismissed.Add(transfer);
                OnChanged();
            }
        }

        private readonly HashSet<Transfer> dismissed = new HashSet<Transfer>();

        /// <summary>Transfers to show on the panel: running ones, and finished ones until dismissed.</summary>
        public List<Transfer> VisibleTransfers()
        {
            return Transfers.Where(t => !dismissed.Contains(t)).ToList();
        }

        private void OnOffered(Transfer offer)
        {
            // The session may have been opened by us (our hello), which skips ShouldAccept: check again.
            if (!ShouldAccept(offer.Peer))
            {
                protocol.Decline(offer);
                dismissed.Add(offer);
                return;
            }
            if (protocol.Transfers.Count(t => t.Peer == offer.Peer && t.Incoming && t.State == TransferState.Offered) > MaxOffersPerPeer)
            {
                protocol.Decline(offer);
                dismissed.Add(offer);
                return;
            }
            Plugin.Log.Info(offer.PeerName + " offered the playlist \"" + offer.Playlist.Name + "\" (" + offer.Playlist.Songs.Count + " songs)");
            ChatNotice(offer.PeerName + " wants to send you the playlist \"" + offer.Playlist.Name + "\". Open the music player to accept.");
        }

        private void OnTransferChanged(Transfer transfer)
        {
            if (!transfer.Incoming && transfer.State == TransferState.Done)
            {
                SetNotice(transfer.Wanted.Count == 0
                    ? transfer.PeerName + " took the playlist \"" + transfer.Playlist.Name + "\"."
                    : "Sent \"" + transfer.Playlist.Name + "\" to " + transfer.PeerName + " (" + Plural(transfer.Wanted.Count, "song") + ").");
                dismissed.Add(transfer);
            }
            else if (!transfer.Incoming && transfer.State == TransferState.Declined)
            {
                SetNotice(transfer.PeerName + " said no thanks to \"" + transfer.Playlist.Name + "\".");
                dismissed.Add(transfer);
            }
            else if (transfer.Incoming && transfer.State == TransferState.Declined)
            {
                dismissed.Add(transfer);
            }
            OnChanged();
        }

        private void OnReceived(Transfer transfer)
        {
            if (transfer.IsJam)
            {
                OnJamSongsReceived(transfer);
                return;
            }
            List<string> ids = new List<string>();
            for (int i = 0; i < transfer.Playlist.Songs.Count; i++)
            {
                if (transfer.LocalIds.TryGetValue(i, out string id) && !ids.Contains(id))
                {
                    ids.Add(id);
                }
            }
            Playlist playlist = CreatePlaylist(transfer.Playlist.Name, ids);
            if (playlist == null)
            {
                SetNotice("Could not make the playlist.", error: true);
                return;
            }
            int coverIndex = transfer.Playlist.CoverSongIndex();
            ApplyCover(playlist, transfer.ReceivedCoverPath,
                coverIndex >= 0 && transfer.LocalIds.TryGetValue(coverIndex, out string coverId) ? coverId : null);
            for (int i = 0; i < transfer.Playlist.Songs.Count; i++)
            {
                if (!transfer.LocalIds.ContainsKey(i))
                {
                    pending.Add(playlist.Name, i, transfer.Playlist.Songs[i]);
                }
            }
            string text = "Got \"" + playlist.Name + "\" from " + transfer.PeerName;
            text += transfer.SongsDone > 0 ? ", with " + Plural(transfer.SongsDone, "new song") + "." : ".";
            int missing = transfer.Playlist.Songs.Count - transfer.LocalIds.Count;
            if (missing > 0)
            {
                text += " " + Plural(missing, "song") + " you don't have will join it once you import them.";
            }
            SetNotice(text);
            dismissed.Add(transfer);
            OpenPlaylistInPanel?.Invoke(playlist.Name);
        }

        // ---------------------------------------------------------------- Playlists

        /// <summary>Makes a playlist named <paramref name="name"/>, or "name (2)" if that's taken, with <paramref name="ids"/>.</summary>
        private Playlist CreatePlaylist(string name, List<string> ids)
        {
            PlaylistStore store = controller.Playlists;
            string baseName = PlaylistStore.CleanName(string.IsNullOrWhiteSpace(name) ? "Shared playlist" : name);
            string candidate = baseName;
            for (int n = 2; store.ValidateName(candidate) != null && n < 1000; n++)
            {
                string suffix = " (" + n + ")";
                candidate = PlaylistStore.CleanName(baseName.Substring(0, Math.Min(baseName.Length, PlaylistStore.MaxNameLength - suffix.Length)) + suffix);
            }
            Playlist playlist = store.Create(candidate);
            if (playlist == null)
            {
                return null;
            }
            foreach (string id in ids)
            {
                store.AddSong(playlist, id);
            }
            return playlist;
        }

        private void ResolvePending()
        {
            if (pending.Entries.Count == 0)
            {
                return;
            }
            int count = controller.LibrarySongs().Count;
            if (count == resolvedLibraryCount)
            {
                return;
            }
            resolvedLibraryCount = count;
            int added = pending.Resolve(new LibraryMatcher(LibrarySnapshot()), (name, position, id) =>
            {
                Playlist playlist = controller.Playlists.Find(name);
                if (playlist == null)
                {
                    return false;
                }
                if (controller.Playlists.AddSong(playlist, id))
                {
                    // Roughly where it was in the shared playlist.
                    int target = Math.Min(position, playlist.Songs.Count - 1);
                    controller.Playlists.MoveSong(playlist, id, target - (playlist.Songs.Count - 1));
                }
                return true;
            });
            if (added > 0)
            {
                Plugin.Log.Info("Added " + added + " newly imported songs to shared playlists");
                OnChanged();
            }
        }

        private void OnPlaylistsChanged()
        {
            // Forget pending songs of playlists that were deleted (or renamed: those songs can be added by hand).
            foreach (string name in pending.Entries.Select(e => e.Playlist).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (controller.Playlists.Find(name) == null)
                {
                    pending.Forget(name);
                }
            }
        }

        private void SavePending()
        {
            try
            {
                pending.Save(PendingPath);
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not save " + PendingPath + ": " + e.Message);
            }
        }

        // ---------------------------------------------------------------- Helpers

        private void SetNotice(string text, bool error = false)
        {
            Notice = text;
            NoticeIsError = error;
            if (error)
            {
                Plugin.Log.Warning(text);
            }
            OnChanged();
        }

        public void ClearNotice()
        {
            Notice = null;
            OnChanged();
        }

        private void OnChanged()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Share change handler failed", e);
            }
        }

        private static void ChatNotice(string text)
        {
            try
            {
                ChatManager chat = FindAnyObjectByType<ChatManager>();
                chat?.AddChatMessage(ChatMessage.CreateSystem(StringUtils.WrapInColor("[Music] " + text, "#4d8cff")));
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not show a chat notice: " + e.Message);
            }
        }

        private void CleanStaging()
        {
            try
            {
                if (Directory.Exists(StagingFolder))
                {
                    Directory.Delete(StagingFolder, recursive: true);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not clean " + StagingFolder + ": " + e.Message);
            }
        }

        private static void Run(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Sharing failed", e);
            }
        }

        private static T SafeSteam<T>(Func<T> call, T fallback)
        {
            try
            {
                return call();
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static string NullIfEmpty(string text) => string.IsNullOrEmpty(text) ? null : text;

        public static string Plural(int count, string noun) => count == 1 ? "1 " + noun : count + " " + noun + "s";

        public static string Megabytes(long bytes) => (bytes / (1024.0 * 1024.0)).ToString(bytes < 10 * 1024 * 1024 ? "0.0" : "0") + " MB";
    }
}
