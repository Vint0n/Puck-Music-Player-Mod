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
    ///   log(1 + contrast) * loudness^2 * sustain
    /// where contrast is the energy of the next 16 s over the previous 8 s, loudness is the
    /// next 16 s relative to the song's loud level, and sustain is the share of those 16 s
    /// that stays loud. Candidates are snapped to the onset within a second of them: the
    /// first moment the energy is halfway up to the drop's level.
    ///
    /// Contrast is capped low (3x) and loudness is squared, so the biggest section wins
    /// rather than whatever follows the quietest moment: a verse coming back after a
    /// near-silent bridge has huge contrast but isn't the drop. The beat coming in during
    /// the first 15 s is an intro, not the drop, so it counts for less.
    ///
    /// Many songs repeat their main drop at the same size. When they do (scores within 8%
    /// of the best), the first one wins, since that's the drop people know the song by.
    /// </summary>
    public sealed class DropDetector
    {
        private const double HopsPerSecond = 21.5;
        private const double BassCutoffHz = 150;
        private const double AfterSeconds = 16;
        private const double BeforeSeconds = 8;
        private const double TailSeconds = 4;
        private const double SmoothSeconds = 0.5;
        private const double MaxContrast = 3;
        private const double LoudPercentile = 0.9;
        private const double LoudShare = 0.7;
        private const double MinCandidateGapSeconds = 10;
        private const double TieShare = 0.92;
        private const double IntroSeconds = 15;
        private const double IntroWeight = 0.7;
        private const int TieCandidates = 8;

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
            int intro = (int)(IntroSeconds * fps);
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
                double rawContrast = afterMean / (beforeMean + 1e-3);
                // Capped, plus a sliver of the raw value: past the cap every spot in the first
                // seconds of a drop would tie, and the sliver makes the true start win.
                double contrastTerm = Math.Log(1 + Math.Min(rawContrast, MaxContrast)) + 0.01 * Math.Log(1 + rawContrast);

                int loudCount = 0;
                for (int j = i; j < end; j++)
                {
                    if (smooth[j] > LoudShare * loud) loudCount++;
                }
                // A window cut short by the end of the song counts the missing part as quiet.
                double sustain = (double)loudCount / after;

                double loudness = afterMean / loud;
                double score = contrastTerm * loudness * loudness * sustain;
                if (i < intro) score *= IntroWeight;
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

                int snapped = Onset(energy, hop - window, hop + window, window);
                result.Add(new DropCandidate(snapped * HopSeconds, entry.Key, hop));
                if (result.Count == maxCount) break;
            }
            return result;
        }

        /// <summary>
        /// The biggest drop in seconds, or null if there isn't one. Among drops within 8% of
        /// the biggest, the earliest that isn't part of the intro.
        /// </summary>
        public double? FindDrop()
        {
            var candidates = FindCandidates(TieCandidates);
            if (candidates.Count == 0) return null;

            double threshold = candidates[0].Score * TieShare;
            DropCandidate pick = candidates[0];
            foreach (var candidate in candidates)
            {
                if (candidate.Score >= threshold && candidate.Seconds < pick.Seconds && candidate.Seconds >= IntroSeconds)
                {
                    pick = candidate;
                }
            }
            return pick.Seconds;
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

        /// <summary>
        /// The first window in [from, to] whose energy is past halfway from the level before
        /// the range to the level after it: where the drop actually lands, rather than the
        /// loudest kick a moment later.
        /// </summary>
        private static int Onset(double[] energy, int from, int to, int span)
        {
            from = Math.Max(0, from);
            to = Math.Min(energy.Length - 1, to);
            if (from >= to) return Math.Max(0, Math.Min(energy.Length - 1, from));

            double low = Mean(energy, from - 3 * span, from);
            double high = Mean(energy, to + 1, to + 1 + 4 * span);
            if (high <= low) return (from + to) / 2;

            double middle = (low + high) / 2;
            for (int i = from; i <= to; i++)
            {
                if (energy[i] >= middle) return i;
            }
            return (from + to) / 2;
        }

        private static double Mean(double[] values, int from, int to)
        {
            from = Math.Max(0, from);
            to = Math.Min(values.Length, to);
            if (to <= from) return 0;
            double sum = 0;
            for (int i = from; i < to; i++) sum += values[i];
            return sum / (to - from);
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
