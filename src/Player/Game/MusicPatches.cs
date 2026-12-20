using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace PuckMusicPlayer.Player.Game
{
    /// <summary>
    /// The Harmony patches on Puck's music code. Each one does nothing unless the player is in control
    /// (source "My music"), so with "Server music" the game behaves exactly like vanilla.
    /// </summary>
    internal static class MusicPatches
    {
        /// <summary>Server music updates: remember them (for goal timing) but don't follow them.</summary>
        [HarmonyPatch(typeof(MusicPlayback), nameof(MusicPlayback.Client_ApplyMusicState))]
        private static class ClientApplyMusicState
        {
            private static bool Prefix(MusicState musicState)
            {
                if (!MusicController.InControl)
                {
                    return true;
                }
                MusicController.Instance.OnServerState(musicState);
                return false;
            }
        }

        /// <summary>The server's forced resync of a client (on join and after moderator commands).</summary>
        [HarmonyPatch(typeof(MusicPlayback), nameof(MusicPlayback.Client_ApplyForcedMusicState))]
        private static class ClientApplyForcedMusicState
        {
            private static bool Prefix(MusicState musicState)
            {
                if (!MusicController.InControl)
                {
                    return true;
                }
                MusicController.Instance.OnServerState(musicState);
                return false;
            }
        }

        /// <summary>The game's own shuffle of the whole library. The player's queue replaces it.</summary>
        [HarmonyPatch(typeof(MusicPlayback), nameof(MusicPlayback.SelectNextSong))]
        private static class SelectNextSong
        {
            private static bool Prefix()
            {
                return !MusicController.InControl;
            }
        }

        /// <summary>The skip button on the game's now-playing widget.</summary>
        [HarmonyPatch(typeof(MusicPlayback), nameof(MusicPlayback.Next))]
        private static class Next
        {
            private static bool Prefix()
            {
                if (!MusicController.InControl)
                {
                    return true;
                }
                MusicController.Instance.Next();
                return false;
            }
        }

        /// <summary>
        /// The end of a song. Online, the game would clear playback and wait for the server, so the player
        /// takes the end over and moves its own queue on.
        /// </summary>
        [HarmonyPatch(typeof(MusicPlayback), nameof(MusicPlayback.HasSongEnded))]
        private static class HasSongEnded
        {
            private static void Postfix(ref bool __result)
            {
                if (__result && MusicController.InControl)
                {
                    MusicController.Instance.OnSongEnded();
                    __result = false;
                }
            }
        }

        /// <summary>Songs were added to or removed from the Music folder.</summary>
        [HarmonyPatch(typeof(MusicPlayback), nameof(MusicPlayback.RefreshAfterLibraryChange))]
        private static class RefreshAfterLibraryChange
        {
            private static bool Prefix()
            {
                if (!MusicController.InControl)
                {
                    return true;
                }
                MusicController.Instance.OnLibraryChanged();
                return false;
            }
        }

        /// <summary>
        /// Tell the now-playing widget the music isn't server driven, so it shows its skip button.
        /// </summary>
        [HarmonyPatch(typeof(MusicPlayback), "PublishSongChange")]
        private static class PublishSongChange
        {
            private static void Postfix()
            {
                if (MusicController.InControl && GlobalStateManager.MusicPlaybackState.IsServerDriven)
                {
                    GameAccess.SetMusicPlaybackState(GlobalStateManager.MusicPlaybackState with { IsServerDriven = false });
                }
            }
        }

        /// <summary>Joining a server clears the game's playback; the player resumes the song afterwards.</summary>
        [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.OnNetworkSpawn))]
        private static class OnNetworkSpawn
        {
            private static void Prefix()
            {
                if (MusicController.InControl)
                {
                    MusicController.Instance.BeforeNetworkSpawn();
                }
            }

            private static void Postfix()
            {
                if (MusicController.InControl)
                {
                    MusicController.Instance.AfterNetworkSpawn();
                }
            }
        }

        /// <summary>
        /// The arena's speakers. Remembers them, and with "dry" audio on, plays through the game's own
        /// (non-spatial) music source instead. Works with either music source.
        /// </summary>
        [HarmonyPatch(typeof(MusicPlayback), nameof(MusicPlayback.AttachSpeakers))]
        private static class AttachSpeakers
        {
            private static void Prefix(ref IReadOnlyList<AudioSource> levelSpeakers)
            {
                MusicController controller = MusicController.Instance;
                if (controller == null)
                {
                    return;
                }
                controller.ArenaSpeakers = levelSpeakers;
                if (controller.Settings.DryAudio)
                {
                    levelSpeakers = Array.Empty<AudioSource>();
                }
            }
        }

        /// <summary>The game's own now-playing popup. The mini player replaces it.</summary>
        [HarmonyPatch(typeof(UIMusicPlayer), "ShouldBeVisible", MethodType.Getter)]
        private static class HideGameNowPlaying
        {
            private static void Postfix(ref bool __result)
            {
                if (MusicController.Instance != null)
                {
                    __result = false;
                }
            }
        }
    }
}
