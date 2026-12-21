using System;
using System.IO;
using System.Security.Cryptography;

namespace PuckMusicPlayer.Player.Core
{
    /// <summary>
    /// Images chosen as playlist covers. Each is copied into the Covers folder under a name made from its
    /// contents, so the same picture is stored once however many playlists use it, and playlists.json only
    /// holds the file name.
    /// </summary>
    public static class PlaylistCovers
    {
        public const long MaxBytes = 4 * 1024 * 1024;

        /// <summary>The Covers folder (MusicPlayer/Covers). Set when the player starts.</summary>
        public static string Folder { get; set; }

        /// <summary>True for a bare file name of a png or jpg, with no folder in it.</summary>
        public static bool IsValidFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || fileName != Path.GetFileName(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || fileName.StartsWith(".", StringComparison.Ordinal))
            {
                return false;
            }
            string extension = Path.GetExtension(fileName).ToLowerInvariant();
            return extension == ".png" || extension == ".jpg" || extension == ".jpeg";
        }

        /// <summary>The full path of a stored cover, or null if it isn't there.</summary>
        public static string PathOf(string fileName)
        {
            if (Folder == null || !IsValidFileName(fileName))
            {
                return null;
            }
            string path = Path.Combine(Folder, fileName);
            return File.Exists(path) ? path : null;
        }

        /// <summary>
        /// Copies a png or jpg into the Covers folder. Returns the stored file name, or null with the reason
        /// in <paramref name="error"/>.
        /// </summary>
        public static string Import(string sourcePath, out string error)
        {
            error = null;
            try
            {
                if (Folder == null)
                {
                    error = "The player hasn't started yet.";
                    return null;
                }
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                {
                    error = "That file doesn't exist.";
                    return null;
                }
                if (new FileInfo(sourcePath).Length > MaxBytes)
                {
                    error = "That image is over 4 MB. Pick a smaller one.";
                    return null;
                }
                byte[] bytes = File.ReadAllBytes(sourcePath);
                string extension = ImageExtension(bytes);
                if (extension == null)
                {
                    error = "Covers can be png or jpg images.";
                    return null;
                }
                return Store(bytes, extension);
            }
            catch (Exception e)
            {
                error = "Couldn't copy the image: " + e.Message;
                return null;
            }
        }

        /// <summary>Stores image bytes, such as a cover received with a shared playlist. Returns the file name, or null if they aren't a png or jpg.</summary>
        public static string Import(byte[] bytes, out string error)
        {
            error = null;
            try
            {
                if (Folder == null)
                {
                    error = "The player hasn't started yet.";
                    return null;
                }
                string extension = bytes != null && bytes.Length <= MaxBytes ? ImageExtension(bytes) : null;
                if (extension == null)
                {
                    error = "Covers can be png or jpg images up to 4 MB.";
                    return null;
                }
                return Store(bytes, extension);
            }
            catch (Exception e)
            {
                error = "Couldn't save the image: " + e.Message;
                return null;
            }
        }

        /// <summary>Deletes a stored cover. Call only once no playlist uses it.</summary>
        public static void Delete(string fileName)
        {
            string path = PathOf(fileName);
            if (path == null)
            {
                return;
            }
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // In use or already gone: it's only a few hundred kilobytes, so leave it.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>".png" or ".jpg" from the file's first bytes, or null for anything else.</summary>
        public static string ImageExtension(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 8)
            {
                return null;
            }
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            {
                return ".png";
            }
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            {
                return ".jpg";
            }
            return null;
        }

        private static string Store(byte[] bytes, string extension)
        {
            string name;
            using (SHA256 sha = SHA256.Create())
            {
                name = BitConverter.ToString(sha.ComputeHash(bytes), 0, 8).Replace("-", string.Empty).ToLowerInvariant() + extension;
            }
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, name);
            if (!File.Exists(path))
            {
                string temporary = path + ".tmp";
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, path);
            }
            return name;
        }
    }
}
