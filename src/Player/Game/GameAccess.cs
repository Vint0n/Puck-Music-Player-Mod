using System;
using HarmonyLib;
using UnityEngine;

namespace PuckMusicPlayer.Player.Game
{
    /// <summary>
    /// The private parts of Puck's music code that the player uses. All reflection lives here, so a game
    /// update that renames something breaks in one place, at startup, with a clear log line.
    /// </summary>
    internal static class GameAccess
    {
        private static Action<MusicPlayback, MusicState, bool> applyMusicState;
        private static AccessTools.FieldRef<MusicPlayback, Coroutine> loadSongCoroutine;
        private static AccessTools.FieldRef<MusicPlayback, SongStream> stream;
        private static Action<MusicPlaybackState> setMusicPlaybackState;

        /// <summary>Resolves everything up front. Returns false, and logs why, if the game changed.</summary>
        public static bool Initialize()
        {
            try
            {
                applyMusicState = AccessTools.MethodDelegate<Action<MusicPlayback, MusicState, bool>>(
                    AccessTools.Method(typeof(MusicPlayback), "ApplyMusicState", new[] { typeof(MusicState), typeof(bool) })
                    ?? throw new MissingMethodException("MusicPlayback.ApplyMusicState(MusicState, bool)"));
                loadSongCoroutine = AccessTools.FieldRefAccess<MusicPlayback, Coroutine>("loadSongCoroutine");
                stream = AccessTools.FieldRefAccess<MusicPlayback, SongStream>("stream");
                setMusicPlaybackState = AccessTools.MethodDelegate<Action<MusicPlaybackState>>(
                    AccessTools.PropertySetter(typeof(GlobalStateManager), nameof(GlobalStateManager.MusicPlaybackState))
                    ?? throw new MissingMethodException("GlobalStateManager.MusicPlaybackState setter"));
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("The music player doesn't fit this version of Puck", e);
                return false;
            }
        }

        /// <summary>
        /// Plays song <paramref name="songId"/> at <paramref name="position"/> seconds, or pauses it there.
        /// This is the same path the game uses for server music, so fades, arena speakers,
        /// the Music volume slider and the now-playing widget all keep working.
        /// </summary>
        public static void Apply(MusicPlayback music, string songId, float position, bool isPlaying, bool hasNewPosition, uint sequence)
        {
            MusicState state = new MusicState
            {
                SongId = songId ?? string.Empty,
                Position = Mathf.Max(position, 0f),
                IsPlaying = isPlaying,
                Sequence = sequence,
                PositionSequence = sequence,
            };
            applyMusicState(music, state, hasNewPosition);
        }

        /// <summary>Publishes a new music state to the game's UI (its setter is internal).</summary>
        public static void SetMusicPlaybackState(MusicPlaybackState state)
        {
            setMusicPlaybackState(state);
        }

        /// <summary>True while the game is opening a song file.</summary>
        public static bool IsLoading(MusicPlayback music)
        {
            return loadSongCoroutine(music) != null;
        }

        /// <summary>True when the current song's audio is open and playable.</summary>
        public static bool IsReady(MusicPlayback music)
        {
            return stream(music)?.IsReady ?? false;
        }

        /// <summary>The current song's length in seconds, or 0 if none is open.</summary>
        public static float Length(MusicPlayback music)
        {
            SongStream songStream = stream(music);
            return songStream != null && songStream.IsReady ? songStream.Length : 0f;
        }
    }
}
