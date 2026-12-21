using System;
using System.Collections.Generic;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The music player window, laid out like a desktop music app: a sidebar with your playlists, Add songs
    /// and Settings; the selected page in the middle; and a now-playing bar along the bottom.
    /// It is a game UIView, so the game shows the mouse, blocks game input while it is open, and closes it on
    /// Escape, like its own windows. The element tree is built in code.
    /// The parts live in partial files: Library (playlists and songs), Settings, Drops (the drop editor), and
    /// the hooks other features fill in (Import, Share). Call MarkDirty() to redraw.
    /// </summary>
    internal partial class PlayerPanel : UIView
    {
        private enum Page
        {
            Playlist,
            AddSongs,
            Settings,
            Queue,
        }

        // ---------------------------------------------------------------- Hooks for other features
        // Partial methods, so the panel builds without the files that implement them.

        /// <summary>Fills the Add songs page. Implemented by the importer (PlayerPanel.Import.cs).</summary>
        partial void RenderImportTab(VisualElement container);

        /// <summary>Adds the importer's rows to the Settings page.</summary>
        partial void RenderImportSettings(VisualElement container);

        /// <summary>Opens Puck/MusicPlayer/Import in the file browser.</summary>
        partial void OpenImportFolder();

        /// <summary>Adds buttons to a song's row, such as removing the song from your files.</summary>
        partial void RenderSongRowExtras(VisualElement row, Song song);

        /// <summary>Adds buttons to a playlist page's header, such as sharing. <paramref name="playlist"/> is null for All songs.</summary>
        partial void RenderPlaylistHeaderExtras(VisualElement header, Playlist playlist);

        /// <summary>The Queue page: what plays now and next. Shown only once <see cref="QueueAvailable"/> says so.</summary>
        partial void RenderQueuePage(VisualElement content);

        /// <summary>Adds a song to the play queue (the song row's "Add to queue" button).</summary>
        partial void AddSongToQueue(string songId);

        /// <summary>Set <paramref name="available"/> to true to show the queue's page and buttons.</summary>
        partial void QueueAvailable(ref bool available);

        private bool IsQueueAvailable
        {
            get
            {
                bool available = false;
                QueueAvailable(ref available);
                return available;
            }
        }

        /// <summary>Adds sound options (such as an equalizer) to Settings, under the Music volume slider.</summary>
        partial void RenderVolumeSettings(VisualElement container);

        /// <summary>Adds entries under the sidebar's playlists, such as importing a shared playlist.</summary>
        partial void RenderSidebarExtras(VisualElement sidebar);

        /// <summary>Adds a section to the Settings page.</summary>
        partial void RenderSettingsExtras(VisualElement container);

        /// <summary>Adds short notices at the top of every page, such as an incoming shared playlist.</summary>
        partial void RenderNotices(VisualElement container);

        /// <summary>For the mini player and other buttons outside the panel.</summary>
        public void OpenImportFolderFromButton()
        {
            OpenImportFolder();
        }

        // ---------------------------------------------------------------- State

        private MusicController controller;
        private bool isOpen;
        private Page page = Page.Playlist;

        private VisualElement window;
        private VisualElement sidebar;
        private VisualElement content;
        private VisualElement sourceRow;

        // The now-playing bar.
        private VisualElement cover;
        private Icons.IconElement coverPlaceholder;
        private Label titleLabel;
        private Label artistLabel;
        private VisualElement transportRow;
        private VisualElement progressFill;
        private Label positionLabel;
        private Label lengthLabel;
        private VisualElement barRight;
        private VisualElement linkSlot;
        private VolumeControl barVolume;

        /// <summary>The volume slider on the Settings page, while it is shown.</summary>
        private VolumeControl settingsVolume;

        public bool IsOpen => isOpen;

        protected override bool ShouldBeVisible => isOpen;

        public override bool BlocksGameInput => IsVisible;

        public static PlayerPanel Create(GameObject host, MusicController controller)
        {
            PlayerPanel panel = host.AddComponent<PlayerPanel>();
            panel.controller = controller;
            panel.InputCapture = UIInputCapture.WhileVisible;
            controller.Changed += panel.OnControllerChanged;
            Ui.ThemeChanged += panel.OnThemeChanged;
            UIManager.RegisterView(panel);
            return panel;
        }

        public override void OnDestroy()
        {
            if (controller != null)
            {
                controller.Changed -= OnControllerChanged;
            }
            Ui.ThemeChanged -= OnThemeChanged;
            UIManager.UnregisterView(this);
            base.OnDestroy();
        }

        public void Toggle()
        {
            if (isOpen)
            {
                Close();
                return;
            }
            isOpen = true;
            MarkDirty();
        }

        public void Close()
        {
            isOpen = false;
            EndRebind();
            CancelInlineEdits();
        }

        /// <summary>True when the listener is typing in a text field anywhere in the game's UI (chat included).</summary>
        public bool IsTypingInTextField()
        {
            Focusable focused = View?.panel?.focusController?.focusedElement;
            for (VisualElement element = focused as VisualElement; element != null; element = element.parent)
            {
                if (element is TextField)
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
            if (!isOpen)
            {
                return false;
            }
            if (IsRebinding)
            {
                EndRebind();
                return true;
            }
            if (CancelInlineEdits())
            {
                return true;
            }
            Close();
            return true;
        }

        private void ShowPage(Page value)
        {
            page = value;
            EndRebind();
            CancelInlineEdits();
            MarkDirty();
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
            BuildWindow(overlay);
            root.Add(overlay);
            return overlay;
        }

        /// <summary>Builds the window into the view, replacing any earlier one (after a theme change).</summary>
        private void BuildWindow(VisualElement overlay)
        {
            overlay.Clear();
            window = Ui.Column();
            window.style.width = 980;
            window.style.height = 640;
            // On small screens or with large UI scaling, shrink to fit instead of running off the screen.
            window.style.maxWidth = Length.Percent(96);
            window.style.maxHeight = Length.Percent(92);
            window.style.backgroundColor = Ui.WindowColor;
            window.style.overflow = Overflow.Hidden;
            Ui.SetRadius(window.style, 12f);
            Ui.SetBorder(window.style, 1f, Ui.Overlay(0.12f));
            overlay.Add(window);

            // Header: title, whose music is playing, close.
            VisualElement header = Ui.Row();
            header.style.flexShrink = 0;
            header.style.paddingLeft = 16;
            header.style.paddingRight = 10;
            header.style.paddingTop = 10;
            header.style.paddingBottom = 10;
            header.Add(Icons.Image(IconKind.Music, Ui.AccentColor, 20));
            Label title = Ui.Label("Music Player", 18, bold: true);
            title.style.marginLeft = 8;
            header.Add(title);
            header.Add(Ui.Spacer());
            sourceRow = Ui.Row();
            sourceRow.style.marginRight = 8;
            header.Add(sourceRow);
            header.Add(Icons.Button(IconKind.Close, Close, "Close (Esc)", 32));
            window.Add(header);

            // Body: sidebar and page.
            VisualElement body = Ui.Row();
            body.style.alignItems = Align.Stretch;
            body.style.flexGrow = 1;
            body.style.flexShrink = 1;
            body.style.minHeight = 0;
            window.Add(body);

            sidebar = Ui.Column();
            sidebar.style.width = 230;
            sidebar.style.flexShrink = 0;
            sidebar.style.paddingLeft = 10;
            sidebar.style.paddingRight = 10;
            sidebar.style.paddingBottom = 10;
            body.Add(sidebar);

            content = Ui.Column();
            content.style.flexGrow = 1;
            content.style.flexShrink = 1;
            content.style.minWidth = 0;
            content.style.marginRight = 12;
            content.style.marginBottom = 10;
            content.style.backgroundColor = Ui.PanelColor;
            Ui.SetRadius(content.style, 10f);
            content.style.overflow = Overflow.Hidden;
            body.Add(content);

            window.Add(BuildNowPlayingBar());
        }

        /// <summary>Rebuilds everything in the new colors.</summary>
        private void OnThemeChanged()
        {
            if (View != null)
            {
                BuildWindow(View);
                MarkDirty();
            }
        }

        /// <summary>The bar along the bottom: song on the left, controls and progress in the middle, link on the right.</summary>
        private VisualElement BuildNowPlayingBar()
        {
            VisualElement bar = Ui.Row();
            bar.style.height = 84;
            bar.style.flexShrink = 0;
            bar.style.paddingLeft = 14;
            bar.style.paddingRight = 14;
            bar.style.borderTopWidth = 1;
            bar.style.borderTopColor = Ui.Overlay(0.08f);
            bar.style.backgroundColor = new Color(0f, 0f, 0f, 0.25f);

            VisualElement left = Ui.Row();
            left.style.width = 280;
            left.style.flexShrink = 0;
            cover = CoverBox(56, out coverPlaceholder);
            left.Add(cover);
            VisualElement details = Ui.Column();
            details.style.marginLeft = 12;
            details.style.flexShrink = 1;
            details.style.overflow = Overflow.Hidden;
            titleLabel = Ui.Label(string.Empty, 15, bold: true);
            artistLabel = Ui.Label(string.Empty, 12, muted: true);
            details.Add(titleLabel);
            details.Add(artistLabel);
            left.Add(details);
            bar.Add(left);

            VisualElement middle = Ui.Column();
            middle.style.flexGrow = 1;
            middle.style.alignItems = Align.Center;
            transportRow = Ui.Row();
            middle.Add(transportRow);
            VisualElement progressRow = Ui.Row();
            progressRow.style.width = Length.Percent(100);
            progressRow.style.maxWidth = 460;
            progressRow.style.marginTop = 6;
            positionLabel = Ui.Label("0:00", 11, muted: true);
            positionLabel.style.width = 40;
            positionLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            progressRow.Add(positionLabel);
            VisualElement track = ProgressTrack(out progressFill, OnProgressPointerDown);
            track.style.marginLeft = 8;
            track.style.marginRight = 8;
            progressRow.Add(track);
            lengthLabel = Ui.Label("0:00", 11, muted: true);
            lengthLabel.style.width = 40;
            progressRow.Add(lengthLabel);
            middle.Add(progressRow);
            bar.Add(middle);

            barRight = Ui.Row();
            barRight.style.width = 280;
            barRight.style.flexShrink = 0;
            barRight.style.justifyContent = Justify.FlexEnd;
            linkSlot = Ui.Row();
            linkSlot.style.marginRight = 8;
            barRight.Add(linkSlot);
            barVolume = new VolumeControl(100f);
            barRight.Add(barVolume);
            bar.Add(barRight);
            return bar;
        }

        /// <summary>A square for album art, with a music note when there is none.</summary>
        internal static VisualElement CoverBox(float size, out Icons.IconElement placeholder)
        {
            VisualElement box = new VisualElement();
            box.style.width = size;
            box.style.height = size;
            box.style.flexShrink = 0;
            box.style.backgroundColor = Ui.Overlay(0.08f);
            box.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Cover);
            box.style.alignItems = Align.Center;
            box.style.justifyContent = Justify.Center;
            box.pickingMode = PickingMode.Ignore;
            Ui.SetRadius(box.style, Mathf.Max(4f, size / 10f));
            placeholder = Icons.Image(IconKind.Music, Ui.MutedTextColor, Mathf.Round(size * 0.45f));
            box.Add(placeholder);
            return box;
        }

        internal static void SetCover(VisualElement box, Icons.IconElement placeholder, Song song)
        {
            bool hasCover = song?.CoverTexture != null;
            box.style.backgroundImage = hasCover ? new StyleBackground(song.CoverTexture) : new StyleBackground(StyleKeyword.None);
            placeholder.style.display = hasCover ? DisplayStyle.None : DisplayStyle.Flex;
        }

        /// <summary>A thin progress bar that seeks where it is clicked.</summary>
        internal static VisualElement ProgressTrack(out VisualElement fill, EventCallback<PointerDownEvent> onPointerDown)
        {
            // A taller invisible hit area around the thin visible track makes it easy to click.
            VisualElement hit = new VisualElement();
            hit.style.flexGrow = 1;
            hit.style.height = 14;
            hit.style.justifyContent = Justify.Center;
            hit.RegisterCallback(onPointerDown);
            VisualElement track = new VisualElement();
            track.style.height = 4;
            track.style.backgroundColor = Ui.TrackColor;
            Ui.SetRadius(track.style, 2f);
            track.pickingMode = PickingMode.Ignore;
            fill = new VisualElement();
            fill.style.height = Length.Percent(100);
            fill.style.width = Length.Percent(0);
            fill.style.backgroundColor = Ui.TextColor;
            Ui.SetRadius(fill.style, 2f);
            fill.pickingMode = PickingMode.Ignore;
            track.Add(fill);
            hit.Add(track);
            return hit;
        }

        protected override void Render()
        {
            if (controller == null || window == null)
            {
                return;
            }
            RenderSource();
            RenderTransport();
            waitingCovers.Clear();
            RenderSidebar();

            // Rebuilding the page would reset its scroll and any text box's focus, so carry them over.
            Dictionary<string, Vector2> scroll = new Dictionary<string, Vector2>();
            content.Query<ScrollView>().ForEach(view => scroll[view.name] = view.scrollOffset);
            string focusedName = FocusedField()?.name;
            content.Clear();
            settingsVolume = null;
            // Notices (invites, Jam updates) go at the top of the page's scrolling list, so however many there
            // are they scroll away instead of pushing the songs out of reach.
            VisualElement notices = Ui.Column();
            notices.name = "Notices";
            notices.style.flexShrink = 0;
            RenderNotices(notices);
            switch (page)
            {
                case Page.Playlist:
                    RenderPlaylistPage();
                    break;
                case Page.AddSongs:
                    int before = content.childCount;
                    RenderImportTab(content);
                    if (content.childCount == before)
                    {
                        content.Add(EmptyNote("Drop mp3 or ogg files into Puck/MusicPlayer/Import and they show up in All songs."));
                    }
                    break;
                case Page.Settings:
                    RenderSettingsPage();
                    break;
                case Page.Queue:
                    if (IsQueueAvailable)
                    {
                        RenderQueuePage(content);
                    }
                    else
                    {
                        page = Page.Playlist;
                        RenderPlaylistPage();
                    }
                    break;
            }
            if (notices.childCount > 0)
            {
                ScrollView list = content.Q<ScrollView>();
                if (list != null)
                {
                    list.contentContainer.Insert(0, notices);
                }
                else
                {
                    content.Insert(0, notices);
                }
            }
            content.Query<ScrollView>().ForEach(view =>
            {
                if (scroll.TryGetValue(view.name, out Vector2 offset))
                {
                    // Restore after layout, once the content has a size to scroll in.
                    view.schedule.Execute(() => view.scrollOffset = offset);
                }
            });
            if (!string.IsNullOrEmpty(focusedName))
            {
                TextField again = content.Q<TextField>(focusedName);
                if (again != null)
                {
                    again.selectAllOnFocus = false;
                    again.schedule.Execute(() => again.Focus());
                }
            }
            RenderNowPlaying();
        }

        private TextField FocusedField()
        {
            for (VisualElement element = View?.panel?.focusController?.focusedElement as VisualElement; element != null; element = element.parent)
            {
                if (element is TextField field && IsWithin(field, content))
                {
                    return field;
                }
            }
            return null;
        }

        private void RenderSource()
        {
            sourceRow.Clear();
            MusicSource source = controller.Settings.Source;
            sourceRow.Add(Ui.Segmented(
                ("My music", source == MusicSource.MyMusic, () => controller.SetSource(MusicSource.MyMusic)),
                ("Server music", source == MusicSource.Server, () => controller.SetSource(MusicSource.Server))));
        }

        private void RenderTransport()
        {
            transportRow.Clear();
            foreach (Button button in TransportButtons(controller, 34f, 40f))
            {
                button.style.marginLeft = 6;
                button.style.marginRight = 6;
                transportRow.Add(button);
            }

            linkSlot.Clear();
            if (IsQueueAvailable)
            {
                linkSlot.Add(Icons.Button(IconKind.Queue, () => ShowPage(page == Page.Queue ? Page.Playlist : Page.Queue), "Queue", 32, active: page == Page.Queue));
            }
            string link = controller.NowPlaying?.Link;
            if (!string.IsNullOrEmpty(link))
            {
                linkSlot.Add(Icons.Button(IconKind.Link, () => EventManager.Trigger(new ExternalLinkOpenRequested(link)), LinkTooltip(link), 32));
            }
        }

        /// <summary>Shuffle, previous, play/pause, next and loop, shared by the panel and the mini player.</summary>
        internal static Button[] TransportButtons(MusicController controller, float size, float playSize)
        {
            PlayerSettings settings = controller.Settings;
            LoopMode loop = settings.Loop;
            bool playing = controller.IsPlaying;
            Button[] buttons =
            {
                Icons.Button(IconKind.Shuffle, () => controller.SetShuffle(!settings.Shuffle), settings.Shuffle ? "Shuffle: on" : "Shuffle: off", size, active: settings.Shuffle),
                Icons.Button(IconKind.Previous, controller.Previous, "Previous", size),
                Icons.Button(playing ? IconKind.Pause : IconKind.Play, controller.TogglePlayPause, playing ? "Pause" : "Play", playSize, primary: true),
                Icons.Button(IconKind.Next, controller.Next, "Next", size),
                Icons.Button(loop == LoopMode.One ? IconKind.LoopOne : IconKind.Loop, controller.CycleLoop,
                    loop == LoopMode.All ? "Loop: playlist" : loop == LoopMode.One ? "Loop: this song" : "Loop: off", size, active: loop != LoopMode.Off),
            };
            bool canControl = controller.CanControl;
            foreach (Button button in buttons)
            {
                button.SetEnabled(canControl);
            }
            return buttons;
        }

        internal static string LinkTooltip(string link)
        {
            if (link.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Open in Spotify";
            }
            return link.IndexOf("soundcloud", StringComparison.OrdinalIgnoreCase) >= 0 ? "Open in SoundCloud" : "Open link";
        }

        // ---------------------------------------------------------------- Live parts

        private bool shownPlaying;
        private Song shownSong;

        private void Update()
        {
            if (!IsVisible || controller == null || window == null)
            {
                return;
            }
            PollRebind();
            PollDropDetection();
            FillWaitingCovers();
            PollCoverPicker();
            barVolume.Refresh();
            settingsVolume?.Refresh();
            if (controller.IsPlaying != shownPlaying || controller.NowPlaying != shownSong)
            {
                // Swap the play and pause icons, and the link and highlighted row for a new song.
                // Server music changes songs without raising Changed, so watch for it here.
                shownPlaying = controller.IsPlaying;
                shownSong = controller.NowPlaying;
                MarkDirty();
            }
            RenderNowPlaying();
        }

        private void RenderNowPlaying()
        {
            Song song = controller.NowPlaying;
            titleLabel.text = song != null ? song.Name : "Nothing playing";
            artistLabel.text = StatusText(song);
            SetCover(cover, coverPlaceholder, song);
            float length = controller.Length;
            float position = Mathf.Min(controller.Position, length);
            progressFill.style.width = Length.Percent(length > 0f ? 100f * position / length : 0f);
            positionLabel.text = Ui.FormatTime(position);
            lengthLabel.text = Ui.FormatTime(length);
        }

        private string StatusText(Song song)
        {
            if (controller.Settings.Source == MusicSource.Server)
            {
                return song != null && !string.IsNullOrEmpty(song.Artist) ? song.Artist + "  ·  server music" : "Server music";
            }
            string reason = controller.SilenceReason;
            if (reason != null && reason != "Paused")
            {
                return reason;
            }
            return song?.Artist ?? string.Empty;
        }

        private void OnProgressPointerDown(PointerDownEvent e)
        {
            VisualElement target = (VisualElement)e.currentTarget;
            float width = target.layout.width;
            if (width > 0f && controller.Length > 0f)
            {
                controller.Seek(controller.Length * Mathf.Clamp01(e.localPosition.x / width));
            }
        }

        private void OnControllerChanged()
        {
            MarkDirty();
        }

        private static Label EmptyNote(string text)
        {
            Label note = Ui.Label(text, 13, muted: true);
            note.style.whiteSpace = WhiteSpace.Normal;
            Ui.SetPadding(note.style, 16f);
            return note;
        }
    }
}
