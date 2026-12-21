using System;
using System.IO;
using PuckMusicPlayer.Player.Audio;

namespace PuckMusicPlayer.Import
{
    /// <summary>Decodes an audio file to interleaved float samples.</summary>
    public interface IAudioDecoder : IDisposable
    {
        int SampleRate { get; }

        int Channels { get; }

        /// <summary>Fills <paramref name="buffer"/> with samples; returns how many, 0 at the end.</summary>
        int Read(float[] buffer, int offset, int count);
    }

    public sealed class ImportResult
    {
        public string SongId { get; set; }

        public string FolderPath { get; set; }

        public string Artist { get; set; }

        public string Title { get; set; }

        public double? DropSeconds { get; set; }

        public bool HasCover { get; set; }

        /// <summary>Where the cover came from: "file", "image next to it", "iTunes", "Deezer", or null for none.</summary>
        public string CoverSource { get; set; }

        /// <summary>The Spotify (search) link written to song.json, or null.</summary>
        public string Link { get; set; }

        /// <summary>Integrated loudness in LUFS, for volume normalisation, or null for silence.</summary>
        public double? Lufs { get; set; }

        /// <summary>Sample peak in dBFS, or null for silence.</summary>
        public double? PeakDb { get; set; }

        /// <summary>The song's audio file in the Music folder.</summary>
        public string AudioPath { get; set; }

    }

    /// <summary>
    /// Turns one audio file into a Puck song folder:
    /// Music/&lt;Artist - Title&gt;/song.mp3, song.json (artist, name, drop) and cover.jpg/png.
    /// The folder is built in a staging folder and moved into Music in one step, so the
    /// game never sees a half-written song.
    /// </summary>
    public sealed class SongImporter
    {
        public static readonly string[] AudioExtensions = { ".mp3", ".ogg" };

        private static readonly string[] SideCoverExtensions = { ".jpg", ".jpeg", ".png" };

        private readonly string musicDirectory;
        private readonly string stagingDirectory;
        private readonly Func<string, IAudioDecoder> openDecoder;
        private readonly SongInfoLookup lookup;
        private readonly Func<bool> lookUpOnline;

        /// <param name="lookup">Finds missing covers and Spotify links online; null to never look anything up.</param>
        /// <param name="lookUpOnline">Asked before each import, so the setting can change at any time.</param>
        public SongImporter(string musicDirectory, string stagingDirectory, Func<string, IAudioDecoder> openDecoder,
            SongInfoLookup lookup = null, Func<bool> lookUpOnline = null)
        {
            this.lookup = lookup;
            this.lookUpOnline = lookUpOnline ?? (() => true);
            this.musicDirectory = musicDirectory ?? throw new ArgumentNullException(nameof(musicDirectory));
            this.stagingDirectory = stagingDirectory ?? throw new ArgumentNullException(nameof(stagingDirectory));
            this.openDecoder = openDecoder ?? throw new ArgumentNullException(nameof(openDecoder));
        }

        public static bool IsAudioFile(string path)
        {
            string extension = Path.GetExtension(path);
            foreach (string audio in AudioExtensions)
            {
                if (string.Equals(extension, audio, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Imports <paramref name="sourcePath"/> and deletes it once the song is in place.
        /// Throws if the file can't be decoded, so the caller can leave it where it is.
        /// </summary>
        public ImportResult Import(string sourcePath)
        {
            if (!IsAudioFile(sourcePath)) throw new ArgumentException("Not an mp3 or ogg file: " + sourcePath);

            string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
            AudioTags tags = extension == ".mp3" ? Id3Reader.Read(sourcePath) : new AudioTags();

            SongFolder.GuessFromFileName(sourcePath, out string guessedArtist, out string guessedTitle);
            string title = tags.Title ?? guessedTitle;
            string artist = tags.Artist ?? (tags.Title == null ? guessedArtist : null);

            AudioAnalysis analysis = Analyze(sourcePath);
            double? drop = analysis.DropSeconds;

            byte[] cover = tags.CoverData;
            string coverExtension = tags.CoverExtension;
            string coverSource = cover != null ? "file" : null;
            string sideCover = FindSideCover(sourcePath);
            if (cover == null && sideCover != null)
            {
                cover = File.ReadAllBytes(sideCover);
                coverExtension = Id3Reader.ImageExtension(cover);
                if (coverExtension == null) cover = null;
                else coverSource = "image next to it";
            }

            string link = null;
            if (lookup != null && lookUpOnline())
            {
                SongInfo info = cover == null ? lookup.Find(artist, title, wantCover: true, wantLink: false) : null;
                if (info != null)
                {
                    if (cover == null && info.CoverData != null)
                    {
                        cover = info.CoverData;
                        coverExtension = info.CoverExtension;
                        coverSource = info.Source;
                    }
                }
            }
            // A Spotify search link needs no lookup, so every song with an artist and title gets one.
            if (!string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(title))
            {
                link = SongInfoLookup.SpotifySearchLink(artist, title);
            }

            Directory.CreateDirectory(musicDirectory);
            string id = SongFolder.UniqueName(musicDirectory, SongFolder.BaseName(artist, title, sourcePath));
            string destination = Path.Combine(musicDirectory, id);
            string json = SongFolder.Json(artist, title, link, drop);

            // Build the folder elsewhere and move it in whole. Directory.Move can't cross
            // drives, so when Music is on another drive (Puck's --musicPath) the folder is
            // built in place instead, with the audio file renamed into place last: until
            // then Puck sees a folder without audio and skips it.
            bool sameDrive = SameRoot(stagingDirectory, musicDirectory);
            string building = sameDrive ? Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N")) : destination;
            Directory.CreateDirectory(building);
            try
            {
                string audioPath = Path.Combine(building, "song" + extension);
                string partialAudio = audioPath + ".part";
                File.Copy(sourcePath, partialAudio);
                File.WriteAllText(Path.Combine(building, "song.json"), json);
                if (cover != null) File.WriteAllBytes(Path.Combine(building, "cover" + coverExtension), cover);
                File.Move(partialAudio, audioPath);

                if (sameDrive) Directory.Move(building, destination);

                TryDelete(sourcePath);
                if (sideCover != null) TryDelete(sideCover);

                return new ImportResult
                {
                    SongId = id,
                    FolderPath = destination,
                    Artist = artist,
                    Title = title,
                    DropSeconds = drop,
                    Lufs = analysis.Lufs,
                    PeakDb = analysis.PeakDb,
                    HasCover = cover != null,
                    CoverSource = coverSource,
                    Link = link,
                    AudioPath = Path.Combine(destination, "song" + extension),
                };
            }
            catch
            {
                TryDeleteDirectory(building);
                throw;
            }
        }

        /// <summary>Decodes the whole file and returns its biggest drop, or null if it has none.</summary>
        public double? DetectDrop(string audioPath)
        {
            return Analyze(audioPath).DropSeconds;
        }

        /// <summary>What one decode of a song tells: its drop and its loudness.</summary>
        public struct AudioAnalysis
        {
            public double? DropSeconds;
            public double? Lufs;
            public double? PeakDb;
        }

        /// <summary>Decodes the whole file once, finding the drop and measuring the loudness.</summary>
        public AudioAnalysis Analyze(string audioPath)
        {
            using (IAudioDecoder decoder = openDecoder(audioPath))
            {
                if (decoder == null || decoder.SampleRate <= 0 || decoder.Channels <= 0)
                {
                    throw new InvalidDataException("Could not decode " + Path.GetFileName(audioPath));
                }
                var detector = new DropDetector(decoder.SampleRate, decoder.Channels);
                var meter = new LoudnessMeter(decoder.SampleRate, decoder.Channels);
                var buffer = new float[decoder.SampleRate * decoder.Channels];
                int read;
                while ((read = decoder.Read(buffer, 0, buffer.Length)) > 0)
                {
                    detector.Add(buffer, 0, read);
                    meter.Add(buffer, 0, read);
                }
                return new AudioAnalysis { DropSeconds = detector.FindDrop(), Lufs = meter.IntegratedLufs, PeakDb = meter.PeakDb };
            }
        }

        /// <summary>An image next to the audio file with the same name, e.g. "song.jpg" for "song.mp3".</summary>
        private static string FindSideCover(string audioPath)
        {
            string stem = Path.Combine(Path.GetDirectoryName(audioPath) ?? ".", Path.GetFileNameWithoutExtension(audioPath));
            foreach (string extension in SideCoverExtensions)
            {
                if (File.Exists(stem + extension)) return stem + extension;
            }
            return null;
        }

        private static bool SameRoot(string a, string b)
        {
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
