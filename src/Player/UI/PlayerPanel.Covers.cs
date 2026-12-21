using System;
using System.Collections.Generic;
using System.IO;
using PuckMusicPlayer.Player.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// Playlist covers: which image a playlist shows, and the picker under the playlist header where you
    /// choose a song's cover or an image of your own.
    /// </summary>
    internal partial class PlayerPanel
    {
        private const int MaxCoverChoices = 60;

        private bool pickingCover;
        private string coverMessage;
        private bool coverMessageIsError;

        /// <summary>The playlist the file picker was opened for, so the answer lands on it even if you moved on or renamed it.</summary>
        private Playlist filePickerPlaylist;

        /// <summary>
        /// The image a playlist shows: its chosen image, else its chosen song's cover, else the first song's
        /// cover that exists. Null for none.
        /// </summary>
        private string PlaylistCoverPath(Playlist playlist, IReadOnlyList<string> ids)
        {
            if (playlist != null)
            {
                string image = PlaylistCovers.PathOf(playlist.CoverImage);
                if (image != null)
                {
                    return image;
                }
                Song chosen = playlist.CoverSong != null ? controller.FindSong(playlist.CoverSong) : null;
                if (chosen != null && chosen.HasCoverFile)
                {
                    return chosen.CoverFilePath;
                }
            }
            for (int i = 0; i < ids.Count && i < 50; i++)
            {
                Song song = controller.FindSong(ids[i]);
                if (song != null && song.HasCoverFile)
                {
                    return song.CoverFilePath;
                }
            }
            return null;
        }

        private void ToggleCoverPicker()
        {
            pickingCover = !pickingCover;
            coverMessage = null;
            MarkDirty();
        }

        private VisualElement CoverPicker(Playlist playlist, List<string> ids)
        {
            VisualElement picker = Ui.Column();
            picker.style.flexShrink = 0;
            picker.style.marginLeft = 8;
            picker.style.marginRight = 8;
            picker.style.marginBottom = 12;
            Ui.SetPadding(picker.style, 12f);
            picker.style.backgroundColor = new Color(1f, 1f, 1f, 0.04f);
            Ui.SetRadius(picker.style, 8f);

            VisualElement top = Ui.Row();
            top.Add(Ui.Label("Playlist cover", 14, bold: true));
            top.Add(Ui.Spacer());
            top.Add(Icons.Button(IconKind.Close, ToggleCoverPicker, "Close", 28));
            picker.Add(top);

            bool usingDefault = playlist.CoverImage == null && playlist.CoverSong == null;
            VisualElement buttons = Ui.Row();
            buttons.style.flexWrap = Wrap.Wrap;
            buttons.style.marginTop = 6;
            if (FilePicker.IsSupported)
            {
                Button choose = Ui.Button(FilePicker.IsOpen ? "Choosing..." : "Choose an image...", () => ChooseCoverFile(playlist), true, 12);
                choose.SetEnabled(!FilePicker.IsOpen);
                buttons.Add(choose);
            }
            buttons.Add(Ui.Button("Open covers folder", OpenCoversFolder, false, 12));
            buttons.Add(Ui.Button("Use the first song's", () => SetPlaylistCover(playlist, null, null), usingDefault, 12));
            foreach (VisualElement button in buttons.Children())
            {
                button.style.marginBottom = 4;
            }
            picker.Add(buttons);

            Label help = Ui.Label(FilePicker.IsSupported
                ? "Pick a png or jpg up to 4 MB, or one of the covers below. Images you put in the covers folder show up here too."
                : "Put a png or jpg (up to 4 MB) in the covers folder and it shows up below, or pick a song's cover.", 11, muted: true);
            help.style.whiteSpace = WhiteSpace.Normal;
            help.style.marginTop = 4;
            picker.Add(help);

            if (!string.IsNullOrEmpty(coverMessage))
            {
                Label message = Ui.Label(coverMessage, 12);
                message.style.color = coverMessageIsError ? Ui.ErrorTextColor : Ui.MutedTextColor;
                message.style.whiteSpace = WhiteSpace.Normal;
                message.style.marginTop = 6;
                picker.Add(message);
            }

            // Covers of the playlist's songs, each once.
            List<(string Path, Action Pick, bool Selected, string Hint)> songCovers = new List<(string, Action, bool, string)>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in ids)
            {
                Song song = controller.FindSong(id);
                if (song == null || !song.HasCoverFile || !seen.Add(song.CoverFilePath))
                {
                    continue;
                }
                string songId = song.Id;
                bool selected = playlist.CoverImage == null && string.Equals(playlist.CoverSong, songId, StringComparison.Ordinal);
                songCovers.Add((song.CoverFilePath, () => SetPlaylistCover(playlist, songId, null), selected, song.Name));
                if (songCovers.Count >= MaxCoverChoices)
                {
                    break;
                }
            }
            if (songCovers.Count > 0)
            {
                picker.Add(CoverGridTitle("From this playlist's songs"));
                picker.Add(CoverGrid(songCovers));
            }

            // Images in the covers folder, newest first.
            List<(string Path, Action Pick, bool Selected, string Hint)> images = new List<(string, Action, bool, string)>();
            foreach (string file in StoredCoverFiles())
            {
                string name = Path.GetFileName(file);
                bool selected = string.Equals(playlist.CoverImage, name, StringComparison.OrdinalIgnoreCase);
                images.Add((file, () => SetPlaylistCover(playlist, null, file), selected, null));
            }
            if (images.Count > 0)
            {
                picker.Add(CoverGridTitle("Your images"));
                picker.Add(CoverGrid(images));
            }
            if (songCovers.Count == 0 && images.Count == 0)
            {
                Label none = Ui.Label("No covers to pick from yet. Songs without covers can't be used.", 12, muted: true);
                none.style.marginTop = 8;
                picker.Add(none);
            }
            return picker;
        }

        private static Label CoverGridTitle(string text)
        {
            Label title = Ui.Label(text.ToUpperInvariant(), 11, bold: true, muted: true);
            title.style.marginTop = 12;
            title.style.marginBottom = 6;
            return title;
        }

        private VisualElement CoverGrid(List<(string Path, Action Pick, bool Selected, string Hint)> covers)
        {
            VisualElement grid = Ui.Row();
            grid.style.flexWrap = Wrap.Wrap;
            grid.style.alignItems = Align.FlexStart;
            foreach ((string path, Action pick, bool selected, string hint) in covers)
            {
                VisualElement frame = new VisualElement();
                frame.style.marginRight = 8;
                frame.style.marginBottom = 8;
                Ui.SetPadding(frame.style, 2f);
                Ui.SetRadius(frame.style, 8f);
                Ui.SetBorder(frame.style, 2f, selected ? Ui.AccentColor : Color.clear);
                VisualElement box = CoverBox(64, out Icons.IconElement placeholder);
                SetThumbnail(box, placeholder, path);
                frame.Add(box);
                frame.tooltip = selected ? (hint != null ? hint + "  ·  in use" : "In use") : hint;
                if (!string.IsNullOrEmpty(frame.tooltip))
                {
                    Ui.AttachHint(frame);
                }
                frame.RegisterCallback<PointerEnterEvent>(_ =>
                {
                    if (!selected)
                    {
                        Ui.SetBorder(frame.style, 2f, new Color(1f, 1f, 1f, 0.3f));
                    }
                });
                frame.RegisterCallback<PointerLeaveEvent>(_ => Ui.SetBorder(frame.style, 2f, selected ? Ui.AccentColor : Color.clear));
                frame.RegisterCallback<ClickEvent>(_ => Ui.Safe(pick));
                grid.Add(frame);
            }
            return grid;
        }

        /// <summary>The png and jpg files in the covers folder, newest first.</summary>
        private static List<string> StoredCoverFiles()
        {
            List<string> files = new List<string>();
            try
            {
                if (PlaylistCovers.Folder != null && Directory.Exists(PlaylistCovers.Folder))
                {
                    foreach (string file in Directory.GetFiles(PlaylistCovers.Folder))
                    {
                        if (PlaylistCovers.IsValidFileName(Path.GetFileName(file)))
                        {
                            files.Add(file);
                        }
                    }
                    files.Sort((a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
                    if (files.Count > MaxCoverChoices)
                    {
                        files.RemoveRange(MaxCoverChoices, files.Count - MaxCoverChoices);
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not list the covers folder: " + e.Message);
            }
            return files;
        }

        /// <summary>
        /// Sets a playlist's cover to a song's cover, an image file (copied into the covers folder if it isn't
        /// there yet), or, with both null, back to the first song's.
        /// </summary>
        private void SetPlaylistCover(Playlist playlist, string songId, string imagePath)
        {
            if (playlist == null || controller.Playlists.Find(playlist.Name) != playlist)
            {
                return;
            }
            if (imagePath != null)
            {
                // An image already in the covers folder is used as it is; anything else is copied in.
                string error = null;
                string fileName = IsInCoversFolder(imagePath) ? Path.GetFileName(imagePath) : PlaylistCovers.Import(imagePath, out error);
                if (fileName == null || !controller.Playlists.SetCoverImage(playlist, fileName))
                {
                    ShowCoverMessage(error ?? "That image can't be used.", true);
                    return;
                }
                Thumbnails.Forget(PlaylistCovers.PathOf(fileName));
            }
            else if (songId != null)
            {
                controller.Playlists.SetCoverSong(playlist, songId);
            }
            else
            {
                controller.Playlists.ClearCover(playlist);
            }
            ShowCoverMessage(null, false);
        }

        private static bool IsInCoversFolder(string path)
        {
            try
            {
                return PlaylistCovers.Folder != null && PlaylistCovers.IsValidFileName(Path.GetFileName(path))
                    && string.Equals(Path.GetFullPath(Path.GetDirectoryName(path)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        Path.GetFullPath(PlaylistCovers.Folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void ChooseCoverFile(Playlist playlist)
        {
            if (FilePicker.Open("Choose a cover for " + playlist.Name))
            {
                filePickerPlaylist = playlist;
                ShowCoverMessage("Choose an image in the window that opened. It may be behind the game: Alt+Tab to it.", false);
            }
            else
            {
                ShowCoverMessage("The file picker didn't open. Put the image in the covers folder instead, then pick it below.", true);
                OpenCoversFolder();
            }
        }

        /// <summary>Picks up the file picker's answer, from Update.</summary>
        private void PollCoverPicker()
        {
            if (!FilePicker.TryTakeResult(out string path, out string error))
            {
                return;
            }
            Playlist playlist = filePickerPlaylist;
            filePickerPlaylist = null;
            if (error != null)
            {
                ShowCoverMessage(error + " Put the image in the covers folder instead, then pick it below.", true);
            }
            else if (path == null)
            {
                ShowCoverMessage(null, false);
            }
            else if (playlist == null || controller.Playlists.Find(playlist.Name) != playlist)
            {
                ShowCoverMessage("That playlist was deleted while you were choosing, so the image wasn't used.", true);
            }
            else
            {
                SetPlaylistCover(playlist, null, path);
            }
        }

        private void OpenCoversFolder()
        {
            try
            {
                string path = PlaylistCovers.Folder;
                if (path == null)
                {
                    return;
                }
                Directory.CreateDirectory(path);
                if (Application.platform == RuntimePlatform.WindowsPlayer)
                {
                    // Explorer copes with spaces and brackets in the path that file:// URLs trip on.
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
                }
                else
                {
                    Application.OpenURL(new Uri(path + Path.DirectorySeparatorChar).AbsoluteUri);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not open the covers folder: " + e.Message);
            }
        }

        private void ShowCoverMessage(string message, bool isError)
        {
            coverMessage = message;
            coverMessageIsError = isError;
            MarkDirty();
        }
    }
}
