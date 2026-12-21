using System;

namespace PuckMusicPlayer.Player.Audio
{
    /// <summary>
    /// A six-band equalizer like Spotify's: 60 Hz, 150 Hz, 400 Hz, 1 kHz, 2.4 kHz and 15 kHz,
    /// each ±12 dB. The filters are peaks tuned together so the response passes through every
    /// band's setting (see BuildMatched). Coefficients are
    /// immutable and swapped in whole, so the main thread can change the gains while the
    /// audio thread runs <see cref="EqualizerState.Process"/>.
    /// </summary>
    public sealed class EqualizerCurve
    {
        public static readonly float[] Frequencies = { 60f, 150f, 400f, 1000f, 2400f, 15000f };

        public const int BandCount = 6;
        public const float MaxGainDb = 12f;

        /// <summary>Wide bands (about 2 octaves) so the response between dots is a smooth hill, not a spike.</summary>
        private const double PeakQ = 0.7;

        private const int CorrectionRounds = 12;

        /// <summary>How far a single filter may go to make the sum land on its dot.</summary>
        private const double MaxFilterGainDb = 18;

        private readonly Biquad[] filters;

        private EqualizerCurve(int sampleRate, float[] gainsDb, Biquad[] filters)
        {
            SampleRate = sampleRate;
            GainsDb = gainsDb;
            this.filters = filters;
        }

        public int SampleRate { get; }

        /// <summary>The band gains this curve was made from (a copy, clamped).</summary>
        public float[] GainsDb { get; }

        /// <summary>True when every band is (near) 0 dB, so processing can be skipped.</summary>
        public bool IsFlat
        {
            get
            {
                foreach (float gain in GainsDb)
                {
                    if (Math.Abs(gain) > 0.05f) return false;
                }
                return true;
            }
        }

        internal Biquad[] Filters => filters;

        public static EqualizerCurve Create(int sampleRate, float[] gainsDb)
        {
            if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
            var gains = new float[BandCount];
            for (int i = 0; i < BandCount; i++)
            {
                float gain = gainsDb != null && i < gainsDb.Length ? gainsDb[i] : 0f;
                if (float.IsNaN(gain)) gain = 0f;
                gains[i] = Math.Max(-MaxGainDb, Math.Min(MaxGainDb, gain));
            }

            var filters = BuildMatched(sampleRate, gains);
            return new EqualizerCurve(sampleRate, gains, filters);
        }

        /// <summary>
        /// Peaking filters whose combined response passes through every band's setting.
        /// Each band's filter also lifts its neighbours a little, so set naively a +6 dB band
        /// next to another +6 dB band would read +8 at both and the curve wouldn't meet the
        /// dots. A few correction rounds solve for the filter gains that land on the targets.
        /// </summary>
        private static Biquad[] BuildMatched(int sampleRate, float[] targets)
        {
            var frequencies = new double[BandCount];
            for (int i = 0; i < BandCount; i++)
            {
                // A band above what the sample rate can carry would be unstable: keep it below Nyquist.
                frequencies[i] = Math.Min(Frequencies[i], sampleRate * 0.45);
            }

            var gains = new double[BandCount];
            for (int i = 0; i < BandCount; i++) gains[i] = targets[i];
            var filters = new Biquad[BandCount];
            for (int round = 0; ; round++)
            {
                for (int i = 0; i < BandCount; i++) filters[i] = Biquad.Peaking(sampleRate, frequencies[i], gains[i], PeakQ);
                if (round == CorrectionRounds) break;
                double worst = 0;
                for (int i = 0; i < BandCount; i++)
                {
                    double response = 0;
                    foreach (Biquad filter in filters) response += filter.MagnitudeDb(frequencies[i], sampleRate);
                    double error = targets[i] - response;
                    worst = Math.Max(worst, Math.Abs(error));
                    gains[i] = Math.Max(-MaxFilterGainDb, Math.Min(MaxFilterGainDb, gains[i] + error));
                }
                if (worst < 0.05) break;
            }
            return filters;
        }

        /// <summary>The curve's actual gain at a frequency, in dB.</summary>
        public double ResponseDb(double frequency)
        {
            double total = 0;
            foreach (Biquad filter in filters)
            {
                total += filter.MagnitudeDb(frequency, SampleRate);
            }
            return total;
        }
    }

    /// <summary>
    /// One audio source's equalizer memory. Not thread-safe: belongs to the audio thread.
    /// </summary>
    public sealed class EqualizerState
    {
        private const int MaxChannels = 8;

        // [channel * BandCount + band] = (x1, x2, y1, y2)
        private readonly double[] memory = new double[MaxChannels * EqualizerCurve.BandCount * 4];
        private EqualizerCurve lastCurve;

        /// <summary>Filters interleaved samples in place.</summary>
        public void Process(EqualizerCurve curve, float[] data, int channels)
        {
            if (curve == null || data == null || channels <= 0) return;
            if (curve != lastCurve)
            {
                // New coefficients keep the old memory: a smooth change, no click.
                if (lastCurve == null || lastCurve.SampleRate != curve.SampleRate) Array.Clear(memory, 0, memory.Length);
                lastCurve = curve;
            }
            int usable = Math.Min(channels, MaxChannels);
            Biquad[] filters = curve.Filters;
            for (int c = 0; c < usable; c++)
            {
                for (int b = 0; b < filters.Length; b++)
                {
                    Biquad f = filters[b];
                    int m = (c * EqualizerCurve.BandCount + b) * 4;
                    double x1 = memory[m], x2 = memory[m + 1], y1 = memory[m + 2], y2 = memory[m + 3];
                    for (int i = c; i < data.Length; i += channels)
                    {
                        double x = data[i];
                        double y = f.B0 * x + f.B1 * x1 + f.B2 * x2 - f.A1 * y1 - f.A2 * y2;
                        x2 = x1;
                        x1 = x;
                        y2 = y1;
                        y1 = y;
                        data[i] = (float)y;
                    }
                    // Flush denormals, which are slow on some CPUs.
                    if (Math.Abs(y1) < 1e-20) y1 = 0;
                    if (Math.Abs(y2) < 1e-20) y2 = 0;
                    memory[m] = x1;
                    memory[m + 1] = x2;
                    memory[m + 2] = y1;
                    memory[m + 3] = y2;
                }
            }
        }

        public void Reset()
        {
            Array.Clear(memory, 0, memory.Length);
            lastCurve = null;
        }
    }

    /// <summary>A second-order filter, normalised so a0 = 1. Formulas from the RBJ Audio EQ Cookbook.</summary>
    internal readonly struct Biquad
    {
        public readonly double B0, B1, B2, A1, A2;

        private Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
        {
            B0 = b0 / a0;
            B1 = b1 / a0;
            B2 = b2 / a0;
            A1 = a1 / a0;
            A2 = a2 / a0;
        }

        /// <summary>From coefficients already divided by a0.</summary>
        public static Biquad FromCoefficients(double b0, double b1, double b2, double a1, double a2)
        {
            return new Biquad(b0, b1, b2, 1, a1, a2);
        }

        public static Biquad Peaking(double rate, double frequency, double gainDb, double q)
        {
            double a = Math.Pow(10, gainDb / 40);
            double w = 2 * Math.PI * frequency / rate;
            double alpha = Math.Sin(w) / (2 * q);
            double cos = Math.Cos(w);
            return new Biquad(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
        }

        /// <summary>|H| at a frequency, in dB.</summary>
        public double MagnitudeDb(double frequency, double rate)
        {
            double w = 2 * Math.PI * frequency / rate;
            double cos1 = Math.Cos(w), sin1 = Math.Sin(w), cos2 = Math.Cos(2 * w), sin2 = Math.Sin(2 * w);
            double numRe = B0 + B1 * cos1 + B2 * cos2, numIm = -(B1 * sin1 + B2 * sin2);
            double denRe = 1 + A1 * cos1 + A2 * cos2, denIm = -(A1 * sin1 + A2 * sin2);
            double num = numRe * numRe + numIm * numIm;
            double den = denRe * denRe + denIm * denIm;
            return 10 * Math.Log10(Math.Max(num, 1e-30) / Math.Max(den, 1e-30));
        }
    }
}
