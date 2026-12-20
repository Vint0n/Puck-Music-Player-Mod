using System;
using System.IO;
using PuckMusicPlayer.Player.Game;
using PuckMusicPlayer.Player.UI;

namespace PuckMusicPlayer.Player
{
    /// <summary>Starts and stops the music player. Called from <see cref="Plugin"/>.</summary>
    internal static class PlayerModule
    {
        /// <summary>The mod's own folder, next to Puck's Music folder. The importer uses it too.</summary>
        public static string Folder => Path.GetFullPath("MusicPlayer");

        private static MusicController controller;

        public static bool Enable()
        {
            if (controller != null)
            {
                return true;
            }
            if (!GameAccess.Initialize())
            {
                return false;
            }
            try
            {
                controller = MusicController.Create(Folder);
                PlayerPanel panel = PlayerPanel.Create(controller.gameObject, controller);
                HotkeyListener.Create(controller.gameObject, controller, panel);
                Plugin.Log.Info("Music player started. Settings are in " + Folder);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Could not start the music player", e);
                Disable();
                return false;
            }
        }

        public static void Disable()
        {
            if (controller == null)
            {
                return;
            }
            try
            {
                controller.Shutdown();
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Could not stop the music player cleanly", e);
            }
            controller = null;
        }
    }
}
