using UnityEngine;

namespace PuckMusicPlayer.Player.Game
{
    /// <summary>
    /// The game's own Music volume (Settings, Audio, Music). The player's volume slider reads and sets this one
    /// setting, so moving either slider moves the other, and the value is saved by the game as usual.
    /// </summary>
    internal static class GameVolume
    {
        private static float beforeMute = 0.5f;

        /// <summary>The music volume, 0 to 1.</summary>
        public static float Value => Mathf.Clamp01(SettingsManager.MusicVolume);

        public static void Set(float value)
        {
            value = Mathf.Clamp01(value);
            if (Mathf.Approximately(value, SettingsManager.MusicVolume))
            {
                return;
            }
            // The same request the game's Audio settings slider sends: it applies, saves and updates that slider.
            EventManager.Trigger(new SettingsMusicVolumeChangeRequested(value));
        }

        /// <summary>Mutes, or brings back the volume from before muting.</summary>
        public static void ToggleMute()
        {
            float current = Value;
            if (current > 0.001f)
            {
                beforeMute = current;
                Set(0f);
            }
            else
            {
                Set(beforeMute > 0.001f ? beforeMute : 0.5f);
            }
        }
    }
}
