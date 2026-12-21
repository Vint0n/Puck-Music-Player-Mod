using System;
using System.Collections.Generic;
using System.IO;
using PuckMusicPlayer.Player.Core;
using UnityEngine;

namespace PuckMusicPlayer.Player.Game
{
    /// <summary>
    /// The client-side player. While the source is "My music" it takes over the game's MusicPlayback:
    /// the Harmony patches stop the game from following the server, and this class decides what plays,
    /// when, and from where. Nothing is sent to the server, so other players are unaffected.
    /// </summary>
    internal class MusicController : MonoBehaviour
    {
        /// <summary>Seconds into a song after which "previous" restarts the song instead.</summary>
        private const float RestartThresholdSeconds = 3f;

        /// <summary>How long a goal waits for the server's own drop timing before estimating it.</summary>
        private const float GoalTimingWaitSeconds = 0.35f;

        /// <summary>A server music update older than this doesn't count as the goal's drop timing.</summary>
        private const float GoalTimingMaxAgeSeconds = 0.5f;

        /// <summary>
        /// Estimate for when the replay reaches the goal, after the score phase ends. Vanilla times the drop to
        /// that moment. With default settings (9 s replay, 4 s score phase, goal slow motion) it is about 4.3 s.
        /// </summary>
        private const float ReplayLeadSeconds = 4.3f;

        private const float SaveDelaySeconds = 1f;

        public static MusicController Instance { get; private set; }

        /// <summary>True while the player, not the server, decides what plays. Read by the patches.</summary>
        public static bool InControl => Instance != null && Instance.inControl;

        public PlayerSettings Settings { get; private set; }

        public PlaylistStore Playlists { get; } = new PlaylistStore();

        public PlayQueue Queue { get; } = new PlayQueue();

        /// <summary>Raised when the queue, playlists, settings or the current song change, for the panel.</summary>
        public event Action Changed;

        private string folder;
        private AudioManager manager;
        private bool inControl;

        private bool userPaused;
        private bool manualOverride;
        private bool stopped;
        private PlayContext? lastContext;
        private GamePhase lastPhase;

        private uint sequence;
        private bool awaitingLoad;
        private int loadFailures;
        private bool songEnded;

        private bool goalPending;
        private float goalPendingSince;
        private float? serverSecondsUntilDrop;
        private float serverDropTimingAt = float.NegativeInfinity;
        private MusicState lastServerState;

        private string resumeSongId;
        private float resumePosition;

        private float saveDueAt = float.PositiveInfinity;

        public static string SettingsPath(string folder) => Path.Combine(folder, "settings.json");

        public static string PlaylistsPath(string folder) => Path.Combine(folder, "playlists.json");

        public static MusicController Create(string folder)
        {
            GameObject host = new GameObject("PuckMusicPlayer");
            DontDestroyOnLoad(host);
            MusicController controller = host.AddComponent<MusicController>();
            controller.Load(folder);
            Instance = controller;
            return controller;
        }

        private void Load(string folder)
        {
            this.folder = folder;
            Settings = PlayerSettings.Load(SettingsPath(folder), Plugin.Log.Warning);
            Playlists.Load(PlaylistsPath(folder), Plugin.Log.Warning);
            Queue.Shuffle = Settings.Shuffle;
            Queue.Loop = Settings.Loop;
            Playlists.Changed += OnPlaylistsChanged;
        }

        private void Start()
        {
            if (Settings.DryAudio)
            {
                ApplySpeakers(); // The arena may already be loaded when the mod starts.
            }
        }

        /// <summary>Hands the music back to the game and saves. Called before the patches are removed.</summary>
        public void Shutdown()
        {
            if (inControl)
            {
                ReleaseControl();
            }
            SaveNow();
            if (Settings.DryAudio)
            {
                // Put the arena speakers back for the game. Instance is cleared first so the patch passes them through.
                Instance = null;
                Settings.DryAudio = false;
                ApplySpeakers();
            }
            Playlists.Changed -= OnPlaylistsChanged;
            if (Instance == this)
            {
                Instance = null;
            }
            Destroy(gameObject);
        }

        // ---------------------------------------------------------------- Game state

        public AudioManager Manager
        {
            get
            {
                if (manager == null)
                {
                    manager = FindAnyObjectByType<AudioManager>();
                }
                return manager;
            }
        }

        private MusicPlayback Music => Manager?.Music;

        private SongLibrary Library => Manager?.Library;

        /// <summary>The song the game is playing (or has paused), or null.</summary>
        public Song NowPlaying => GlobalStateManager.MusicPlaybackState.Song;

        public bool IsPlaying => GlobalStateManager.MusicPlaybackState.IsPlaying;

        public float Position => Music?.Position ?? 0f;

        public float Length => Music != null ? GameAccess.Length(Music) : 0f;

        public PlayContext CurrentContext
        {
            get
            {
                AudioManager audioManager = Manager;
                if (audioManager == null || !audioManager.IsServerDriven)
                {
                    return PlayContext.MainMenu;
                }
                switch (GlobalStateManager.GameState.Phase)
                {
                    case GamePhase.None:
                    case GamePhase.Warmup:
                        return PlayContext.Warmup;
                    case GamePhase.BlueScore:
                    case GamePhase.RedScore:
                    case GamePhase.Replay:
                        return PlayContext.Goals;
                    case GamePhase.Play:
                        return PlayContext.DuringPlay;
                    default:
                        return PlayContext.Breaks;
                }
            }
        }

        /// <summary>True when "when to play" allows music right now.</summary>
        public bool ContextAllows => Settings.PlayWhen.Allows(CurrentContext);

        private bool DesiredPlaying => !stopped && !userPaused && (ContextAllows || manualOverride || JamActive);

        /// <summary>Why nothing is playing, for the panel, or null if it should be playing.</summary>
        public string SilenceReason
        {
            get
            {
                if (Settings.Source != MusicSource.MyMusic)
                {
                    return null;
                }
                if (Library == null || !Library.HasSongs)
                {
                    return "No songs in the Music folder";
                }
                if (Queue.IsEmpty)
                {
                    return "This playlist has no songs";
                }
                if (stopped)
                {
                    return "Reached the end of the playlist";
                }
                if (userPaused)
                {
                    return "Paused";
                }
                if (!ContextAllows && !manualOverride)
                {
                    return "Muted here by your \"When to play\" setting";
                }
                return null;
            }
        }

        // ---------------------------------------------------------------- Frame loop

        private void Update()
        {
            try
            {
                Tick();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Music player update failed", e);
            }
            if (Time.realtimeSinceStartup >= saveDueAt)
            {
                SaveNow();
            }
        }

        private void Tick()
        {
            AudioManager audioManager = Manager;
            if (audioManager == null || ApplicationManager.IsDedicatedGameServer)
            {
                return;
            }
            bool wantControl = Settings.Source == MusicSource.MyMusic || JamActive;
            if (wantControl != inControl)
            {
                if (wantControl)
                {
                    TakeControl();
                }
                else
                {
                    ReleaseControl();
                }
            }
            if (!inControl)
            {
                return;
            }

            PlayContext context = CurrentContext;
            if (context != lastContext)
            {
                // A manual "play" lasts until the listener moves on to another part of the game.
                manualOverride = false;
                lastContext = context;
                RaiseChanged();
            }

            GamePhase phase = audioManager.IsServerDriven ? GlobalStateManager.GameState.Phase : GamePhase.None;
            if (phase != lastPhase)
            {
                lastPhase = phase;
                if (phase == GamePhase.BlueScore || phase == GamePhase.RedScore)
                {
                    BeginGoal();
                }
                else
                {
                    goalPending = false;
                }
            }
            if (goalPending && Time.realtimeSinceStartup - goalPendingSince >= GoalTimingWaitSeconds)
            {
                ResolveGoal();
            }

            if (songEnded)
            {
                songEnded = false;
                // A Jam member waits for the host to say what's next, instead of starting a song of their own.
                if (!JamFollowing)
                {
                    Advance(true);
                }
            }
            CheckLoad();
            Reconcile();
        }

        /// <summary>Makes the game's playback match what the player wants: playing, paused, or a song started.</summary>
        private void Reconcile()
        {
            MusicPlayback music = Music;
            if (GameAccess.IsLoading(music))
            {
                return;
            }
            bool desired = DesiredPlaying;
            Song song = NowPlaying;
            if (song == null)
            {
                if (desired && !Queue.IsEmpty)
                {
                    PlayQueueCurrentOrNext();
                }
                return;
            }
            if (IsPlaying != desired && GameAccess.IsReady(music))
            {
                GameAccess.Apply(music, song.Id, music.Position, desired, false, ++sequence);
            }
        }

        private void CheckLoad()
        {
            if (!awaitingLoad || GameAccess.IsLoading(Music))
            {
                return;
            }
            awaitingLoad = false;
            if (GameAccess.IsReady(Music))
            {
                loadFailures = 0;
                RaiseChanged();
                return;
            }
            loadFailures++;
            Plugin.Log.Warning("Could not play " + (Queue.Current ?? "a song") + ", skipping it");
            if (loadFailures >= Math.Max(Queue.Count, 1))
            {
                loadFailures = 0;
                Plugin.Log.Error("None of the songs in this playlist could be played");
                Stop();
                return;
            }
            Advance(false);
        }

        // ---------------------------------------------------------------- Taking over from the game

        private void TakeControl()
        {
            inControl = true;
            lastContext = null;
            lastPhase = GamePhase.None;
            stopped = false;
            RebuildQueue();
            Song song = NowPlaying;
            bool keepSong = song != null && !Manager.IsServerDriven && Queue.Select(song.Id);
            if (!keepSong)
            {
                Music.ClearPlayback();
            }
            Plugin.Log.Info("Playing your own music");
            RaiseChanged();
        }

        private void ReleaseControl()
        {
            inControl = false;
            goalPending = false;
            awaitingLoad = false;
            MusicPlayback music = Music;
            if (music != null)
            {
                music.ResetAppliedState();
                if (Manager.IsServerDriven)
                {
                    music.Client_ApplyForcedMusicState(Manager.MusicState.Value);
                }
                else
                {
                    music.SelectNextSong();
                }
            }
            Plugin.Log.Info("Following the server's music");
            RaiseChanged();
        }

        // ---------------------------------------------------------------- Calls from the patches

        public void OnSongEnded()
        {
            songEnded = true;
        }

        public void OnLibraryChanged()
        {
            // Song objects are reused while their files are unchanged (SongLibrary.ReuseLoadedSong),
            // so a different instance below really means the playing song was removed or replaced.
            RebuildQueue();
            Song song = NowPlaying;
            if (song != null && Library.Find(song.Id) != song)
            {
                // The playing song was removed or its files changed.
                if (Library.Find(song.Id) != null)
                {
                    PlaySong(song.Id, Position, IsPlaying);
                }
                else
                {
                    Advance(false);
                }
            }
            RaiseChanged();
        }

        public void OnServerState(MusicState state)
        {
            bool jumped = state.PositionSequence != lastServerState.PositionSequence;
            lastServerState = state;
            if (!jumped || !state.IsPlaying || Library == null)
            {
                return;
            }
            // When the server jumps to a song's drop, its position tells us exactly when the drop is due.
            Song song = Library.Find(state.SongId.ToString());
            if (song?.DropPosition is float drop && drop > state.Position)
            {
                serverSecondsUntilDrop = drop - state.Position;
                serverDropTimingAt = Time.realtimeSinceStartup;
                if (goalPending)
                {
                    ResolveGoal();
                }
            }
        }

        public void BeforeNetworkSpawn()
        {
            resumeSongId = NowPlaying?.Id;
            resumePosition = Position;
        }

        public void AfterNetworkSpawn()
        {
            // Joining a server clears the game's playback. Carry on where the song was instead.
            if (NowPlaying == null && resumeSongId != null && Library.Find(resumeSongId) != null)
            {
                PlaySong(resumeSongId, resumePosition, DesiredPlaying);
            }
            resumeSongId = null;
        }

        // ---------------------------------------------------------------- Goals

        private void BeginGoal()
        {
            if (!Settings.PlayWhen.Goals || !Settings.JumpToDropOnGoals || userPaused || JamActive)
            {
                return;
            }
            goalPending = true;
            goalPendingSince = Time.realtimeSinceStartup;
            if (serverSecondsUntilDrop.HasValue && goalPendingSince - serverDropTimingAt <= GoalTimingMaxAgeSeconds)
            {
                // The server's drop arrived just before the phase change.
                ResolveGoal();
            }
        }

        private void ResolveGoal()
        {
            goalPending = false;
            float now = Time.realtimeSinceStartup;
            float secondsUntilDrop;
            if (serverSecondsUntilDrop.HasValue && now - serverDropTimingAt <= GoalTimingMaxAgeSeconds + GoalTimingWaitSeconds)
            {
                secondsUntilDrop = serverSecondsUntilDrop.Value - (now - serverDropTimingAt);
            }
            else
            {
                // GameState.Tick counts the whole seconds left in the score phase.
                secondsUntilDrop = GlobalStateManager.GameState.Tick + 0.5f + ReplayLeadSeconds;
            }
            serverSecondsUntilDrop = null;

            Song current = NowPlaying;
            string target = null;
            if (current != null && current.Id == Queue.Current && current.DropPosition is float currentDrop && Position < currentDrop)
            {
                target = current.Id;
            }
            else
            {
                target = Queue.FindFromCurrent(id => Library.Find(id)?.DropPosition != null, includeCurrent: false);
                if (target == null && current?.DropPosition != null && current.Id == Queue.Current)
                {
                    target = current.Id; // The only song with a drop: play its drop again.
                }
            }
            if (target == null)
            {
                return; // No song in this playlist has a drop; the music just carries on.
            }
            Queue.JumpTo(target);
            stopped = false;
            PlaySong(target, Library.Find(target).DropPosition.Value - secondsUntilDrop, true);
        }

        // ---------------------------------------------------------------- Playback

        private void PlayQueueCurrentOrNext()
        {
            string id = Queue.Current ?? Queue.Next(false);
            if (id != null)
            {
                PlaySong(id, 0f, DesiredPlaying);
            }
        }

        private void Advance(bool ended)
        {
            string next = Queue.Next(ended);
            if (next == null)
            {
                Stop();
                return;
            }
            PlaySong(next, 0f, DesiredPlaying);
        }

        private void PlaySong(string songId, float position, bool playing)
        {
            if (Library?.Find(songId) == null)
            {
                // Gone from the library since the queue was built: count it like a song that failed to load.
                RebuildQueue();
                loadFailures++;
                if (loadFailures >= Math.Max(Queue.Count, 1))
                {
                    loadFailures = 0;
                    Stop();
                }
                else
                {
                    Advance(false);
                }
                return;
            }
            GameAccess.Apply(Music, songId, position, playing, true, ++sequence);
            awaitingLoad = true;
            RaiseChanged();
        }

        private void Stop()
        {
            // With an empty queue this isn't the end of a playlist: music starts again as soon as songs appear.
            stopped = !Queue.IsEmpty;
            Music.ClearPlayback();
            RaiseChanged();
        }

        // ---------------------------------------------------------------- Jam (src/Share/Game/ShareService.Jam.cs)

        public enum JamAction
        {
            TogglePlay,
            Next,
            Previous,
            Seek,
            PlaySong,
            SetPlaylist,
        }

        /// <summary>
        /// True while the listener is in a Jam: music plays whatever "When to play" says, it plays even with
        /// Server music selected, and goals don't jump to the drop, so everyone stays in step.
        /// </summary>
        public bool JamActive { get; set; }

        /// <summary>True for a Jam member: their player follows the host's and doesn't move on at a song's end by itself.</summary>
        public bool JamFollowing { get; set; }

        /// <summary>
        /// Set by a Jam member: gets the listener's play/pause/skip/seek/song picks first (action, seek position,
        /// playlist, song id) and returns true to stop them here, because they go to the Jam's host instead.
        /// </summary>
        public Func<JamAction, float, string, string, bool> Remote { get; set; }

        private bool Intercept(JamAction action, float position = 0f, string playlist = null, string songId = null)
        {
            try
            {
                return Remote != null && Remote(action, position, playlist, songId);
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Jam control failed", e);
                return true;
            }
        }

        /// <summary>True while the game is opening the song file, when a seek would be lost.</summary>
        public bool IsLoadingSong => Music != null && GameAccess.IsLoading(Music);

        /// <summary>
        /// The Jam's shared queue (the listener's song ids, in queue order), which plays instead of the active
        /// playlist while it's set. Null outside a Jam.
        /// </summary>
        public IReadOnlyList<string> JamSongs { get; private set; }

        public void SetJamSongs(IReadOnlyList<string> ids)
        {
            JamSongs = ids;
            // The Jam's order is the same for everyone, so no local shuffle while it plays.
            Queue.Shuffle = ids == null && Settings.Shuffle;
            if (ids != null)
            {
                Queue.ClearUpNext();
            }
            RebuildQueue();
            RaiseChanged();
        }

        /// <summary>Jam member: plays <paramref name="songId"/> from the active playlist at a position, to follow the host.</summary>
        public void PlayAt(string songId, float position, bool playing)
        {
            if (!inControl || Library?.Find(songId) == null)
            {
                return;
            }
            Queue.Select(songId);
            stopped = false;
            userPaused = !playing;
            manualOverride = false;
            PlaySong(songId, Mathf.Max(0f, position), playing);
        }

        /// <summary>Jam member: pauses or resumes the current song without restarting it.</summary>
        public void FollowPlayState(bool playing)
        {
            if (!inControl)
            {
                return;
            }
            stopped = false;
            userPaused = !playing;
            RaiseChanged();
        }

        // ---------------------------------------------------------------- The queue

        /// <summary>
        /// Raised by AddToQueue, RemoveFromQueue and MoveInQueue during a Jam instead of changing the local queue:
        /// the Jam's shared queue is changed instead (src/Share/Game/ShareService.Jam.cs).
        /// </summary>
        public Action<string> JamAddToQueue { get; set; }

        /// <summary>Queues a song to play next, after songs already queued ("Next in queue").</summary>
        public void AddToQueue(string songId)
        {
            if (Library?.Find(songId) == null)
            {
                return;
            }
            if (JamAddToQueue != null)
            {
                JamAddToQueue(songId);
                return;
            }
            Queue.Enqueue(songId);
            if (inControl && NowPlaying == null)
            {
                stopped = false;
            }
            RaiseChanged();
        }

        /// <summary>Removes a song from "Next in queue" (<paramref name="queued"/>) or from the playlist's upcoming songs.</summary>
        public void RemoveFromQueue(bool queued, int position)
        {
            if (queued ? Queue.RemoveUpNext(position) : Queue.RemoveUpcoming(position))
            {
                RaiseChanged();
            }
        }

        /// <summary>Reorders "Next in queue" (<paramref name="queued"/>) or the playlist's upcoming songs.</summary>
        public void MoveInQueue(bool queued, int from, int to)
        {
            if (queued ? Queue.MoveUpNext(from, to) : Queue.MoveUpcoming(from, to))
            {
                RaiseChanged();
            }
        }

        /// <summary>Plays a song from the queue right away: one of "Next in queue", or one of the playlist's upcoming songs.</summary>
        public void PlayFromQueue(bool queued, int position)
        {
            if (!inControl)
            {
                return;
            }
            string id;
            if (queued)
            {
                if (position < 0 || position >= Queue.UpNext.Count)
                {
                    return;
                }
                // Drop the queued songs before it, like skipping ahead in a queue.
                for (int i = 0; i < position; i++)
                {
                    Queue.RemoveUpNext(0);
                }
                stopped = false;
                Advance(false);
                return;
            }
            List<string> upcoming = Queue.Upcoming;
            if (position < 0 || position >= upcoming.Count)
            {
                return;
            }
            id = upcoming[position];
            Queue.JumpTo(id);
            Resume();
            PlaySong(id, 0f, true);
        }

        // ---------------------------------------------------------------- Listener actions

        public bool CanControl => inControl;

        public void TogglePlayPause()
        {
            if (!inControl || Intercept(JamAction.TogglePlay))
            {
                return;
            }
            if (DesiredPlaying)
            {
                userPaused = true;
                manualOverride = false;
            }
            else
            {
                if (stopped)
                {
                    // The playlist ran out: play starts it again.
                    Queue.Next(false);
                }
                Resume();
            }
            RaiseChanged();
        }

        private void Resume()
        {
            userPaused = false;
            if (!ContextAllows)
            {
                manualOverride = true;
            }
            stopped = false;
        }

        public void Next()
        {
            if (!inControl || Intercept(JamAction.Next))
            {
                return;
            }
            stopped = false;
            Advance(false);
        }

        public void Previous()
        {
            if (!inControl || Intercept(JamAction.Previous))
            {
                return;
            }
            Song song = NowPlaying;
            if (song != null && Position > RestartThresholdSeconds)
            {
                Seek(0f);
                return;
            }
            stopped = false;
            string id = Queue.Previous();
            if (id != null)
            {
                PlaySong(id, 0f, DesiredPlaying);
            }
        }

        public void Seek(float position)
        {
            Song song = NowPlaying;
            if (!inControl || song == null || GameAccess.IsLoading(Music) || Intercept(JamAction.Seek, position))
            {
                return;
            }
            PlaySong(song.Id, Mathf.Clamp(position, 0f, Math.Max(Length - 0.5f, 0f)), DesiredPlaying);
        }

        /// <summary>Plays a song picked from a playlist, making that playlist the active one.</summary>
        public void PlayFromPlaylist(string playlistName, string songId)
        {
            if (!inControl || Intercept(JamAction.PlaySong, 0f, playlistName, songId))
            {
                return;
            }
            if (!string.Equals(Settings.ActivePlaylist, playlistName, StringComparison.OrdinalIgnoreCase))
            {
                Settings.ActivePlaylist = playlistName;
                RebuildQueue();
                SaveSoon();
            }
            if (!Queue.Select(songId))
            {
                return;
            }
            Resume();
            PlaySong(songId, 0f, true);
        }

        public void SetActivePlaylist(string playlistName)
        {
            if (Intercept(JamAction.SetPlaylist, 0f, playlistName))
            {
                return;
            }
            Settings.ActivePlaylist = playlistName;
            RebuildQueue();
            SaveSoon();
            if (inControl)
            {
                stopped = false;
                if (NowPlaying == null || Queue.Current != NowPlaying.Id)
                {
                    Advance(false);
                }
            }
            RaiseChanged();
        }

        /// <summary>Renames a playlist, keeping it the active one if it was.</summary>
        public bool RenamePlaylist(Playlist playlist, string name)
        {
            bool wasActive = playlist != null && string.Equals(Settings.ActivePlaylist, playlist.Name, StringComparison.OrdinalIgnoreCase);
            string previous = Settings.ActivePlaylist;
            if (wasActive)
            {
                // Set first: the rename's Changed event rebuilds the queue from the active playlist.
                Settings.ActivePlaylist = PlaylistStore.CleanName(name);
            }
            if (Playlists.Rename(playlist, name))
            {
                return true;
            }
            Settings.ActivePlaylist = previous;
            return false;
        }

        public void SetShuffle(bool shuffle)
        {
            Settings.Shuffle = shuffle;
            Queue.Shuffle = shuffle && JamSongs == null;
            SaveSoon();
            RaiseChanged();
        }

        public void CycleLoop()
        {
            Settings.Loop = Settings.Loop == LoopMode.All ? LoopMode.One : Settings.Loop == LoopMode.One ? LoopMode.Off : LoopMode.All;
            Queue.Loop = Settings.Loop;
            SaveSoon();
            RaiseChanged();
        }

        public void SetSource(MusicSource source)
        {
            if (Settings.Source == source)
            {
                return;
            }
            Settings.Source = source;
            SaveSoon();
            // Tick hands over on the next frame, in one place.
            RaiseChanged();
        }

        public void SetContext(PlayContext context, bool allowed)
        {
            Settings.PlayWhen.Set(context, allowed);
            SaveSoon();
            RaiseChanged();
        }

        public void ApplyPreset(ContextPreset preset)
        {
            Settings.PlayWhen.Apply(preset);
            SaveSoon();
            RaiseChanged();
        }

        public void SetJumpToDrop(bool value)
        {
            Settings.JumpToDropOnGoals = value;
            SaveSoon();
            RaiseChanged();
        }

        /// <summary>The arena's music speakers, as the game last gave them (see the AttachSpeakers patch).</summary>
        public IReadOnlyList<AudioSource> ArenaSpeakers { get; set; }

        public void SetDryAudio(bool dry)
        {
            Settings.DryAudio = dry;
            SaveSoon();
            ApplySpeakers();
            RaiseChanged();
        }

        /// <summary>Re-attaches the arena speakers, so the patch applies the current "dry" setting.</summary>
        private void ApplySpeakers()
        {
            MusicPlayback music = Music;
            if (music == null)
            {
                return;
            }
            IReadOnlyList<AudioSource> speakers = ArenaSpeakers;
            if (speakers == null)
            {
                // The mod started after the arena loaded, so the game never handed the speakers over.
                Level level = FindAnyObjectByType<Level>();
                speakers = level != null ? level.MusicSpeakers : null;
            }
            music.AttachSpeakers(speakers ?? Array.Empty<AudioSource>());
        }

        public void SetMiniPlayerMode(MiniPlayerMode mode)
        {
            Settings.MiniPlayer.Mode = mode;
            SaveSoon();
            RaiseChanged();
        }

        public void ResetMiniPlayerPosition()
        {
            Settings.MiniPlayer.X = MiniPlayerSettings.DefaultX;
            Settings.MiniPlayer.Y = MiniPlayerSettings.DefaultY;
            SaveSoon();
            RaiseChanged();
        }

        public void SaveSoon()
        {
            saveDueAt = Math.Min(saveDueAt, Time.realtimeSinceStartup + SaveDelaySeconds);
        }

        // ---------------------------------------------------------------- Playlists and the library

        /// <summary>Every playable song in the library, sorted by artist and name.</summary>
        public List<Song> LibrarySongs()
        {
            List<Song> songs = new List<Song>(Library?.Songs ?? (IReadOnlyList<Song>)Array.Empty<Song>());
            songs.Sort((a, b) => string.Compare(DisplayName(a), DisplayName(b), StringComparison.OrdinalIgnoreCase));
            return songs;
        }

        public Song FindSong(string songId) => Library?.Find(songId);

        public static string DisplayName(Song song)
        {
            return string.IsNullOrEmpty(song.Artist) ? song.Name : song.Artist + " - " + song.Name;
        }

        /// <summary>The song ids of a playlist, the built-in one included, in playlist order.</summary>
        public List<string> SongIdsOf(string playlistName)
        {
            if (PlaylistStore.IsBuiltIn(playlistName))
            {
                return LibrarySongs().ConvertAll(song => song.Id);
            }
            return new List<string>(Playlists.Find(playlistName)?.Songs ?? new List<string>());
        }

        private void RebuildQueue()
        {
            if (!PlaylistStore.IsBuiltIn(Settings.ActivePlaylist) && Playlists.Find(Settings.ActivePlaylist) == null)
            {
                Settings.ActivePlaylist = PlayerSettings.BuiltInPlaylistName;
            }
            List<string> ids = JamSongs != null ? new List<string>(JamSongs) : SongIdsOf(Settings.ActivePlaylist);
            ids.RemoveAll(id => Library?.Find(id) == null);
            Queue.SetSongs(ids);
        }

        private void OnPlaylistsChanged()
        {
            RebuildQueue();
            SaveSoon();
            RaiseChanged();
        }

        private void SaveNow()
        {
            saveDueAt = float.PositiveInfinity;
            if (folder == null || Settings == null)
            {
                return;
            }
            try
            {
                Settings.Save(SettingsPath(folder));
                Playlists.Save(PlaylistsPath(folder));
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Could not save the music player settings", e);
            }
        }

        private void OnApplicationQuit()
        {
            SaveNow();
        }

        private void RaiseChanged()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Music player panel failed to refresh", e);
            }
        }
    }
}
