using System;
using System.Collections.Generic;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using PuckMusicPlayer.Share;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The Queue page: what's playing, "Next in queue" (songs added with Add to queue) and the rest of the playlist in
    /// play order (shuffled when shuffle is on), each draggable to reorder. In a Jam it shows the shared queue instead,
    /// which everyone in the Jam can reorder. Owned by sharing; PlayerPanel.cs calls these hooks.
    /// </summary>
    internal partial class PlayerPanel
    {
        /// <summary>Upcoming playlist songs shown at most; the rest are summarised.</summary>
        private const int MaxUpcomingRows = 100;

        partial void QueueAvailable(ref bool available)
        {
            available = true;
        }

        partial void AddSongToQueue(string songId)
        {
            controller.AddToQueue(songId);
            Song song = controller.FindSong(songId);
            if (song != null && (share?.Jam == null || !share.Jam.InJam))
            {
                playlistMessage = "Added " + MusicController.DisplayName(song) + " to the queue.";
                playlistMessageIsError = false;
            }
            MarkDirty();
        }

        partial void RenderQueuePage(VisualElement content)
        {
            JamSession jam = share?.Jam;
            bool inJam = jam != null && jam.InJam;
            Song now = controller.NowPlaying;
            string source = PlaylistStore.IsBuiltIn(controller.Settings.ActivePlaylist) ? "All songs" : controller.Settings.ActivePlaylist;
            int coming = inJam ? jam.Queue.Count : controller.Queue.UpNext.Count + controller.Queue.Upcoming.Count;

            content.Add(QueueHeader(inJam, now, source, coming));

            // The list, laid out like a playlist's song list.
            ScrollView scroll = new ScrollView(ScrollViewMode.Vertical) { name = "Queue" };
            scroll.style.flexGrow = 1;
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            scroll.contentContainer.style.paddingLeft = 12;
            scroll.contentContainer.style.paddingRight = 12;
            scroll.contentContainer.style.paddingBottom = 12;
            content.Add(scroll);

            if (inJam)
            {
                VisualElement card = JamCard(jam);
                card.style.marginLeft = 8;
                card.style.marginRight = 8;
                card.style.marginBottom = 8;
                scroll.Add(card);
                RenderJamQueue(scroll, jam);
                return;
            }

            scroll.Add(QueueSection("Now playing"));
            if (now != null)
            {
                scroll.Add(QueueSongRow(now.Id, null, null, controller.Queue.IsPlayingQueued ? "From your queue" : null,
                    playing: true, play: controller.TogglePlayPause, remove: null, handle: null));
            }
            else
            {
                scroll.Add(QueueEmpty("Nothing is playing. Press play on a playlist, or Add to queue on any song."));
            }

            IReadOnlyList<string> upNext = controller.Queue.UpNext;
            if (upNext.Count > 0)
            {
                VisualElement heading = Ui.Row();
                Label title = QueueSection("Next in queue");
                title.style.flexGrow = 1;
                heading.Add(title);
                Button clear = Ui.Button("Clear queue", () =>
                {
                    controller.Queue.ClearUpNext();
                    MarkDirty();
                }, false, 11);
                clear.style.marginTop = 10;
                heading.Add(clear);
                scroll.Add(heading);
                List<VisualElement> rows = new List<VisualElement>();
                for (int i = 0; i < upNext.Count; i++)
                {
                    int position = i;
                    rows.Add(QueueSongRow(upNext[i], null, (i + 1).ToString(), null, false,
                        () => controller.PlayFromQueue(true, position),
                        () => controller.RemoveFromQueue(true, position),
                        DragHandle()));
                }
                AddDraggable(scroll, rows, (from, to) => controller.MoveInQueue(true, from, to));
            }

            List<string> upcoming = controller.Queue.Upcoming;
            scroll.Add(QueueSection("Next from " + source + (controller.Settings.Shuffle ? "  ·  shuffled" : string.Empty)));
            if (upcoming.Count == 0)
            {
                scroll.Add(QueueEmpty(controller.Settings.Loop == LoopMode.Off
                    ? "That's the end of the playlist."
                    : controller.Settings.Shuffle ? "The playlist starts again in a new shuffled order." : "The playlist starts again from the top."));
                return;
            }
            List<VisualElement> upcomingRows = new List<VisualElement>();
            for (int i = 0; i < upcoming.Count && i < MaxUpcomingRows; i++)
            {
                int position = i;
                upcomingRows.Add(QueueSongRow(upcoming[i], null, (upNext.Count + i + 1).ToString(), null, false,
                    () => controller.PlayFromQueue(false, position),
                    () => controller.RemoveFromQueue(false, position),
                    DragHandle()));
            }
            AddDraggable(scroll, upcomingRows, (from, to) => controller.MoveInQueue(false, from, to));
            if (upcoming.Count > MaxUpcomingRows)
            {
                scroll.Add(QueueEmpty("And " + (upcoming.Count - MaxUpcomingRows) + " more."));
            }
        }

        /// <summary>The top of the page, like a playlist's: the playing song's cover, the title, and a big play button.</summary>
        private VisualElement QueueHeader(bool inJam, Song now, string source, int coming)
        {
            VisualElement header = Ui.Column();
            header.style.flexShrink = 0;
            header.style.paddingLeft = 20;
            header.style.paddingRight = 20;
            header.style.paddingTop = 18;
            header.style.paddingBottom = 12;

            VisualElement top = Ui.Row();
            VisualElement art = CoverBox(84, out Icons.IconElement placeholder);
            placeholder.Kind = IconKind.Queue;
            SetThumbnail(art, placeholder, now);
            top.Add(art);

            VisualElement text = Ui.Column();
            text.style.marginLeft = 16;
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.Add(Ui.Label(inJam ? "JAM" : "PLAYING NEXT", 11, bold: true, muted: true));
            text.Add(Ui.Label(inJam ? "Jam queue" : "Queue", 28, bold: true));
            string count = coming == 1 ? "1 song" : coming + " songs";
            text.Add(Ui.Label(inJam ? count + " in the queue  ·  shared with everyone in the Jam" : count + " up next  ·  from " + source, 12, muted: true));
            top.Add(text);
            header.Add(top);

            VisualElement actions = Ui.Row();
            actions.style.marginTop = 14;
            bool playing = controller.IsPlaying;
            Button play = Icons.Button(playing ? IconKind.Pause : IconKind.Play, controller.TogglePlayPause, playing ? "Pause" : "Play", 44, primary: true);
            play.SetEnabled(controller.CanControl && (now != null || coming > 0));
            actions.Add(play);
            Button shuffle = Icons.Button(IconKind.Shuffle, () => controller.SetShuffle(!controller.Settings.Shuffle),
                controller.Settings.Shuffle ? "Shuffle: on" : "Shuffle: off", 34, active: controller.Settings.Shuffle);
            shuffle.style.marginLeft = 10;
            shuffle.SetEnabled(!inJam);
            actions.Add(shuffle);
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

        private void RenderJamQueue(VisualElement scroll, JamSession jam)
        {
            scroll.Add(QueueSection("Up next"));
            if (jam.Queue.Count == 0)
            {
                scroll.Add(QueueEmpty("The queue is empty. Use Add to queue on any song to queue it for everyone."));
                return;
            }
            List<VisualElement> rows = new List<VisualElement>();
            int number = 0;
            foreach (JamEntry entry in jam.Queue)
            {
                number++;
                int id = entry.Id;
                string local = share.JamLocalId(id);
                string owner = null;
                foreach (JamMember member in jam.Members)
                {
                    if (member.Id == entry.Owner)
                    {
                        owner = member.Name;
                    }
                }
                string detail = (owner != null ? "Added by " + owner : "Added by someone who left") + (local == null ? "  ·  getting it..." : string.Empty);
                rows.Add(QueueSongRow(local != null && controller.FindSong(local) != null ? local : null, entry.Song, number.ToString(), detail,
                    id == jam.NowEntry,
                    local != null ? (Action)(() => share.PlayJamEntry(id)) : null,
                    () => share.RemoveJamEntry(id),
                    DragHandle()));
            }
            List<JamEntry> entries = new List<JamEntry>(jam.Queue);
            AddDraggable(scroll, rows, (from, to) => share.MoveJamEntry(entries[from].Id, to));
        }

        private static Label QueueSection(string text)
        {
            Label label = Ui.Label(text.ToUpperInvariant(), 11, bold: true, muted: true);
            label.style.marginLeft = 8;
            label.style.marginTop = 14;
            label.style.marginBottom = 6;
            return label;
        }

        private static Label QueueEmpty(string text)
        {
            Label label = Ui.Label(text, 13, muted: true);
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.marginLeft = 8;
            label.style.marginBottom = 6;
            return label;
        }

        /// <summary>
        /// One song in the queue, laid out like a playlist's song row: drag handle, number, cover, name and artist,
        /// then play and remove. <paramref name="songId"/> is the local song, or null to show <paramref name="shared"/>'s
        /// details (a Jam song still on its way).
        /// </summary>
        private VisualElement QueueSongRow(string songId, SharedSong shared, string number, string detail, bool playing,
            Action play, Action remove, VisualElement handle)
        {
            Song song = songId != null ? controller.FindSong(songId) : null;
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

            // The drag handle must be the row's first child (see AddDraggable).
            if (handle != null)
            {
                row.Add(handle);
            }
            else
            {
                VisualElement gap = new VisualElement();
                gap.style.width = 18;
                row.Add(gap);
            }

            Label index = Ui.Label(number ?? string.Empty, 12, muted: true);
            index.style.width = 24;
            index.style.unityTextAlign = TextAnchor.MiddleRight;
            index.style.marginRight = 6;
            row.Add(index);

            VisualElement art = CoverBox(36, out Icons.IconElement placeholder);
            SetThumbnail(art, placeholder, song);
            row.Add(art);

            VisualElement text = Ui.Column();
            text.style.marginLeft = 10;
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.style.overflow = Overflow.Hidden;
            string name = song != null ? song.Name : shared?.Name ?? songId ?? "Unknown song";
            string artist = song != null ? song.Artist : shared?.Artist ?? string.Empty;
            Label title = Ui.Label(name, 14, bold: playing);
            if (playing)
            {
                title.style.color = Ui.AccentColor;
            }
            text.Add(title);
            string second = string.IsNullOrEmpty(detail) ? artist : string.IsNullOrEmpty(artist) ? detail : artist + "  ·  " + detail;
            text.Add(Ui.Label(second, 12, muted: true));
            if (play != null)
            {
                // Clicking the name plays it, like a playlist row.
                text.RegisterCallback<ClickEvent>(_ => Ui.Safe(play));
            }
            row.Add(text);

            if (play != null)
            {
                bool pause = playing && controller.IsPlaying;
                row.Add(Icons.Button(pause ? IconKind.Pause : IconKind.Play, play, pause ? "Pause" : playing ? "Play" : "Play now", 30));
            }
            if (remove != null)
            {
                row.Add(Icons.Button(IconKind.Close, remove, "Remove from the queue", 28));
            }
            return row;
        }

        private static VisualElement DragHandle()
        {
            VisualElement handle = Icons.Image(IconKind.Menu, Ui.MutedTextColor, 18);
            handle.pickingMode = PickingMode.Position;
            handle.tooltip = "Drag to reorder";
            Ui.AttachHint(handle);
            return handle;
        }

        /// <summary>
        /// Adds rows that can be reordered by dragging their handle (the row's first child). While dragging, a line
        /// shows where the row will land; <paramref name="onMove"/> gets the old and new index on release.
        /// </summary>
        private void AddDraggable(VisualElement parent, List<VisualElement> rows, Action<int, int> onMove)
        {
            VisualElement list = Ui.Column();
            parent.Add(list);
            foreach (VisualElement row in rows)
            {
                list.Add(row);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                int from = i;
                VisualElement row = rows[i];
                VisualElement handle = row.childCount > 0 ? row[0] : row;
                int target = -1;
                bool dragging = false;

                handle.RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 0)
                    {
                        return;
                    }
                    dragging = true;
                    target = from;
                    handle.CapturePointer(e.pointerId);
                    row.style.opacity = 0.6f;
                    e.StopPropagation();
                });
                handle.RegisterCallback<PointerMoveEvent>(e =>
                {
                    if (!dragging)
                    {
                        return;
                    }
                    float y = list.WorldToLocal(e.position).y;
                    target = rows.Count - 1;
                    for (int j = 0; j < rows.Count; j++)
                    {
                        Rect box = rows[j].layout;
                        if (y < box.y + box.height / 2f)
                        {
                            target = j;
                            break;
                        }
                    }
                    for (int j = 0; j < rows.Count; j++)
                    {
                        bool above = j == target && target < from;
                        bool below = j == target && target > from;
                        rows[j].style.borderTopWidth = above ? 2f : 0f;
                        rows[j].style.borderBottomWidth = below ? 2f : 0f;
                        rows[j].style.borderTopColor = Ui.AccentColor;
                        rows[j].style.borderBottomColor = Ui.AccentColor;
                    }
                });
                void Finish(int pointerId, bool apply)
                {
                    if (!dragging)
                    {
                        return;
                    }
                    dragging = false;
                    if (handle.HasPointerCapture(pointerId))
                    {
                        handle.ReleasePointer(pointerId);
                    }
                    row.style.opacity = 1f;
                    foreach (VisualElement other in rows)
                    {
                        other.style.borderTopWidth = 0f;
                        other.style.borderBottomWidth = 0f;
                    }
                    if (apply && target >= 0 && target != from)
                    {
                        Ui.Safe(() => onMove(from, target));
                        MarkDirty();
                    }
                }
                handle.RegisterCallback<PointerUpEvent>(e => Finish(e.pointerId, true));
                handle.RegisterCallback<PointerCaptureOutEvent>(e => Finish(e.pointerId, false));
            }
        }
    }
}
