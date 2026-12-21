using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PuckMusicPlayer.Share;
using Xunit;

public class ShareTests
{
    private static string TempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "pmp-share-" + Path.GetRandomFileName());
        Directory.CreateDirectory(path);
        return path;
    }

    private static string MakeSong(string music, string id, string artist, string name, int audioBytes, string drop = "1:02.2", bool cover = true)
    {
        string folder = Path.Combine(music, id);
        Directory.CreateDirectory(folder);
        byte[] audio = new byte[audioBytes];
        new Random(audioBytes).NextBytes(audio);
        File.WriteAllBytes(Path.Combine(folder, "song.mp3"), audio);
        File.WriteAllText(Path.Combine(folder, "song.json"), PuckMusicPlayer.Import.SongFolder.Json(artist, name, "https://example.com/" + name, 62.2));
        if (drop == null) File.WriteAllText(Path.Combine(folder, "song.json"), PuckMusicPlayer.Import.SongFolder.Json(artist, name, null, null));
        if (cover) File.WriteAllBytes(Path.Combine(folder, "cover.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3 });
        return folder;
    }

    private static List<LocalSong> Scan(string music)
    {
        return Directory.GetDirectories(music).Select(f =>
        {
            SongInstaller.ReadJson(Path.Combine(f, "song.json"), out string artist, out string name, out _);
            return new LocalSong(Path.GetFileName(f), artist, name, f);
        }).ToList();
    }

    [Fact]
    public void SongKeysIgnoreCaseAccentsAndPunctuation()
    {
        Assert.Equal(SongKey.Of("Beyoncé", "Halo!"), SongKey.Of("beyonce", "HALO"));
        Assert.Equal(SongKey.OfId("beke - 001deeper"), SongKey.Of("Beke", "001 Deeper"));
        Assert.Null(SongKey.Of("artist", "  "));
    }

    [Fact]
    public void MatcherFindsByIdThenByTags()
    {
        LibraryMatcher matcher = new LibraryMatcher(new[]
        {
            new LocalSong("beke - 001deeper", "beke", "001deeper"),
            new LocalSong("My Folder", "Daft Punk", "One More Time"),
        });
        Assert.Equal("beke - 001deeper", matcher.Find(new SharedSong { Id = "BEKE - 001deeper" }).Id);
        Assert.Equal("My Folder", matcher.Find(new SharedSong { Id = "Daft Punk - One More Time (2)", Artist = "daft punk", Name = "One more time" }).Id);
        Assert.Equal("beke - 001deeper", matcher.Find(new SharedSong { Id = "something else", Artist = "Beke", Name = "001Deeper" }).Id);
        Assert.Null(matcher.Find(new SharedSong { Id = "Nope", Artist = "No", Name = "Pe" }));
    }

    [Fact]
    public void ShareCodeRoundTrips()
    {
        SharedPlaylist playlist = new SharedPlaylist { Name = "Goal songs ⚽" };
        playlist.Songs.Add(new SharedSong { Id = "beke - 001deeper", Artist = "beke", Name = "001deeper", Drop = "1:02.2", Link = "https://open.spotify.com/track/x" });
        playlist.Songs.Add(new SharedSong { Id = "Custom Folder", Artist = "A", Name = "B" });
        playlist.Songs.Add(new SharedSong { Id = "Only an id" });
        string code = ShareCode.Encode(playlist);
        Assert.StartsWith("PMP1-", code);
        Assert.True(ShareCode.Contains("look: " + code + " cool"));

        SharedPlaylist back = ShareCode.Decode("here you go\n" + code + "\n");
        Assert.Equal("Goal songs ⚽", back.Name);
        Assert.Equal(3, back.Songs.Count);
        Assert.Equal("beke - 001deeper", back.Songs[0].Id);
        Assert.Equal("1:02.2", back.Songs[0].Drop);
        Assert.Equal("https://open.spotify.com/track/x", back.Songs[0].Link);
        Assert.Equal("Custom Folder", back.Songs[1].Id);
        Assert.Equal("B", back.Songs[1].Name);
        Assert.Equal("Only an id", back.Songs[2].Id);
    }

    [Fact]
    public void ShareCodeIsShortEnoughToPaste()
    {
        SharedPlaylist playlist = new SharedPlaylist { Name = "Big" };
        for (int i = 0; i < 25; i++)
        {
            playlist.Songs.Add(new SharedSong { Id = "Artist " + i + " - Song title " + i, Artist = "Artist " + i, Name = "Song title " + i, Drop = "1:0" + (i % 10) });
        }
        // Discord allows 2000 characters per message.
        Assert.True(ShareCode.Encode(playlist).Length < 2000);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello there")]
    [InlineData("PMP1-")]
    [InlineData("PMP1-abc")]
    [InlineData("PMP0-bm90IGpzb24")]
    public void BadShareCodesSayWhy(string text)
    {
        FormatException e = Assert.Throws<FormatException>(() => ShareCode.Decode(text));
        Assert.False(string.IsNullOrEmpty(e.Message));
    }

    [Fact]
    public void ZipRoundTripsAndChecksCrc()
    {
        string dir = TempFolder();
        string zipPath = Path.Combine(dir, "a.zip");
        byte[] big = new byte[300000];
        new Random(1).NextBytes(big);
        File.WriteAllBytes(Path.Combine(dir, "big.bin"), big);
        using (FileStream file = File.Create(zipPath))
        using (ZipWriter zip = new ZipWriter(file))
        {
            zip.AddText("folder/ünïcode.txt", "hello");
            zip.AddFile("big.bin", Path.Combine(dir, "big.bin"));
        }
        using (ZipReader zip = ZipReader.Open(zipPath))
        {
            Assert.Equal(new[] { "folder/ünïcode.txt", "big.bin" }, zip.Entries.Select(e => e.Name));
            Assert.Equal("hello", zip.ReadText(zip.Entries[0]));
            MemoryStream copy = new MemoryStream();
            zip.Extract(zip.Entries[1], copy);
            Assert.Equal(big, copy.ToArray());
        }

        // Flip a byte of the stored data: the crc check catches it.
        byte[] raw = File.ReadAllBytes(zipPath);
        raw[raw.Length / 2] ^= 0xFF;
        File.WriteAllBytes(zipPath, raw);
        using (ZipReader zip = ZipReader.Open(zipPath))
        {
            Assert.Throws<InvalidDataException>(() => zip.Extract(zip.Entries[1], new MemoryStream()));
        }
    }

    [Fact]
    public void ZipReaderReadsZipsMadeByOtherTools()
    {
        // .NET's own ZipArchive deflates entries, like Windows' "compressed folder" does.
        string dir = TempFolder();
        string zipPath = Path.Combine(dir, "other.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("Artist - Song/song.json");
            using (var writer = new StreamWriter(entry.Open())) writer.Write(new string('x', 5000));
        }
        using (ZipReader zip = ZipReader.Open(zipPath))
        {
            Assert.Equal(8, zip.Entries[0].Method);
            Assert.Equal(new string('x', 5000), zip.ReadText(zip.Entries[0]));
        }
    }

    [Fact]
    public void PackExportAndInstall()
    {
        string root = TempFolder();
        string mine = Path.Combine(root, "mine");
        string theirs = Path.Combine(root, "theirs");
        string import = Path.Combine(root, "import");
        Directory.CreateDirectory(theirs);
        MakeSong(mine, "beke - 001deeper", "beke", "001deeper", 5000);
        MakeSong(mine, "B - Two", "B", "Two", 7000, cover: false);
        MakeSong(mine, "C - Three", "C", "Three", 9000);
        // They already have one, under a different folder name.
        MakeSong(theirs, "Three by C", "c", "three", 100);

        string zip = Path.Combine(root, SongPack.FileName("Goal: songs?"));
        Assert.Equal("Goal songs (Puck Music).zip", Path.GetFileName(zip));
        int count = SongPack.Write(zip, "Goal: songs?", new[] { "C - Three", "B - Two", "beke - 001deeper" }.Select(id => Scan(mine).Single(s => s.Id == id)));
        Assert.Equal(3, count);
        Assert.True(SongPack.LooksLikeSongs(zip));

        SongInstaller installer = new SongInstaller(theirs, Path.Combine(root, "staging"));
        PackResult result = SongPack.Install(zip, installer, new LibraryMatcher(Scan(theirs)), import);
        Assert.Equal("Goal: songs?", result.PlaylistName);
        Assert.Equal(2, result.Added);
        Assert.Equal(1, result.AlreadyHad);
        Assert.Empty(result.Problems);
        Assert.Equal(new[] { "Three by C", "B - Two", "beke - 001deeper" }, result.SongIds);
        Assert.Equal(File.ReadAllBytes(Path.Combine(mine, "beke - 001deeper", "song.mp3")), File.ReadAllBytes(Path.Combine(theirs, "beke - 001deeper", "song.mp3")));
        Assert.Contains("1:02.2", File.ReadAllText(Path.Combine(theirs, "beke - 001deeper", "song.json")));
        Assert.True(File.Exists(Path.Combine(theirs, "beke - 001deeper", "cover.jpg")));
        Assert.False(File.Exists(Path.Combine(theirs, "B - Two", "cover.jpg")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "staging")));

        // Installing the same pack again adds nothing.
        PackResult again = SongPack.Install(zip, installer, new LibraryMatcher(Scan(theirs)), import);
        Assert.Equal(0, again.Added);
        Assert.Equal(3, again.AlreadyHad);
    }

    [Fact]
    public void LooseMp3sInAZipGoToTheImporter()
    {
        string root = TempFolder();
        string zipPath = Path.Combine(root, "songs.zip");
        using (FileStream file = File.Create(zipPath))
        using (ZipWriter zip = new ZipWriter(file))
        {
            zip.AddText("Artist - One.mp3", "fake audio 1");
            zip.AddText("Artist - One.jpg", "fake cover");
            zip.AddText("album/Two.mp3", "fake audio 2");
            zip.AddText("album/Three.mp3", "fake audio 3");
            zip.AddText("../evil.mp3", "nope");
            zip.AddText("__MACOSX/._Two.mp3", "nope");
        }
        string music = Path.Combine(root, "music");
        string import = Path.Combine(root, "import");
        PackResult result = SongPack.Install(zipPath, new SongInstaller(music, Path.Combine(root, "staging")), new LibraryMatcher(null), import);
        Assert.Equal(3, result.SentToImporter);
        Assert.Equal(0, result.Added);
        Assert.Equal(new[] { "Artist - One.jpg", "Artist - One.mp3", "Three.mp3", "Two.mp3" }, Directory.GetFiles(import).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.False(File.Exists(Path.Combine(root, "evil.mp3")));
    }

    [Fact]
    public void PendingSongsResolveOnceImported()
    {
        PendingSongs pending = new PendingSongs();
        pending.Add("Chill", 2, new SharedSong { Id = "A - B", Artist = "A", Name = "B" });
        pending.Add("Chill", 2, new SharedSong { Id = "A - B", Artist = "a", Name = "b" });
        pending.Add("Gone", 0, new SharedSong { Id = "A - B", Artist = "A", Name = "B" });
        pending.Add("Chill", 3, new SharedSong { Id = "C - D", Artist = "C", Name = "D" });
        Assert.Equal(3, pending.Entries.Count);

        List<string> added = new List<string>();
        int resolved = pending.Resolve(new LibraryMatcher(new[] { new LocalSong("a - b", "A", "B") }),
            (playlist, position, id) => { if (playlist == "Gone") return false; added.Add(playlist + ":" + position + ":" + id); return true; });
        Assert.Equal(1, resolved);
        Assert.Equal(new[] { "Chill:2:a - b" }, added);
        Assert.Single(pending.Entries);

        string path = Path.Combine(TempFolder(), "share.json");
        pending.Save(path);
        PendingSongs loaded = new PendingSongs();
        loaded.Load(path, null);
        Assert.Equal("C - D", loaded.Entries.Single().Song.Id);
    }

    /// <summary>Two players joined by an in-memory link with a small send buffer, like Steam's.</summary>
    private sealed class Link : IShareTransport
    {
        public readonly Queue<(ulong to, byte[] data)> InFlight = new Queue<(ulong, byte[])>();
        public int Capacity = 300 * 1024;
        public int Used;
        public ulong From;

        public bool Send(ulong peer, byte[] message)
        {
            if (Used + message.Length > Capacity) return false;
            Used += message.Length;
            InFlight.Enqueue((peer, message));
            return true;
        }
    }

    private sealed class Pair
    {
        public double Time;
        public Link AtoB = new Link { From = 1 };
        public Link BtoA = new Link { From = 2 };
        public ShareProtocol A, B;
        public string MusicA, MusicB;

        public Pair(string root)
        {
            MusicA = Path.Combine(root, "a");
            MusicB = Path.Combine(root, "b");
            Directory.CreateDirectory(MusicA);
            Directory.CreateDirectory(MusicB);
            A = new ShareProtocol(AtoB, new SongInstaller(MusicA, Path.Combine(root, "sa")), () => new LibraryMatcher(Scan(MusicA)), () => Time) { LocalName = "Alice" };
            B = new ShareProtocol(BtoA, new SongInstaller(MusicB, Path.Combine(root, "sb")), () => new LibraryMatcher(Scan(MusicB)), () => Time) { LocalName = "Bob" };
        }

        /// <summary>Delivers everything in flight and pumps both sides, until nothing moves.</summary>
        public void Run(int maxRounds = 10000)
        {
            for (int i = 0; i < maxRounds; i++)
            {
                A.Pump();
                B.Pump();
                if (AtoB.InFlight.Count == 0 && BtoA.InFlight.Count == 0) return;
                while (AtoB.InFlight.Count > 0) { var m = AtoB.InFlight.Dequeue(); B.Receive(1, m.data); }
                while (BtoA.InFlight.Count > 0) { var m = BtoA.InFlight.Dequeue(); A.Receive(2, m.data); }
                AtoB.Used = 0;
                BtoA.Used = 0;
                Time += 0.016;
            }
            throw new Exception("Transfer never settled");
        }
    }

    private static (SharedPlaylist, List<string>) Describe(string music, params string[] ids)
    {
        SharedPlaylist playlist = new SharedPlaylist { Name = "Mix" };
        List<string> folders = new List<string>();
        foreach (string id in ids)
        {
            string folder = Path.Combine(music, id);
            playlist.Songs.Add(SongFiles.In(folder).Describe(id, includeSize: true));
            folders.Add(folder);
        }
        return (playlist, folders);
    }

    [Fact]
    public void HelloFindsPlayersWithTheMod()
    {
        Pair pair = new Pair(TempFolder());
        pair.A.SayHello(2);
        pair.Run();
        Assert.True(pair.A.HasMod(2));
        Assert.Equal("Bob", pair.A.Peers[2].Name);
        Assert.Equal("Alice", pair.B.Peers[1].Name);
    }

    [Fact]
    public void SendsOnlyTheMissingSongs()
    {
        Pair pair = new Pair(TempFolder());
        MakeSong(pair.MusicA, "A - One", "A", "One", 500000);
        MakeSong(pair.MusicA, "B - Two", "B", "Two", 70000);
        MakeSong(pair.MusicA, "C - Three", "C", "Three", 1000);
        MakeSong(pair.MusicB, "b - two", "b", "two", 10);
        pair.A.SayHello(2);
        pair.Run();

        Transfer offered = null;
        Transfer received = null;
        pair.B.Offered += t => offered = t;
        pair.B.Received += t => received = t;
        var (playlist, folders) = Describe(pair.MusicA, "A - One", "B - Two", "C - Three");
        Transfer sending = pair.A.Offer(2, playlist, folders);
        pair.Run();
        Assert.NotNull(offered);
        Assert.Equal("Alice", offered.PeerName);
        Assert.Equal(TransferState.Offered, offered.State);

        LibraryMatcher theirs = new LibraryMatcher(Scan(pair.MusicB));
        List<int> missing = Enumerable.Range(0, offered.Playlist.Songs.Count).Where(i => theirs.Find(offered.Playlist.Songs[i]) == null).ToList();
        Assert.Equal(new[] { 0, 2 }, missing);
        pair.B.Accept(offered, missing);
        pair.Run();

        Assert.Equal(TransferState.Done, sending.State);
        Assert.Equal(TransferState.Done, offered.State);
        Assert.Same(offered, received);
        Assert.Equal("A - One", received.LocalIds[0]);
        Assert.Equal("b - two", received.LocalIds[1]);
        Assert.Equal("C - Three", received.LocalIds[2]);
        Assert.Equal(File.ReadAllBytes(Path.Combine(pair.MusicA, "A - One", "song.mp3")), File.ReadAllBytes(Path.Combine(pair.MusicB, "A - One", "song.mp3")));
        Assert.True(File.Exists(Path.Combine(pair.MusicB, "C - Three", "cover.jpg")));
        Assert.Contains("1:02.2", File.ReadAllText(Path.Combine(pair.MusicB, "C - Three", "song.json")));
        Assert.Equal(1f, offered.Progress);
        Assert.Equal(2, received.SongsDone);
    }

    [Fact]
    public void PlaylistOnlyAndDecline()
    {
        Pair pair = new Pair(TempFolder());
        MakeSong(pair.MusicA, "A - One", "A", "One", 1000);
        Transfer offered = null;
        pair.B.Offered += t => offered = t;
        var (playlist, folders) = Describe(pair.MusicA, "A - One");

        Transfer first = pair.A.Offer(2, playlist, folders);
        pair.Run();
        pair.B.Decline(offered);
        pair.Run();
        Assert.Equal(TransferState.Declined, first.State);

        Transfer second = pair.A.Offer(2, playlist, folders);
        pair.Run();
        pair.B.Accept(offered, new int[0]);
        pair.Run();
        Assert.Equal(TransferState.Done, offered.State);
        Assert.Equal(TransferState.Done, second.State);
        Assert.Empty(offered.LocalIds);
        Assert.Empty(Directory.GetDirectories(pair.MusicB));
    }

    [Fact]
    public void UnansweredOffersAndStalledSendsTimeOut()
    {
        Pair pair = new Pair(TempFolder());
        MakeSong(pair.MusicA, "A - One", "A", "One", 1000);
        var (playlist, folders) = Describe(pair.MusicA, "A - One");
        Transfer sending = pair.A.Offer(2, playlist, folders);
        pair.AtoB.InFlight.Clear(); // the offer never arrives
        pair.Time += ShareProtocol.OfferTimeout + 1;
        pair.A.Pump();
        Assert.Equal(TransferState.Failed, sending.State);
        Assert.Equal("No answer", sending.Error);
    }

    [Fact]
    public void CancelMidTransferLeavesNothingBehind()
    {
        string root = TempFolder();
        Pair pair = new Pair(root);
        MakeSong(pair.MusicA, "A - One", "A", "One", 2000000);
        Transfer offered = null;
        pair.B.Offered += t => offered = t;
        var (playlist, folders) = Describe(pair.MusicA, "A - One");
        Transfer sending = pair.A.Offer(2, playlist, folders);
        pair.Run();
        pair.B.Accept(offered, new[] { 0 });
        // A few rounds only, then the receiver gives up.
        for (int i = 0; i < 3; i++)
        {
            pair.A.Pump();
            while (pair.AtoB.InFlight.Count > 0) pair.B.Receive(1, pair.AtoB.InFlight.Dequeue().data);
            while (pair.BtoA.InFlight.Count > 0) pair.A.Receive(2, pair.BtoA.InFlight.Dequeue().data);
            pair.AtoB.Used = 0;
        }
        Assert.Equal(TransferState.Sending, offered.State);
        Assert.True(offered.Progress > 0f && offered.Progress < 1f);
        pair.B.Cancel(offered);
        pair.Run();
        Assert.Equal(TransferState.Failed, sending.State);
        Assert.Equal("Cancelled", sending.Error);
        Assert.Empty(Directory.GetDirectories(pair.MusicB));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "sb")));
    }

    [Fact]
    public void RefusesFilesNobodyAskedFor()
    {
        Pair pair = new Pair(TempFolder());
        MakeSong(pair.MusicA, "A - One", "A", "One", 1000);
        Transfer offered = null;
        pair.B.Offered += t => offered = t;
        var (playlist, folders) = Describe(pair.MusicA, "A - One");
        // Claim the song is tiny: the real file is bigger than offered, so the receiver must refuse it.
        playlist.Songs[0].Size = 10;
        pair.A.Offer(2, playlist, folders);
        pair.Run();
        pair.B.Accept(offered, new[] { 0 });
        pair.Run();
        Assert.Equal(TransferState.Failed, offered.State);
        Assert.Empty(Directory.GetDirectories(pair.MusicB));
    }
}

public class ShareCoverTests
{
    private static string TempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "pmp-cover-" + Path.GetRandomFileName());
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Song(string music, string id, int bytes)
    {
        string folder = Path.Combine(music, id);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "song.mp3"), new byte[bytes]);
        int split = id.IndexOf(" - ");
        File.WriteAllText(Path.Combine(folder, "song.json"), PuckMusicPlayer.Import.SongFolder.Json(id.Substring(0, split), id.Substring(split + 3), null, null));
        return folder;
    }

    private static List<LocalSong> Scan(string music) => Directory.GetDirectories(music).Select(f =>
    {
        SongInstaller.ReadJson(Path.Combine(f, "song.json"), out string a, out string n, out _);
        return new LocalSong(Path.GetFileName(f), a, n, f);
    }).ToList();

    [Fact]
    public void ShareCodeCarriesTheCoverSong()
    {
        SharedPlaylist playlist = new SharedPlaylist { Name = "Mix", CoverSong = "B - Two" };
        playlist.Songs.Add(new SharedSong { Id = "A - One", Artist = "A", Name = "One" });
        playlist.Songs.Add(new SharedSong { Id = "B - Two", Artist = "B", Name = "Two" });
        SharedPlaylist back = ShareCode.Decode(ShareCode.Encode(playlist));
        Assert.Equal("B - Two", back.CoverSong);
        Assert.Equal(1, back.CoverSongIndex());

        playlist.CoverSong = null;
        Assert.Null(ShareCode.Decode(ShareCode.Encode(playlist)).CoverSong);
    }

    [Fact]
    public void PacksCarryTheCoverImageOrSong()
    {
        string root = TempFolder();
        string mine = Path.Combine(root, "mine"), theirs = Path.Combine(root, "theirs");
        Directory.CreateDirectory(theirs);
        Song(mine, "A - One", 100);
        Song(mine, "B - Two", 200);
        string image = Path.Combine(root, "art.png");
        File.WriteAllBytes(image, new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
        SongInstaller installer = new SongInstaller(theirs, Path.Combine(root, "staging"));

        string withImage = Path.Combine(root, "image.zip");
        SongPack.Write(withImage, "Mix", Scan(mine), coverSong: "B - Two", coverImage: image);
        PackResult result = SongPack.Install(withImage, installer, new LibraryMatcher(Scan(theirs)), Path.Combine(root, "import"));
        Assert.EndsWith(".png", result.CoverImagePath);
        Assert.Equal(File.ReadAllBytes(image), File.ReadAllBytes(result.CoverImagePath));
        Assert.Null(result.CoverSongId); // the image wins
        result.CleanUp();
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "staging")));

        string withSong = Path.Combine(root, "song.zip");
        SongPack.Write(withSong, "Mix", Scan(mine), coverSong: "B - Two");
        PackResult second = SongPack.Install(withSong, installer, new LibraryMatcher(Scan(theirs)), Path.Combine(root, "import"));
        Assert.Null(second.CoverImagePath);
        Assert.Equal("B - Two", second.CoverSongId);
    }

    private sealed class Link : IShareTransport
    {
        public readonly Queue<byte[]> InFlight = new Queue<byte[]>();
        public bool Send(ulong peer, byte[] message) { InFlight.Enqueue(message); return true; }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectSendCarriesTheCoverImage(bool withSongs)
    {
        string root = TempFolder();
        string musicA = Path.Combine(root, "a"), musicB = Path.Combine(root, "b");
        Directory.CreateDirectory(musicB);
        string folder = Song(musicA, "A - One", 3000);
        string image = Path.Combine(root, "art.jpg");
        byte[] art = new byte[100000];
        new Random(3).NextBytes(art);
        File.WriteAllBytes(image, art);

        Link ab = new Link(), ba = new Link();
        ShareProtocol a = new ShareProtocol(ab, new SongInstaller(musicA, Path.Combine(root, "sa")), () => new LibraryMatcher(Scan(musicA)), () => 0);
        ShareProtocol b = new ShareProtocol(ba, new SongInstaller(musicB, Path.Combine(root, "sb")), () => new LibraryMatcher(Scan(musicB)), () => 0);
        Transfer offered = null;
        byte[] receivedArt = null;
        b.Offered += t => offered = t;
        b.Received += t => receivedArt = t.ReceivedCoverPath == null ? null : File.ReadAllBytes(t.ReceivedCoverPath);
        void Run()
        {
            for (int i = 0; i < 1000; i++)
            {
                a.Pump(); b.Pump();
                if (ab.InFlight.Count == 0 && ba.InFlight.Count == 0) return;
                while (ab.InFlight.Count > 0) b.Receive(1, ab.InFlight.Dequeue());
                while (ba.InFlight.Count > 0) a.Receive(2, ba.InFlight.Dequeue());
            }
        }

        SharedPlaylist playlist = new SharedPlaylist { Name = "Mix" };
        playlist.Songs.Add(SongFiles.In(folder).Describe("A - One", includeSize: true));
        Transfer sending = a.Offer(2, playlist, new List<string> { folder }, image);
        Run();
        Assert.Equal(art.Length, offered.Playlist.CoverImageSize);
        b.Accept(offered, withSongs ? new[] { 0 } : new int[0]);
        Run();
        Assert.Equal(TransferState.Done, offered.State);
        Assert.Equal(TransferState.Done, sending.State);
        Assert.Equal(art, receivedArt);
        Assert.Equal(withSongs, Directory.Exists(Path.Combine(musicB, "A - One")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "sb")));
    }
}
