using System;
using HarmonyLib;
using PuckMusicPlayer.Player;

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

        private Harmony harmony;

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
                Log.Info("Enabled");
                return true;
            }
            catch (Exception e)
            {
                Log.Exception("Failed to enable", e);
                return false;
            }
        }

        public bool OnDisable()
        {
            try
            {
                // Hand the music back to the game before the patches go.
                PlayerModule.Disable();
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
