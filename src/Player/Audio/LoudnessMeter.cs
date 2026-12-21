using System;
using System.Collections.Generic;

namespace PuckMusicPlayer.Player.Audio
{
    /// <summary>
    /// Measures a song's integrated loudness in LUFS (ITU-R BS.1770 / EBU R128), the measure
    /// Spotify normalises to, plus its sample peak. Feed it the whole song in order with
    /// <see cref="Add"/>, then read <see cref="IntegratedLufs"/>.
    ///
    /// Steps: K-weighting (a high shelf, then a high-pass), mean square per 100 ms, 400 ms
    /// blocks overlapping by 75%, an absolute gate at -70 LUFS, then a relative gate 10 LU
    /// below the loudness of what's left.
    /// </summary>
    public sealed class LoudnessMeter
    {
        private const int MaxChannels = 8;

        private readonly int channels;
        private readonly int stepSize;
        private readonly Biquad shelf;
        private readonly Biquad highPass;
        private readonly double[] state = new double[MaxChannels * 8];
        private readonly List<double> steps = new List<double>();

        private double stepSum;
        private int stepFill;
        private float peak;

        public LoudnessMeter(int sampleRate, int channels)
        {
            if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
            if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
            this.channels = channels;
            stepSize = Math.Max(1, sampleRate / 10);
            // BS.1770's two stages, designed for any rate (the values libebur128 uses).
            shelf = KShelf(sampleRate);
            highPass = KHighPass(sampleRate);
        }

        /// <summary>The highest absolute sample seen, 0..1 for unclipped audio.</summary>
        public float SamplePeak => peak;

        /// <summary>Peak in dBFS, or null for silence.</summary>
        public double? PeakDb => peak > 0 ? 20 * Math.Log10(peak) : (double?)null;

        public void Add(float[] interleaved, int offset, int count)
        {
            int frames = count / channels;
            int index = offset;
            int used = Math.Min(channels, MaxChannels);
            for (int frame = 0; frame < frames; frame++)
            {
                double energy = 0;
                for (int c = 0; c < channels; c++)
                {
                    float sample = interleaved[index++];
                    float abs = Math.Abs(sample);
                    if (abs > peak) peak = abs;
                    if (c >= used) continue;

                    int s = c * 8;
                    double x = sample;
                    double y = shelf.B0 * x + shelf.B1 * state[s] + shelf.B2 * state[s + 1] - shelf.A1 * state[s + 2] - shelf.A2 * state[s + 3];
                    state[s + 1] = state[s];
                    state[s] = x;
                    state[s + 3] = state[s + 2];
                    state[s + 2] = y;
                    double z = highPass.B0 * y + highPass.B1 * state[s + 4] + highPass.B2 * state[s + 5] - highPass.A1 * state[s + 6] - highPass.A2 * state[s + 7];
                    state[s + 5] = state[s + 4];
                    state[s + 4] = y;
                    state[s + 7] = state[s + 6];
                    state[s + 6] = z;
                    // Front channels weigh 1; this ignores surround weighting, which music files don't use.
                    energy += z * z;
                }
                stepSum += energy;
                if (++stepFill == stepSize)
                {
                    steps.Add(stepSum / stepSize);
                    stepSum = 0;
                    stepFill = 0;
                }
            }
        }

        /// <summary>Integrated loudness in LUFS, or null when the audio is shorter than 400 ms or silent.</summary>
        public double? IntegratedLufs
        {
            get
            {
                if (steps.Count < 4) return null;
                var blocks = new List<double>(steps.Count);
                for (int i = 0; i + 4 <= steps.Count; i++)
                {
                    blocks.Add((steps[i] + steps[i + 1] + steps[i + 2] + steps[i + 3]) / 4);
                }

                double absoluteGate = Power(-70);
                double sum = 0;
                int count = 0;
                foreach (double block in blocks)
                {
                    if (block > absoluteGate)
                    {
                        sum += block;
                        count++;
                    }
                }
                if (count == 0) return null;

                double relativeGate = sum / count * Math.Pow(10, -10 / 10.0);
                sum = 0;
                count = 0;
                foreach (double block in blocks)
                {
                    if (block > absoluteGate && block > relativeGate)
                    {
                        sum += block;
                        count++;
                    }
                }
                return count == 0 ? (double?)null : Lufs(sum / count);
            }
        }

        private static double Lufs(double meanSquare) => -0.691 + 10 * Math.Log10(meanSquare);

        private static double Power(double lufs) => Math.Pow(10, (lufs + 0.691) / 10);

        /// <summary>BS.1770's RLB high-pass around 38 Hz, as libebur128 builds it.</summary>
        private static Biquad KHighPass(double rate)
        {
            double f0 = 38.13547087602444;
            double q = 0.5003270373238773;
            double k = Math.Tan(Math.PI * f0 / rate);
            double a0 = 1 + k / q + k * k;
            return Biquad.FromCoefficients(1, -2, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
        }

        /// <summary>BS.1770's pre-filter: a +4 dB high shelf around 1.7 kHz, as libebur128 builds it.</summary>
        private static Biquad KShelf(double rate)
        {
            double f0 = 1681.974450955533;
            double g = 3.999843853973347;
            double q = 0.7071752369554196;
            double k = Math.Tan(Math.PI * f0 / rate);
            double vh = Math.Pow(10, g / 20);
            double vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1 + k / q + k * k;
            return Biquad.FromCoefficients(
                (vh + vb * k / q + k * k) / a0,
                2 * (k * k - vh) / a0,
                (vh - vb * k / q + k * k) / a0,
                2 * (k * k - 1) / a0,
                (1 - k / q + k * k) / a0);
        }
    }
}
