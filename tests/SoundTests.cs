using System;
using System.IO;
using System.Linq;
using PuckMusicPlayer.Player.Audio;
using Xunit;

namespace PuckMusicPlayer.Tests
{
    public class LoudnessMeterTests
    {
        private static float[] Sine(int rate, int channels, double frequency, double amplitude, double seconds)
        {
            int frames = (int)(rate * seconds);
            var data = new float[frames * channels];
            for (int i = 0; i < frames; i++)
            {
                float v = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / rate));
                for (int c = 0; c < channels; c++) data[i * channels + c] = v;
            }
            return data;
        }

        [Theory]
        [InlineData(48000)]
        [InlineData(44100)]
        public void AStereoSineAtMinus23dBFSIsMinus23Lufs(int rate)
        {
            // EBU Tech 3341, case 1: a 1 kHz stereo sine at -23 dBFS reads -23 LUFS.
            float[] sine = Sine(rate, 2, 1000, Math.Pow(10, -23 / 20.0), 20);
            var meter = new LoudnessMeter(rate, 2);
            for (int offset = 0; offset < sine.Length; offset += 4096) meter.Add(sine, offset, Math.Min(4096, sine.Length - offset));

            Assert.InRange(meter.IntegratedLufs.Value, -23.1, -22.9);
            Assert.InRange(meter.PeakDb.Value, -23.05, -22.95);
        }

        [Fact]
        public void TheRelativeGateIgnoresQuietParts()
        {
            // EBU Tech 3341, case 3 style: -36 dB then -23 dB then -36 dB reads -23.
            int rate = 48000;
            float[] quiet = Sine(rate, 2, 1000, Math.Pow(10, -36 / 20.0), 10);
            float[] loud = Sine(rate, 2, 1000, Math.Pow(10, -23 / 20.0), 60);
            var meter = new LoudnessMeter(rate, 2);
            meter.Add(quiet, 0, quiet.Length);
            meter.Add(loud, 0, loud.Length);
            meter.Add(quiet, 0, quiet.Length);

            Assert.InRange(meter.IntegratedLufs.Value, -23.1, -22.9);
        }

        [Fact]
        public void SilenceHasNoLoudness()
        {
            var meter = new LoudnessMeter(48000, 2);
            var silence = new float[48000 * 2 * 3];
            meter.Add(silence, 0, silence.Length);
            Assert.Null(meter.IntegratedLufs);
            Assert.Null(meter.PeakDb);
        }
    }

    public class EqualizerTests
    {
        private static double MeasureGainDb(EqualizerCurve curve, double frequency)
        {
            int rate = curve.SampleRate;
            int frames = rate; // 1 s
            var data = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float v = (float)(0.1 * Math.Sin(2 * Math.PI * frequency * i / rate));
                data[2 * i] = v;
                data[2 * i + 1] = v;
            }
            new EqualizerState().Process(curve, data, 2);
            // Skip the first half second while the filters settle.
            double input = 0, output = 0;
            for (int i = frames / 2; i < frames; i++)
            {
                double x = 0.1 * Math.Sin(2 * Math.PI * frequency * i / rate);
                input += x * x;
                output += data[2 * i] * (double)data[2 * i];
            }
            return 10 * Math.Log10(output / input);
        }

        [Fact]
        public void FlatChangesNothing()
        {
            var curve = EqualizerCurve.Create(48000, new float[6]);
            Assert.True(curve.IsFlat);
            Assert.InRange(MeasureGainDb(curve, 1000), -0.01, 0.01);
        }

        [Theory]
        [InlineData(0, 60.0)]
        [InlineData(2, 400.0)]
        [InlineData(3, 1000.0)]
        [InlineData(4, 2400.0)]
        public void EachBandBoostsItsFrequency(int band, double frequency)
        {
            var gains = new float[6];
            gains[band] = 9;
            var curve = EqualizerCurve.Create(48000, gains);

            double measured = MeasureGainDb(curve, frequency);
            Assert.InRange(measured, 7.5, 10.5);
            Assert.InRange(curve.ResponseDb(frequency), measured - 0.3, measured + 0.3);
            // Far away bands barely move.
            Assert.InRange(MeasureGainDb(curve, band <= 2 ? 10000 : 50), -1.5, 1.5);
        }

        [Fact]
        public void TheTopBandCutsTheHighs()
        {
            var curve = EqualizerCurve.Create(44100, new float[] { 0, 0, 0, 0, 0, -12 });
            Assert.InRange(curve.ResponseDb(15000), -12.5, -11);
            Assert.InRange(curve.ResponseDb(1000), -0.5, 0.5);
        }

        [Theory]
        [InlineData(new float[] { 6, 3, 0, 0, 1, 0 })]          // the user's screenshot
        [InlineData(new float[] { 6, 6, 6, 6, 6, 6 })]          // neighbours add up if not tuned together
        [InlineData(new float[] { 12, 0, 0, 0, 0, -12 })]
        [InlineData(new float[] { 6, -6, 6, -6, 6, -6 })]
        [InlineData(new float[] { 0, 0, 12, 0, 0, 0 })]
        public void TheCurvePassesThroughEveryDot(float[] gains)
        {
            foreach (int rate in new[] { 44100, 48000 })
            {
                var curve = EqualizerCurve.Create(rate, gains);
                for (int i = 0; i < gains.Length; i++)
                {
                    Assert.InRange(curve.ResponseDb(EqualizerCurve.Frequencies[i]), gains[i] - 0.3, gains[i] + 0.3);
                }
            }
        }

        [Fact]
        public void ExtremeZigZagsGetAsCloseAsTheFiltersAllowAndStayStable()
        {
            // Bands about an octave apart can't swing a full 24 dB between them; the tuning gets
            // most of the way and points the right way, without wild overshoot.
            float[] gains = { 12, -12, 12, -12, 12, -12 };
            var curve = EqualizerCurve.Create(48000, gains);
            for (int i = 0; i < gains.Length; i++)
            {
                double response = curve.ResponseDb(EqualizerCurve.Frequencies[i]);
                Assert.InRange(response, gains[i] - 6, gains[i] + 6);
                Assert.Equal(Math.Sign(gains[i]), Math.Sign(response));
            }
            // Nothing between the dots shoots far past them.
            for (double f = 40; f < 20000; f *= 1.05)
            {
                Assert.InRange(curve.ResponseDb(f), -16, 16);
            }
        }

        [Fact]
        public void GainsAreClamped()
        {
            var curve = EqualizerCurve.Create(48000, new float[] { 40, -40, float.NaN });
            Assert.Equal(new float[] { 12, -12, 0, 0, 0, 0 }, curve.GainsDb);
        }

        [Fact]
        public void StaysStableAtLowSampleRates()
        {
            var curve = EqualizerCurve.Create(22050, new float[] { 12, 12, 12, 12, 12, 12 });
            Assert.True(MeasureGainDb(curve, 5000) < 40);
        }
    }

    public class SoundProcessorTests
    {
        [Fact]
        public void TheLimiterLeavesQuietSamplesAndNeverPassesFullScale()
        {
            Assert.Equal(0.5f, SoundProcessor.Limit(0.5f));
            Assert.Equal(-0.89f, SoundProcessor.Limit(-0.89f));
            Assert.True(SoundProcessor.Limit(4f) <= 1f);
            Assert.True(SoundProcessor.Limit(-4f) >= -1f);
            Assert.True(SoundProcessor.Limit(0.95f) > SoundProcessor.Limit(0.9f));
        }

        [Fact]
        public void GainRampsToItsTarget()
        {
            var processor = new SoundProcessor();
            var data = Enumerable.Repeat(0.1f, 4096 * 2).ToArray();
            processor.Process(new SoundSnapshot(null, 2f), data, 2);
            Assert.True(data[0] < 0.11f);
            Assert.Equal(0.2f, data[data.Length - 1], 3);

            var next = Enumerable.Repeat(0.1f, 64).ToArray();
            processor.Process(new SoundSnapshot(null, 2f), next, 2);
            Assert.All(next, v => Assert.Equal(0.2f, v, 3));
        }

        [Fact]
        public void OffDoesNothing()
        {
            var processor = new SoundProcessor();
            var data = new[] { 0.3f, -0.95f, 1.2f };
            processor.Process(SoundSnapshot.Off, data, 1);
            Assert.Equal(new[] { 0.3f, -0.95f, 1.2f }, data);
        }
    }

    public class SoundSettingsTests
    {
        [Theory]
        [InlineData(-8.0, -0.5, -6.0)]     // loud master: turned down to -14
        [InlineData(-20.0, -10.0, 6.0)]    // quiet song with headroom: up 6 dB
        [InlineData(-20.0, -3.0, 2.0)]     // quiet song, little headroom: up to 1 dB below peak
        [InlineData(-40.0, -30.0, 12.0)]   // never more than +12 dB
        public void NormalisesToMinus14Lufs(double lufs, double peak, double expected)
        {
            Assert.Equal(expected, SoundSettings.NormalizationGainDb(lufs, peak), 3);
        }

        [Fact]
        public void UnmeasuredSongsAreLeftAlone()
        {
            Assert.Equal(0, SoundSettings.NormalizationGainDb(null, null));
        }

        [Fact]
        public void PresetsAreRecognisedSavedAndLoaded()
        {
            var settings = new SoundSettings();
            Assert.Equal("Flat", settings.CurrentPresetName());
            settings.ApplyPreset(SoundSettings.BuiltInPresets.First(p => p.Name == "Rock"));
            Assert.Equal("Rock", settings.CurrentPresetName());
            settings.SetBand(0, 11.3f);
            Assert.Equal(11.5f, settings.Bands[0]);
            Assert.Equal(SoundSettings.ManualPreset, settings.CurrentPresetName());

            Assert.Equal("Rock (2)", settings.SavePreset("Rock"));
            Assert.Equal("Rock (2)", settings.CurrentPresetName());
            Assert.Equal("Mine", settings.SavePreset("Mine"));
            settings.SetBand(1, -3);
            Assert.Equal("mine", settings.SavePreset("mine")); // replaces the one named "Mine"
            Assert.Single(settings.UserPresets, p => p.Name.Equals("mine", StringComparison.OrdinalIgnoreCase));

            string path = Path.Combine(Path.GetTempPath(), "sound-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                settings.EqualizerOn = true;
                settings.Normalize = false;
                settings.Save(path);
                SoundSettings loaded = SoundSettings.Load(path);
                Assert.True(loaded.EqualizerOn);
                Assert.False(loaded.Normalize);
                Assert.Equal(settings.Bands, loaded.Bands);
                Assert.Equal(2, loaded.UserPresets.Count);
                Assert.Equal("mine", loaded.CurrentPresetName(), ignoreCase: true);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void ABrokenFileGivesDefaults()
        {
            string path = Path.Combine(Path.GetTempPath(), "sound-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path, "{ not json");
            try
            {
                SoundSettings loaded = SoundSettings.Load(path);
                Assert.True(loaded.Normalize);
                Assert.Equal(6, loaded.Bands.Length);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    public class LoudnessCacheTests
    {
        [Fact]
        public void RemembersUntilTheFileChanges()
        {
            string dir = Path.Combine(Path.GetTempPath(), "loud-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string audio = Path.Combine(dir, "song.mp3");
                File.WriteAllBytes(audio, new byte[] { 1, 2, 3 });
                string cachePath = Path.Combine(dir, "loudness.json");
                var cache = new LoudnessCache(cachePath);
                Assert.Null(cache.Get(audio));

                cache.Set(audio, -9.123, -0.2);
                cache.Save();
                SongLoudness entry = new LoudnessCache(cachePath).Get(audio);
                Assert.Equal(-9.12, entry.Lufs);
                Assert.Equal(-0.2, entry.PeakDb);

                File.WriteAllBytes(audio, new byte[] { 1, 2, 3, 4 });
                Assert.Null(new LoudnessCache(cachePath).Get(audio));

                File.Delete(audio);
                var pruned = new LoudnessCache(cachePath);
                Assert.Equal(1, pruned.Prune());
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
