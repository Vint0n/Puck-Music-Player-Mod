using System;
using System.IO;
using HarmonyLib;
using PuckMusicPlayer.Player;
using PuckMusicPlayer.Player.Audio;
using PuckMusicPlayer.Import;

namespace PuckMusicPlayer
{
    /// <summary>
    /// Entry point. Puck loads the first DLL in Plugins/&lt;mod&gt;/ and creates the first
    /// class that implements IPuckPlugin, so this mod must stay a single DLL.
    /// </summary>
    public class Plugin : IPuckPlugin
    {
        public const string Id = "puck-music-player";

        internal static readonly Logger Log = new Logger("PuckMusicPlayer");

        /// <summary>Puck/MusicPlayer: the import folder, settings and playlists live here.</summary>
        public static string ModDirectory => Path.GetFullPath("./MusicPlayer");

        private Harmony harmony;

        private ImportService importService;

        public bool OnEnable()
        {
            try
            {
                harmony = new Harmony(Id);
                harmony.PatchAll(typeof(Plugin).Assembly);
                if (!PlayerModule.Enable())
                {
                    OnDisable();
                    return false;
                }
                StartImporter();
                StartSound();
                Log.Info("Enabled");
                return true;
            }
            catch (Exception e)
            {
                Log.Exception("Failed to enable", e);
                OnDisable();
                return false;
            }
        }

        /// <summary>The importer is optional: if it can't start, the player still works.</summary>
        private void StartImporter()
        {
            try
            {
                importService = new ImportService(Log, ModDirectory, ImportService.ResolveMusicDirectory());
                importService.Start();
            }
            catch (Exception e)
            {
                Log.Exception("Could not start the song importer", e);
                importService?.Dispose();
                importService = null;
            }
        }

        /// <summary>Normalisation and the equalizer are optional too.</summary>
        private static void StartSound()
        {
            try
            {
                SoundSystem.Start();
            }
            catch (Exception e)
            {
                Log.Exception("Could not start volume normalisation and the equalizer", e);
                try { SoundSystem.Stop(); } catch { }
            }
        }

        public bool OnDisable()
        {
            try
            {
                // Hand the music back to the game before the patches go.
                try { SoundSystem.Stop(); } catch (Exception e) { Log.Exception("Could not stop the sound effects", e); }
                PlayerModule.Disable();
                importService?.Dispose();
                importService = null;
                harmony?.UnpatchSelf();
                harmony = null;
                Log.Info("Disabled");
                return true;
            }
            catch (Exception e)
            {
                Log.Exception("Failed to disable", e);
                return false;
            }
        }
    }
}
