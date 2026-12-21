using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace PuckMusicPlayer.Player.Audio
{
    /// <summary>Spotify's volume levels: the loudness songs are normalised to.</summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public enum VolumeLevel
    {
        Quiet,
        Normal,
        Loud,
    }

    /// <summary>An equalizer preset: six band gains in dB, 60 Hz to 15 kHz.</summary>
    public sealed class EqPreset
    {
        public EqPreset(string name, params float[] gainsDb)
        {
            Name = name;
            GainsDb = gainsDb;
        }

        public string Name { get; }

        public float[] GainsDb { get; }
    }

    /// <summary>
    /// The volume controls: normalisation, the volume level and the equalizer. Saved in
    /// Puck/MusicPlayer/sound.json. Changed on the main thread; the audio thread reads
    /// snapshots made from it (see SoundProcessor).
    /// </summary>
    public sealed class SoundSettings
    {
        /// <summary>The name shown when the bands don't match any preset.</summary>
        public const string ManualPreset = "Manual";

        /// <summary>Built-in presets, roughly Spotify's.</summary>
        public static readonly IReadOnlyList<EqPreset> BuiltInPresets = new[]
        {
            new EqPreset("Flat", 0, 0, 0, 0, 0, 0),
            new EqPreset("Bass Booster", 6, 4, 1, 0, 0, 0),
            new EqPreset("Bass Reducer", -6, -4, -1, 0, 0, 0),
            new EqPreset("Treble Booster", 0, 0, 0, 1, 4, 6),
            new EqPreset("Treble Reducer", 0, 0, 0, -1, -4, -6),
            new EqPreset("Vocal Booster", -2, -1, 2, 4, 3, 0),
            new EqPreset("Acoustic", 4, 3, 1, 1, 3, 3),
            new EqPreset("Dance", 5, 6, 2, 0, 2, 3),
            new EqPreset("Electronic", 5, 3, 0, -1, 2, 4),
            new EqPreset("Hip-Hop", 5, 4, 1, 2, -1, 2),
            new EqPreset("Pop", -1, 1, 3, 3, 1, -1),
            new EqPreset("Rock", 5, 3, -2, -1, 2, 4),
            new EqPreset("Loudness", 6, 3, 0, -2, 1, 5),
            new EqPreset("Late Night", 3, 3, 1, -1, 1, 2),
        };

        [JsonProperty("normalize")]
        public bool Normalize { get; set; } = true;

        [JsonProperty("level")]
        public VolumeLevel Level { get; set; } = VolumeLevel.Normal;

        [JsonProperty("equalizer")]
        public bool EqualizerOn { get; set; }

        [JsonProperty("bands")]
        public float[] Bands { get; set; } = new float[EqualizerCurve.BandCount];

        [JsonProperty("presets")]
        public List<SavedPreset> UserPresets { get; set; } = new List<SavedPreset>();

        public sealed class SavedPreset
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("bands")]
            public float[] Bands { get; set; }
        }

        /// <summary>The loudness each level aims for, in LUFS (Spotify's values).</summary>
        public static double TargetLufs(VolumeLevel level)
        {
            switch (level)
            {
                case VolumeLevel.Quiet: return -23;
                case VolumeLevel.Loud: return -11;
                default: return -14;
            }
        }

        /// <summary>
        /// The gain in dB that brings a song to the level's loudness. Quiet and Normal never
        /// raise a song past 1 dB below its peak, so they never distort; Loud may, and the
        /// limiter catches it (that's the "may reduce audio quality"). Unmeasured songs get 0.
        /// </summary>
        public static double NormalizationGainDb(VolumeLevel level, double? songLufs, double? peakDb)
        {
            if (!songLufs.HasValue) return 0;
            double gain = TargetLufs(level) - songLufs.Value;
            if (level != VolumeLevel.Loud && peakDb.HasValue) gain = Math.Min(gain, -1 - peakDb.Value);
            return Math.Max(-24, Math.Min(12, gain));
        }

        /// <summary>All presets, built-in then saved ones.</summary>
        public IEnumerable<EqPreset> AllPresets()
        {
            foreach (EqPreset preset in BuiltInPresets) yield return preset;
            foreach (SavedPreset saved in UserPresets ?? Enumerable.Empty<SavedPreset>())
            {
                if (!string.IsNullOrWhiteSpace(saved?.Name) && saved.Bands != null) yield return new EqPreset(saved.Name, Clean(saved.Bands));
            }
        }

        /// <summary>The preset matching the current bands, or "Manual".</summary>
        public string CurrentPresetName()
        {
            float[] bands = Clean(Bands);
            foreach (EqPreset preset in AllPresets().Reverse())
            {
                if (Same(bands, preset.GainsDb)) return preset.Name;
            }
            return ManualPreset;
        }

        public void ApplyPreset(EqPreset preset)
        {
            Bands = Clean(preset.GainsDb);
        }

        public void SetBand(int band, float gainDb)
        {
            float[] bands = Clean(Bands);
            if (band < 0 || band >= bands.Length) return;
            bands[band] = Round(Clamp(gainDb));
            Bands = bands;
        }

        public void ResetBands()
        {
            Bands = new float[EqualizerCurve.BandCount];
        }

        /// <summary>
        /// Saves the current bands under a name, replacing a saved preset of that name.
        /// Built-in names are taken, so "Rock" becomes "Rock (2)". Returns the name used.
        /// </summary>
        public string SavePreset(string name)
        {
            name = (name ?? string.Empty).Trim();
            if (name.Length == 0) name = "My preset";
            if (name.Length > 32) name = name.Substring(0, 32).Trim();
            string wanted = name;
            for (int n = 2; IsBuiltIn(name) || name == ManualPreset; n++) name = wanted + " (" + n + ")";

            if (UserPresets == null) UserPresets = new List<SavedPreset>();
            UserPresets.RemoveAll(p => p != null && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            UserPresets.Add(new SavedPreset { Name = name, Bands = Clean(Bands) });
            return name;
        }

        public bool DeletePreset(string name)
        {
            return UserPresets != null && UserPresets.RemoveAll(p => p != null && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        /// <summary>A name for the next saved preset: "My preset", "My preset 2", ...</summary>
        public string NextPresetName()
        {
            for (int n = 1; ; n++)
            {
                string name = n == 1 ? "My preset" : "My preset " + n;
                if (UserPresets == null || !UserPresets.Any(p => p != null && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) return name;
            }
        }

        public static bool IsBuiltIn(string name)
        {
            return BuiltInPresets.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        public static SoundSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    SoundSettings loaded = JsonConvert.DeserializeObject<SoundSettings>(File.ReadAllText(path));
                    if (loaded != null)
                    {
                        loaded.Bands = Clean(loaded.Bands);
                        if (loaded.UserPresets == null) loaded.UserPresets = new List<SavedPreset>();
                        loaded.UserPresets.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Name) || p.Bands == null);
                        if (!Enum.IsDefined(typeof(VolumeLevel), loaded.Level)) loaded.Level = VolumeLevel.Normal;
                        return loaded;
                    }
                }
            }
            catch (Exception)
            {
                // A broken file falls back to the defaults; the next save replaces it.
            }
            return new SoundSettings();
        }

        public void Save(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(this, Formatting.Indented));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        private static float[] Clean(float[] bands)
        {
            var result = new float[EqualizerCurve.BandCount];
            for (int i = 0; i < result.Length; i++)
            {
                float value = bands != null && i < bands.Length ? bands[i] : 0f;
                result[i] = float.IsNaN(value) ? 0f : Clamp(value);
            }
            return result;
        }

        private static float Clamp(float value) => Math.Max(-EqualizerCurve.MaxGainDb, Math.Min(EqualizerCurve.MaxGainDb, value));

        private static float Round(float value) => (float)Math.Round(value * 2, MidpointRounding.AwayFromZero) / 2;

        private static bool Same(float[] a, float[] b)
        {
            for (int i = 0; i < EqualizerCurve.BandCount; i++)
            {
                if (Math.Abs(a[i] - (i < b.Length ? b[i] : 0f)) > 0.01f) return false;
            }
            return true;
        }
    }
}
