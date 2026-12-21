using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PuckMusicPlayer.Import;
using Xunit;

namespace PuckMusicPlayer.Tests
{
    /// <summary>Answers requests from canned responses, by URL prefix, and records them.</summary>
    internal sealed class FakeWeb : IWebFetcher
    {
        private readonly List<KeyValuePair<string, byte[]>> responses = new List<KeyValuePair<string, byte[]>>();

        public List<string> Requests { get; } = new List<string>();

        public FakeWeb On(string urlPrefix, string body) => On(urlPrefix, Encoding.UTF8.GetBytes(body));

        public FakeWeb On(string urlPrefix, byte[] body)
        {
            responses.Add(new KeyValuePair<string, byte[]>(urlPrefix, body));
            return this;
        }

        public byte[] Get(string url)
        {
            Requests.Add(url);
            foreach (var response in responses)
            {
                if (url.StartsWith(response.Key, StringComparison.Ordinal)) return response.Value;
            }
            return null; // like a failed request
        }
    }

    public class SongInfoLookupTests
    {
        private const string Itunes = "https://itunes.apple.com/search";
        private const string Deezer = "https://api.deezer.com/search";

        private static string ItunesResult(params (string Artist, string Track, string Url, string Art)[] results) =>
            "{\"resultCount\":" + results.Length + ",\"results\":[" + string.Join(",", results.Select(r =>
                $"{{\"artistName\":\"{r.Artist}\",\"trackName\":\"{r.Track}\",\"trackViewUrl\":\"{r.Url}\",\"artworkUrl100\":\"{r.Art}\"}}")) + "]}";


        [Fact]
        public void FindsTheCoverOnItunes()
        {
            var web = new FakeWeb()
                .On(Itunes, ItunesResult(
                    ("Someone Else", "001deeper", "https://music.apple.com/x", "https://a.mzstatic.com/x/100x100bb.jpg"),
                    ("beke", "001deeper", "https://music.apple.com/us/album/1?i=2", "https://a.mzstatic.com/y/100x100bb.jpg")))
                .On("https://a.mzstatic.com/y/600x600bb.jpg", Id3Builder.Jpeg);

            SongInfo info = new SongInfoLookup(web).Find("beke", "001deeper");

            Assert.Equal(Id3Builder.Jpeg, info.CoverData);
            Assert.Equal(".jpg", info.CoverExtension);
            Assert.Equal("iTunes", info.Source);
            Assert.Equal("https://open.spotify.com/search/beke%20001deeper", info.SpotifyLink);
        }

        [Fact]
        public void FallsBackToDeezer()
        {
            var web = new FakeWeb()
                .On(Itunes, ItunesResult())
                .On(Deezer, "{\"data\":[{\"title\":\"001deeper\",\"link\":\"https://www.deezer.com/track/9\",\"artist\":{\"name\":\"beke\"},\"album\":{\"cover_xl\":\"https://cdn.deezer.com/c.jpg\"}}]}")
                .On("https://cdn.deezer.com/c.jpg", Id3Builder.Jpeg);

            SongInfo info = new SongInfoLookup(web).Find("beke", "001deeper");

            Assert.Equal("Deezer", info.Source);
            Assert.NotNull(info.CoverData);
        }

        [Fact]
        public void StillGivesASpotifySearchLinkWhenNothingIsFound()
        {
            var web = new FakeWeb(); // every request fails

            SongInfo info = new SongInfoLookup(web).Find("beke", "001deeper");

            Assert.Null(info.CoverData);
            Assert.Equal("https://open.spotify.com/search/beke%20001deeper", info.SpotifyLink);
        }

        [Fact]
        public void IgnoresResultsForOtherSongs()
        {
            var web = new FakeWeb()
                .On(Itunes, ItunesResult(("beke", "Different Song", "https://music.apple.com/x", "https://a.mzstatic.com/x/100x100bb.jpg")))
                .On(Deezer, "{\"data\":[{\"title\":\"001deeper\",\"link\":\"https://www.deezer.com/track/9\",\"artist\":{\"name\":\"Not Beke\"},\"album\":{\"cover_xl\":\"https://cdn.deezer.com/c.jpg\"}}]}")
                .On("https", Id3Builder.Jpeg);

            SongInfo info = new SongInfoLookup(web).Find("beke", "001deeper");

            Assert.Null(info.CoverData);
        }

        [Fact]
        public void SurvivesBrokenResponses()
        {
            var web = new FakeWeb().On(Itunes, "<html>rate limited</html>").On(Deezer, "{\"data\": 5}");

            SongInfo info = new SongInfoLookup(web).Find("beke", "001deeper");

            Assert.NotNull(info);
            Assert.Null(info.CoverData);
        }

        [Fact]
        public void RejectsNonImageCovers()
        {
            var web = new FakeWeb()
                .On(Itunes, ItunesResult(("beke", "001deeper", "https://music.apple.com/x", "https://a.mzstatic.com/x/100x100bb.jpg")))
                .On("https://a.mzstatic.com/", "not an image");

            Assert.Null(new SongInfoLookup(web).Find("beke", "001deeper").CoverData);
        }

        [Fact]
        public void DoesNotAskWithoutArtistAndTitle()
        {
            var web = new FakeWeb();

            Assert.Null(new SongInfoLookup(web).Find(null, "Title"));
            Assert.Null(new SongInfoLookup(web).Find("Artist", " "));
            Assert.Empty(web.Requests);
        }

        [Fact]
        public void SkipsTheCoverWhenNotWanted()
        {
            var web = new FakeWeb()
                .On(Itunes, ItunesResult(("beke", "001deeper", "https://music.apple.com/x", "https://a.mzstatic.com/x/100x100bb.jpg")));

            SongInfo info = new SongInfoLookup(web).Find("beke", "001deeper", wantCover: false);

            Assert.Null(info.CoverData);
            Assert.Empty(web.Requests);
            Assert.NotNull(info.SpotifyLink);
        }

        [Theory]
        [InlineData("beke", "001deeper", "beke", "001deeper", true)]
        [InlineData("Beke", "001 Deeper", "beke", "001deeper", true)]
        [InlineData("Daft Punk", "One More Time", "Daft Punk", "One More Time (Radio Edit feat. Romanthony)", true)]
        [InlineData("Daft Punk", "Get Lucky (feat. Pharrell Williams)", "Daft Punk, Pharrell Williams & Nile Rodgers", "Get Lucky", true)]
        [InlineData("Queen", "Bohemian Rhapsody - Remastered 2011", "Queen", "Bohemian Rhapsody", true)]
        [InlineData("Beyoncé", "Halo", "Beyonce", "Halo", true)]
        [InlineData("Artist A", "Song", "Artist B", "Song", false)]
        [InlineData("Artist", "Song", "Artist", "Song 2", false)]
        [InlineData("Black Eyed Peas", "Pump It", "The Black Eyed Peas", "Pump It", true)]
        [InlineData("The Black Eyed Peas", "I Gotta Feeling", "Black Eyed Peas", "I Gotta Feeling", true)]
        [InlineData("The Weeknd", "Blinding Lights", "Weeknd", "Blinding Lights", true)]
        [InlineData("Black Eyed Peas", "Pump It", "Black Eyed Peas", "Pump It (iTunes Originals Version)", false)]
        public void MatchesTheSameSongOnly(string artist, string title, string foundArtist, string foundTitle, bool expected)
        {
            Assert.Equal(expected, SongInfoLookup.Matches(artist, title, foundArtist, foundTitle));
        }

        [Theory]
        [InlineData("Pump It (iTunes Originals Version)", true)]
        [InlineData("Pump It - Single Version", true)]
        [InlineData("Pump It [Explicit]", true)]
        [InlineData("Pump It (Radio Edit)", true)]
        [InlineData("Pump It (Remix)", false)]
        [InlineData("Pump It (Live from Wembley)", false)]
        [InlineData("Pump It (Instrumental)", false)]
        [InlineData("Pump It - Acoustic", false)]
        [InlineData("Pump It (Originally Performed by Black Eyed Peas) [Karaoke]", false)]
        [InlineData("Pump It Louder", false)]
        [InlineData("Pump It Harder (Bonus Track)", false)]
        public void LooselyMatchesOtherVersionsOfTheSameRecording(string foundTitle, bool expected)
        {
            Assert.Equal(expected, SongInfoLookup.Matches("Black Eyed Peas", "Pump It", "Black Eyed Peas", foundTitle, loose: true));
        }

        [Fact]
        public void PrefersTheExactSongOnEitherServiceOverAVersion()
        {
            // What the services answer for Pump It: iTunes only has another version, Deezer
            // has the song under "The Black Eyed Peas".
            var web = new FakeWeb()
                .On(Itunes, ItunesResult(
                    ("Black Eyed Peas", "Pump It (iTunes Originals Version)", "https://music.apple.com/a", "https://a.mzstatic.com/originals/100x100bb.jpg"),
                    ("Tiësto & Black Eyed Peas", "Pump It Louder", "https://music.apple.com/b", "https://a.mzstatic.com/louder/100x100bb.jpg")))
                .On(Deezer, "{\"data\":[{\"title\":\"Pump It\",\"artist\":{\"name\":\"The Black Eyed Peas\"},\"album\":{\"cover_xl\":\"https://cdn.deezer.com/monkey.jpg\"}}]}")
                .On("https://cdn.deezer.com/monkey.jpg", Id3Builder.Jpeg)
                .On("https://a.mzstatic.com/", Id3Builder.Png);

            SongInfo info = new SongInfoLookup(web).Find("Black Eyed Peas", "Pump It");

            Assert.Equal("Deezer", info.Source);
            Assert.Equal(Id3Builder.Jpeg, info.CoverData);
            Assert.Equal(1, web.Requests.Count(r => r.StartsWith(Itunes, StringComparison.Ordinal)));
            Assert.Equal(1, web.Requests.Count(r => r.StartsWith(Deezer, StringComparison.Ordinal)));
        }

        [Fact]
        public void FallsBackToAnotherVersionsCover()
        {
            var web = new FakeWeb()
                .On(Itunes, ItunesResult(
                    ("Black Eyed Peas", "Pump It (Remix)", "https://music.apple.com/r", "https://a.mzstatic.com/remix/100x100bb.jpg"),
                    ("Black Eyed Peas", "Pump It (iTunes Originals Version)", "https://music.apple.com/a", "https://a.mzstatic.com/originals/100x100bb.jpg")))
                .On(Deezer, "{\"data\":[]}")
                .On("https://a.mzstatic.com/originals/600x600bb.jpg", Id3Builder.Jpeg);

            SongInfo info = new SongInfoLookup(web).Find("Black Eyed Peas", "Pump It");

            Assert.Equal("iTunes", info.Source);
            Assert.Equal(Id3Builder.Jpeg, info.CoverData);
            Assert.Equal(1, web.Requests.Count(r => r.StartsWith(Itunes, StringComparison.Ordinal)));
        }
    }

    public class SongImporterLookupTests
    {
        private sealed class SilentDecoder : IAudioDecoder
        {
            private bool done;

            public int SampleRate => 8000;

            public int Channels => 1;

            public int Read(float[] buffer, int offset, int count)
            {
                if (done) return 0;
                done = true;
                int n = Math.Min(count, 8000);
                Array.Clear(buffer, offset, n);
                return n;
            }

            public void Dispose() { }
        }

        private static (string import, string music, string staging) Dirs()
        {
            string root = TempDir.Create();
            string import = Path.Combine(root, "Import");
            Directory.CreateDirectory(import);
            return (import, Path.Combine(root, "Music"), Path.Combine(root, ".staging"));
        }

        private static FakeWeb BekeWeb() => new FakeWeb()
            .On("https://itunes.apple.com/search", "{\"results\":[{\"artistName\":\"beke\",\"trackName\":\"001deeper\",\"trackViewUrl\":\"https://music.apple.com/t\",\"artworkUrl100\":\"https://a.mzstatic.com/y/100x100bb.jpg\"}]}")
            .On("https://a.mzstatic.com/y/600x600bb.jpg", Id3Builder.Jpeg);

        [Fact]
        public void AddsTheOnlineCoverAndLinkToTheSong()
        {
            var (import, music, staging) = Dirs();
            string source = Path.Combine(import, "beke - 001deeper.mp3");
            File.WriteAllBytes(source, new byte[100]);
            var importer = new SongImporter(music, staging, _ => new SilentDecoder(), new SongInfoLookup(BekeWeb()), () => true);

            ImportResult result = importer.Import(source);

            Assert.Equal("iTunes", result.CoverSource);
            Assert.Equal(Id3Builder.Jpeg, File.ReadAllBytes(Path.Combine(result.FolderPath, "cover.jpg")));
            Assert.Equal("https://open.spotify.com/search/beke%20001deeper", result.Link);
            Assert.Contains("\"link\": \"https://open.spotify.com/search/beke%20001deeper\"", File.ReadAllText(Path.Combine(result.FolderPath, "song.json")));
        }

        [Fact]
        public void KeepsTheEmbeddedCover()
        {
            var (import, music, staging) = Dirs();
            string source = Path.Combine(import, "x.mp3");
            byte[] tag = Id3Builder.Tag(3, Id3Builder.Text(3, "TIT2", "001deeper"), Id3Builder.Text(3, "TPE1", "beke"), Id3Builder.Picture(3, 3, Id3Builder.Png));
            File.WriteAllBytes(source, tag.Concat(new byte[100]).ToArray());
            FakeWeb web = BekeWeb();
            var importer = new SongImporter(music, staging, _ => new SilentDecoder(), new SongInfoLookup(web), () => true);

            ImportResult result = importer.Import(source);

            Assert.Equal("file", result.CoverSource);
            Assert.True(File.Exists(Path.Combine(result.FolderPath, "cover.png")));
            Assert.Empty(web.Requests);
            Assert.Equal("https://open.spotify.com/search/beke%20001deeper", result.Link);
        }

        [Fact]
        public void AsksNothingWhenTheSettingIsOff()
        {
            var (import, music, staging) = Dirs();
            string source = Path.Combine(import, "beke - 001deeper.mp3");
            File.WriteAllBytes(source, new byte[100]);
            FakeWeb web = BekeWeb();
            var importer = new SongImporter(music, staging, _ => new SilentDecoder(), new SongInfoLookup(web), () => false);

            ImportResult result = importer.Import(source);

            Assert.Empty(web.Requests);
            Assert.False(result.HasCover);
            Assert.Equal("https://open.spotify.com/search/beke%20001deeper", result.Link); // needs no lookup
        }
    }

    public class SongFolderFieldTests
    {
        [Fact]
        public void SetsReadsAndRemovesAnyField()
        {
            string folder = TempDir.Create();
            File.WriteAllText(Path.Combine(folder, "song.json"), "{\n    \"artist\": \"beke\",\n    \"drop\": \"1:02\"\n}\n");

            string path = SongFolder.SetField(folder, "link", "https://open.spotify.com/track/abc?si=\"x\"");

            string json = File.ReadAllText(path);
            Assert.Equal("https://open.spotify.com/track/abc?si=\"x\"", SongFolder.ReadField(json, "link"));
            Assert.Equal("beke", SongFolder.ReadField(json, "artist"));
            Assert.Equal("1:02", SongFolder.ReadField(json, "drop"));
            Assert.Null(SongFolder.ReadField(json, "name"));
            Assert.Null(SongFolder.ReadField(SongFolder.WithField(json, "link", null), "link"));
        }
    }
}
