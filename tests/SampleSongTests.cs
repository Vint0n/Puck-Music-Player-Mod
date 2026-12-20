#if HAS_NLAYER
using System;
using System.IO;
using NLayer;
using PuckMusicPlayer.Import;
using Xunit;
using Xunit.Abstractions;

namespace PuckMusicPlayer.Tests
{
    /// <summary>
    /// Checks drop detection on a real song with a hand-picked drop. Point
    /// PUCK_SAMPLE_SONG at a song folder (audio plus song.json with a "drop") to run it,
    /// e.g. the "beke - 001deeper" folder, whose drop is 1:02. Without it the test passes
    /// without checking anything.
    /// </summary>
    public class SampleSongTests
    {
        private readonly ITestOutputHelper output;

        public SampleSongTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private sealed class MpegDecoder : IAudioDecoder
        {
            private readonly MpegFile file;

            public MpegDecoder(string path)
            {
                file = new MpegFile(path);
            }

            public int SampleRate => file.SampleRate;

            public int Channels => file.Channels;

            public int Read(float[] buffer, int offset, int count) => file.ReadSamples(buffer, offset, count);

            public void Dispose() => file.Dispose();
        }

        [Fact]
        public void FindsTheHandPickedDrop()
        {
            string folder = Environment.GetEnvironmentVariable("PUCK_SAMPLE_SONG");
            if (string.IsNullOrEmpty(folder)) return;

            string mp3 = Directory.GetFiles(folder, "*.mp3")[0];
            string json = File.ReadAllText(Directory.GetFiles(folder, "*.json")[0]);
            string drop = System.Text.RegularExpressions.Regex.Match(json, "\"drop\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
            string[] parts = drop.Split(':');
            double expected = parts.Length == 2 ? int.Parse(parts[0]) * 60 + double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)
                                                : double.Parse(drop, System.Globalization.CultureInfo.InvariantCulture);

            var importer = new SongImporter(Path.GetTempPath(), Path.GetTempPath(), p => new MpegDecoder(p));
            double? found = importer.DetectDrop(mp3);

            output.WriteLine($"expected {drop}, found {(found.HasValue ? SongFolder.FormatDrop(found.Value) : "none")}");
            Assert.NotNull(found);
            Assert.InRange(found.Value, expected - 1, expected + 1);
        }
    }
}
#endif
