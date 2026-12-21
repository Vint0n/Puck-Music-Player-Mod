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
            ScrollView scroll = Ui.ScrollView();
            scroll.name = "Queue";
            scroll.style.marginLeft = 20;
            scroll.style.marginRight = 20;
            scroll.style.marginTop = 12;
            scroll.style.marginBottom = 12;
            content.Add(scroll);

            JamSession jam = share?.Jam;
            if (jam != null && jam.InJam)
            {
                scroll.Add(JamCard(jam));
                RenderJamQueue(scroll, jam);
                return;
            }

            scroll.Add(QueueHeading("Now playing"));
            Song now = controller.NowPlaying;
            scroll.Add(now != null
                ? QueueRow(MusicController.DisplayName(now), controller.Queue.IsPlayingQueued ? "From your queue" : null, null, null, null, highlight: true)
                : EmptyNote("Nothing is playing."));

            IReadOnlyList<string> upNext = controller.Queue.UpNext;
            if (upNext.Count > 0)
            {
                VisualElement heading = Ui.Row();
                Label title = QueueHeading("Next in queue");
                title.style.flexGrow = 1;
                heading.Add(title);
                Button clear = Ui.Button("CLEAR", () => { controller.Queue.ClearUpNext(); MarkDirty(); }, false, 11);
                heading.Add(clear);
                scroll.Add(heading);
                List<VisualElement> rows = new List<VisualElement>();
                for (int i = 0; i < upNext.Count; i++)
                {
                    int position = i;
                    rows.Add(QueueRow(SongName(upNext[i]), null,
                        () => controller.PlayFromQueue(true, position),
                        () => controller.RemoveFromQueue(true, position),
                        DragHandle()));
                }
                AddDraggable(scroll, rows, (from, to) => controller.MoveInQueue(true, from, to));
            }

            string source = PlaylistStore.IsBuiltIn(controller.Settings.ActivePlaylist) ? "All songs" : controller.Settings.ActivePlaylist;
            List<string> upcoming = controller.Queue.Upcoming;
            scroll.Add(QueueHeading("Next from " + source + (controller.Settings.Shuffle ? " (shuffled)" : "")));
            if (upcoming.Count == 0)
            {
                scroll.Add(EmptyNote(controller.Settings.Loop == LoopMode.Off
                    ? "That's the end of the playlist."
                    : controller.Settings.Shuffle ? "The playlist starts again in a new shuffled order." : "The playlist starts again from the top."));
                return;
            }
            List<VisualElement> upcomingRows = new List<VisualElement>();
            for (int i = 0; i < upcoming.Count && i < MaxUpcomingRows; i++)
            {
                int position = i;
                upcomingRows.Add(QueueRow(SongName(upcoming[i]), null,
                    () => controller.PlayFromQueue(false, position),
                    () => controller.RemoveFromQueue(false, position),
                    DragHandle()));
            }
            AddDraggable(scroll, upcomingRows, (from, to) => controller.MoveInQueue(false, from, to));
            if (upcoming.Count > MaxUpcomingRows)
            {
                scroll.Add(EmptyNote("And " + (upcoming.Count - MaxUpcomingRows) + " more."));
            }
        }

        private void RenderJamQueue(VisualElement scroll, JamSession jam)
        {
            scroll.Add(QueueHeading("Jam queue"));
            if (jam.Queue.Count == 0)
            {
                scroll.Add(EmptyNote("The queue is empty. Use Add to queue on any song to queue it for everyone."));
                return;
            }
            List<VisualElement> rows = new List<VisualElement>();
            foreach (JamEntry entry in jam.Queue)
            {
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
                string detail = (owner != null ? "Added by " + owner : "Added by someone who left") + (local == null ? "  ·  getting it..." : "");
                string name = local != null && controller.FindSong(local) != null ? SongName(local) : entry.Song.DisplayName;
                rows.Add(QueueRow(name, detail,
                    local != null ? (Action)(() => share.PlayJamEntry(id)) : null,
                    () => share.RemoveJamEntry(id),
                    DragHandle(), highlight: id == jam.NowEntry));
            }
            List<JamEntry> entries = new List<JamEntry>(jam.Queue);
            AddDraggable(scroll, rows, (from, to) => share.MoveJamEntry(entries[from].Id, to));
        }

        private string SongName(string id)
        {
            Song song = controller.FindSong(id);
            return song != null ? MusicController.DisplayName(song) : id;
        }

        private static Label QueueHeading(string text)
        {
            Label label = Ui.Label(text, 14, bold: true);
            label.style.marginTop = 12;
            label.style.marginBottom = 6;
            return label;
        }

        private static VisualElement QueueRow(string name, string detail, Action play, Action remove, VisualElement handle, bool highlight = false)
        {
            VisualElement row = Ui.Row();
            Ui.SetPadding(row.style, 6f);
            row.style.marginBottom = 2;
            Ui.SetRadius(row.style, 6f);
            row.style.backgroundColor = highlight ? Ui.Overlay(0.10f) : Ui.Overlay(0.03f);
            if (handle != null)
            {
                row.Add(handle);
            }
            VisualElement text = Ui.Column();
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.style.marginLeft = 6;
            text.pickingMode = PickingMode.Ignore;
            Label title = Ui.Label(name, 13, bold: highlight);
            if (highlight)
            {
                title.style.color = Ui.AccentColor;
            }
            text.Add(title);
            if (!string.IsNullOrEmpty(detail))
            {
                text.Add(Ui.Label(detail, 11, muted: true));
            }
            row.Add(text);
            if (play != null)
            {
                row.Add(Icons.Button(IconKind.Play, play, "Play now", 28));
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
