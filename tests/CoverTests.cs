using System.IO;
using PuckMusicPlayer.Player.Core;
using Xunit;

[Collection("Covers")]
public class CoverTests
{
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
    private static readonly byte[] Jpg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 9 };

    private static string TempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "pmp-covers-" + Path.GetRandomFileName());
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void ImportCopiesImagesOnceByContent()
    {
        string root = TempFolder();
        PlaylistCovers.Folder = Path.Combine(root, "Covers");
        string source = Path.Combine(root, "My Cover.PNG");
        File.WriteAllBytes(source, Png);

        string name = PlaylistCovers.Import(source, out string error);
        Assert.Null(error);
        Assert.EndsWith(".png", name);
        Assert.Equal(20, name.Length);
        Assert.Equal(Png, File.ReadAllBytes(PlaylistCovers.PathOf(name)));
        Assert.Equal(name, PlaylistCovers.Import(Png, out _));
        Assert.Single(Directory.GetFiles(PlaylistCovers.Folder));

        Assert.EndsWith(".jpg", PlaylistCovers.Import(Jpg, out _));
        PlaylistCovers.Delete(name);
        Assert.Null(PlaylistCovers.PathOf(name));
    }

    [Fact]
    public void ImportRefusesOtherFiles()
    {
        string root = TempFolder();
        PlaylistCovers.Folder = Path.Combine(root, "Covers");
        string text = Path.Combine(root, "notes.png");
        File.WriteAllText(text, "not really an image");
        Assert.Null(PlaylistCovers.Import(text, out string error));
        Assert.NotNull(error);
        Assert.Null(PlaylistCovers.Import(Path.Combine(root, "missing.png"), out error));
        Assert.NotNull(error);
        Assert.Null(PlaylistCovers.Import(new byte[PlaylistCovers.MaxBytes + 1], out error));
    }

    [Theory]
    [InlineData("abc.png", true)]
    [InlineData("abc.JPEG", true)]
    [InlineData("abc.gif", false)]
    [InlineData("../abc.png", false)]
    [InlineData("sub/abc.png", false)]
    [InlineData(".png", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void FileNames(string name, bool valid)
    {
        Assert.Equal(valid, PlaylistCovers.IsValidFileName(name));
    }

    [Fact]
    public void StoreKeepsOneKindOfCover()
    {
        PlaylistStore store = new PlaylistStore();
        Playlist chill = store.Create("Chill");
        Assert.False(store.ClearCover(chill));
        Assert.True(store.SetCoverSong(chill, "song-a"));
        Assert.Equal("song-a", chill.CoverSong);
        Assert.True(store.SetCoverImage(chill, "0123456789abcdef.png"));
        Assert.Null(chill.CoverSong);
        Assert.True(store.IsCoverImageUsed("0123456789ABCDEF.png"));
        Assert.False(store.SetCoverImage(chill, "../evil.png"));
        Assert.True(store.ClearCover(chill));
        Assert.Null(chill.CoverImage);
        Assert.False(store.IsCoverImageUsed("0123456789abcdef.png"));
    }

    [Fact]
    public void CoversSurviveSaveAndLoad()
    {
        string path = Path.Combine(TempFolder(), "playlists.json");
        PlaylistStore store = new PlaylistStore();
        store.SetCoverSong(store.Create("A"), "song-a");
        store.SetCoverImage(store.Create("B"), "0123456789abcdef.jpg");
        store.Create("C");
        store.Save(path);
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Name\": \"C\"", "\"Name\": \"C\", \"CoverImage\": \"../x.png\"").Replace("\"name\": \"C\"", "\"name\": \"C\", \"coverImage\": \"../x.png\""));

        PlaylistStore loaded = new PlaylistStore();
        loaded.Load(path, null);
        Assert.Equal("song-a", loaded.Find("A").CoverSong);
        Assert.Equal("0123456789abcdef.jpg", loaded.Find("B").CoverImage);
        Assert.Null(loaded.Find("C").CoverImage);
    }
}
