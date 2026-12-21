using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PuckMusicPlayer.Import;
using Xunit;

namespace PuckMusicPlayer.Tests
{
    /// <summary>Builds ID3v2 tags byte by byte, so the tests need no audio tools.</summary>
    internal static class Id3Builder
    {
        public static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        public static readonly byte[] Png = { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 };

        public static byte[] Tag(int version, params byte[][] frames)
        {
            byte[] body = frames.SelectMany(f => f).Concat(new byte[16]).ToArray(); // plus padding
            var header = new List<byte> { (byte)'I', (byte)'D', (byte)'3', (byte)version, 0, 0 };
            header.AddRange(SyncSafe(body.Length));
            return header.Concat(body).ToArray();
        }

        public static byte[] Text(int version, string id, string value, byte encoding = 3)
        {
            byte[] text = encoding == 1
                ? new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes(value)).ToArray()
                : encoding == 0 ? Encoding.GetEncoding(28591).GetBytes(value) : Encoding.UTF8.GetBytes(value);
            return Frame(version, id, new[] { encoding }.Concat(text).ToArray());
        }

        public static byte[] Picture(int version, byte type, byte[] image)
        {
            var data = new List<byte> { 0 };
            if (version == 2) data.AddRange(Encoding.ASCII.GetBytes("JPG"));
            else { data.AddRange(Encoding.ASCII.GetBytes("image/jpeg")); data.Add(0); }
            data.Add(type);
            data.AddRange(Encoding.ASCII.GetBytes("desc"));
            data.Add(0);
            data.AddRange(image);
            return Frame(version, version == 2 ? "PIC" : "APIC", data.ToArray());
        }

        private static byte[] Frame(int version, string id, byte[] data)
        {
            var frame = new List<byte>(Encoding.ASCII.GetBytes(id));
            if (version == 2)
            {
                frame.Add((byte)(data.Length >> 16)); frame.Add((byte)(data.Length >> 8)); frame.Add((byte)data.Length);
            }
            else
            {
                frame.AddRange(version == 4 ? SyncSafe(data.Length) : BigEndian(data.Length));
                frame.Add(0); frame.Add(0);
            }
            frame.AddRange(data);
            return frame.ToArray();
        }

        private static byte[] SyncSafe(int n) =>
            new[] { (byte)((n >> 21) & 0x7F), (byte)((n >> 14) & 0x7F), (byte)((n >> 7) & 0x7F), (byte)(n & 0x7F) };

        private static byte[] BigEndian(int n) => new[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n };
    }

    public class Id3ReaderTests
    {
        private static AudioTags Read(byte[] bytes) => Id3Reader.Read(new MemoryStream(bytes.Concat(new byte[200]).ToArray()));

        [Theory]
        [InlineData(3)]
        [InlineData(4)]
        public void ReadsTitleArtistAndCover(int version)
        {
            byte[] tag = Id3Builder.Tag(version,
                Id3Builder.Text(version, "TIT2", "001deeper"),
                Id3Builder.Text(version, "TPE1", "beke"),
                Id3Builder.Picture(version, 3, Id3Builder.Jpeg));

            AudioTags tags = Read(tag);

            Assert.Equal("001deeper", tags.Title);
            Assert.Equal("beke", tags.Artist);
            Assert.Equal(Id3Builder.Jpeg, tags.CoverData);
            Assert.Equal(".jpg", tags.CoverExtension);
        }

        [Fact]
        public void ReadsId3v22()
        {
            byte[] tag = Id3Builder.Tag(2,
                Id3Builder.Text(2, "TT2", "Old Song", encoding: 0),
                Id3Builder.Text(2, "TP1", "Old Artist", encoding: 0),
                Id3Builder.Picture(2, 3, Id3Builder.Png));

            AudioTags tags = Read(tag);

            Assert.Equal("Old Song", tags.Title);
            Assert.Equal("Old Artist", tags.Artist);
            Assert.Equal(".png", tags.CoverExtension);
        }

        [Fact]
        public void ReadsUtf16Text()
        {
            byte[] tag = Id3Builder.Tag(3, Id3Builder.Text(3, "TIT2", "Café ☕", encoding: 1));

            Assert.Equal("Café ☕", Read(tag).Title);
        }

        [Fact]
        public void PrefersTheFrontCover()
        {
            byte[] tag = Id3Builder.Tag(3,
                Id3Builder.Picture(3, 0, Id3Builder.Png),   // "other"
                Id3Builder.Picture(3, 3, Id3Builder.Jpeg),  // front cover
                Id3Builder.Picture(3, 4, Id3Builder.Png));  // back cover

            Assert.Equal(Id3Builder.Jpeg, Read(tag).CoverData);
        }

        [Fact]
        public void IgnoresPicturesPuckCannotLoad()
        {
            byte[] gif = Encoding.ASCII.GetBytes("GIF89a....");
            byte[] tag = Id3Builder.Tag(3, Id3Builder.Picture(3, 3, gif));

            Assert.Null(Read(tag).CoverData);
        }

        [Fact]
        public void FallsBackToId3v1()
        {
            var v1 = new byte[128];
            Encoding.ASCII.GetBytes("TAG").CopyTo(v1, 0);
            Encoding.ASCII.GetBytes("V1 Title").CopyTo(v1, 3);
            Encoding.ASCII.GetBytes("V1 Artist").CopyTo(v1, 33);
            byte[] file = new byte[500].Concat(v1).ToArray();

            AudioTags tags = Id3Reader.Read(new MemoryStream(file));

            Assert.Equal("V1 Title", tags.Title);
            Assert.Equal("V1 Artist", tags.Artist);
        }

        [Fact]
        public void SurvivesATruncatedTag()
        {
            byte[] tag = Id3Builder.Tag(3, Id3Builder.Text(3, "TIT2", "Fine"), Id3Builder.Picture(3, 3, Id3Builder.Jpeg));
            byte[] cut = tag.Take(tag.Length - 30).ToArray();

            AudioTags tags = Id3Reader.Read(new MemoryStream(cut));

            Assert.Null(tags.CoverData);
        }

        [Fact]
        public void NoTagsGivesNulls()
        {
            AudioTags tags = Id3Reader.Read(new MemoryStream(new byte[1000]));

            Assert.Null(tags.Title);
            Assert.Null(tags.Artist);
            Assert.Null(tags.CoverData);
        }
    }

    public class SongFolderTests
    {
        [Theory]
        [InlineData("beke", "001deeper", "x.mp3", "beke - 001deeper")]
        [InlineData(null, "Only Title", "x.mp3", "Only Title")]
        [InlineData(null, null, "My File.mp3", "My File")]
        [InlineData("AC/DC", "Back: In \"Black\"?", "x.mp3", "AC DC - Back In Black")]
        [InlineData("Artist", "Ends with dot...", "x.mp3", "Artist - Ends with dot")]
        [InlineData(null, "CON", "x.mp3", "_CON")]
        [InlineData(null, null, "???.mp3", "Song")]
        public void BuildsSafeNames(string artist, string title, string file, string expected)
        {
            Assert.Equal(expected, SongFolder.BaseName(artist, title, file));
        }

        [Fact]
        public void NamesFitTheSyncLimit()
        {
            string name = SongFolder.BaseName("Ünïcödé Ärtist", new string('é', 80), "x.mp3");

            Assert.True(Encoding.UTF8.GetByteCount(name) <= SongFolder.MaxIdBytes);
            Assert.StartsWith("Ünïcödé Ärtist - éé", name);
        }

        [Fact]
        public void TruncationDoesNotSplitSurrogatePairs()
        {
            string emoji = string.Concat(Enumerable.Repeat("🏒", 30)); // 4 bytes each

            string cut = SongFolder.TruncateUtf8(emoji, 61);

            Assert.Equal(15 * 2, cut.Length);
            Assert.True(Encoding.UTF8.GetByteCount(cut) <= 61);
        }

        [Fact]
        public void NumbersDuplicates()
        {
            string dir = TempDir.Create();
            Directory.CreateDirectory(Path.Combine(dir, "Song"));
            Directory.CreateDirectory(Path.Combine(dir, "Song (2)"));

            Assert.Equal("Song (3)", SongFolder.UniqueName(dir, "Song"));
            Assert.Equal("Other", SongFolder.UniqueName(dir, "Other"));
        }

        [Fact]
        public void NumberedDuplicatesStayWithinTheLimit()
        {
            string dir = TempDir.Create();
            string longName = new string('a', SongFolder.MaxIdBytes);
            Directory.CreateDirectory(Path.Combine(dir, longName));

            string unique = SongFolder.UniqueName(dir, longName);

            Assert.EndsWith(" (2)", unique);
            Assert.True(Encoding.UTF8.GetByteCount(unique) <= SongFolder.MaxIdBytes);
        }

        [Theory]
        [InlineData("beke - 001deeper.mp3", "beke", "001deeper")]
        [InlineData("just a title.mp3", null, "just a title")]
        [InlineData("A - B - C.mp3", "A", "B - C")]
        [InlineData("Black Eyed Peas \u2013 I Gotta Feeling (Lyrics)_320k.mp3", "Black Eyed Peas", "I Gotta Feeling")]
        public void GuessesFromFileNames(string file, string artist, string title)
        {
            SongFolder.GuessFromFileName(file, out string a, out string t);

            Assert.Equal(artist, a);
            Assert.Equal(title, t);
        }

        [Theory]
        [InlineData("Joji - Slow Dancing In The Dark Lyrics_320k", "Joji - Slow Dancing In The Dark")]
        [InlineData("Tiffany Day - AMERICAN GIRL Lyric Video_320k", "Tiffany Day - AMERICAN GIRL")]
        [InlineData("Kesha - Die Young Lyrics_320k", "Kesha - Die Young")]
        [InlineData("Avicii - Levels (Official Video) [HD]", "Avicii - Levels")]
        [InlineData("Daft_Punk_-_One_More_Time_128kbps", "Daft Punk - One More Time")]
        [InlineData("Artist - Song (Official Music Video)", "Artist - Song")]
        [InlineData("Artist - Song - Official Audio", "Artist - Song")]
        [InlineData("Buggles - Video Killed the Radio Star", "Buggles - Video Killed the Radio Star")]
        [InlineData("Lyrics", "Lyrics")]
        [InlineData("beke - 001deeper", "beke - 001deeper")]
        [InlineData("Black Eyed Peas \u2013 I Gotta Feeling (Lyrics)_320k", "Black Eyed Peas - I Gotta Feeling")]
        [InlineData("Artist\u2014Song", "Artist - Song")]
        [InlineData("Jay-Z - Song", "Jay-Z - Song")]
        public void CleansDownloadedFileNames(string name, string expected)
        {
            Assert.Equal(expected, SongFolder.CleanDownloadName(name));
        }

        [Theory]
        [InlineData(62.23, "1:02.2")]
        [InlineData(0, "0:00.0")]
        [InlineData(59.96, "1:00.0")]
        [InlineData(125.5, "2:05.5")]
        public void FormatsDrops(double seconds, string expected)
        {
            Assert.Equal(expected, SongFolder.FormatDrop(seconds));
        }

        [Fact]
        public void WritesPuckStyleJson()
        {
            string json = SongFolder.Json("beke", "001 \"deeper\"", null, 62.2);

            Assert.Equal("{\n    \"artist\": \"beke\",\n    \"name\": \"001 \\\"deeper\\\"\",\n    \"drop\": \"1:02.2\"\n}\n", json);
        }

        [Fact]
        public void ReplacesAnExistingDrop()
        {
            string json = "{\n    \"artist\": \"beke\",\n    \"drop\": \"1:02\",\n    \"link\": \"https://x\"\n}";

            Assert.Equal("{\n    \"artist\": \"beke\",\n    \"drop\": \"0:45.5\",\n    \"link\": \"https://x\"\n}", SongFolder.WithDrop(json, 45.5));
        }

        [Fact]
        public void AddsAMissingDrop()
        {
            Assert.Equal("{\n    \"name\": \"a\",\n    \"drop\": \"0:10.0\"\n}", SongFolder.WithDrop("{\n    \"name\": \"a\"\n}", 10));
            Assert.Equal("{\n    \"drop\": \"0:10.0\"\n}", SongFolder.WithDrop("{}", 10));
        }

        [Theory]
        [InlineData("{\n    \"name\": \"a\",\n    \"drop\": \"1:02\"\n}", "{\n    \"name\": \"a\"\n}")]
        [InlineData("{\n    \"drop\": \"1:02\",\n    \"name\": \"a\"\n}", "{\n    \"name\": \"a\"\n}")]
        [InlineData("{\"drop\": 62}", "{}")]
        [InlineData("{\n    \"name\": \"a\"\n}", "{\n    \"name\": \"a\"\n}")]
        public void RemovesTheDrop(string json, string expected)
        {
            Assert.Equal(expected, SongFolder.WithDrop(json, null));
        }

        [Fact]
        public void SetDropRenamesTheJsonSoPuckReloadsTheSong()
        {
            string folder = TempDir.Create();
            File.WriteAllText(Path.Combine(folder, "song.json"), "{\n    \"name\": \"a\",\n    \"link\": \"https://x\"\n}");

            string first = SongFolder.SetDrop(folder, 30);
            string second = SongFolder.SetDrop(folder, 40);

            Assert.Equal("info.json", Path.GetFileName(first));
            Assert.Equal("song.json", Path.GetFileName(second));
            Assert.Single(Directory.GetFiles(folder, "*.json"));
            Assert.Equal("{\n    \"name\": \"a\",\n    \"link\": \"https://x\",\n    \"drop\": \"0:40.0\"\n}", File.ReadAllText(second));
        }

        [Fact]
        public void SetDropCreatesJsonWhenMissing()
        {
            string folder = Path.Combine(TempDir.Create(), "My Song");
            Directory.CreateDirectory(folder);

            string path = SongFolder.SetDrop(folder, 12);

            Assert.Equal("{\n    \"name\": \"My Song\",\n    \"drop\": \"0:12.0\"\n}\n", File.ReadAllText(path));
        }

        [Fact]
        public void JsonLeavesOutMissingFields()
        {
            Assert.Equal("{\n    \"name\": \"Title\"\n}\n", SongFolder.Json(null, "Title", "", null));
        }
    }

    public class SongImporterTests
    {
        /// <summary>A decoder over a fixed buffer, standing in for mp3 decoding.</summary>
        private sealed class FakeDecoder : IAudioDecoder
        {
            private readonly float[] samples;
            private int position;

            public FakeDecoder(float[] samples, int rate, int channels)
            {
                this.samples = samples;
                SampleRate = rate;
                Channels = channels;
            }

            public int SampleRate { get; }

            public int Channels { get; }

            public int Read(float[] buffer, int offset, int count)
            {
                int n = Math.Min(count, samples.Length - position);
                Array.Copy(samples, position, buffer, offset, n);
                position += n;
                return n;
            }

            public void Dispose() { }
        }

        private static float[] SongWithDropAt(int rate, double dropSeconds, double totalSeconds)
        {
            var samples = new float[(int)(rate * totalSeconds)];
            for (int i = 0; i < samples.Length; i++)
            {
                double t = (double)i / rate;
                samples[i] = t < dropSeconds ? 0.02f * (float)Math.Sin(2 * Math.PI * 3000 * t) : 0.6f * (float)Math.Sin(2 * Math.PI * 55 * t);
            }
            return samples;
        }

        private static (string import, string music, string staging) Dirs()
        {
            string root = TempDir.Create();
            string import = Path.Combine(root, "Import");
            Directory.CreateDirectory(import);
            return (import, Path.Combine(root, "Music"), Path.Combine(root, ".staging"));
        }

        [Fact]
        public void ImportsATaggedMp3IntoASongFolder()
        {
            var (import, music, staging) = Dirs();
            string source = Path.Combine(import, "track01.mp3");
            byte[] tag = Id3Builder.Tag(3,
                Id3Builder.Text(3, "TIT2", "001deeper"),
                Id3Builder.Text(3, "TPE1", "beke"),
                Id3Builder.Picture(3, 3, Id3Builder.Jpeg));
            byte[] fileBytes = tag.Concat(new byte[1000]).ToArray();
            File.WriteAllBytes(source, fileBytes);
            var importer = new SongImporter(music, staging, _ => new FakeDecoder(SongWithDropAt(8000, 30, 70), 8000, 1));

            ImportResult result = importer.Import(source);

            string folder = Path.Combine(music, "beke - 001deeper");
            Assert.Equal("beke - 001deeper", result.SongId);
            Assert.Equal(folder, result.FolderPath);
            Assert.Equal(fileBytes, File.ReadAllBytes(Path.Combine(folder, "song.mp3")));
            Assert.Equal(Id3Builder.Jpeg, File.ReadAllBytes(Path.Combine(folder, "cover.jpg")));
            string json = File.ReadAllText(Path.Combine(folder, "song.json"));
            Assert.Contains("\"artist\": \"beke\"", json);
            Assert.Contains("\"name\": \"001deeper\"", json);
            Assert.Contains("\"drop\": \"0:30.0\"", json);
            Assert.InRange(result.DropSeconds.Value, 29.7, 30.3);
            Assert.False(File.Exists(source));
            Assert.Empty(Directory.GetDirectories(staging));
        }

        [Fact]
        public void UsesTheFileNameAndASideCoverWithoutTags()
        {
            var (import, music, staging) = Dirs();
            string source = Path.Combine(import, "Some Artist - Some Song.ogg");
            File.WriteAllBytes(source, new byte[100]);
            File.WriteAllBytes(Path.Combine(import, "Some Artist - Some Song.png"), Id3Builder.Png);
            var importer = new SongImporter(music, staging, _ => new FakeDecoder(new float[8000 * 3], 8000, 1));

            ImportResult result = importer.Import(source);

            Assert.Equal("Some Artist - Some Song", result.SongId);
            Assert.True(File.Exists(Path.Combine(result.FolderPath, "song.ogg")));
            Assert.True(File.Exists(Path.Combine(result.FolderPath, "cover.png")));
            Assert.Null(result.DropSeconds);
            Assert.DoesNotContain("drop", File.ReadAllText(Path.Combine(result.FolderPath, "song.json")));
            Assert.Empty(Directory.GetFiles(import));
        }

        [Fact]
        public void KeepsBothSongsWhenNamesClash()
        {
            var (import, music, staging) = Dirs();
            Directory.CreateDirectory(Path.Combine(music, "Same"));
            string source = Path.Combine(import, "Same.mp3");
            File.WriteAllBytes(source, new byte[100]);
            var importer = new SongImporter(music, staging, _ => new FakeDecoder(new float[8000], 8000, 1));

            Assert.Equal("Same (2)", importer.Import(source).SongId);
        }

        [Fact]
        public void LeavesTheFileAndMusicFolderAloneWhenDecodingFails()
        {
            var (import, music, staging) = Dirs();
            string source = Path.Combine(import, "broken.mp3");
            File.WriteAllBytes(source, new byte[100]);
            var importer = new SongImporter(music, staging, _ => null);

            Assert.Throws<InvalidDataException>(() => importer.Import(source));
            Assert.True(File.Exists(source));
            Assert.False(Directory.Exists(music) && Directory.GetDirectories(music).Length > 0);
        }

        [Theory]
        [InlineData("a.mp3", true)]
        [InlineData("a.MP3", true)]
        [InlineData("a.ogg", true)]
        [InlineData("a.wav", false)]
        [InlineData("a.mp3.part", false)]
        public void RecognisesAudioFiles(string file, bool expected)
        {
            Assert.Equal(expected, SongImporter.IsAudioFile(file));
        }
    }

    internal static class TempDir
    {
        public static string Create()
        {
            string path = Path.Combine(Path.GetTempPath(), "pmp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
