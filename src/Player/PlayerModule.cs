using System;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using PuckMusicPlayer.Player.UI;

namespace PuckMusicPlayer.Player
{
    /// <summary>Starts and stops the music player. Called from <see cref="Plugin"/>.</summary>
    internal static class PlayerModule
    {
        /// <summary>The mod's own folder (Puck/MusicPlayer), shared with the importer.</summary>
        public static string Folder => Plugin.ModDirectory;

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
                PlaylistCovers.Folder = System.IO.Path.Combine(Folder, "Covers");
                controller = MusicController.Create(Folder);
                Ui.ApplyTheme(controller.Settings.Theme);
                PlayerPanel panel = PlayerPanel.Create(controller.gameObject, controller);
                StartSharing(panel);
                MiniPlayer.Create(controller.gameObject, controller, panel);
                HotkeyListener.Create(controller.gameObject, controller, panel);
                MenuButtons.Panel = panel;
                MenuButtons.AddToExistingMenus();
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

        /// <summary>Sharing is optional: if it can't start, the player still works.</summary>
        private static void StartSharing(PlayerPanel panel)
        {
            try
            {
                Share.Game.ShareService share = Share.Game.ShareService.Create(controller.gameObject, controller);
                panel.AttachSharing(share);
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Could not start sharing", e);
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
            MenuButtons.RemoveAll();
            Thumbnails.Clear();
        }
    }
}
