using System;
using System.Collections.Generic;

namespace PuckMusicPlayer.Import
{
    /// <summary>
    /// Finds a song's biggest drop: the moment where a long, loud, bass-heavy section
    /// starts right after a quieter build-up. Works like the beat/drop detection in audio
    /// visualizers, on a loudness envelope instead of a full spectrum.
    ///
    /// Each window of ~46 ms is reduced to two energies, the full signal and its bass
    /// (a 2-pole low-pass at 150 Hz). Every candidate time is then scored by
    ///   log(1 + contrast) * loudness * sustain
    /// where contrast is the energy of the next 16 s over the previous 8 s (capped),
    /// loudness is the next 16 s relative to the song's loud level, and sustain is the
    /// share of those 16 s that stays loud. The best candidate is snapped to the
    /// sharpest energy rise within a second of it.
    /// </summary>
    public sealed class DropDetector
    {
        private const double HopsPerSecond = 21.5;
        private const double BassCutoffHz = 150;
        private const double AfterSeconds = 16;
        private const double BeforeSeconds = 8;
        private const double TailSeconds = 4;
        private const double SmoothSeconds = 0.5;
        private const double MaxContrast = 10;
        private const double LoudPercentile = 0.9;
        private const double LoudShare = 0.7;
        private const double MinCandidateGapSeconds = 10;

        private readonly int channels;
        private readonly int hopSize;
        private readonly double bassCoefficient;
        private readonly List<double> fullEnergies = new List<double>();
        private readonly List<double> bassEnergies = new List<double>();

        private double bass1;
        private double bass2;
        private double fullSum;
        private double bassSum;
        private int hopFill;

        public DropDetector(int sampleRate, int channels)
        {
            if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
            if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
            SampleRate = sampleRate;
            this.channels = channels;
            hopSize = Math.Max(1, (int)Math.Round(sampleRate / HopsPerSecond));
            bassCoefficient = 1 - Math.Exp(-2 * Math.PI * BassCutoffHz / sampleRate);
        }

        public int SampleRate { get; }

        public double HopSeconds => (double)hopSize / SampleRate;

        /// <summary>Feeds interleaved samples. Call as often as needed, in order.</summary>
        public void Add(float[] interleaved, int offset, int count)
        {
            int frames = count / channels;
            int index = offset;
            for (int frame = 0; frame < frames; frame++)
            {
                double mono = 0;
                for (int c = 0; c < channels; c++)
                {
                    mono += interleaved[index++];
                }
                mono /= channels;

                bass1 += bassCoefficient * (mono - bass1);
                bass2 += bassCoefficient * (bass1 - bass2);

                fullSum += mono * mono;
                bassSum += bass2 * bass2;
                if (++hopFill == hopSize)
                {
                    fullEnergies.Add(Math.Sqrt(fullSum / hopSize));
                    bassEnergies.Add(Math.Sqrt(bassSum / hopSize));
                    fullSum = 0;
                    bassSum = 0;
                    hopFill = 0;
                }
            }
        }

        /// <summary>
        /// Returns drop candidates, biggest first, at least 10 s apart.
        /// Empty when the song is too short or too flat to have a drop.
        /// </summary>
        public IReadOnlyList<DropCandidate> FindCandidates(int maxCount = 3)
        {
            var result = new List<DropCandidate>();
            int n = fullEnergies.Count;
            double fps = 1 / HopSeconds;
            int after = (int)(AfterSeconds * fps);
            int before = (int)(BeforeSeconds * fps);
            int tail = (int)(TailSeconds * fps);
            if (n < before + tail + 1 || maxCount <= 0)
            {
                return result;
            }

            double[] energy = CombinedEnergy();
            double[] smooth = MovingAverage(energy, Math.Max(1, (int)(SmoothSeconds * fps)));
            double loud = Percentile(smooth, LoudPercentile);
            if (loud <= 1e-6)
            {
                return result;
            }

            // Prefix sums make every window mean O(1).
            var prefix = new double[n + 1];
            for (int i = 0; i < n; i++) prefix[i + 1] = prefix[i] + smooth[i];

            var scored = new List<KeyValuePair<double, int>>();
            for (int i = before; i < n - tail; i++)
            {
                int end = Math.Min(n, i + after);
                int length = end - i;
                double afterMean = (prefix[end] - prefix[i]) / length;
                double beforeMean = (prefix[i] - prefix[i - before]) / before;
                double contrast = Math.Min(afterMean / (beforeMean + 1e-3), MaxContrast);

                int loudCount = 0;
                for (int j = i; j < end; j++)
                {
                    if (smooth[j] > LoudShare * loud) loudCount++;
                }
                // A window cut short by the end of the song counts the missing part as quiet.
                double sustain = (double)loudCount / after;

                double score = Math.Log(1 + contrast) * (afterMean / loud) * sustain;
                if (score > 0)
                {
                    scored.Add(new KeyValuePair<double, int>(score, i));
                }
            }
            scored.Sort((a, b) => b.Key.CompareTo(a.Key));

            int minGap = (int)(MinCandidateGapSeconds * fps);
            int window = (int)Math.Round(fps);
            foreach (var entry in scored)
            {
                int hop = entry.Value;
                bool farEnough = true;
                foreach (var picked in result)
                {
                    if (Math.Abs(picked.Hop - hop) <= minGap)
                    {
                        farEnough = false;
                        break;
                    }
                }
                if (!farEnough) continue;

                int snapped = SharpestRise(energy, hop - window, hop + window);
                result.Add(new DropCandidate(snapped * HopSeconds, entry.Key, hop));
                if (result.Count == maxCount) break;
            }
            return result;
        }

        /// <summary>The biggest drop in seconds, or null if there isn't one.</summary>
        public double? FindDrop()
        {
            var candidates = FindCandidates(1);
            return candidates.Count > 0 ? candidates[0].Seconds : (double?)null;
        }

        private double[] CombinedEnergy()
        {
            int n = fullEnergies.Count;
            double fullMean = 0, bassMean = 0;
            for (int i = 0; i < n; i++)
            {
                fullMean += fullEnergies[i];
                bassMean += bassEnergies[i];
            }
            fullMean = Math.Max(fullMean / n, 1e-9);
            bassMean = Math.Max(bassMean / n, 1e-9);

            var energy = new double[n];
            for (int i = 0; i < n; i++)
            {
                energy[i] = 0.5 * fullEnergies[i] / fullMean + 0.5 * bassEnergies[i] / bassMean;
            }
            return energy;
        }

        private static double[] MovingAverage(double[] values, int width)
        {
            var result = new double[values.Length];
            int half = width / 2;
            double sum = 0;
            int lo = 0, hi = 0; // window is [lo, hi)
            for (int i = 0; i < values.Length; i++)
            {
                int wantLo = Math.Max(0, i - half);
                int wantHi = Math.Min(values.Length, i - half + width);
                while (hi < wantHi) sum += values[hi++];
                while (lo < wantLo) sum -= values[lo++];
                result[i] = sum / width;
            }
            return result;
        }

        private static double Percentile(double[] values, double fraction)
        {
            var sorted = (double[])values.Clone();
            Array.Sort(sorted);
            int index = (int)Math.Min(sorted.Length - 1, Math.Max(0, Math.Round(fraction * (sorted.Length - 1))));
            return sorted[index];
        }

        private static int SharpestRise(double[] energy, int from, int to)
        {
            from = Math.Max(1, from);
            to = Math.Min(energy.Length - 1, to);
            int best = Math.Max(0, Math.Min(energy.Length - 1, (from + to) / 2));
            double bestRise = double.NegativeInfinity;
            for (int i = from; i <= to; i++)
            {
                double rise = energy[i] - energy[i - 1];
                if (rise > bestRise)
                {
                    bestRise = rise;
                    best = i;
                }
            }
            return best;
        }
    }

    public readonly struct DropCandidate
    {
        public DropCandidate(double seconds, double score, int hop)
        {
            Seconds = seconds;
            Score = score;
            Hop = hop;
        }

        public double Seconds { get; }

        public double Score { get; }

        internal int Hop { get; }
    }
}
