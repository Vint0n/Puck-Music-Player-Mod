using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Player.Core
{
    /// <summary>A named list of songs. Songs are stored by id, which is the song's folder name in Puck/Music.</summary>
    public class Playlist
    {
        public string Name { get; set; }

        public List<string> Songs { get; set; } = new List<string>();

        /// <summary>The song whose cover is the playlist's cover, by id. Null for the first song's.</summary>
        public string CoverSong { get; set; }

        /// <summary>An image chosen for the cover: a file name in the Covers folder (see <see cref="PlaylistCovers"/>). Wins over <see cref="CoverSong"/>.</summary>
        public string CoverImage { get; set; }
    }

    /// <summary>
    /// The listener's playlists, saved as playlists.json. The built-in "All songs" playlist isn't stored:
    /// it is always the whole library.
    /// </summary>
    public class PlaylistStore
    {
        public const int MaxNameLength = 40;

        private class FileContents
        {
            public int Version { get; set; } = 1;

            public List<Playlist> Playlists { get; set; } = new List<Playlist>();
        }

        private readonly List<Playlist> playlists = new List<Playlist>();

        /// <summary>Raised after any change, so the player and the panel can refresh.</summary>
        public event Action Changed;

        public IReadOnlyList<Playlist> Playlists => playlists;

        public static bool IsBuiltIn(string name)
        {
            return string.Equals(name, PlayerSettings.BuiltInPlaylistName, StringComparison.OrdinalIgnoreCase);
        }

        public Playlist Find(string name)
        {
            return playlists.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Checks a name for a new or renamed playlist. Returns null if it's fine, else the reason.</summary>
        public string ValidateName(string name, Playlist renaming = null)
        {
            name = CleanName(name);
            if (name.Length == 0)
            {
                return "Type a name first";
            }
            if (IsBuiltIn(name))
            {
                return "That name is taken by the built-in playlist";
            }
            Playlist existing = Find(name);
            if (existing != null && existing != renaming)
            {
                return "A playlist with that name already exists";
            }
            return null;
        }

        public Playlist Create(string name)
        {
            if (ValidateName(name) != null)
            {
                return null;
            }
            Playlist playlist = new Playlist { Name = CleanName(name) };
            playlists.Add(playlist);
            OnChanged();
            return playlist;
        }

        public bool Rename(Playlist playlist, string name)
        {
            if (playlist == null || ValidateName(name, playlist) != null)
            {
                return false;
            }
            playlist.Name = CleanName(name);
            OnChanged();
            return true;
        }

        public bool Delete(Playlist playlist)
        {
            if (!playlists.Remove(playlist))
            {
                return false;
            }
            OnChanged();
            return true;
        }

        public bool AddSong(Playlist playlist, string songId)
        {
            if (playlist == null || string.IsNullOrEmpty(songId) || playlist.Songs.Contains(songId))
            {
                return false;
            }
            playlist.Songs.Add(songId);
            OnChanged();
            return true;
        }

        public bool RemoveSong(Playlist playlist, string songId)
        {
            if (playlist == null || !playlist.Songs.Remove(songId))
            {
                return false;
            }
            OnChanged();
            return true;
        }

        /// <summary>Uses a song's cover as the playlist's cover. The song doesn't have to be in the playlist.</summary>
        public bool SetCoverSong(Playlist playlist, string songId)
        {
            if (playlist == null || string.IsNullOrEmpty(songId))
            {
                return false;
            }
            playlist.CoverSong = songId;
            playlist.CoverImage = null;
            OnChanged();
            return true;
        }

        /// <summary>Uses an image from the Covers folder, by file name, as the playlist's cover.</summary>
        public bool SetCoverImage(Playlist playlist, string fileName)
        {
            if (playlist == null || !PlaylistCovers.IsValidFileName(fileName))
            {
                return false;
            }
            playlist.CoverImage = fileName;
            playlist.CoverSong = null;
            OnChanged();
            return true;
        }

        /// <summary>Goes back to the first song's cover.</summary>
        public bool ClearCover(Playlist playlist)
        {
            if (playlist == null || (playlist.CoverSong == null && playlist.CoverImage == null))
            {
                return false;
            }
            playlist.CoverSong = null;
            playlist.CoverImage = null;
            OnChanged();
            return true;
        }

        /// <summary>True if any playlist uses this image, so it isn't deleted while in use.</summary>
        public bool IsCoverImageUsed(string fileName)
        {
            return playlists.Exists(p => string.Equals(p.CoverImage, fileName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Moves a song up (negative) or down (positive) in the playlist.</summary>
        public bool MoveSong(Playlist playlist, string songId, int offset)
        {
            if (playlist == null)
            {
                return false;
            }
            int from = playlist.Songs.IndexOf(songId);
            int to = from + offset;
            if (from < 0 || to < 0 || to >= playlist.Songs.Count || to == from)
            {
                return false;
            }
            playlist.Songs.RemoveAt(from);
            playlist.Songs.Insert(to, songId);
            OnChanged();
            return true;
        }

        public void Load(string path, Action<string> warn)
        {
            playlists.Clear();
            try
            {
                if (File.Exists(path))
                {
                    FileContents contents = JsonConvert.DeserializeObject<FileContents>(File.ReadAllText(path), PlayerSettings.JsonSettings);
                    foreach (Playlist playlist in contents?.Playlists ?? new List<Playlist>())
                    {
                        AddLoaded(playlist);
                    }
                }
            }
            catch (Exception e)
            {
                warn?.Invoke("Could not read " + path + ": " + e.Message);
                // Keep the broken file for the listener instead of overwriting it on the next save.
                JsonFiles.TryBackUp(path, warn);
            }
            Changed?.Invoke();
        }

        public void Save(string path)
        {
            FileContents contents = new FileContents { Playlists = playlists };
            JsonFiles.WriteAtomically(path, JsonConvert.SerializeObject(contents, PlayerSettings.JsonSettings));
        }

        private void AddLoaded(Playlist playlist)
        {
            if (playlist == null)
            {
                return;
            }
            string name = CleanName(playlist.Name);
            if (name.Length == 0 || IsBuiltIn(name) || Find(name) != null)
            {
                return;
            }
            List<string> songs = new List<string>();
            foreach (string id in playlist.Songs ?? new List<string>())
            {
                if (!string.IsNullOrEmpty(id) && !songs.Contains(id))
                {
                    songs.Add(id);
                }
            }
            playlists.Add(new Playlist
            {
                Name = name,
                Songs = songs,
                CoverSong = string.IsNullOrEmpty(playlist.CoverSong) ? null : playlist.CoverSong,
                CoverImage = PlaylistCovers.IsValidFileName(playlist.CoverImage) ? playlist.CoverImage : null,
            });
        }

        /// <summary>The name as it will be stored: trimmed and cut to <see cref="MaxNameLength"/>.</summary>
        public static string CleanName(string name)
        {
            name = (name ?? string.Empty).Trim();
            return name.Length > MaxNameLength ? name.Substring(0, MaxNameLength).TrimEnd() : name;
        }

        private void OnChanged()
        {
            Changed?.Invoke();
        }
    }
}
