using System;
using System.Collections.Generic;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>The sidebar and the playlist pages: playing, adding, reordering and removing songs, and editing playlists.</summary>
    internal partial class PlayerPanel
    {
        private const string RenameFieldName = "RenamePlaylist";
        private const float DeleteConfirmSeconds = 4f;

        /// <summary>The playlist shown on the playlist page.</summary>
        private string viewedPlaylist;

        /// <summary>When true, the playlist page lists the whole library to add songs from.</summary>
        private bool addingSongs;

        private bool renaming;
        private TextField renameField;

        /// <summary>What has been typed in the rename box, kept across redraws.</summary>
        private string renameText;

        /// <summary>Until when the delete button asks for a second click.</summary>
        private float confirmDeleteUntil = float.NegativeInfinity;

        /// <summary>The song whose "add to playlist" picker is open, or null.</summary>
        private string addToPlaylistSongId;

        private string playlistMessage;
        private bool playlistMessageIsError;

        private Vector2 sidebarScroll;

        /// <summary>Closes rename, delete confirmation and pickers. Returns true if one was open (Escape closes these first).</summary>
        private bool CancelInlineEdits()
        {
            bool any = renaming || pickingCover || addToPlaylistSongId != null || editingDropSongId != null || Time.realtimeSinceStartup < confirmDeleteUntil;
            renaming = false;
            renameText = null;
            pickingCover = false;
            coverMessage = null;
            addToPlaylistSongId = null;
            colorDrafts.Clear();
            editingDropSongId = null;
            dropText = null;
            confirmDeleteUntil = float.NegativeInfinity;
            if (any)
            {
                MarkDirty();
            }
            return any;
        }

        // ---------------------------------------------------------------- Sidebar

        private void RenderSidebar()
        {
            ScrollView oldList = sidebar.Q<ScrollView>();
            if (oldList != null)
            {
                sidebarScroll = oldList.scrollOffset;
            }
            sidebar.Clear();

            // Add songs and Settings sit at the top, like Home and Search in Spotify, so a long list of
            // playlists can never push them out of the window.
            VisualElement pages = Ui.Column();
            pages.style.flexShrink = 0;
            pages.style.marginTop = 4;
            if (IsQueueAvailable)
            {
                pages.Add(NavItem(IconKind.Queue, "Queue", null, page == Page.Queue, false, () => ShowPage(Page.Queue)));
            }
            pages.Add(NavItem(IconKind.Folder, "Add songs", null, page == Page.AddSongs, false, () => ShowPage(Page.AddSongs)));
            pages.Add(NavItem(IconKind.Settings, "Settings", null, page == Page.Settings, false, () => ShowPage(Page.Settings)));
            sidebar.Add(pages);

            VisualElement divider = new VisualElement();
            divider.style.height = 1;
            divider.style.flexShrink = 0;
            divider.style.marginTop = 8;
            divider.style.marginBottom = 10;
            divider.style.backgroundColor = Ui.Overlay(0.08f);
            sidebar.Add(divider);

            sidebar.Add(SidebarHeading("Your library"));
            ScrollView list = new ScrollView(ScrollViewMode.Vertical);
            list.style.flexGrow = 1;
            list.style.flexShrink = 1;
            list.style.minHeight = 0;
            list.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            sidebar.Add(list);

            string active = controller.Settings.ActivePlaylist;
            list.Add(PlaylistNavItem(PlayerSettings.BuiltInPlaylistName, null, controller.LibrarySongs().Count, active));
            foreach (Playlist playlist in controller.Playlists.Playlists)
            {
                list.Add(PlaylistNavItem(playlist.Name, playlist, playlist.Songs.Count, active));
            }
            list.Add(NavItem(IconKind.Plus, "New playlist", null, false, false, CreatePlaylist));
            RenderSidebarExtras(list);
            Vector2 offset = sidebarScroll;
            list.schedule.Execute(() => list.scrollOffset = offset);
        }

        private static Label SidebarHeading(string text)
        {
            Label label = Ui.Label(text.ToUpperInvariant(), 11, bold: true, muted: true);
            label.style.marginLeft = 8;
            label.style.marginTop = 4;
            label.style.marginBottom = 6;
            label.style.flexShrink = 0;
            return label;
        }

        private VisualElement PlaylistNavItem(string name, Playlist playlist, int songCount, string activePlaylist)
        {
            bool selected = page == Page.Playlist && string.Equals(name, viewedPlaylist ?? activePlaylist, StringComparison.OrdinalIgnoreCase);
            bool playing = string.Equals(name, activePlaylist, StringComparison.OrdinalIgnoreCase) && controller.Settings.Source == MusicSource.MyMusic;
            VisualElement item = NavItem(IconKind.Music, name, songCount == 1 ? "1 song" : songCount + " songs", selected, playing, () => OpenPlaylist(name));
            if (playlist != null)
            {
                // A small cover in place of the icon, like Spotify's library.
                VisualElement box = CoverBox(32, out Icons.IconElement placeholder);
                box.style.marginLeft = -4;
                box.style.marginRight = -4;
                SetThumbnail(box, placeholder, PlaylistCoverPath(playlist, playlist.Songs));
                item.RemoveAt(0);
                item.Insert(0, box);
            }
            return item;
        }

        /// <summary>A sidebar entry: icon, name, an optional detail line. <paramref name="playing"/> paints the name in the accent color.</summary>
        private static VisualElement NavItem(IconKind icon, string name, string detail, bool selected, bool playing, Action onClick)
        {
            VisualElement item = Ui.Row();
            Ui.SetPadding(item.style, 7f);
            item.style.marginBottom = 2;
            item.style.flexShrink = 0;
            Ui.SetRadius(item.style, 6f);
            Color normal = selected ? Ui.Overlay(0.12f) : Color.clear;
            item.style.backgroundColor = normal;
            item.Add(Icons.Image(icon, playing ? Ui.AccentColor : selected ? Ui.TextColor : Ui.MutedTextColor, 18));
            VisualElement text = Ui.Column();
            text.style.marginLeft = 10;
            text.style.flexShrink = 1;
            text.style.overflow = Overflow.Hidden;
            text.pickingMode = PickingMode.Ignore;
            Label label = Ui.Label(name, 14, bold: selected || playing);
            if (playing)
            {
                label.style.color = Ui.AccentColor;
            }
            text.Add(label);
            if (detail != null)
            {
                text.Add(Ui.Label(playing ? "Playing  ·  " + detail : detail, 11, muted: true));
            }
            item.Add(text);
            item.RegisterCallback<PointerEnterEvent>(_ => item.style.backgroundColor = selected ? normal : Ui.Overlay(0.06f));
            item.RegisterCallback<PointerLeaveEvent>(_ => item.style.backgroundColor = normal);
            item.RegisterCallback<ClickEvent>(_ => Ui.Safe(onClick));
            return item;
        }

        private void OpenPlaylist(string name)
        {
            viewedPlaylist = name;
            addingSongs = false;
            playlistMessage = null;
            ShowPage(Page.Playlist);
        }

        // ---------------------------------------------------------------- Playlist page

        private void RenderPlaylistPage()
        {
            if (viewedPlaylist == null || (!PlaylistStore.IsBuiltIn(viewedPlaylist) && controller.Playlists.Find(viewedPlaylist) == null))
            {
                viewedPlaylist = controller.Settings.ActivePlaylist;
                addingSongs = false;
                renaming = false;
            }
            bool builtIn = PlaylistStore.IsBuiltIn(viewedPlaylist);
            Playlist playlist = builtIn ? null : controller.Playlists.Find(viewedPlaylist);
            bool isActive = string.Equals(viewedPlaylist, controller.Settings.ActivePlaylist, StringComparison.OrdinalIgnoreCase)
                && controller.Settings.Source == MusicSource.MyMusic;
            List<string> ids = controller.SongIdsOf(viewedPlaylist);

            content.Add(PlaylistHeader(playlist, ids, isActive));

            ScrollView songs = new ScrollView(ScrollViewMode.Vertical);
            songs.name = (addingSongs ? "Add:" : "Songs:") + viewedPlaylist;
            songs.style.flexGrow = 1;
            songs.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            songs.contentContainer.style.paddingLeft = 12;
            songs.contentContainer.style.paddingRight = 12;
            songs.contentContainer.style.paddingBottom = 12;
            content.Add(songs);
            if (pickingCover && playlist != null)
            {
                // At the top of the list, so a lot of covers scroll with the songs instead of crowding them out.
                songs.Add(CoverPicker(playlist, ids));
            }

            if (addingSongs && playlist != null)
            {
                RenderAddSongs(songs, playlist);
                return;
            }
            if (ids.Count == 0)
            {
                songs.Add(EmptyNote(builtIn
                    ? "No songs yet. Open Add songs in the sidebar to bring in your mp3s."
                    : "This playlist is empty. Press Add songs above to fill it."));
            }
            string nowPlayingId = isActive ? controller.NowPlaying?.Id : null;
            for (int i = 0; i < ids.Count; i++)
            {
                songs.Add(SongRow(ids[i], i, ids.Count, playlist, ids[i] == nowPlayingId));
                if (addToPlaylistSongId == ids[i])
                {
                    songs.Add(AddToPlaylistPicker(ids[i]));
                }
                Song song = controller.FindSong(ids[i]);
                if (song != null && string.Equals(editingDropSongId, ids[i], StringComparison.Ordinal))
                {
                    songs.Add(DropEditor(song));
                }
            }
        }

        private VisualElement PlaylistHeader(Playlist playlist, List<string> ids, bool isActive)
        {
            VisualElement header = Ui.Column();
            header.style.paddingLeft = 20;
            header.style.paddingRight = 20;
            header.style.paddingTop = 18;
            header.style.paddingBottom = 12;

            VisualElement top = Ui.Row();
            VisualElement art = CoverBox(84, out Icons.IconElement placeholder);
            SetThumbnail(art, placeholder, PlaylistCoverPath(playlist, ids));
            if (playlist != null)
            {
                // Click the cover to change it, like Spotify.
                art.pickingMode = PickingMode.Position;
                art.tooltip = "Change the cover";
                Ui.AttachHint(art);
                art.RegisterCallback<ClickEvent>(_ => Ui.Safe(ToggleCoverPicker));
            }
            top.Add(art);

            VisualElement text = Ui.Column();
            text.style.marginLeft = 16;
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.Add(Ui.Label(playlist == null ? "ALL YOUR SONGS" : "PLAYLIST", 11, bold: true, muted: true));
            if (renaming && playlist != null)
            {
                VisualElement renameRow = Ui.Row();
                renameField = Ui.TextField("Playlist name");
                renameField.name = RenameFieldName;
                renameField.value = renameText ?? playlist.Name;
                // Select the whole name when the box opens, but not on a redraw after you've started typing.
                renameField.selectAllOnFocus = renameText == null;
                renameField.RegisterValueChangedCallback(e => renameText = e.newValue);
                renameField.RegisterCallback<KeyDownEvent>(e =>
                {
                    if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                    {
                        FinishRename(playlist);
                    }
                });
                renameRow.Add(renameField);
                renameRow.Add(Icons.Button(IconKind.Check, () => FinishRename(playlist), "Save name", 32, active: true));
                renameRow.Add(Icons.Button(IconKind.Close, CancelRename, "Cancel", 32));
                text.Add(renameRow);
                renameField.schedule.Execute(() => renameField.Focus());
            }
            else
            {
                Label name = Ui.Label(viewedPlaylist, 28, bold: true);
                text.Add(name);
            }
            string count = ids.Count == 1 ? "1 song" : ids.Count + " songs";
            text.Add(Ui.Label(isActive ? count + "  ·  playing now" : count, 12, muted: true));
            top.Add(text);
            header.Add(top);

            VisualElement actions = Ui.Row();
            actions.style.marginTop = 14;
            bool canControl = controller.CanControl;
            bool playingThis = isActive && controller.IsPlaying;
            Button play = Icons.Button(playingThis ? IconKind.Pause : IconKind.Play, () => PlayPlaylist(isActive, ids),
                playingThis ? "Pause" : "Play this playlist", 44, primary: true);
            play.SetEnabled(canControl && ids.Count > 0);
            actions.Add(play);
            if (!canControl)
            {
                Label hint = Ui.Label("Switch to My music (top right) to play your playlists.", 12, muted: true);
                hint.style.marginLeft = 10;
                actions.Add(hint);
            }
            if (playlist != null)
            {
                Button add = Ui.Button(addingSongs ? "Done adding" : "Add songs", () =>
                {
                    addingSongs = !addingSongs;
                    MarkDirty();
                }, addingSongs, 12);
                add.style.marginLeft = 12;
                actions.Add(add);
                actions.Add(Icons.Button(IconKind.Edit, StartRename, "Rename", 34));
                actions.Add(Icons.Button(IconKind.Image, ToggleCoverPicker, "Change the cover", 34, active: pickingCover));
                bool confirming = Time.realtimeSinceStartup < confirmDeleteUntil;
                if (confirming)
                {
                    Button really = Ui.Button("Click again to delete", () => DeletePlaylist(playlist), false, 12);
                    really.style.backgroundColor = new Color(0.75f, 0.2f, 0.2f, 1f);
                    actions.Add(really);
                }
                else
                {
                    actions.Add(Icons.Button(IconKind.Trash, AskToDelete, "Delete this playlist (your songs stay)", 34));
                }
            }
            actions.Add(Ui.Spacer());
            RenderPlaylistHeaderExtras(actions, playlist);
            header.Add(actions);

            if (!string.IsNullOrEmpty(playlistMessage))
            {
                Label message = Ui.Label(playlistMessage, 12);
                message.style.color = playlistMessageIsError ? Ui.ErrorTextColor : Ui.MutedTextColor;
                message.style.whiteSpace = WhiteSpace.Normal;
                message.style.marginTop = 8;
                header.Add(message);
            }
            return header;
        }

        /// <summary>One song in a playlist: play button, cover, name, drop, and edit buttons.</summary>
        private VisualElement SongRow(string id, int index, int count, Playlist playlist, bool playing)
        {
            Song song = controller.FindSong(id);
            VisualElement row = Ui.Row();
            row.style.paddingLeft = 6;
            row.style.paddingRight = 6;
            row.style.paddingTop = 4;
            row.style.paddingBottom = 4;
            row.style.marginBottom = 2;
            Ui.SetRadius(row.style, 6f);
            Color normal = playing ? new Color(Ui.AccentColor.r, Ui.AccentColor.g, Ui.AccentColor.b, 0.16f) : Color.clear;
            row.style.backgroundColor = normal;
            row.RegisterCallback<PointerEnterEvent>(_ => row.style.backgroundColor = playing ? normal : Ui.Overlay(0.05f));
            row.RegisterCallback<PointerLeaveEvent>(_ => row.style.backgroundColor = normal);

            Label number = Ui.Label((index + 1).ToString(), 12, muted: true);
            number.style.width = 24;
            number.style.unityTextAlign = TextAnchor.MiddleRight;
            number.style.marginRight = 6;
            if (playing)
            {
                number.style.color = Ui.AccentColor;
            }
            row.Add(number);

            Button play = Icons.Button(playing && controller.IsPlaying ? IconKind.Pause : IconKind.Play,
                () => PlaySongRow(id, playing), playing && controller.IsPlaying ? "Pause" : "Play", 30);
            play.SetEnabled(controller.CanControl && song != null);
            row.Add(play);

            VisualElement art = CoverBox(36, out Icons.IconElement placeholder);
            art.style.marginLeft = 6;
            SetThumbnail(art, placeholder, song);
            row.Add(art);

            VisualElement text = Ui.Column();
            text.style.marginLeft = 10;
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.style.overflow = Overflow.Hidden;
            Label title = Ui.Label(song != null ? song.Name : id, 14, bold: playing);
            if (playing)
            {
                title.style.color = Ui.AccentColor;
            }
            text.Add(title);
            text.Add(Ui.Label(song == null ? "Missing from your Music folder" : song.Artist, 12, muted: true));
            if (song != null && controller.CanControl)
            {
                // Clicking the name plays the song too, like a music app.
                text.RegisterCallback<ClickEvent>(_ => PlaySongRow(id, playing));
            }
            row.Add(text);

            if (song != null)
            {
                row.Add(DropButton(song));
                RenderSongRowExtras(row, song);
                if (IsQueueAvailable)
                {
                    string songId = song.Id;
                    row.Add(Icons.Button(IconKind.Queue, () => AddSongToQueue(songId), "Add to queue", 28));
                }
            }
            if (playlist != null)
            {
                Button up = Icons.Button(IconKind.Up, () => controller.Playlists.MoveSong(playlist, id, -1), "Move up", 28);
                up.SetEnabled(index > 0);
                row.Add(up);
                Button down = Icons.Button(IconKind.Down, () => controller.Playlists.MoveSong(playlist, id, 1), "Move down", 28);
                down.SetEnabled(index < count - 1);
                row.Add(down);
                row.Add(Icons.Button(IconKind.Close, () => controller.Playlists.RemoveSong(playlist, id), "Remove from this playlist", 28));
            }
            else if (song != null)
            {
                bool open = addToPlaylistSongId == id;
                row.Add(Icons.Button(IconKind.Plus, () =>
                {
                    addToPlaylistSongId = open ? null : id;
                    MarkDirty();
                }, "Add to a playlist", 28, active: open));
            }
            return row;
        }

        /// <summary>The row under a song listing your playlists, to add the song to one.</summary>
        private VisualElement AddToPlaylistPicker(string songId)
        {
            VisualElement picker = Ui.Row();
            picker.style.flexWrap = Wrap.Wrap;
            picker.style.marginLeft = 66;
            picker.style.marginBottom = 6;
            Ui.SetPadding(picker.style, 8f);
            picker.style.backgroundColor = Ui.Overlay(0.06f);
            Ui.SetRadius(picker.style, 6f);
            Label label = Ui.Label("Add to:", 12, muted: true);
            label.style.marginRight = 8;
            picker.Add(label);
            foreach (Playlist playlist in controller.Playlists.Playlists)
            {
                bool contains = playlist.Songs.Contains(songId);
                Button button = Ui.Button(playlist.Name, () =>
                {
                    if (contains)
                    {
                        controller.Playlists.RemoveSong(playlist, songId);
                    }
                    else
                    {
                        controller.Playlists.AddSong(playlist, songId);
                    }
                }, contains, 12);
                button.style.marginBottom = 4;
                picker.Add(button);
            }
            Button create = Ui.Button("New playlist", () =>
            {
                Playlist created = controller.Playlists.Create(NextPlaylistName());
                if (created != null)
                {
                    controller.Playlists.AddSong(created, songId);
                    ShowPlaylistMessage("Added to " + created.Name + ".", false);
                }
            }, false, 12);
            create.style.marginBottom = 4;
            picker.Add(create);
            return picker;
        }

        /// <summary>The whole library, to add songs to a playlist.</summary>
        private void RenderAddSongs(ScrollView songs, Playlist playlist)
        {
            List<Song> library = controller.LibrarySongs();
            if (library.Count == 0)
            {
                songs.Add(EmptyNote("No songs in the Music folder yet. Open Add songs in the sidebar to bring in your mp3s."));
            }
            foreach (Song song in library)
            {
                bool added = playlist.Songs.Contains(song.Id);
                VisualElement row = Ui.Row();
                Ui.SetPadding(row.style, 5f);
                row.style.marginBottom = 2;
                Ui.SetRadius(row.style, 6f);
                VisualElement art = CoverBox(36, out Icons.IconElement placeholder);
                SetThumbnail(art, placeholder, song);
                row.Add(art);
                VisualElement text = Ui.Column();
                text.style.marginLeft = 10;
                text.style.flexGrow = 1;
                text.style.flexShrink = 1;
                text.style.overflow = Overflow.Hidden;
                text.Add(Ui.Label(song.Name, 14));
                text.Add(Ui.Label(song.Artist, 12, muted: true));
                row.Add(text);
                row.Add(Icons.Button(added ? IconKind.Check : IconKind.Plus, () =>
                {
                    if (added)
                    {
                        controller.Playlists.RemoveSong(playlist, song.Id);
                    }
                    else
                    {
                        controller.Playlists.AddSong(playlist, song.Id);
                    }
                }, added ? "In this playlist (click to remove)" : "Add to this playlist", 32, active: added));
                songs.Add(row);
            }
        }

        // ---------------------------------------------------------------- Covers

        /// <summary>Cover boxes still waiting for their thumbnail; filled in place as thumbnails load.</summary>
        private readonly List<(VisualElement Box, Icons.IconElement Placeholder, string Path)> waitingCovers =
            new List<(VisualElement, Icons.IconElement, string)>();

        private void SetThumbnail(VisualElement box, Icons.IconElement placeholder, Song song)
        {
            SetThumbnail(box, placeholder, song != null && song.HasCoverFile ? song.CoverFilePath : null);
        }

        /// <summary>Shows an image file's thumbnail in a cover box, now if it's loaded or in a moment if not.</summary>
        private void SetThumbnail(VisualElement box, Icons.IconElement placeholder, string path)
        {
            Texture2D thumbnail = Thumbnails.Get(path);
            box.style.backgroundImage = thumbnail != null ? new StyleBackground(thumbnail) : new StyleBackground(StyleKeyword.None);
            placeholder.style.display = thumbnail != null ? DisplayStyle.None : DisplayStyle.Flex;
            if (thumbnail == null && !string.IsNullOrEmpty(path))
            {
                waitingCovers.Add((box, placeholder, path));
            }
        }

        /// <summary>Loads a few thumbnails a frame and puts them into the boxes that wait for them.</summary>
        private void FillWaitingCovers()
        {
            if (waitingCovers.Count == 0 || !Thumbnails.Pump())
            {
                return;
            }
            waitingCovers.RemoveAll(entry =>
            {
                Texture2D thumbnail = Thumbnails.Get(entry.Path);
                if (thumbnail == null)
                {
                    return entry.Box.panel == null; // Drop boxes that are no longer shown.
                }
                entry.Box.style.backgroundImage = new StyleBackground(thumbnail);
                entry.Placeholder.style.display = DisplayStyle.None;
                return true;
            });
        }

        // ---------------------------------------------------------------- Actions

        private void PlayPlaylist(bool isActive, List<string> ids)
        {
            if (isActive && controller.NowPlaying != null)
            {
                controller.TogglePlayPause();
                return;
            }
            List<string> playable = ids.FindAll(id => controller.FindSong(id) != null);
            if (playable.Count == 0)
            {
                return;
            }
            string first = controller.Settings.Shuffle ? playable[UnityEngine.Random.Range(0, playable.Count)] : playable[0];
            controller.PlayFromPlaylist(viewedPlaylist, first);
        }

        private void PlaySongRow(string id, bool isCurrent)
        {
            if (isCurrent)
            {
                controller.TogglePlayPause();
            }
            else
            {
                controller.PlayFromPlaylist(viewedPlaylist, id);
            }
        }

        private void CreatePlaylist()
        {
            Playlist playlist = controller.Playlists.Create(NextPlaylistName());
            if (playlist == null)
            {
                return;
            }
            // Leave any hotkey capture or other edit behind, so the name you type doesn't land there.
            EndRebind();
            CancelInlineEdits();
            viewedPlaylist = playlist.Name;
            page = Page.Playlist;
            addingSongs = false;
            renaming = true; // Name it straight away.
            renameText = null;
            playlistMessage = null;
            MarkDirty();
        }

        private string NextPlaylistName()
        {
            for (int i = 1; ; i++)
            {
                string name = "My playlist " + i;
                if (controller.Playlists.Find(name) == null)
                {
                    return name;
                }
            }
        }

        private void StartRename()
        {
            renaming = true;
            renameText = null;
            playlistMessage = null;
            MarkDirty();
        }

        private void CancelRename()
        {
            renaming = false;
            renameText = null;
            MarkDirty();
        }

        private void FinishRename(Playlist playlist)
        {
            string name = renameField?.value;
            if (string.Equals(PlaylistStore.CleanName(name), playlist.Name, StringComparison.Ordinal))
            {
                CancelRename();
                return;
            }
            string error = controller.Playlists.ValidateName(name, playlist);
            if (error != null)
            {
                ShowPlaylistMessage(error, true);
                return;
            }
            controller.RenamePlaylist(playlist, name);
            viewedPlaylist = playlist.Name;
            renaming = false;
            renameText = null;
            ShowPlaylistMessage(null, false);
        }

        private void AskToDelete()
        {
            confirmDeleteUntil = Time.realtimeSinceStartup + DeleteConfirmSeconds;
            MarkDirty();
            // Put the trash icon back if the second click never comes.
            content.schedule.Execute(MarkDirty).ExecuteLater((long)(DeleteConfirmSeconds * 1000f) + 50);
        }

        private void DeletePlaylist(Playlist playlist)
        {
            confirmDeleteUntil = float.NegativeInfinity;
            controller.Playlists.Delete(playlist);
            viewedPlaylist = PlayerSettings.BuiltInPlaylistName;
            addingSongs = false;
            ShowPlaylistMessage("Deleted " + playlist.Name + ". Its songs are still in All songs.", false);
        }

        private void ShowPlaylistMessage(string message, bool isError)
        {
            playlistMessage = message;
            playlistMessageIsError = isError;
            MarkDirty();
        }
    }
}
