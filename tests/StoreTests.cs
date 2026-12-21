using System.IO;
using PuckMusicPlayer.Player.Core;
using Xunit;

public class StoreTests
{
    private static string TempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "pmp-tests-" + Path.GetRandomFileName());
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void PlaylistEditing()
    {
        PlaylistStore store = new PlaylistStore();
        int changes = 0;
        store.Changed += () => changes++;
        Playlist chill = store.Create("  Chill  ");
        Assert.Equal("Chill", chill.Name);
        Assert.Null(store.Create("chill"));
        Assert.Null(store.Create("All songs"));
        Assert.Null(store.Create("   "));
        Assert.True(store.AddSong(chill, "a"));
        Assert.False(store.AddSong(chill, "a"));
        store.AddSong(chill, "b");
        Assert.True(store.MoveSong(chill, "b", -1));
        Assert.Equal(new[] { "b", "a" }, chill.Songs);
        Assert.False(store.MoveSong(chill, "b", -1));
        Assert.True(store.RemoveSong(chill, "b"));
        Assert.True(store.Rename(chill, "Hype"));
        Assert.NotNull(store.Find("HYPE"));
        Assert.True(store.Delete(chill));
        Assert.Empty(store.Playlists);
        Assert.Equal(7, changes);
    }

    [Fact]
    public void PlaylistsRoundTrip()
    {
        string folder = TempFolder();
        string path = Path.Combine(folder, "playlists.json");
        PlaylistStore store = new PlaylistStore();
        store.AddSong(store.Create("One"), "beke - 001deeper");
        store.Save(path);
        store.Save(path); // Overwrites an existing file too.

        PlaylistStore loaded = new PlaylistStore();
        loaded.Load(path, null);
        Assert.Equal(new[] { "beke - 001deeper" }, loaded.Find("one").Songs);
    }

    [Fact]
    public void BrokenPlaylistsFileIsBackedUp()
    {
        string folder = TempFolder();
        string path = Path.Combine(folder, "playlists.json");
        File.WriteAllText(path, "{ not json");
        string warning = null;
        PlaylistStore store = new PlaylistStore();
        store.Load(path, w => warning = w);
        Assert.NotNull(warning);
        Assert.Empty(store.Playlists);
        Assert.True(File.Exists(path + ".broken"));
    }

    [Fact]
    public void SettingsRoundTripAndDefaults()
    {
        string folder = TempFolder();
        string path = Path.Combine(folder, "settings.json");
        PlayerSettings defaults = PlayerSettings.Load(path, null);
        Assert.Equal(MusicSource.MyMusic, defaults.Source);
        Assert.Equal(ContextPreset.Vanilla, defaults.PlayWhen.MatchingPreset());

        defaults.Source = MusicSource.Server;
        defaults.Loop = LoopMode.One;
        defaults.PlayWhen.Apply(ContextPreset.GoalsOnly);
        defaults.Hotkeys.Next = "N";
        defaults.Save(path);
        Assert.Contains("\"server\"", File.ReadAllText(path).ToLowerInvariant());

        PlayerSettings loaded = PlayerSettings.Load(path, null);
        Assert.Equal(MusicSource.Server, loaded.Source);
        Assert.Equal(LoopMode.One, loaded.Loop);
        Assert.Equal(ContextPreset.GoalsOnly, loaded.PlayWhen.MatchingPreset());
        Assert.Equal("N", loaded.Hotkeys.Next);
        Assert.Equal(string.Empty, loaded.Hotkeys.TogglePanel);
    }

    [Fact]
    public void OldDefaultF6IsClearedOnceButAChosenF6Stays()
    {
        string path = Path.Combine(TempFolder(), "settings.json");
        File.WriteAllText(path, "{ \"hotkeys\": { \"togglePanel\": \"F6\", \"next\": \"F9\" } }");
        PlayerSettings old = PlayerSettings.Load(path, null);
        Assert.Equal(string.Empty, old.Hotkeys.TogglePanel);

        old.Hotkeys.TogglePanel = "F6";
        old.Save(path);
        Assert.Equal("F6", PlayerSettings.Load(path, null).Hotkeys.TogglePanel);
    }

    [Fact]
    public void BrokenSettingsFileIsBackedUp()
    {
        string path = Path.Combine(TempFolder(), "settings.json");
        File.WriteAllText(path, "{ \"source\": \"Nope\" }");
        PlayerSettings settings = PlayerSettings.Load(path, null);
        Assert.Equal(MusicSource.MyMusic, settings.Source);
        Assert.True(File.Exists(path + ".broken"));
    }

    [Fact]
    public void PartialSettingsFileKeepsDefaults()
    {
        string folder = TempFolder();
        string path = Path.Combine(folder, "settings.json");
        File.WriteAllText(path, "{ \"shuffle\": false, \"playWhen\": null }");
        PlayerSettings settings = PlayerSettings.Load(path, null);
        Assert.False(settings.Shuffle);
        Assert.NotNull(settings.PlayWhen);
        Assert.Equal(LoopMode.All, settings.Loop);
        Assert.Equal(PlayerSettings.BuiltInPlaylistName, settings.ActivePlaylist);
    }

    [Fact]
    public void MiniPlayerSettingsAreKeptInRange()
    {
        string path = Path.Combine(TempFolder(), "settings.json");
        File.WriteAllText(path, "{ \"miniPlayer\": { \"mode\": \"AlwaysOn\", \"x\": 3, \"y\": -1, \"popUpSeconds\": 0 }, \"dryAudio\": true }");
        PlayerSettings settings = PlayerSettings.Load(path, null);
        Assert.Equal(MiniPlayerMode.AlwaysOn, settings.MiniPlayer.Mode);
        Assert.Equal(1f, settings.MiniPlayer.X);
        Assert.Equal(0f, settings.MiniPlayer.Y);
        Assert.Equal(MiniPlayerSettings.DefaultPopUpSeconds, settings.MiniPlayer.PopUpSeconds);
        Assert.True(settings.DryAudio);

        PlayerSettings defaults = PlayerSettings.Load(Path.Combine(TempFolder(), "none.json"), null);
        Assert.Equal(MiniPlayerMode.PopUp, defaults.MiniPlayer.Mode);
        Assert.False(defaults.DryAudio);
    }

    [Fact]
    public void Presets()
    {
        PlayContexts contexts = new PlayContexts();
        contexts.Apply(ContextPreset.Always);
        Assert.True(contexts.DuringPlay);
        Assert.Equal(ContextPreset.Always, contexts.MatchingPreset());
        contexts.Set(PlayContext.Breaks, false);
        Assert.Null(contexts.MatchingPreset());
        contexts.Apply(ContextPreset.MainMenuOnly);
        Assert.True(contexts.Allows(PlayContext.MainMenu));
        Assert.False(contexts.Allows(PlayContext.Warmup));
    }
}
