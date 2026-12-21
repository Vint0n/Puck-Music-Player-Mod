using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace PuckMusicPlayer.Player.Core
{
    /// <summary>Whose music the player follows.</summary>
    public enum MusicSource
    {
        /// <summary>The listener's own playlists, played only on this computer.</summary>
        MyMusic,
        /// <summary>Vanilla: the server picks the song (in the main menu, the game shuffles the library).</summary>
        Server,
    }

    /// <summary>Where the listener is, for the "when to play" setting.</summary>
    public enum PlayContext
    {
        MainMenu,
        Warmup,
        Goals,
        Breaks,
        DuringPlay,
    }

    public enum ContextPreset
    {
        Always,
        Vanilla,
        GoalsOnly,
        WarmupOnly,
        MainMenuOnly,
    }

    /// <summary>The "when to play" switches, one per <see cref="PlayContext"/>.</summary>
    public class PlayContexts
    {
        public bool MainMenu { get; set; } = true;
        public bool Warmup { get; set; } = true;
        public bool Goals { get; set; } = true;
        public bool Breaks { get; set; } = true;
        public bool DuringPlay { get; set; }

        public bool Allows(PlayContext context)
        {
            switch (context)
            {
                case PlayContext.MainMenu: return MainMenu;
                case PlayContext.Warmup: return Warmup;
                case PlayContext.Goals: return Goals;
                case PlayContext.Breaks: return Breaks;
                case PlayContext.DuringPlay: return DuringPlay;
                default: return false;
            }
        }

        public void Set(PlayContext context, bool value)
        {
            switch (context)
            {
                case PlayContext.MainMenu: MainMenu = value; break;
                case PlayContext.Warmup: Warmup = value; break;
                case PlayContext.Goals: Goals = value; break;
                case PlayContext.Breaks: Breaks = value; break;
                case PlayContext.DuringPlay: DuringPlay = value; break;
            }
        }

        public void Apply(ContextPreset preset)
        {
            foreach (PlayContext context in AllContexts)
            {
                Set(context, PresetAllows(preset, context));
            }
        }

        /// <summary>The preset these switches match, or null for a custom mix.</summary>
        public ContextPreset? MatchingPreset()
        {
            foreach (ContextPreset preset in (ContextPreset[])Enum.GetValues(typeof(ContextPreset)))
            {
                bool matches = true;
                foreach (PlayContext context in AllContexts)
                {
                    matches &= Allows(context) == PresetAllows(preset, context);
                }
                if (matches)
                {
                    return preset;
                }
            }
            return null;
        }

        public static readonly PlayContext[] AllContexts = (PlayContext[])Enum.GetValues(typeof(PlayContext));

        public static bool PresetAllows(ContextPreset preset, PlayContext context)
        {
            switch (preset)
            {
                case ContextPreset.Always: return true;
                case ContextPreset.Vanilla: return context != PlayContext.DuringPlay;
                case ContextPreset.GoalsOnly: return context == PlayContext.Goals;
                case ContextPreset.WarmupOnly: return context == PlayContext.Warmup;
                case ContextPreset.MainMenuOnly: return context == PlayContext.MainMenu;
                default: return false;
            }
        }
    }

    public enum MiniPlayerMode
    {
        /// <summary>Shows for a few seconds when a song starts, is paused or resumed, and while the mouse is over it.</summary>
        PopUp,
        AlwaysOn,
        Off,
    }

    /// <summary>The small on-screen player that replaces the game's now-playing popup.</summary>
    public class MiniPlayerSettings
    {
        public const float DefaultX = 1f;
        public const float DefaultY = 0.86f;

        [JsonConverter(typeof(StringEnumConverter))]
        public MiniPlayerMode Mode { get; set; } = MiniPlayerMode.PopUp;

        /// <summary>Horizontal position, from 0 (left edge of the screen) to 1 (right edge).</summary>
        public float X { get; set; } = DefaultX;

        /// <summary>Vertical position, from 0 (top of the screen) to 1 (bottom).</summary>
        public float Y { get; set; } = DefaultY;

        public const float DefaultPopUpSeconds = 5f;

        /// <summary>The old default, from before it was shortened: settings saved with it move to the new one.</summary>
        private const float OldDefaultPopUpSeconds = 8f;

        public float PopUpSeconds { get; set; } = DefaultPopUpSeconds;

        public void Normalize()
        {
            X = Clamp01(X, DefaultX);
            Y = Clamp01(Y, DefaultY);
            if (float.IsNaN(PopUpSeconds) || PopUpSeconds < 1f || PopUpSeconds > 120f || PopUpSeconds == OldDefaultPopUpSeconds)
            {
                PopUpSeconds = DefaultPopUpSeconds;
            }
        }

        private static float Clamp01(float value, float fallback)
        {
            return float.IsNaN(value) || float.IsInfinity(value) ? fallback : Math.Max(0f, Math.Min(1f, value));
        }
    }

    /// <summary>Player keys, as names of Unity Input System keys (UnityEngine.InputSystem.Key).</summary>
    public class HotkeySettings
    {
        /// <summary>Unset by default: the Music button in the main and Esc menus opens the player.</summary>
        public string TogglePanel { get; set; } = string.Empty;
        public string Previous { get; set; } = "F7";
        public string PlayPause { get; set; } = "F8";
        public string Next { get; set; } = "F9";
    }

    /// <summary>Everything the player remembers between sessions, saved as settings.json.</summary>
    public class PlayerSettings
    {
        public const string BuiltInPlaylistName = "All songs";

        private const int CurrentVersion = 2;

        /// <summary>Which version of the defaults the file was saved with, for one-time changes to them. 0 for files from before it existed.</summary>
        public int SettingsVersion { get; set; }

        [JsonConverter(typeof(StringEnumConverter))]
        public MusicSource Source { get; set; } = MusicSource.MyMusic;

        public PlayContexts PlayWhen { get; set; } = new PlayContexts();

        /// <summary>On a goal, jump to a song's drop like vanilla does, so the drop hits during the replay.</summary>
        public bool JumpToDropOnGoals { get; set; } = true;

        /// <summary>Play music "dry", straight to your ears, instead of through the arena's speakers.</summary>
        public bool DryAudio { get; set; }

        public MiniPlayerSettings MiniPlayer { get; set; } = new MiniPlayerSettings();

        public bool Shuffle { get; set; } = true;

        [JsonConverter(typeof(StringEnumConverter))]
        public LoopMode Loop { get; set; } = LoopMode.All;

        public string ActivePlaylist { get; set; } = BuiltInPlaylistName;

        public HotkeySettings Hotkeys { get; set; } = new HotkeySettings();

        /// <summary>The player's colors.</summary>
        public ThemeSettings Theme { get; set; } = new ThemeSettings();

        public static PlayerSettings Load(string path, Action<string> warn)
        {
            try
            {
                if (File.Exists(path))
                {
                    PlayerSettings settings = JsonConvert.DeserializeObject<PlayerSettings>(File.ReadAllText(path), JsonSettings);
                    if (settings != null)
                    {
                        settings.Normalize();
                        return settings;
                    }
                }
            }
            catch (Exception e)
            {
                warn?.Invoke("Could not read " + path + ", using defaults: " + e.Message);
                JsonFiles.TryBackUp(path, warn);
            }
            return new PlayerSettings();
        }

        public void Save(string path)
        {
            JsonFiles.WriteAtomically(path, JsonConvert.SerializeObject(this, JsonSettings));
        }

        private void Normalize()
        {
            PlayWhen = PlayWhen ?? new PlayContexts();
            Hotkeys = Hotkeys ?? new HotkeySettings();
            MiniPlayer = MiniPlayer ?? new MiniPlayerSettings();
            MiniPlayer.Normalize();
            if (SettingsVersion < 2 && Hotkeys.TogglePanel == "F6")
            {
                // F6 was the default way to open the player before the menus had a Music button.
                Hotkeys.TogglePanel = string.Empty;
            }
            SettingsVersion = CurrentVersion;
            Theme = Theme ?? new ThemeSettings();
            Theme.Normalize();
            if (string.IsNullOrEmpty(ActivePlaylist))
            {
                ActivePlaylist = BuiltInPlaylistName;
            }
        }

        internal static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver
            {
                NamingStrategy = new Newtonsoft.Json.Serialization.CamelCaseNamingStrategy(),
            },
        };
    }

    internal static class JsonFiles
    {
        /// <summary>Keeps an unreadable file as .broken, so the next save doesn't throw the listener's edits away.</summary>
        public static void TryBackUp(string path, Action<string> warn)
        {
            try
            {
                File.Copy(path, path + ".broken", overwrite: true);
            }
            catch (Exception e)
            {
                warn?.Invoke("Could not back up " + path + ": " + e.Message);
            }
        }

        /// <summary>Writes to a temporary file first, so a crash mid-write never leaves a half-written file.</summary>
        public static void WriteAtomically(string path, string contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + ".tmp";
            File.WriteAllText(temp, contents);
            if (!File.Exists(path))
            {
                File.Move(temp, path);
                return;
            }
            try
            {
                File.Replace(temp, path, null);
            }
            catch (PlatformNotSupportedException)
            {
                File.Copy(temp, path, overwrite: true);
                File.Delete(temp);
            }
        }
    }
}
