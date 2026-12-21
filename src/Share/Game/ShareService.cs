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
    /// Sharing in game: share codes on the clipboard, song pack zips (made in Puck/MusicPlayer/Shared, installed
    /// when dropped in the Import folder), and sending straight to other players over Steam.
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
        private Thread packWatcher;
        private volatile bool stopping;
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

        /// <summary>Songs a share code listed that the listener doesn't have yet.</summary>
        public PendingSongs Pending => pending;

        /// <summary>True when Steam is up and direct sending works.</summary>
        public bool CanSendDirect => transport != null;

        public IReadOnlyList<Transfer> Transfers => protocol?.Transfers ?? (IReadOnlyList<Transfer>)Array.Empty<Transfer>();

        public bool IsExporting { get; private set; }

        public bool IsInstallingPack { get; private set; }

        public static string Folder => PuckMusicPlayer.Player.PlayerModule.Folder;

        public static string SharedFolder => Path.Combine(Folder, "Shared");

        private static string StagingFolder => Path.Combine(Folder, ".share-staging");

        private static string PendingPath => Path.Combine(Folder, "share.json");

        private static string SettingsPath => Path.Combine(Folder, "share-settings.json");

        private static string ImportFolder => Path.Combine(Folder, "Import");

        private static string FailedFolder => Path.Combine(ImportFolder, "Failed");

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
            packWatcher = new Thread(WatchForPacks) { IsBackground = true, Name = "PuckMusicPlayer Share" };
            packWatcher.Start();
        }

        private void OnDestroy()
        {
            stopping = true;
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

        /// <summary>The songs in Puck/Music read straight from disk, for use off the main thread.</summary>
        private static List<LocalSong> ScanMusicFolder(string music)
        {
            List<LocalSong> songs = new List<LocalSong>();
            if (!Directory.Exists(music))
            {
                return songs;
            }
            foreach (string folder in Directory.GetDirectories(music))
            {
                SongFiles files = SongFiles.In(folder);
                if (files.Audio == null)
                {
                    continue;
                }
                string artist = null, name = null;
                if (files.Json != null)
                {
                    SongInstaller.ReadJson(files.Json, out artist, out name, out _);
                }
                songs.Add(new LocalSong(Path.GetFileName(folder), artist, name, folder));
            }
            return songs;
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

        // ---------------------------------------------------------------- Share codes

        public void CopyShareCode(string playlistName)
        {
            SharedPlaylist shared = Describe(playlistName, out _, out _);
            foreach (SharedSong song in shared.Songs)
            {
                song.Size = 0;
            }
            if (shared.Songs.Count == 0)
            {
                SetNotice("This playlist has no songs to share yet.", error: true);
                return;
            }
            string code = ShareCode.Encode(shared);
            GUIUtility.systemCopyBuffer = code;
            SetNotice("Share code for \"" + playlistName + "\" copied (" + Plural(shared.Songs.Count, "song") + "). Paste it anywhere, "
                + "and friends with the mod use Paste share code. It holds the song names, not the music.");
        }

        public void PasteShareCode()
        {
            SharedPlaylist shared;
            try
            {
                shared = ShareCode.Decode(GUIUtility.systemCopyBuffer);
            }
            catch (FormatException e)
            {
                SetNotice(e.Message, error: true);
                return;
            }
            LibraryMatcher matcher = CurrentLibrary();
            MatchResult match = MatchResult.Of(shared, matcher);
            Playlist playlist = CreatePlaylist(shared.Name, match.FoundIds);
            if (playlist == null)
            {
                SetNotice("Could not make the playlist.", error: true);
                return;
            }
            int coverIndex = shared.CoverSongIndex();
            ApplyCover(playlist, null, coverIndex >= 0 ? matcher.Find(shared.Songs[coverIndex])?.Id : null);
            int position = 0;
            foreach (SharedSong song in shared.Songs)
            {
                if (match.Missing.Contains(song))
                {
                    pending.Add(playlist.Name, position, song);
                }
                position++;
            }
            string text = "Added playlist \"" + playlist.Name + "\" with " + match.FoundIds.Count + " of " + Plural(shared.Songs.Count, "song") + ".";
            if (match.Missing.Count > 0)
            {
                text += " " + Plural(match.Missing.Count, "song") + " you don't have will join it once you import them.";
            }
            SetNotice(text);
            OpenPlaylistInPanel?.Invoke(playlist.Name);
        }

        /// <summary>Set by the panel so the service can show a new playlist.</summary>
        public Action<string> OpenPlaylistInPanel { get; set; }

        // ---------------------------------------------------------------- Song packs

        public long PackSize(string playlistName)
        {
            Describe(playlistName, out _, out long bytes);
            return bytes;
        }

        public void ExportPack(string playlistName)
        {
            if (IsExporting)
            {
                return;
            }
            List<LocalSong> songs = new List<LocalSong>();
            foreach (string id in controller.SongIdsOf(playlistName))
            {
                Song song = controller.FindSong(id);
                if (song?.AudioFilePath != null)
                {
                    songs.Add(new LocalSong(id, song.Artist, song.Config?.name, Path.GetDirectoryName(song.AudioFilePath)));
                }
            }
            if (songs.Count == 0)
            {
                SetNotice("This playlist has no songs to export yet.", error: true);
                return;
            }
            IsExporting = true;
            SetNotice("Making the song pack for \"" + playlistName + "\"...");
            string path = Path.Combine(SharedFolder, SongPack.FileName(playlistName));
            string coverSong = controller.Playlists.Find(playlistName)?.CoverSong;
            string coverImage = CoverImageOf(playlistName);
            new Thread(() =>
            {
                try
                {
                    Directory.CreateDirectory(SharedFolder);
                    int count = SongPack.Write(path, playlistName, songs, coverSong, coverImage);
                    long size = new FileInfo(path).Length;
                    mainThread.Enqueue(() =>
                    {
                        IsExporting = false;
                        SetNotice("Saved " + Path.GetFileName(path) + " (" + Plural(count, "song") + ", " + Megabytes(size) + "). "
                            + "Send it to a friend; they drop it in their Import folder.");
                        ShowInExplorer(path);
                    });
                }
                catch (Exception e)
                {
                    Plugin.Log.Exception("Could not export " + playlistName, e);
                    mainThread.Enqueue(() =>
                    {
                        IsExporting = false;
                        SetNotice("Could not make the song pack: " + e.Message, error: true);
                    });
                }
            }) { IsBackground = true, Name = "PuckMusicPlayer Export" }.Start();
        }

        public static void OpenSharedFolder()
        {
            Directory.CreateDirectory(SharedFolder);
            ShowInExplorer(SharedFolder);
        }

        private static void ShowInExplorer(string path)
        {
            try
            {
                if (Application.platform == RuntimePlatform.WindowsPlayer)
                {
                    string args = File.Exists(path) ? "/select,\"" + path + "\"" : "\"" + path + "\"";
                    System.Diagnostics.Process.Start("explorer.exe", args);
                }
                else
                {
                    string folder = File.Exists(path) ? Path.GetDirectoryName(path) : path;
                    Application.OpenURL(new Uri(folder + Path.DirectorySeparatorChar).AbsoluteUri);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not open " + path + ": " + e.Message);
            }
        }

        /// <summary>
        /// Installs zips dropped in the Import folder, on its own thread. The importer leaves zips alone,
        /// so the two never touch the same file. A zip is taken once it has stopped changing for two seconds.
        /// </summary>
        private void WatchForPacks()
        {
            Dictionary<string, (long, DateTime)> seen = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                while (!stopping)
                {
                    Thread.Sleep(2000);
                    try
                    {
                        if (!Directory.Exists(ImportFolder))
                        {
                            continue;
                        }
                        foreach (string zip in Directory.GetFiles(ImportFolder, "*.zip"))
                        {
                            if (stopping) return;
                            FileInfo info = new FileInfo(zip);
                            (long, DateTime) now = (info.Length, info.LastWriteTimeUtc);
                            if (!seen.TryGetValue(zip, out (long, DateTime) before) || before != now)
                            {
                                seen[zip] = now;
                                continue;
                            }
                            if (failed.Contains(zip) || !IsUnlocked(zip))
                            {
                                continue;
                            }
                            seen.Remove(zip);
                            if (!InstallPack(zip))
                            {
                                failed.Add(zip);
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.Exception("Song pack scan failed", e);
                    }
                }
            }
            catch (Exception e)
            {
                try { Plugin.Log.Exception("Song pack watcher stopped", e); } catch { }
            }
        }

        private bool InstallPack(string zip)
        {
            string name = Path.GetFileName(zip);
            mainThread.Enqueue(() => { IsInstallingPack = true; SetNotice("Adding the songs in " + name + "..."); });
            try
            {
                if (!SongPack.LooksLikeSongs(zip))
                {
                    MoveToFailed(zip, "This zip has no mp3 or ogg files in it.");
                    mainThread.Enqueue(() => { IsInstallingPack = false; SetNotice(name + " has no songs in it.", error: true); });
                    return true;
                }
                LibraryMatcher matcher = new LibraryMatcher(ScanMusicFolder(installer.MusicDirectory));
                PackResult result = SongPack.Install(zip, installer, matcher, ImportFolder);
                Plugin.Log.Info($"Installed song pack {name}: {result.Added} added, {result.AlreadyHad} already there, {result.SentToImporter} sent to the importer");
                foreach (string problem in result.Problems)
                {
                    Plugin.Log.Warning(name + ": " + problem);
                }
                File.Delete(zip);
                mainThread.Enqueue(() =>
                {
                    try
                    {
                        FinishPack(name, result);
                    }
                    finally
                    {
                        result.CleanUp();
                    }
                });
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.Error("Could not install " + name + ": " + e.Message);
                MoveToFailed(zip, e.Message);
                mainThread.Enqueue(() => { IsInstallingPack = false; SetNotice("Could not add " + name + ": " + e.Message, error: true); });
                return !File.Exists(zip);
            }
        }

        private void FinishPack(string name, PackResult result)
        {
            IsInstallingPack = false;
            string text = "Added " + Plural(result.Added, "song") + " from " + name;
            if (result.AlreadyHad > 0)
            {
                text += " (" + result.AlreadyHad + " you already had)";
            }
            if (result.SentToImporter > 0)
            {
                text += "; " + Plural(result.SentToImporter, "file") + " went to the importer";
            }
            text += ".";
            if (result.PlaylistName != null && result.SongIds.Count > 0)
            {
                Playlist playlist = CreatePlaylist(result.PlaylistName, result.SongIds);
                if (playlist != null)
                {
                    ApplyCover(playlist, result.CoverImagePath, result.CoverSongId);
                    text += " Playlist: \"" + playlist.Name + "\".";
                }
            }
            if (result.Problems.Count > 0)
            {
                text += " " + Plural(result.Problems.Count, "song") + " could not be added (see Puck.log).";
            }
            SetNotice(text, error: result.Added == 0 && result.AlreadyHad == 0 && result.SentToImporter == 0);
        }

        private static bool IsUnlocked(string path)
        {
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static void MoveToFailed(string file, string reason)
        {
            try
            {
                Directory.CreateDirectory(FailedFolder);
                string target = Path.Combine(FailedFolder, Path.GetFileName(file));
                if (File.Exists(target))
                {
                    target = Path.Combine(FailedFolder, Path.GetFileNameWithoutExtension(file) + "-" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".zip");
                }
                File.Move(file, target);
                File.WriteAllText(target + ".txt", reason + Environment.NewLine);
            }
            catch (Exception e)
            {
                Plugin.Log.Error("Could not move " + Path.GetFileName(file) + " to " + FailedFolder + ": " + e.Message);
            }
        }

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
            if (jamPlaylist != null && !syncingJamPlaylist)
            {
                OnJamPlaylistEdited();
            }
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
