using System;
using System.Collections.Generic;
using PuckMusicPlayer.Import;
using Xunit;

namespace PuckMusicPlayer.Tests
{
    public class DropDetectorTests
    {
        private const int Rate = 11025;

        /// <summary>A section of a synthetic song: kick-like bass plus hi-hat-like noise.</summary>
        private sealed class Section
        {
            public double Seconds;
            public double Bass;
            public double Noise;
        }

        private static float[] Render(int channels, params Section[] sections)
        {
            var random = new Random(1);
            var samples = new List<float>();
            double t = 0;
            foreach (var section in sections)
            {
                int count = (int)(section.Seconds * Rate);
                for (int i = 0; i < count; i++, t += 1.0 / Rate)
                {
                    double bass = section.Bass * Math.Sin(2 * Math.PI * 55 * t);
                    double noise = section.Noise * (random.NextDouble() * 2 - 1);
                    float value = (float)(bass + noise);
                    for (int c = 0; c < channels; c++) samples.Add(value);
                }
            }
            return samples.ToArray();
        }

        private static IReadOnlyList<DropCandidate> Detect(float[] samples, int channels, int chunk = 4096)
        {
            var detector = new DropDetector(Rate, channels);
            for (int offset = 0; offset < samples.Length; offset += chunk)
            {
                detector.Add(samples, offset, Math.Min(chunk, samples.Length - offset));
            }
            return detector.FindCandidates();
        }

        [Fact]
        public void FindsTheDropAfterABuildUp()
        {
            float[] song = Render(1,
                new Section { Seconds = 30, Bass = 0.1, Noise = 0.05 },  // intro
                new Section { Seconds = 15, Bass = 0.0, Noise = 0.08 },  // build-up, no bass
                new Section { Seconds = 40, Bass = 0.6, Noise = 0.15 },  // drop at 45 s
                new Section { Seconds = 20, Bass = 0.05, Noise = 0.05 }); // outro

            var candidates = Detect(song, 1);

            Assert.NotEmpty(candidates);
            Assert.InRange(candidates[0].Seconds, 44.7, 45.3);
        }

        [Fact]
        public void PrefersTheLongLoudDropOverAShortOne()
        {
            float[] song = Render(2,
                new Section { Seconds = 20, Bass = 0.0, Noise = 0.03 },
                new Section { Seconds = 8, Bass = 0.6, Noise = 0.15 },   // short burst at 20 s
                new Section { Seconds = 20, Bass = 0.0, Noise = 0.03 },
                new Section { Seconds = 45, Bass = 0.6, Noise = 0.15 },  // the real drop at 48 s
                new Section { Seconds = 15, Bass = 0.0, Noise = 0.03 });

            var candidates = Detect(song, 2);

            Assert.InRange(candidates[0].Seconds, 47.7, 48.3);
        }

        [Fact]
        public void PrefersTheDropWithTheBiggestContrast()
        {
            float[] song = Render(1,
                new Section { Seconds = 20, Bass = 0.3, Noise = 0.1 },
                new Section { Seconds = 30, Bass = 0.6, Noise = 0.15 },  // step up at 20 s, small contrast
                new Section { Seconds = 15, Bass = 0.0, Noise = 0.01 },  // near silence
                new Section { Seconds = 30, Bass = 0.6, Noise = 0.15 },  // drop out of silence at 65 s
                new Section { Seconds = 10, Bass = 0.0, Noise = 0.01 });

            var candidates = Detect(song, 1);

            Assert.InRange(candidates[0].Seconds, 64.7, 65.3);
        }

        [Fact]
        public void PicksTheFirstOfTwoEqualDrops()
        {
            float[] song = Render(1,
                new Section { Seconds = 40, Bass = 0.0, Noise = 0.06 },  // long build-up
                new Section { Seconds = 40, Bass = 0.55, Noise = 0.15 }, // first drop at 40 s
                new Section { Seconds = 25, Bass = 0.0, Noise = 0.04 },  // shorter, quieter break
                new Section { Seconds = 40, Bass = 0.56, Noise = 0.15 }, // repeat drop at 105 s, a bit bigger
                new Section { Seconds = 10, Bass = 0.0, Noise = 0.03 });

            var detector = new DropDetector(Rate, 1);
            detector.Add(song, 0, song.Length);

            Assert.InRange(detector.FindDrop().Value, 39.7, 40.3);
        }

        [Fact]
        public void PicksAClearlyBiggerLaterDrop()
        {
            float[] song = Render(1,
                new Section { Seconds = 40, Bass = 0.0, Noise = 0.06 },
                new Section { Seconds = 40, Bass = 0.5, Noise = 0.13 },  // first chorus at 40 s
                new Section { Seconds = 25, Bass = 0.0, Noise = 0.04 },
                new Section { Seconds = 40, Bass = 0.6, Noise = 0.15 },  // the big drop at 105 s
                new Section { Seconds = 10, Bass = 0.0, Noise = 0.03 });

            var detector = new DropDetector(Rate, 1);
            detector.Add(song, 0, song.Length);

            Assert.InRange(detector.FindDrop().Value, 104.7, 105.3);
        }

        [Fact]
        public void TheBeatComingInDuringTheIntroIsNotTheDrop()
        {
            float[] song = Render(1,
                new Section { Seconds = 10, Bass = 0.0, Noise = 0.03 },  // a short intro
                new Section { Seconds = 50, Bass = 0.55, Noise = 0.15 }, // the beat comes in at 10 s
                new Section { Seconds = 12, Bass = 0.0, Noise = 0.05 },  // break
                new Section { Seconds = 40, Bass = 0.55, Noise = 0.15 }, // the drop at 72 s, same size
                new Section { Seconds = 10, Bass = 0.0, Noise = 0.03 });

            var detector = new DropDetector(Rate, 1);
            detector.Add(song, 0, song.Length);

            Assert.InRange(detector.FindDrop().Value, 71.7, 72.3);
        }

        [Fact]
        public void ALoudChorusBeatsAQuietVerseAfterSilence()
        {
            float[] song = Render(1,
                new Section { Seconds = 20, Bass = 0.2, Noise = 0.05 },
                new Section { Seconds = 15, Bass = 0.0, Noise = 0.005 }, // near-silent bridge
                new Section { Seconds = 25, Bass = 0.4, Noise = 0.1 },  // verse back at 35 s: huge contrast
                new Section { Seconds = 40, Bass = 0.6, Noise = 0.15 },  // chorus at 60 s: the biggest part
                new Section { Seconds = 10, Bass = 0.0, Noise = 0.03 });

            var detector = new DropDetector(Rate, 1);
            detector.Add(song, 0, song.Length);

            Assert.InRange(detector.FindDrop().Value, 59.7, 60.3);
        }

        [Fact]
        public void CandidatesAreAtLeastTenSecondsApartAndSortedByScore()
        {
            float[] song = Render(1,
                new Section { Seconds = 15, Bass = 0, Noise = 0.02 },
                new Section { Seconds = 25, Bass = 0.6, Noise = 0.1 },
                new Section { Seconds = 15, Bass = 0, Noise = 0.02 },
                new Section { Seconds = 25, Bass = 0.6, Noise = 0.1 },
                new Section { Seconds = 15, Bass = 0, Noise = 0.02 });

            var candidates = Detect(song, 1);

            Assert.True(candidates.Count >= 2);
            for (int i = 1; i < candidates.Count; i++)
            {
                Assert.True(candidates[i - 1].Score >= candidates[i].Score);
                for (int j = 0; j < i; j++)
                {
                    Assert.True(Math.Abs(candidates[i].Seconds - candidates[j].Seconds) > 9);
                }
            }
        }

        [Fact]
        public void SilenceHasNoDrop()
        {
            var detector = new DropDetector(Rate, 2);
            var silence = new float[Rate * 2 * 60];
            detector.Add(silence, 0, silence.Length);

            Assert.Null(detector.FindDrop());
        }

        [Fact]
        public void TooShortHasNoDrop()
        {
            float[] song = Render(1, new Section { Seconds = 5, Bass = 0.5, Noise = 0.1 });
            var detector = new DropDetector(Rate, 1);
            detector.Add(song, 0, song.Length);

            Assert.Null(detector.FindDrop());
        }

        [Fact]
        public void ChunkSizeDoesNotChangeTheResult()
        {
            float[] song = Render(2,
                new Section { Seconds = 20, Bass = 0.0, Noise = 0.05 },
                new Section { Seconds = 30, Bass = 0.5, Noise = 0.1 },
                new Section { Seconds = 10, Bass = 0.0, Noise = 0.05 });

            double a = Detect(song, 2, chunk: 1000)[0].Seconds;
            double b = Detect(song, 2, chunk: 88200)[0].Seconds;

            Assert.Equal(a, b, 6);
        }
    }
}
