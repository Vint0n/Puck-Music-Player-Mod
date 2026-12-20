using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PuckMusicPlayer.Import;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The in-game music player panel. It is a game UIView, so the game shows the mouse, blocks game input
    /// while it is open, and closes it on Escape, like its own windows. The element tree is built in code.
    /// </summary>
    internal partial class PlayerPanel : UIView
    {
        private enum Tab
        {
            Playlists,
            WhenToPlay,
            Hotkeys,
            Import,
        }

        // ---------------------------------------------------------------- Importer hooks
        // Implemented in PlayerPanel.Import.cs, which the importer owns. Partial methods, so the panel
        // builds without that file (the Import tab is then empty and the folder button does nothing).

        /// <summary>Fills the IMPORT tab.</summary>
        partial void RenderImportTab(VisualElement container);

        /// <summary>Adds the importer's rows (such as online lookup) to the SETTINGS tab.</summary>
        partial void RenderImportSettings(VisualElement container);

        /// <summary>Opens Puck/MusicPlayer/Import in the file browser.</summary>
        partial void OpenImportFolder();

        /// <summary>For the mini player and other buttons outside the panel.</summary>
        public void OpenImportFolderFromButton()
        {
            OpenImportFolder();
        }

        private static readonly (PlayContext Context, string Name, string Description)[] ContextRows =
        {
            (PlayContext.MainMenu, "Main menu", "In the menus, before you join a server"),
            (PlayContext.Warmup, "Warmup", "Warmup and practice"),
            (PlayContext.Goals, "Goals", "After a goal and during its replay"),
            (PlayContext.Breaks, "Breaks", "Before the game, face-offs, intermission and game over"),
            (PlayContext.DuringPlay, "During play", "While the puck is live"),
        };

        private static readonly (ContextPreset Preset, string Name)[] PresetButtons =
        {
            (ContextPreset.Always, "ALWAYS"),
            (ContextPreset.Vanilla, "LIKE VANILLA"),
            (ContextPreset.GoalsOnly, "GOALS ONLY"),
            (ContextPreset.WarmupOnly, "WARMUP ONLY"),
            (ContextPreset.MainMenuOnly, "MAIN MENU ONLY"),
        };

        private MusicController controller;
        private bool isOpen;
        private Tab tab = Tab.Playlists;

        /// <summary>The playlist shown on the right of the Playlists tab.</summary>
        private string viewedPlaylist;

        /// <summary>When true, the right column lists the whole library to add songs from.</summary>
        private bool addingSongs;

        private string playlistMessage;
        private bool playlistMessageIsError;

        /// <summary>The song whose drop editor is open under its row, or null.</summary>
        private string editingDropSongId;
        private TextField dropField;
        private string dropMessage;
        private bool dropMessageIsError;

        /// <summary>The song whose drop is being detected on a background thread, or null. Main thread only.</summary>
        private string detectingDropSongId;

        /// <summary>A finished detection's message, handed from the worker thread to Update().</summary>
        private DropResult finishedDetection;

        private Func<HotkeySettings, string> rebindGetter;
        private Action<HotkeySettings, string> rebindSetter;
        private int rebindEndedFrame = -1;

        private VisualElement window;
        private VisualElement cover;
        private Label titleLabel;
        private Label artistLabel;
        private Label statusLabel;
        private VisualElement progressTrack;
        private VisualElement progressFill;
        private Label timeLabel;
        private VisualElement sourceRow;
        private VisualElement transportRow;
        private VisualElement tabRow;
        private VisualElement content;
        private TextField nameField;

        public bool IsOpen => isOpen;

        /// <summary>True while a hotkey is being rebound, and on the frame it was, so the new key doesn't also fire.</summary>
        public bool IsRebinding => rebindSetter != null || rebindEndedFrame == Time.frameCount;

        protected override bool ShouldBeVisible => isOpen;

        public override bool BlocksGameInput => IsVisible;

        public static PlayerPanel Create(GameObject host, MusicController controller)
        {
            PlayerPanel panel = host.AddComponent<PlayerPanel>();
            panel.controller = controller;
            panel.InputCapture = UIInputCapture.WhileVisible;
            controller.Changed += panel.OnControllerChanged;
            UIManager.RegisterView(panel);
            return panel;
        }

        public override void OnDestroy()
        {
            if (controller != null)
            {
                controller.Changed -= OnControllerChanged;
            }
            UIManager.UnregisterView(this);
            base.OnDestroy();
        }

        public void Toggle()
        {
            isOpen = !isOpen;
            if (isOpen)
            {
                MarkDirty();
            }
            else
            {
                EndRebind();
            }
        }

        public void Close()
        {
            isOpen = false;
            EndRebind();
        }

        /// <summary>True when the listener is typing in a text field anywhere in the game's UI (chat included).</summary>
        public bool IsTypingInTextField()
        {
            Focusable focused = View?.panel?.focusController?.focusedElement;
            for (VisualElement element = focused as VisualElement; element != null; element = element.parent)
            {
                if (element is TextField || element is TextElement && element.focusable && element.parent is TextField)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsWithin(VisualElement element, VisualElement ancestor)
        {
            for (; element != null; element = element.parent)
            {
                if (element == ancestor)
                {
                    return true;
                }
            }
            return false;
        }

        protected override bool HandleCancel()
        {
            if (IsRebinding)
            {
                EndRebind();
                return true;
            }
            if (isOpen)
            {
                Close();
                return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- Building

        protected override VisualElement ResolveView(VisualElement root)
        {
            // The game calls this again after a UI reload, so drop any earlier copy first.
            View?.RemoveFromHierarchy();

            VisualElement overlay = new VisualElement { name = "PuckMusicPlayerView" };
            overlay.style.position = Position.Absolute;
            overlay.style.left = 0;
            overlay.style.right = 0;
            overlay.style.top = 0;
            overlay.style.bottom = 0;
            overlay.style.alignItems = Align.Center;
            overlay.style.justifyContent = Justify.Center;
            overlay.pickingMode = PickingMode.Ignore;

            window = Ui.Column();
            window.style.width = 820;
            window.style.height = 600;
            window.style.backgroundColor = Ui.WindowColor;
            Ui.SetRadius(window.style, 10f);
            Ui.SetBorder(window.style, 1f, new Color(1f, 1f, 1f, 0.12f));
            Ui.SetPadding(window.style, 16f);
            overlay.Add(window);

            VisualElement header = Ui.Row();
            header.Add(Ui.Label("MUSIC PLAYER", 20, bold: true));
            header.Add(Ui.Spacer());
            sourceRow = Ui.Row();
            header.Add(sourceRow);
            header.Add(Ui.Button("CLOSE", Close));
            window.Add(header);

            VisualElement nowPlaying = Ui.Row();
            nowPlaying.style.marginTop = 14;
            cover = new VisualElement();
            cover.style.width = 72;
            cover.style.height = 72;
            cover.style.flexShrink = 0;
            cover.style.backgroundColor = Ui.SurfaceColor;
            cover.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Cover);
            Ui.SetRadius(cover.style, 6f);
            nowPlaying.Add(cover);
            VisualElement details = Ui.Column();
            details.style.flexGrow = 1;
            details.style.flexShrink = 1;
            details.style.marginLeft = 12;
            details.style.overflow = Overflow.Hidden;
            titleLabel = Ui.Label(string.Empty, 17, bold: true);
            artistLabel = Ui.Label(string.Empty, 13, muted: true);
            statusLabel = Ui.Label(string.Empty, 12, muted: true);
            details.Add(titleLabel);
            details.Add(artistLabel);
            details.Add(statusLabel);
            VisualElement progressRow = Ui.Row();
            progressRow.style.marginTop = 6;
            progressTrack = new VisualElement();
            progressTrack.style.flexGrow = 1;
            progressTrack.style.height = 8;
            progressTrack.style.backgroundColor = Ui.TrackColor;
            Ui.SetRadius(progressTrack.style, 4f);
            progressTrack.RegisterCallback<PointerDownEvent>(OnProgressPointerDown);
            progressFill = new VisualElement();
            progressFill.style.height = Length.Percent(100);
            progressFill.style.width = Length.Percent(0);
            progressFill.style.backgroundColor = Ui.AccentColor;
            Ui.SetRadius(progressFill.style, 4f);
            progressFill.pickingMode = PickingMode.Ignore;
            progressTrack.Add(progressFill);
            progressRow.Add(progressTrack);
            timeLabel = Ui.Label("0:00 / 0:00", 12, muted: true);
            timeLabel.style.marginLeft = 10;
            timeLabel.style.width = 90;
            timeLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            progressRow.Add(timeLabel);
            details.Add(progressRow);
            nowPlaying.Add(details);
            window.Add(nowPlaying);

            transportRow = Ui.Row();
            transportRow.style.marginTop = 12;
            window.Add(transportRow);

            tabRow = Ui.Row();
            tabRow.style.marginTop = 16;
            tabRow.style.marginBottom = 10;
            window.Add(tabRow);

            content = new VisualElement();
            content.style.flexGrow = 1;
            content.style.flexShrink = 1;
            window.Add(content);

            nameField = Ui.TextField("Playlist name");

            root.Add(overlay);
            return overlay;
        }

        protected override void Render()
        {
            if (controller == null || window == null)
            {
                return;
            }
            RenderSource();
            RenderTransport();
            RenderTabs();
            // Rebuilding the lists would reset their scroll and the name box's focus, so carry them over.
            Dictionary<string, Vector2> scroll = new Dictionary<string, Vector2>();
            content.Query<ScrollView>().ForEach(view => scroll[view.name] = view.scrollOffset);
            bool nameFocused = IsWithin(View?.panel?.focusController?.focusedElement as VisualElement, nameField);
            content.Clear();
            switch (tab)
            {
                case Tab.Playlists:
                    RenderPlaylists();
                    break;
                case Tab.WhenToPlay:
                    RenderWhenToPlay();
                    break;
                case Tab.Hotkeys:
                    RenderHotkeys();
                    break;
                case Tab.Import:
                    RenderImportTab(content);
                    break;
            }
            content.Query<ScrollView>().ForEach(view =>
            {
                if (scroll.TryGetValue(view.name, out Vector2 offset))
                {
                    // Restore after layout, once the content has a size to scroll in.
                    view.schedule.Execute(() => view.scrollOffset = offset);
                }
            });
            if (nameFocused && nameField.panel != null)
            {
                nameField.schedule.Execute(() => nameField.Focus());
            }
            RenderNowPlaying();
        }

        private void RenderSource()
        {
            sourceRow.Clear();
            MusicSource source = controller.Settings.Source;
            sourceRow.Add(Ui.Button("MY MUSIC", () => controller.SetSource(MusicSource.MyMusic), source == MusicSource.MyMusic));
            sourceRow.Add(Ui.Button("SERVER MUSIC", () => controller.SetSource(MusicSource.Server), source == MusicSource.Server));
            sourceRow.style.marginRight = 12;
        }

        private void RenderTransport()
        {
            transportRow.Clear();
            transportRow.SetEnabled(controller.CanControl);
            transportRow.Add(Ui.Button("PREV", controller.Previous));
            transportRow.Add(Ui.Button(controller.SilenceReason == null ? "PAUSE" : "PLAY", controller.TogglePlayPause, selected: true));
            transportRow.Add(Ui.Button("NEXT", controller.Next));
            transportRow.Add(Ui.Spacer());
            bool shuffle = controller.Settings.Shuffle;
            transportRow.Add(Ui.Button(shuffle ? "SHUFFLE: ON" : "SHUFFLE: OFF", () => controller.SetShuffle(!shuffle), shuffle));
            LoopMode loop = controller.Settings.Loop;
            string loopText = loop == LoopMode.All ? "LOOP: PLAYLIST" : loop == LoopMode.One ? "LOOP: SONG" : "LOOP: OFF";
            transportRow.Add(Ui.Button(loopText, controller.CycleLoop, loop != LoopMode.Off));
        }

        private void RenderTabs()
        {
            tabRow.Clear();
            tabRow.Add(Ui.Button("PLAYLISTS", () => SetTab(Tab.Playlists), tab == Tab.Playlists));
            tabRow.Add(Ui.Button("SETTINGS", () => SetTab(Tab.WhenToPlay), tab == Tab.WhenToPlay));
            tabRow.Add(Ui.Button("HOTKEYS", () => SetTab(Tab.Hotkeys), tab == Tab.Hotkeys));
            tabRow.Add(Ui.Button("IMPORT", () => SetTab(Tab.Import), tab == Tab.Import));
        }

        private void SetTab(Tab value)
        {
            tab = value;
            EndRebind();
            MarkDirty();
        }

        // ---------------------------------------------------------------- Playlists tab

        private void RenderPlaylists()
        {
            if (viewedPlaylist == null || (!PlaylistStore.IsBuiltIn(viewedPlaylist) && controller.Playlists.Find(viewedPlaylist) == null))
            {
                viewedPlaylist = controller.Settings.ActivePlaylist;
                addingSongs = false;
            }

            VisualElement columns = Ui.Row();
            columns.style.alignItems = Align.Stretch;
            columns.style.flexGrow = 1;
            content.Add(columns);

            VisualElement left = Ui.Column();
            left.style.width = 260;
            left.style.flexShrink = 0;
            left.style.marginRight = 12;
            columns.Add(left);

            ScrollView list = Ui.ScrollView();
            list.name = "PlaylistList";
            left.Add(list);
            list.Add(PlaylistRow(PlayerSettings.BuiltInPlaylistName, controller.LibrarySongs().Count));
            foreach (Playlist playlist in controller.Playlists.Playlists)
            {
                list.Add(PlaylistRow(playlist.Name, playlist.Songs.Count));
            }

            VisualElement nameRow = Ui.Row();
            nameRow.style.marginTop = 8;
            nameRow.Add(nameField);
            left.Add(nameRow);
            VisualElement buttons = Ui.Row();
            buttons.style.marginTop = 6;
            buttons.Add(Ui.Button("NEW", CreatePlaylist));
            bool canEdit = !PlaylistStore.IsBuiltIn(viewedPlaylist);
            Button rename = Ui.Button("RENAME", RenamePlaylist);
            rename.SetEnabled(canEdit);
            buttons.Add(rename);
            Button delete = Ui.Button("DELETE", DeletePlaylist);
            delete.SetEnabled(canEdit);
            buttons.Add(delete);
            left.Add(buttons);
            if (!string.IsNullOrEmpty(playlistMessage))
            {
                Label message = Ui.Label(playlistMessage, 12);
                message.style.color = playlistMessageIsError ? Ui.ErrorTextColor : Ui.MutedTextColor;
                message.style.whiteSpace = WhiteSpace.Normal;
                message.style.marginTop = 6;
                left.Add(message);
            }

            VisualElement right = Ui.Column();
            right.style.flexGrow = 1;
            right.style.flexShrink = 1;
            columns.Add(right);
            RenderPlaylistSongs(right);
        }

        private VisualElement PlaylistRow(string name, int songCount)
        {
            bool isViewed = string.Equals(name, viewedPlaylist, StringComparison.OrdinalIgnoreCase);
            bool isActive = string.Equals(name, controller.Settings.ActivePlaylist, StringComparison.OrdinalIgnoreCase);
            VisualElement row = Ui.Row();
            row.style.paddingLeft = 8;
            row.style.paddingRight = 8;
            row.style.paddingTop = 6;
            row.style.paddingBottom = 6;
            row.style.marginBottom = 2;
            Ui.SetRadius(row.style, 4f);
            row.style.backgroundColor = isViewed ? new Color(1f, 1f, 1f, 0.12f) : Color.clear;
            Label label = Ui.Label(name, 14, bold: isActive);
            label.style.flexShrink = 1;
            row.Add(label);
            row.Add(Ui.Spacer());
            row.Add(Ui.Label(isActive ? "PLAYING  " + songCount : songCount.ToString(), 11, muted: true));
            row.RegisterCallback<PointerDownEvent>(_ =>
            {
                viewedPlaylist = name;
                addingSongs = false;
                playlistMessage = null;
                if (!PlaylistStore.IsBuiltIn(name))
                {
                    nameField.value = name;
                }
                MarkDirty();
            });
            return row;
        }

        private void RenderPlaylistSongs(VisualElement right)
        {
            bool builtIn = PlaylistStore.IsBuiltIn(viewedPlaylist);
            Playlist playlist = builtIn ? null : controller.Playlists.Find(viewedPlaylist);
            bool isActive = string.Equals(viewedPlaylist, controller.Settings.ActivePlaylist, StringComparison.OrdinalIgnoreCase);

            VisualElement header = Ui.Row();
            header.style.marginBottom = 8;
            Label title = Ui.Label(addingSongs ? "Add songs to " + viewedPlaylist : viewedPlaylist, 15, bold: true);
            title.style.flexShrink = 1;
            header.Add(title);
            header.Add(Ui.Spacer());
            if (!isActive && !addingSongs)
            {
                Button playThis = Ui.Button("PLAY THIS PLAYLIST", () => controller.SetActivePlaylist(viewedPlaylist));
                playThis.SetEnabled(controller.CanControl);
                header.Add(playThis);
            }
            if (playlist != null)
            {
                header.Add(Ui.Button(addingSongs ? "DONE" : "ADD SONGS", () =>
                {
                    addingSongs = !addingSongs;
                    MarkDirty();
                }, addingSongs));
            }
            right.Add(header);

            ScrollView songs = Ui.ScrollView();
            // One scroll position per list, so switching playlists starts at the top.
            songs.name = (addingSongs ? "Add:" : "Songs:") + viewedPlaylist;
            right.Add(songs);

            if (addingSongs && playlist != null)
            {
                List<Song> library = controller.LibrarySongs();
                if (library.Count == 0)
                {
                    songs.Add(EmptyNote("No songs in the Music folder yet."));
                }
                foreach (Song song in library)
                {
                    bool added = playlist.Songs.Contains(song.Id);
                    VisualElement row = SongRow(MusicController.DisplayName(song), song.Id, false);
                    row.Add(Ui.Button(added ? "ADDED" : "ADD", () =>
                    {
                        if (added)
                        {
                            controller.Playlists.RemoveSong(playlist, song.Id);
                        }
                        else
                        {
                            controller.Playlists.AddSong(playlist, song.Id);
                        }
                    }, added, 11));
                    songs.Add(row);
                }
                return;
            }

            List<string> ids = controller.SongIdsOf(viewedPlaylist);
            if (ids.Count == 0)
            {
                songs.Add(EmptyNote(builtIn
                    ? "No songs in the Music folder yet. Drop mp3 files in the import folder to add some."
                    : "This playlist is empty. Press ADD SONGS to fill it."));
            }
            string nowPlayingId = controller.NowPlaying?.Id;
            for (int i = 0; i < ids.Count; i++)
            {
                string id = ids[i];
                Song song = controller.FindSong(id);
                bool playing = isActive && id == nowPlayingId;
                VisualElement row = SongRow(song != null ? MusicController.DisplayName(song) : id + " (missing)", id, playing);
                if (song != null)
                {
                    Button play = Ui.Button("PLAY", () => controller.PlayFromPlaylist(viewedPlaylist, id), size: 11);
                    play.SetEnabled(controller.CanControl);
                    row.Add(play);
                    row.Add(DropButton(song));
                }
                if (playlist != null)
                {
                    Button up = Ui.Button("UP", () => controller.Playlists.MoveSong(playlist, id, -1), size: 11);
                    up.SetEnabled(i > 0);
                    row.Add(up);
                    Button down = Ui.Button("DOWN", () => controller.Playlists.MoveSong(playlist, id, 1), size: 11);
                    down.SetEnabled(i < ids.Count - 1);
                    row.Add(down);
                    row.Add(Ui.Button("REMOVE", () => controller.Playlists.RemoveSong(playlist, id), size: 11));
                }
                songs.Add(row);
                if (song != null && string.Equals(editingDropSongId, id, StringComparison.Ordinal))
                {
                    songs.Add(DropEditor(song));
                }
            }
        }

        // ---------------------------------------------------------------- Drop editing

        private readonly struct DropResult
        {
            public DropResult(string songId, string message, bool isError)
            {
                SongId = songId;
                Message = message;
                IsError = isError;
            }

            public string SongId { get; }

            public string Message { get; }

            public bool IsError { get; }
        }

        /// <summary>Shows the song's drop; opens or closes its editor.</summary>
        private Button DropButton(Song song)
        {
            bool editing = string.Equals(editingDropSongId, song.Id, StringComparison.Ordinal);
            string text = song.DropPosition.HasValue ? "DROP " + SongFolder.FormatDrop(song.DropPosition.Value) : "NO DROP";
            return Ui.Button(text, () =>
            {
                editingDropSongId = editing ? null : song.Id;
                dropMessage = null;
                MarkDirty();
            }, editing, 11);
        }

        /// <summary>
        /// The row under a song for setting its drop: type a time, take the playing position,
        /// detect it again, or clear it. Saving rewrites the song's json under a new name so
        /// Puck's watcher reloads it, and the panel refreshes through the library change.
        /// </summary>
        private VisualElement DropEditor(Song song)
        {
            VisualElement editor = Ui.Column();
            editor.style.marginLeft = 16;
            editor.style.marginBottom = 6;
            Ui.SetPadding(editor.style, 8f);
            Ui.SetRadius(editor.style, 4f);
            editor.style.backgroundColor = Ui.SurfaceColor;

            Label help = Ui.Label("Goal music starts here, timed to hit as the replay begins. Type m:ss (like 1:02.5) or seconds.", 11, muted: true);
            help.style.whiteSpace = WhiteSpace.Normal;
            help.style.marginBottom = 6;
            editor.Add(help);

            VisualElement row = Ui.Row();
            dropField = Ui.TextField("m:ss");
            dropField.maxLength = 12;
            dropField.value = song.DropPosition.HasValue ? SongFolder.FormatDrop(song.DropPosition.Value) : string.Empty;
            dropField.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    SaveTypedDrop(song);
                }
            });
            row.Add(dropField);
            row.Add(Ui.Button("SAVE", () => SaveTypedDrop(song), selected: true, size: 11));

            bool isPlaying = controller.NowPlaying != null && controller.NowPlaying.Id == song.Id;
            Button now = Ui.Button("USE CURRENT TIME", () => SaveDrop(song, controller.Position), size: 11);
            now.SetEnabled(isPlaying);
            now.tooltip = "Set the drop to where this song is playing now";
            row.Add(now);

            bool detecting = detectingDropSongId != null;
            Button auto = Ui.Button(string.Equals(detectingDropSongId, song.Id, StringComparison.Ordinal) ? "DETECTING..." : "AUTO-DETECT", () => DetectDrop(song), size: 11);
            auto.SetEnabled(!detecting);
            row.Add(auto);

            Button clear = Ui.Button("CLEAR", () => SaveDrop(song, null), size: 11);
            clear.SetEnabled(song.DropPosition.HasValue);
            clear.tooltip = "Without a drop, the song isn't used for goal music";
            row.Add(clear);
            editor.Add(row);

            if (dropMessage != null)
            {
                Label message = Ui.Label(dropMessage, 11, muted: !dropMessageIsError);
                if (dropMessageIsError)
                {
                    message.style.color = Ui.ErrorTextColor;
                }
                message.style.whiteSpace = WhiteSpace.Normal;
                message.style.marginTop = 6;
                editor.Add(message);
            }
            return editor;
        }

        private void SaveTypedDrop(Song song)
        {
            string text = dropField?.value?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                ShowDropMessage("Type a time like 1:02.5, or press CLEAR to remove the drop.", true);
                return;
            }
            if (!TimeUtils.TryParseDuration(text, out float seconds) || seconds < 0f)
            {
                ShowDropMessage("\"" + text + "\" isn't a time. Use m:ss (like 1:02.5) or seconds (like 62.5).", true);
                return;
            }
            SaveDrop(song, seconds);
        }

        private void SaveDrop(Song song, float? seconds)
        {
            float length = song.Duration > 0f ? song.Duration : controller.NowPlaying == song ? controller.Length : 0f;
            if (seconds.HasValue && length > 0f && seconds.Value >= length)
            {
                ShowDropMessage("That's past the end of the song (" + Ui.FormatTime(length) + ").", true);
                return;
            }
            try
            {
                SongFolder.SetDrop(SongFolderOf(song), seconds);
                ShowDropMessage(seconds.HasValue ? "Drop saved at " + SongFolder.FormatDrop(seconds.Value) + "." : "Drop cleared.", false);
            }
            catch (Exception e)
            {
                ShowDropMessage("Couldn't save the drop: " + e.Message, true);
            }
        }

        /// <summary>Runs drop detection on a worker thread; it takes a few seconds per song.</summary>
        private void DetectDrop(Song song)
        {
            if (detectingDropSongId != null)
            {
                return;
            }
            string songId = song.Id;
            string folder = SongFolderOf(song);
            detectingDropSongId = songId;
            ShowDropMessage("Listening for the biggest drop. This takes a few seconds.", false);
            Task.Run(() =>
            {
                DropResult result;
                try
                {
                    double? drop = ImportService.RedetectDrop(folder);
                    result = drop.HasValue
                        ? new DropResult(songId, "Found the drop at " + SongFolder.FormatDrop(drop.Value) + " and saved it.", false)
                        : new DropResult(songId, "No clear drop found, so the current one was kept.", false);
                }
                catch (Exception e)
                {
                    result = new DropResult(songId, "Couldn't detect the drop: " + e.Message, true);
                }
                finishedDetection = result;
                Volatile.Write(ref detectionFinished, 1);
            });
        }

        private int detectionFinished;

        /// <summary>Picks up a finished detection on the main thread.</summary>
        private void PollDropDetection()
        {
            if (Interlocked.Exchange(ref detectionFinished, 0) == 0)
            {
                return;
            }
            DropResult result = finishedDetection;
            detectingDropSongId = null;
            if (string.Equals(editingDropSongId, result.SongId, StringComparison.Ordinal))
            {
                dropMessage = result.Message;
                dropMessageIsError = result.IsError;
            }
            MarkDirty();
        }

        private void ShowDropMessage(string message, bool isError)
        {
            dropMessage = message;
            dropMessageIsError = isError;
            MarkDirty();
        }

        private static string SongFolderOf(Song song)
        {
            return Path.GetDirectoryName(song.AudioFilePath);
        }

        private static VisualElement SongRow(string text, string songId, bool playing)
        {
            VisualElement row = Ui.Row();
            row.style.paddingLeft = 8;
            row.style.paddingTop = 4;
            row.style.paddingBottom = 4;
            row.style.marginBottom = 2;
            Ui.SetRadius(row.style, 4f);
            row.style.backgroundColor = playing ? new Color(0.25f, 0.55f, 1f, 0.25f) : Color.clear;
            Label label = Ui.Label(text, 13, bold: playing);
            label.style.flexGrow = 1;
            label.style.flexShrink = 1;
            row.Add(label);
            return row;
        }

        private static Label EmptyNote(string text)
        {
            Label note = Ui.Label(text, 13, muted: true);
            note.style.whiteSpace = WhiteSpace.Normal;
            Ui.SetPadding(note.style, 8f);
            return note;
        }

        private void CreatePlaylist()
        {
            string error = controller.Playlists.ValidateName(nameField.value);
            if (error != null)
            {
                ShowPlaylistMessage(error, true);
                return;
            }
            Playlist playlist = controller.Playlists.Create(nameField.value);
            viewedPlaylist = playlist.Name;
            addingSongs = true;
            ShowPlaylistMessage("Created " + playlist.Name + ". Add some songs.", false);
        }

        private void RenamePlaylist()
        {
            Playlist playlist = controller.Playlists.Find(viewedPlaylist);
            string error = playlist == null ? "Pick one of your playlists first" : controller.Playlists.ValidateName(nameField.value, playlist);
            if (error != null)
            {
                ShowPlaylistMessage(error, true);
                return;
            }
            controller.RenamePlaylist(playlist, nameField.value);
            viewedPlaylist = playlist.Name;
            ShowPlaylistMessage("Renamed to " + playlist.Name, false);
        }

        private void DeletePlaylist()
        {
            Playlist playlist = controller.Playlists.Find(viewedPlaylist);
            if (playlist == null)
            {
                return;
            }
            controller.Playlists.Delete(playlist);
            viewedPlaylist = PlayerSettings.BuiltInPlaylistName;
            addingSongs = false;
            nameField.value = string.Empty;
            ShowPlaylistMessage("Deleted " + playlist.Name, false);
        }

        private void ShowPlaylistMessage(string message, bool isError)
        {
            playlistMessage = message;
            playlistMessageIsError = isError;
            MarkDirty();
        }

        // ---------------------------------------------------------------- When to play tab

        private void RenderWhenToPlay()
        {
            PlayContexts playWhen = controller.Settings.PlayWhen;
            ContextPreset? preset = playWhen.MatchingPreset();

            ScrollView scroll = Ui.ScrollView();
            content.Add(scroll);

            if (controller.Settings.Source != MusicSource.MyMusic)
            {
                scroll.Add(EmptyNote("These settings apply to My music. With Server music, the server decides when music plays."));
            }

            scroll.Add(SectionTitle("When to play"));
            VisualElement presets = Ui.Row();
            presets.style.flexWrap = Wrap.Wrap;
            presets.style.marginBottom = 10;
            foreach ((ContextPreset value, string name) in PresetButtons)
            {
                Button button = Ui.Button(name, () => controller.ApplyPreset(value), preset == value, 12);
                button.style.marginBottom = 6;
                presets.Add(button);
            }
            scroll.Add(presets);

            PlayContext current = controller.CurrentContext;
            foreach ((PlayContext context, string name, string description) in ContextRows)
            {
                bool allowed = playWhen.Allows(context);
                scroll.Add(ToggleRow(name + (context == current ? "   (you are here)" : string.Empty), description, allowed,
                    () => controller.SetContext(context, !allowed)));
            }

            PlayerSettings settings = controller.Settings;

            scroll.Add(SectionTitle("On a goal"));
            bool jump = settings.JumpToDropOnGoals;
            scroll.Add(ChoiceRow("When someone scores",
                jump
                    ? "Skips to a song's drop so it hits during the replay, like vanilla. Needs Goals on, and songs with a drop."
                    : "The song just keeps playing. No skip and no jump to the drop.",
                ("JUMP TO THE DROP", jump, () => controller.SetJumpToDrop(true)),
                ("KEEP PLAYING", !jump, () => controller.SetJumpToDrop(false))));

            scroll.Add(SectionTitle("Sound"));
            bool dry = settings.DryAudio;
            scroll.Add(ToggleRow("Play music dry",
                "In the arena, play music straight to your headphones instead of through the arena's speakers, so it sounds the same wherever you are. Works with My music and Server music.",
                dry, () => controller.SetDryAudio(!dry)));

            scroll.Add(SectionTitle("Mini player"));
            MiniPlayerMode mode = settings.MiniPlayer.Mode;
            scroll.Add(ChoiceRow("Now-playing card",
                "Replaces the game's popup. Drag it by the song name to move it anywhere, whenever the mouse is free (menus, pause menu, or with this panel open).",
                ("POP UP", mode == MiniPlayerMode.PopUp, () => controller.SetMiniPlayerMode(MiniPlayerMode.PopUp)),
                ("ALWAYS ON", mode == MiniPlayerMode.AlwaysOn, () => controller.SetMiniPlayerMode(MiniPlayerMode.AlwaysOn)),
                ("OFF", mode == MiniPlayerMode.Off, () => controller.SetMiniPlayerMode(MiniPlayerMode.Off)),
                ("RESET POSITION", false, controller.ResetMiniPlayerPosition)));

            scroll.Add(SectionTitle("Adding songs"));
            scroll.Add(ChoiceRow("Import folder",
                "Drop mp3 or ogg files here, even while the game runs. They show up in All songs a few seconds later.",
                ("OPEN IMPORT FOLDER", false, OpenImportFolderFromButton)));
            RenderImportSettings(scroll);
        }

        private static Label SectionTitle(string text)
        {
            Label title = Ui.Label(text.ToUpperInvariant(), 12, bold: true, muted: true);
            title.style.marginTop = 12;
            title.style.marginBottom = 6;
            return title;
        }

        /// <summary>A setting with a few buttons, the selected one painted in the accent color.</summary>
        private static VisualElement ChoiceRow(string name, string description, params (string Label, bool Selected, Action OnClick)[] options)
        {
            VisualElement row = Ui.Column();
            Ui.SetPadding(row.style, 8f);
            row.style.marginBottom = 4;
            row.style.backgroundColor = Ui.SurfaceColor;
            Ui.SetRadius(row.style, 6f);
            row.Add(Ui.Label(name, 14, bold: true));
            Label detail = Ui.Label(description, 12, muted: true);
            detail.style.whiteSpace = WhiteSpace.Normal;
            detail.style.marginBottom = 6;
            row.Add(detail);
            VisualElement buttons = Ui.Row();
            buttons.style.flexWrap = Wrap.Wrap;
            foreach ((string label, bool selected, Action onClick) in options)
            {
                buttons.Add(Ui.Button(label, onClick, selected, 12));
            }
            row.Add(buttons);
            return row;
        }

        private static VisualElement ToggleRow(string name, string description, bool on, Action toggle)
        {
            VisualElement row = Ui.Row();
            row.style.paddingLeft = 8;
            row.style.paddingTop = 8;
            row.style.paddingBottom = 8;
            row.style.marginBottom = 4;
            row.style.backgroundColor = Ui.SurfaceColor;
            Ui.SetRadius(row.style, 6f);
            VisualElement text = Ui.Column();
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.Add(Ui.Label(name, 14, bold: true));
            Label detail = Ui.Label(description, 12, muted: true);
            detail.style.whiteSpace = WhiteSpace.Normal;
            text.Add(detail);
            row.Add(text);
            Button button = Ui.Button(on ? "ON" : "OFF", toggle, on);
            button.style.width = 64;
            row.Add(button);
            return row;
        }

        // ---------------------------------------------------------------- Hotkeys tab

        private void RenderHotkeys()
        {
            ScrollView scroll = Ui.ScrollView();
            content.Add(scroll);
            HotkeySettings keys = controller.Settings.Hotkeys;
            scroll.Add(HotkeyRow("Open or close this panel", keys, k => k.TogglePanel, (k, v) => k.TogglePanel = v));
            scroll.Add(HotkeyRow("Play / pause", keys, k => k.PlayPause, (k, v) => k.PlayPause = v));
            scroll.Add(HotkeyRow("Next song", keys, k => k.Next, (k, v) => k.Next = v));
            scroll.Add(HotkeyRow("Previous song", keys, k => k.Previous, (k, v) => k.Previous = v));
            scroll.Add(EmptyNote("Click a key, then press the new key. Escape cancels, Backspace clears it. "
                + "Hotkeys don't fire while you type in chat or in a text box."));
        }

        private VisualElement HotkeyRow(string name, HotkeySettings keys, Func<HotkeySettings, string> get, Action<HotkeySettings, string> set)
        {
            VisualElement row = Ui.Row();
            row.style.paddingLeft = 8;
            row.style.paddingTop = 6;
            row.style.paddingBottom = 6;
            row.style.marginBottom = 4;
            row.style.backgroundColor = Ui.SurfaceColor;
            Ui.SetRadius(row.style, 6f);
            Label label = Ui.Label(name, 14);
            label.style.flexGrow = 1;
            row.Add(label);
            bool capturing = rebindGetter == get;
            string key = get(keys);
            string text = capturing ? "PRESS A KEY..." : string.IsNullOrEmpty(key) ? "NOT SET" : key.ToUpperInvariant();
            Button button = Ui.Button(text, () =>
            {
                rebindGetter = get;
                rebindSetter = set;
                MarkDirty();
            }, capturing);
            button.style.width = 150;
            row.Add(button);
            return row;
        }

        private void EndRebind()
        {
            if (rebindSetter != null)
            {
                rebindEndedFrame = Time.frameCount;
            }
            rebindGetter = null;
            rebindSetter = null;
            MarkDirty();
        }

        private void PollRebind()
        {
            Keyboard keyboard = Keyboard.current;
            if (rebindSetter == null || keyboard == null)
            {
                return;
            }
            foreach (KeyControl control in keyboard.allKeys)
            {
                if (control == null || !control.wasPressedThisFrame)
                {
                    continue;
                }
                if (control.keyCode == Key.Escape)
                {
                    EndRebind();
                    return;
                }
                string value = control.keyCode == Key.Backspace || control.keyCode == Key.Delete ? string.Empty : control.keyCode.ToString();
                rebindSetter(controller.Settings.Hotkeys, value);
                controller.SaveSoon();
                EndRebind();
                return;
            }
        }

        // ---------------------------------------------------------------- Live parts

        private void Update()
        {
            if (!IsVisible || controller == null || window == null)
            {
                return;
            }
            PollRebind();
            PollDropDetection();
            RenderNowPlaying();
        }

        private void RenderNowPlaying()
        {
            Song song = controller.NowPlaying;
            titleLabel.text = song != null ? song.Name : "Nothing playing";
            artistLabel.text = song != null ? song.Artist : string.Empty;
            cover.style.backgroundImage = song?.CoverTexture != null ? new StyleBackground(song.CoverTexture) : new StyleBackground(StyleKeyword.None);
            statusLabel.text = StatusText();
            float length = controller.Length;
            float position = Mathf.Min(controller.Position, length);
            progressFill.style.width = Length.Percent(length > 0f ? 100f * position / length : 0f);
            timeLabel.text = Ui.FormatTime(position) + " / " + Ui.FormatTime(length);
        }

        private string StatusText()
        {
            if (controller.Settings.Source == MusicSource.Server)
            {
                return "Following the server's music. Switch to MY MUSIC to use your playlists.";
            }
            string reason = controller.SilenceReason;
            string playlist = "Playlist: " + controller.Settings.ActivePlaylist;
            return reason != null ? reason + "  |  " + playlist : playlist;
        }

        private void OnProgressPointerDown(PointerDownEvent e)
        {
            float width = progressTrack.layout.width;
            if (width <= 0f || controller.Length <= 0f)
            {
                return;
            }
            controller.Seek(controller.Length * Mathf.Clamp01(e.localPosition.x / width));
        }

        private void OnControllerChanged()
        {
            MarkDirty();
        }
    }
}
