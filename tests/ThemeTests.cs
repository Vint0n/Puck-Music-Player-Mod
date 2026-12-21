using System.IO;
using PuckMusicPlayer.Player.Core;
using Xunit;

public class ThemeTests
{
    [Theory]
    [InlineData("#1ed760", "#1ED760")]
    [InlineData("1ED760", "#1ED760")]
    [InlineData(" #abc ", "#AABBCC")]
    [InlineData("#12345", null)]
    [InlineData("#GGGGGG", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void CleansColorCodes(string value, string expected)
    {
        Assert.Equal(expected, ThemeSettings.Clean(value));
    }

    [Fact]
    public void ParsesAndJudgesBrightness()
    {
        Assert.True(ThemeSettings.TryParse("#FF8000", out float r, out float g, out float b));
        Assert.Equal(1f, r);
        Assert.Equal(128f / 255f, g, 3);
        Assert.Equal(0f, b);
        Assert.True(ThemeSettings.Luminance(1f, 1f, 1f) > 0.99f);
        Assert.False(ThemeSettings.TryParse("nope", out _, out _, out _));
    }

    [Fact]
    public void BadColorsFallBackAndSurviveSaving()
    {
        string path = Path.Combine(Path.GetTempPath(), "pmp-theme-" + Path.GetRandomFileName() + ".json");
        PlayerSettings settings = new PlayerSettings();
        settings.Theme = new ThemeSettings { Primary = "#121212", Secondary = "purple", Accent = "1ed760" };
        settings.Save(path);
        PlayerSettings loaded = PlayerSettings.Load(path, null);
        Assert.Equal("#121212", loaded.Theme.Primary);
        Assert.Equal(ThemeSettings.DefaultSecondary, loaded.Theme.Secondary);
        Assert.Equal("#1ED760", loaded.Theme.Accent);
        Assert.True(loaded.Theme.Matches("#121212", ThemeSettings.DefaultSecondary, "#1ed760"));
    }

    [Fact]
    public void PresetsAreValid()
    {
        foreach (var preset in ThemeSettings.Presets)
        {
            Assert.NotNull(ThemeSettings.Clean(preset.Primary));
            Assert.NotNull(ThemeSettings.Clean(preset.Secondary));
            Assert.NotNull(ThemeSettings.Clean(preset.Accent));
        }
    }
}
