using System;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PuckMusicPlayer.Player.Game
{
    /// <summary>Polls the player's hotkeys. Keys are Unity Input System key names, set in the panel or settings.json.</summary>
    internal class HotkeyListener : MonoBehaviour
    {
        private MusicController controller;
        private PlayerPanel panel;

        public static HotkeyListener Create(GameObject host, MusicController controller, PlayerPanel panel)
        {
            HotkeyListener listener = host.AddComponent<HotkeyListener>();
            listener.controller = controller;
            listener.panel = panel;
            return listener;
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null || controller == null || panel == null || panel.IsRebinding || panel.IsTypingInTextField())
            {
                return;
            }
            try
            {
                HotkeySettings keys = controller.Settings.Hotkeys;
                if (WasPressed(keyboard, keys.TogglePanel))
                {
                    panel.Toggle();
                }
                if (WasPressed(keyboard, keys.PlayPause))
                {
                    controller.TogglePlayPause();
                }
                if (WasPressed(keyboard, keys.Next))
                {
                    controller.Next();
                }
                if (WasPressed(keyboard, keys.Previous))
                {
                    controller.Previous();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Music player hotkey failed", e);
            }
        }

        private static bool WasPressed(Keyboard keyboard, string keyName)
        {
            if (string.IsNullOrEmpty(keyName) || !Enum.TryParse(keyName, true, out Key key) || key == Key.None)
            {
                return false;
            }
            return keyboard[key].wasPressedThisFrame;
        }
    }
}
