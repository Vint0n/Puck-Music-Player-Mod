using System;
using System.Collections.Generic;
using PuckMusicPlayer.Import;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The importer's parts of the panel: the Add songs page, its section in Settings, the trash button on song rows, and the
    /// open-folder action. Owned by the importer; PlayerPanel.cs only calls these hooks.
    /// </summary>
    internal partial class PlayerPanel
    {
        private const string LookUpOnlineName = "Find missing covers and Spotify links online";
        private const string LookUpOnlineDescription =
            "When an imported song has no album art, look it up on iTunes and Deezer by its artist and title, and add a Spotify link to the song.";

        /// <summary>The import history version the Add songs page last drew, to redraw only on changes.</summary>
        private int drawnImportsVersion = -1;

        /// <summary>The removed-songs version the tab last drew.</summary>
        private int drawnRemovedVersion = -1;

        /// <summary>The button that was clicked once and now asks to confirm (see ConfirmButton).</summary>
        private string confirmKey;

        /// <summary>When that question lapses, in Time.realtimeSinceStartup.</summary>
        private float confirmUntil;

        private const float ConfirmSeconds = 4f;

        private static readonly Color DangerColor = new Color(0.8f, 0.25f, 0.22f, 1f);

        partial void OpenImportFolder()
        {
            ImportService.OpenImportFolder();
        }

        partial void RenderImportSettings(VisualElement container)
        {
            bool on = ImportSettings.LookUpOnline;
            container.Add(ToggleRow(LookUpOnlineName, LookUpOnlineDescription, on, () =>
            {
                ImportSettings.LookUpOnline = !on;
                MarkDirty();
            }));
        }

        partial void RenderImportTab(VisualElement container)
        {
            ScrollView scroll = Ui.ScrollView();
            scroll.name = "Import";
            container.Add(scroll);

            // Folder
            VisualElement folder = Ui.Column();
            folder.style.paddingLeft = 8;
            folder.style.paddingTop = 8;
            folder.style.paddingBottom = 8;
            folder.style.paddingRight = 8;
            folder.style.marginBottom = 8;
            folder.style.backgroundColor = Ui.SurfaceColor;
            Ui.SetRadius(folder.style, 6f);
            folder.Add(Ui.Label("Add songs", 14, bold: true));
            Label how = Ui.Label("Drop .mp3 or .ogg files into the import folder, even while you play. Each one becomes a song with its "
                + "name, artist, cover, Spotify link and drop filled in, and shows up in All songs a few seconds later.", 12, muted: true);
            how.style.whiteSpace = WhiteSpace.Normal;
            how.style.marginBottom = 6;
            folder.Add(how);
            VisualElement folderRow = Ui.Row();
            Label path = Ui.Label(ImportService.ImportFolderPath, 11, muted: true);
            path.style.flexGrow = 1;
            path.style.flexShrink = 1;
            path.style.whiteSpace = WhiteSpace.Normal;
            folderRow.Add(path);
            folderRow.Add(Ui.Button("Open import folder", OpenImportFolder, selected: true));
            folder.Add(folderRow);
            scroll.Add(folder);

            // Online lookup
            scroll.Add(ToggleRow(LookUpOnlineName, LookUpOnlineDescription, ImportSettings.LookUpOnline, () =>
            {
                ImportSettings.LookUpOnline = !ImportSettings.LookUpOnline;
                MarkDirty();
            }));

            VisualElement library = Ui.Row();
            library.style.paddingLeft = 8;
            library.style.paddingTop = 8;
            library.style.paddingBottom = 8;
            library.style.marginBottom = 8;
            library.style.backgroundColor = Ui.SurfaceColor;
            Ui.SetRadius(library.style, 6f);
            VisualElement libraryText = Ui.Column();
            libraryText.style.flexGrow = 1;
            libraryText.style.flexShrink = 1;
            libraryText.Add(Ui.Label("Songs you already have", 14, bold: true));
            Label libraryDetail = Ui.Label("Look up covers and Spotify links for songs in your Music folder that are missing them. "
                + "Takes a few seconds a song, in the background.", 12, muted: true);
            libraryDetail.style.whiteSpace = WhiteSpace.Normal;
            libraryText.Add(libraryDetail);
            library.Add(libraryText);
            bool finding = ImportService.IsFindingMissingInfo;
            Button find = Ui.Button(finding ? "Looking up..." : "Find missing", () =>
            {
                ImportService.FindMissingInfoForLibrary(ImportService.ResolveMusicDirectory());
                MarkDirty();
            });
            find.SetEnabled(!finding);
            library.Add(find);
            scroll.Add(library);

            // Recent imports
            scroll.Add(Ui.Label("Recent imports", 14, bold: true));
            string current = ImportService.CurrentlyImporting;
            if (current != null)
            {
                scroll.Add(ImportRecordRow(DateTime.Now, current, "Importing: reading tags, finding the drop, looking up the cover...", true, busy: true));
            }
            List<ImportService.ImportRecord> records = ImportService.RecentImports();
            if (records.Count == 0 && current == null)
            {
                scroll.Add(EmptyNote("Nothing imported since the game started."));
            }
            foreach (ImportService.ImportRecord record in records)
            {
                scroll.Add(ImportRecordRow(record.Time, record.FileName, record.Message, record.Succeeded, busy: false));
            }

            RenderRemovedSongs(scroll);

            // Redraw while this tab is showing and imports or removals change. The scheduler
            // pauses when the tab's elements are removed, so this costs nothing on other tabs.
            drawnImportsVersion = ImportService.RecentImportsVersion;
            drawnRemovedVersion = ImportService.Remover.Version;
            scroll.schedule.Execute(() =>
            {
                if (ImportService.RecentImportsVersion != drawnImportsVersion || ImportService.Remover.Version != drawnRemovedVersion)
                {
                    drawnImportsVersion = ImportService.RecentImportsVersion;
                    drawnRemovedVersion = ImportService.Remover.Version;
                    MarkDirty();
                }
            }).Every(500);
        }

        partial void RenderSongRowExtras(VisualElement row, Song song)
        {
            row.Add(RemoveButton(song.Id));
        }

        /// <summary>
        /// The trash button for a song row. The first click turns it into a red "Click again",
        /// and a second click within a few seconds moves the song's folder to the
        /// removed-songs bin, where it can be restored for a week.
        /// </summary>
        private VisualElement RemoveButton(string songId)
        {
            if (ImportService.Remover.IsPending(songId))
            {
                Button waiting = Ui.Button("Removing...", () => { }, size: 11);
                waiting.tooltip = "This song is playing. It will be removed from your files as soon as it stops.";
                waiting.SetEnabled(false);
                return waiting;
            }
            string key = "remove:" + songId;
            if (IsConfirming(key))
            {
                Button confirm = ConfirmButton(key, "Click again to remove", "Click again to remove", () =>
                {
                    ImportService.RemoveSong(songId);
                    Thumbnails.Clear();
                });
                confirm.tooltip = "Click again to remove this song from your files. You can restore it from Add songs for a week.";
                return confirm;
            }
            return Icons.Button(IconKind.Trash, () =>
            {
                confirmKey = key;
                confirmUntil = Time.realtimeSinceStartup + ConfirmSeconds;
                MarkDirty();
            }, "Remove from your files", 28);
        }

        private bool IsConfirming(string key)
        {
            return confirmKey == key && Time.realtimeSinceStartup < confirmUntil;
        }

        /// <summary>
        /// A button that asks before doing something it can't easily undo: the first click
        /// shows <paramref name="confirmText"/> in red, and a second click within a few
        /// seconds runs <paramref name="action"/>. Only one button asks at a time.
        /// </summary>
        private Button ConfirmButton(string key, string text, string confirmText, Action action)
        {
            bool confirming = IsConfirming(key);
            Button button = Ui.Button(confirming ? confirmText : text, () =>
            {
                if (IsConfirming(key))
                {
                    confirmKey = null;
                    action();
                }
                else
                {
                    confirmKey = key;
                    confirmUntil = Time.realtimeSinceStartup + ConfirmSeconds;
                }
                MarkDirty();
            }, size: 11);
            if (confirming)
            {
                button.style.backgroundColor = DangerColor;
                // Go back to the plain button once the question lapses.
                button.schedule.Execute(() =>
                {
                    if (confirmKey == key) confirmKey = null;
                    MarkDirty();
                }).ExecuteLater((long)(ConfirmSeconds * 1000) + 50);
            }
            return button;
        }

        private void RenderRemovedSongs(VisualElement container)
        {
            List<RemovedSong> removed;
            IReadOnlyList<string> pending;
            try
            {
                removed = ImportService.Remover.List();
                pending = ImportService.Remover.Pending;
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not list removed songs: " + e.Message);
                return;
            }

            VisualElement header = Ui.Row();
            header.style.marginTop = 12;
            Label title = Ui.Label("Removed songs", 14, bold: true);
            title.style.flexGrow = 1;
            header.Add(title);
            if (removed.Count > 0)
            {
                Button empty = ConfirmButton("empty-bin", "Delete all", "Click again to delete all",
                    () => ImportService.DeleteRemovedForGood(null));
                empty.tooltip = "Delete every removed song's files now, instead of after a week";
                header.Add(empty);
            }
            container.Add(header);

            Label note = Ui.Label("Removed songs stay here for " + (int)SongRemover.KeepFor.TotalDays
                + " days in case you change your mind, then their files are deleted.", 12, muted: true);
            note.style.whiteSpace = WhiteSpace.Normal;
            note.style.marginBottom = 4;
            container.Add(note);

            foreach (string songId in pending)
            {
                VisualElement row = RemovedRow(songId, "Will be removed when it stops playing");
                string id = songId;
                row.Add(Ui.Button("Keep", () =>
                {
                    ImportService.Remover.CancelPending(id);
                    MarkDirty();
                }, size: 11));
                container.Add(row);
            }
            if (removed.Count == 0 && pending.Count == 0)
            {
                container.Add(EmptyNote("No removed songs."));
            }
            foreach (RemovedSong song in removed)
            {
                VisualElement row = RemovedRow(song.DisplayName, "Removed " + song.RemovedUtc.ToLocalTime().ToString("MMM d, HH:mm"));
                string binName = song.BinName;
                Button restore = Ui.Button("Restore", () =>
                {
                    ImportService.RestoreSong(binName);
                    Thumbnails.Clear();
                    MarkDirty();
                }, selected: true, size: 11);
                restore.tooltip = "Put this song back in your Music folder";
                row.Add(restore);
                Button delete = ConfirmButton("delete:" + binName, "Delete", "Click again to delete",
                    () => ImportService.DeleteRemovedForGood(binName));
                delete.tooltip = "Delete this song's files for good";
                delete.style.marginLeft = 4;
                row.Add(delete);
                container.Add(row);
            }
        }

        private static VisualElement RemovedRow(string name, string detail)
        {
            VisualElement row = Ui.Row();
            row.style.paddingLeft = 8;
            row.style.paddingTop = 4;
            row.style.paddingBottom = 4;
            row.style.paddingRight = 4;
            row.style.marginBottom = 2;
            row.style.alignItems = Align.Center;
            VisualElement text = Ui.Column();
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.Add(Ui.Label(name, 13, bold: true));
            text.Add(Ui.Label(detail, 11, muted: true));
            row.Add(text);
            return row;
        }

        private static VisualElement ImportRecordRow(DateTime time, string fileName, string message, bool succeeded, bool busy)
        {
            VisualElement row = Ui.Column();
            row.style.paddingLeft = 8;
            row.style.paddingTop = 4;
            row.style.paddingBottom = 4;
            row.style.marginBottom = 2;
            Ui.SetRadius(row.style, 4f);
            row.style.backgroundColor = busy ? new Color(Ui.AccentColor.r, Ui.AccentColor.g, Ui.AccentColor.b, 0.2f) : Color.clear;

            VisualElement top = Ui.Row();
            Label name = Ui.Label(fileName, 13, bold: true);
            name.style.flexGrow = 1;
            name.style.flexShrink = 1;
            top.Add(name);
            top.Add(Ui.Label(time.ToString("HH:mm"), 11, muted: true));
            row.Add(top);

            Label detail = Ui.Label(message, 12, muted: succeeded);
            if (!succeeded)
            {
                detail.style.color = Ui.ErrorTextColor;
            }
            detail.style.whiteSpace = WhiteSpace.Normal;
            row.Add(detail);
            return row;
        }
    }
}
