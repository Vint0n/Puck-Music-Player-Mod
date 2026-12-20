using System;
using System.Collections.Generic;
using PuckMusicPlayer.Import;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The importer's parts of the panel: the IMPORT tab, its row in SETTINGS, and the
    /// open-folder action. Owned by the importer; PlayerPanel.cs only calls these hooks.
    /// </summary>
    internal partial class PlayerPanel
    {
        private const string LookUpOnlineName = "Find missing covers and Spotify links online";
        private const string LookUpOnlineDescription =
            "When an imported song has no album art, look it up on iTunes and Deezer by its artist and title, and add a Spotify link to the song.";

        /// <summary>The import history version the IMPORT tab last drew, to redraw only on changes.</summary>
        private int drawnImportsVersion = -1;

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
            folderRow.Add(Ui.Button("OPEN IMPORT FOLDER", OpenImportFolder, selected: true));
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
            Button find = Ui.Button(finding ? "LOOKING UP..." : "FIND MISSING", () =>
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

            // Redraw while this tab is showing and imports change. The scheduler pauses
            // when the tab's elements are removed, so this costs nothing on other tabs.
            drawnImportsVersion = ImportService.RecentImportsVersion;
            scroll.schedule.Execute(() =>
            {
                if (ImportService.RecentImportsVersion != drawnImportsVersion)
                {
                    drawnImportsVersion = ImportService.RecentImportsVersion;
                    MarkDirty();
                }
            }).Every(500);
        }

        private static VisualElement ImportRecordRow(DateTime time, string fileName, string message, bool succeeded, bool busy)
        {
            VisualElement row = Ui.Column();
            row.style.paddingLeft = 8;
            row.style.paddingTop = 4;
            row.style.paddingBottom = 4;
            row.style.marginBottom = 2;
            Ui.SetRadius(row.style, 4f);
            row.style.backgroundColor = busy ? new Color(0.25f, 0.55f, 1f, 0.2f) : Color.clear;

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
