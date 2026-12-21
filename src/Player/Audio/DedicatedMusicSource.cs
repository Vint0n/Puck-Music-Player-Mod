using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PuckMusicPlayer.Player.Audio
{
    /// <summary>
    /// Gives the music its own AudioSource, on its own child GameObject, in place of the
    /// AudioSource on Puck's AudioManager object, which plays the music when it isn't going
    /// through the arena speakers (menus, and "Play music dry").
    ///
    /// Why: an audio filter (OnAudioFilterRead) runs on the AudioSource of its own GameObject,
    /// and Unity doesn't say which one when an object has several, so on a shared object the
    /// equalizer could end up on another source, or on none. On an object of its own it can't.
    ///
    /// The new source copies everything from the old one (mixer group, volume, 3D settings),
    /// takes over the clip and the play position without a gap, and MusicOutput's
    /// <c>audioSource</c> field is pointed at it. <see cref="Restore"/> hands back.
    /// </summary>
    internal static class DedicatedMusicSource
    {
        public const string ObjectName = "PuckMusicPlayer Music";

        private static readonly FieldInfo SourceField = AccessTools.Field(typeof(MusicOutput), "audioSource");
        private static readonly MethodInfo RebuildMethod = AccessTools.Method(typeof(MusicOutput), "RebuildSourceLists");

        private static AudioSource original;
        private static AudioSource dedicated;

        /// <summary>Swaps in the dedicated source if it isn't already. Main thread.</summary>
        public static void Ensure(MusicOutput output)
        {
            if (output == null || SourceField == null || RebuildMethod == null) return;
            var current = SourceField.GetValue(output) as AudioSource;
            if (current == null) return;
            if (current == dedicated) return;
            if (current.gameObject.name == ObjectName) return;
            // Puck made a new music output (it rebuilds it when the audio manager respawns): drop our old source.
            if (dedicated != null) UnityEngine.Object.Destroy(dedicated.gameObject);
            dedicated = null;

            var host = new GameObject(ObjectName);
            host.transform.SetParent(current.transform, false);
            AudioSource source = host.AddComponent<AudioSource>();
            CopySettings(current, source);
            MusicEffects.AttachAll(new[] { source });

            // Take over the clip and position, then silence the old source.
            AudioClip clip = current.clip;
            bool playing = current.isPlaying;
            int position = clip != null ? current.timeSamples : 0;
            if (clip != null)
            {
                source.clip = clip;
                source.loop = current.loop;
                // Play, then seek, like Puck's own SeekTo; a paused song stays paused there, so UnPause works.
                source.Play();
                source.timeSamples = Mathf.Clamp(position, 0, Math.Max(0, clip.samples - 1));
                if (!playing) source.Pause();
            }

            KeepBaseVolume(output, current, source);
            SourceField.SetValue(output, source);
            RebuildMethod.Invoke(output, null);

            current.Stop();
            current.clip = null;
            original = current;
            dedicated = source;
            Plugin.Log.Info("The music now plays through its own audio source (" + Describe(source) + ")");
        }

        /// <summary>Points MusicOutput back at Puck's own source and removes ours. Main thread.</summary>
        public static void Restore(MusicOutput output)
        {
            if (dedicated == null || original == null || output == null || SourceField == null) return;
            if (SourceField.GetValue(output) as AudioSource == dedicated)
            {
                AudioClip clip = dedicated.clip;
                if (clip != null)
                {
                    original.clip = clip;
                    original.loop = dedicated.loop;
                    original.volume = dedicated.volume;
                    bool playing = dedicated.isPlaying;
                    original.Play();
                    original.timeSamples = dedicated.timeSamples;
                    if (!playing) original.Pause();
                }
                KeepBaseVolume(output, dedicated, original);
                SourceField.SetValue(output, original);
                RebuildMethod?.Invoke(output, null);
            }
            UnityEngine.Object.Destroy(dedicated.gameObject);
            dedicated = null;
            original = null;
        }

        private static void CopySettings(AudioSource from, AudioSource to)
        {
            to.playOnAwake = false;
            to.outputAudioMixerGroup = from.outputAudioMixerGroup;
            to.volume = from.volume;
            to.pitch = from.pitch;
            to.mute = from.mute;
            to.priority = from.priority;
            to.panStereo = from.panStereo;
            to.spatialBlend = from.spatialBlend;
            to.spatialize = from.spatialize;
            to.spatializePostEffects = from.spatializePostEffects;
            to.reverbZoneMix = from.reverbZoneMix;
            to.dopplerLevel = from.dopplerLevel;
            to.spread = from.spread;
            to.rolloffMode = from.rolloffMode;
            to.minDistance = from.minDistance;
            to.maxDistance = from.maxDistance;
            to.ignoreListenerPause = from.ignoreListenerPause;
            to.ignoreListenerVolume = from.ignoreListenerVolume;
            to.bypassListenerEffects = from.bypassListenerEffects;
            to.bypassReverbZones = from.bypassReverbZones;
            to.bypassEffects = false;
            to.velocityUpdateMode = from.velocityUpdateMode;
            if (from.rolloffMode == AudioRolloffMode.Custom)
            {
                to.SetCustomCurve(AudioSourceCurveType.CustomRolloff, from.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            }
        }

        /// <summary>MusicOutput remembers each source's volume before its fades; carry that over.</summary>
        private static void KeepBaseVolume(MusicOutput output, AudioSource from, AudioSource to)
        {
            var bases = Traverse.Create(output).Field("baseVolumesBySource").GetValue<Dictionary<AudioSource, float>>();
            if (bases == null) return;
            if (bases.TryGetValue(from, out float value))
            {
                bases.Remove(from);
                bases[to] = value;
            }
        }

        private static string Describe(AudioSource source)
        {
            string group = source.outputAudioMixerGroup != null ? source.outputAudioMixerGroup.name : "no mixer group";
            return group + ", " + (source.spatialBlend > 0 ? "3D" : "2D");
        }
    }
}
