using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PuckMusicPlayer.Import;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>The drop editor under a song row: type a time, use the playing position, detect it again, or clear it.</summary>
    internal partial class PlayerPanel
    {
        /// <summary>The song whose drop editor is open under its row, or null.</summary>
        private string editingDropSongId;
        private TextField dropField;

        /// <summary>What is typed in the drop box, kept so a redraw (a new song, a pause) doesn't wipe it. Null until typed.</summary>
        private string dropText;
        private string dropMessage;
        private bool dropMessageIsError;

        /// <summary>The song whose drop is being detected on a background thread, or null. Main thread only.</summary>
        private string detectingDropSongId;

        /// <summary>A finished detection's message, handed from the worker thread to Update().</summary>
        private DropResult finishedDetection;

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
                dropText = null;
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
            dropField.name = "DropField";
            dropField.value = dropText ?? (song.DropPosition.HasValue ? SongFolder.FormatDrop(song.DropPosition.Value) : string.Empty);
            // Once something is typed, a redraw puts the caret back instead of selecting it all for the next key to replace.
            dropField.selectAllOnFocus = dropText == null;
            dropField.RegisterValueChangedCallback(e => dropText = e.newValue);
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
            Ui.AttachHint(now);
            row.Add(now);

            bool detecting = detectingDropSongId != null;
            Button auto = Ui.Button(string.Equals(detectingDropSongId, song.Id, StringComparison.Ordinal) ? "DETECTING..." : "AUTO-DETECT", () => DetectDrop(song), size: 11);
            auto.SetEnabled(!detecting);
            row.Add(auto);

            Button clear = Ui.Button("CLEAR", () => SaveDrop(song, null), size: 11);
            clear.SetEnabled(song.DropPosition.HasValue);
            clear.tooltip = "Without a drop, the song isn't used for goal music";
            Ui.AttachHint(clear);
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
                dropText = null; // Show the saved value, not what was typed.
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
    }
}
