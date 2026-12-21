using System;

namespace PuckMusicPlayer.Player.Audio
{
    /// <summary>
    /// What the audio thread applies to the music, as one immutable snapshot: the equalizer
    /// curve (or null when off or flat) and the normalisation gain.
    /// </summary>
    public sealed class SoundSnapshot
    {
        public static readonly SoundSnapshot Off = new SoundSnapshot(null, 1f);

        public SoundSnapshot(EqualizerCurve curve, float gain)
        {
            Curve = curve;
            Gain = gain;
        }

        public EqualizerCurve Curve { get; }

        /// <summary>Linear gain for normalisation.</summary>
        public float Gain { get; }
    }

    /// <summary>
    /// The per-source audio processing: equalizer, then gain (ramped, so changes don't click),
    /// then a soft limiter that only touches samples near full scale. Owned by one audio source
    /// and run on the audio thread.
    /// </summary>
    public sealed class SoundProcessor
    {
        /// <summary>Samples below this pass untouched; above it they bend smoothly toward 1.</summary>
        public const float LimiterKnee = 0.89f;

        /// <summary>How long a gain change takes, in samples per channel at most.</summary>
        private const int RampFrames = 2048;

        private readonly EqualizerState equalizer = new EqualizerState();
        private float currentGain = 1f;

        public void Process(SoundSnapshot snapshot, float[] data, int channels)
        {
            if (snapshot == null || data == null || channels <= 0) return;

            if (snapshot.Curve != null && !snapshot.Curve.IsFlat)
            {
                equalizer.Process(snapshot.Curve, data, channels);
            }

            float target = snapshot.Gain;
            int frames = data.Length / channels;
            bool touched = snapshot.Curve != null || target != 1f || currentGain != 1f;
            if (!touched) return;

            float step = frames > 0 ? (target - currentGain) / Math.Min(frames, RampFrames) : 0f;
            int index = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                if (currentGain != target)
                {
                    currentGain += step;
                    if ((step > 0 && currentGain > target) || (step < 0 && currentGain < target)) currentGain = target;
                }
                for (int c = 0; c < channels; c++, index++)
                {
                    data[index] = Limit(data[index] * currentGain);
                }
            }
            currentGain = target;
        }

        /// <summary>A soft knee: identity below the knee, then a tanh curve that never passes 1.</summary>
        public static float Limit(float x)
        {
            float abs = Math.Abs(x);
            if (abs <= LimiterKnee) return x;
            float room = 1f - LimiterKnee;
            float bent = LimiterKnee + room * (float)Math.Tanh((abs - LimiterKnee) / room);
            return x < 0 ? -bent : bent;
        }
    }
}
