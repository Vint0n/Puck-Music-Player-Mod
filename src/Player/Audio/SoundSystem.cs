using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HarmonyLib;
using PuckMusicPlayer.Import;
using PuckMusicPlayer.Player.Game;
using UnityEngine;

namespace PuckMusicPlayer.Player.Audio
{
    /// <summary>
    /// Volume normalisation and the equalizer, applied to the music.
    ///
    /// Every AudioSource that plays Puck's music (its own, and the arena speakers) gets a
    /// <see cref="MusicEffects"/> filter. Each frame the main thread works out what to apply
    /// (the equalizer curve, and the gain that brings the playing song to the target loudness)
    /// and publishes it as one snapshot that the filters read on the audio thread.
    ///
    /// Loudness is measured when a song is imported, and otherwise in the background on a
    /// low-priority thread: the playing song first, then the rest of the library while
    /// normalisation is on. Until a song is measured it plays at its own level.
    /// </summary>
    public static class SoundSystem
    {
        private static readonly object Gate = new object();
        private static SoundSettings settings;
        private static LoudnessCache cache;
        private static GameObject host;
        private static volatile SoundSnapshot snapshot = SoundSnapshot.Off;
        private static int settingsVersion;
        private static int measuredVersion;

        // Background measuring.
        private static readonly LinkedList<string> queue = new LinkedList<string>();
        private static readonly HashSet<string> failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly AutoResetEvent wake = new AutoResetEvent(false);
        private static Thread worker;
        private static int generation;
        private static volatile string measuring;
        private static bool libraryQueued;

        private static string SettingsPath => Path.Combine(Plugin.ModDirectory, "sound.json");

        private static string CachePath => Path.Combine(Plugin.ModDirectory, "loudness.json");

        /// <summary>What the music filters apply right now. Read on the audio thread.</summary>
        public static SoundSnapshot Snapshot => snapshot;

        /// <summary>The settings. Change them on the main thread, then call <see cref="SettingsChanged"/>.</summary>
        public static SoundSettings Settings
        {
            get
            {
                lock (Gate)
                {
                    if (settings == null) settings = SoundSettings.Load(SettingsPath);
                    return settings;
                }
            }
        }

        /// <summary>Goes up when the settings change or a song gets measured, for redrawing.</summary>
        public static int Version => Volatile.Read(ref settingsVersion) + Volatile.Read(ref measuredVersion);

        /// <summary>The file being measured right now, or null.</summary>
        public static string Measuring => measuring;

        /// <summary>How many songs are waiting to be measured.</summary>
        public static int QueuedCount
        {
            get { lock (queue) return queue.Count; }
        }

        /// <summary>
        /// Whether the effects are actually running: how many music sources called their
        /// filter in the last second. 0 while nothing plays.
        /// </summary>
        public static int ActiveSourceCount => MusicEffects.ActiveCount(1.0);

        /// <summary>The gain normalisation applies to the playing song, in dB, or null when it isn't measured yet.</summary>
        public static double? CurrentGainDb { get; private set; }

        private static LoudnessCache Cache
        {
            get
            {
                lock (Gate)
                {
                    if (cache == null) cache = new LoudnessCache(CachePath);
                    return cache;
                }
            }
        }

        public static void Start()
        {
            if (host != null) return;
            int mine = Interlocked.Increment(ref generation);
            host = new GameObject("PuckMusicPlayer Sound");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.hideFlags = HideFlags.HideAndDontSave;
            host.AddComponent<SoundDriver>();
            worker = new Thread(() => MeasureLoop(mine)) { IsBackground = true, Name = "PuckMusicPlayer Loudness", Priority = System.Threading.ThreadPriority.Lowest };
            worker.Start();
            AttachToMusic();
        }

        public static void Stop()
        {
            // A worker still finishing a song after this sees the new generation and stops.
            Interlocked.Increment(ref generation);
            libraryQueued = false;
            lastSongFile = null;
            lock (queue) queue.Clear();
            try { wake.Set(); } catch (ObjectDisposedException) { }
            snapshot = SoundSnapshot.Off;
            try
            {
                MusicOutput output = FindMusicOutput();
                if (output != null) DedicatedMusicSource.Restore(output);
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not hand the music back to the game's audio source: " + e.Message);
            }
            MusicEffects.RemoveAll();
            if (host != null)
            {
                UnityEngine.Object.Destroy(host);
                host = null;
            }
            try { Cache.Save(); } catch (Exception e) { Plugin.Log.Warning("Could not save loudness.json: " + e.Message); }
        }

        /// <summary>Saves the settings and applies them straight away.</summary>
        public static void SettingsChanged()
        {
            Interlocked.Increment(ref settingsVersion);
            try
            {
                Settings.Save(SettingsPath);
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not save sound.json: " + e.Message);
            }
            if (!Settings.Normalize)
            {
                // Nothing to measure for; the library is queued again if it's turned back on.
                lock (queue) queue.Clear();
                libraryQueued = false;
            }
            Refresh();
        }

        /// <summary>Applies the settings without saving them, for live changes such as dragging an equalizer band.</summary>
        public static void Preview()
        {
            Refresh();
        }

        /// <summary>Remembers a song's loudness measured elsewhere (the importer). Any thread.</summary>
        public static void RecordLoudness(string audioFile, double? lufs, double? peakDb)
        {
            if (string.IsNullOrEmpty(audioFile)) return;
            try
            {
                Cache.Set(audioFile, lufs, peakDb);
                Interlocked.Increment(ref measuredVersion);
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not remember the loudness of " + Path.GetFileName(audioFile) + ": " + e.Message);
            }
        }

        /// <summary>Attaches the music filter to the sources Puck plays music through.</summary>
        internal static void AttachToMusic()
        {
            MusicOutput output;
            try
            {
                output = FindMusicOutput();
                if (output == null) return;
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not find the music output: " + e.Message);
                return;
            }
            try
            {
                DedicatedMusicSource.Ensure(output);
            }
            catch (Exception e)
            {
                if (!dedicatedFailed) Plugin.Log.Exception("Could not give the music its own audio source", e);
                dedicatedFailed = true;
            }
            try
            {
                MusicEffects.AttachAll(Traverse.Create(output).Field("allSources").GetValue<List<AudioSource>>());
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not attach the equalizer to the music: " + e.Message);
            }
        }

        private static bool dedicatedFailed;

        private static MusicOutput FindMusicOutput()
        {
            MusicPlayback playback = MusicController.Instance?.Manager?.Music;
            return playback != null ? Traverse.Create(playback).Field("output").GetValue<MusicOutput>() : null;
        }

        // ---------------------------------------------------------------- Main thread, every frame

        private static string lastSongFile;
        private static int lastSampleRate;
        private static int lastMeasuredVersion = -1;

        internal static void Update()
        {
            string songFile = null;
            try
            {
                songFile = MusicController.Instance?.NowPlaying?.AudioFilePath;
            }
            catch (Exception)
            {
                // No song yet.
            }
            int rate = AudioSettings.outputSampleRate;
            int measured = Volatile.Read(ref measuredVersion);
            if (songFile == lastSongFile && rate == lastSampleRate && measured == lastMeasuredVersion) return;
            lastSongFile = songFile;
            lastSampleRate = rate;
            lastMeasuredVersion = measured;
            Refresh();
        }

        private static void Refresh()
        {
            SoundSettings current = Settings;
            int rate = lastSampleRate > 0 ? lastSampleRate : AudioSettings.outputSampleRate;
            EqualizerCurve curve = current.EqualizerOn && rate > 0 ? EqualizerCurve.Create(rate, current.Bands) : null;
            if (curve != null && curve.IsFlat) curve = null;

            float gain = 1f;
            CurrentGainDb = null;
            if (current.Normalize && lastSongFile != null)
            {
                SongLoudness loudness = Cache.Get(lastSongFile);
                if (loudness != null)
                {
                    double db = SoundSettings.NormalizationGainDb(loudness.Lufs, loudness.PeakDb);
                    CurrentGainDb = db;
                    gain = (float)Math.Pow(10, db / 20);
                }
                else
                {
                    QueueMeasure(lastSongFile, first: true);
                }
                if (!libraryQueued)
                {
                    libraryQueued = true;
                    QueueLibrary();
                }
            }
            snapshot = curve == null && gain == 1f ? SoundSnapshot.Off : new SoundSnapshot(curve, gain);
        }

        // ---------------------------------------------------------------- Measuring

        private static void QueueLibrary()
        {
            try
            {
                List<string> files = MusicController.Instance?.LibrarySongs()?
                    .Select(song => song.AudioFilePath)
                    .Where(file => !string.IsNullOrEmpty(file))
                    .ToList();
                if (files == null) return;
                foreach (string file in files)
                {
                    QueueMeasure(file, first: false);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not list songs to measure: " + e.Message);
            }
        }

        private static void QueueMeasure(string file, bool first)
        {
            lock (queue)
            {
                if (failed.Contains(file)) return;
                if (queue.Contains(file, StringComparer.OrdinalIgnoreCase))
                {
                    if (!first) return;
                    queue.Remove(queue.First(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase)));
                }
                if (first) queue.AddFirst(file);
                else queue.AddLast(file);
            }
            try { wake.Set(); } catch (ObjectDisposedException) { }
        }

        private static void MeasureLoop(int mine)
        {
            int sinceSave = 0;
            try
            {
                // Forget songs that are gone, so loudness.json doesn't grow forever.
                if (Cache.Prune() > 0) TrySave();
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not tidy loudness.json: " + e.Message);
            }
            while (Volatile.Read(ref generation) == mine)
            {
                string file = null;
                lock (queue)
                {
                    if (queue.Count > 0)
                    {
                        file = queue.First.Value;
                        queue.RemoveFirst();
                    }
                }
                if (file == null)
                {
                    if (sinceSave > 0)
                    {
                        TrySave();
                        sinceSave = 0;
                    }
                    wake.WaitOne(2000);
                    continue;
                }
                try
                {
                    if (Cache.Get(file) != null || !File.Exists(file)) continue;
                    measuring = file;
                    Interlocked.Increment(ref measuredVersion);
                    SongImporter.AudioAnalysis analysis = new SongImporter(".", ".", GameAudioDecoder.Open).Analyze(file);
                    Cache.Set(file, analysis.Lufs, analysis.PeakDb);
                    if (++sinceSave >= 10)
                    {
                        TrySave();
                        sinceSave = 0;
                    }
                }
                catch (Exception e)
                {
                    lock (queue) failed.Add(file);
                    Plugin.Log.Warning("Could not measure the loudness of " + Path.GetFileName(Path.GetDirectoryName(file)) + ": " + e.Message);
                }
                finally
                {
                    measuring = null;
                    Interlocked.Increment(ref measuredVersion);
                }
            }
            TrySave();
        }

        private static void TrySave()
        {
            try
            {
                Cache.Save();
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not save loudness.json: " + e.Message);
            }
        }

        /// <summary>Runs <see cref="Update"/> each frame and re-attaches the filters if the music sources change.</summary>
        private sealed class SoundDriver : MonoBehaviour
        {
            private float nextAttach;

            private void Update()
            {
                try
                {
                    SoundSystem.Update();
                    MusicEffects.ActiveCount(1.0); // logs the first call of each filter
                    // Cheap insurance for sources created without RebuildSourceLists (the patch covers the rest).
                    if (Time.unscaledTime >= nextAttach)
                    {
                        nextAttach = Time.unscaledTime + 2f;
                        AttachToMusic();
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.Exception("Sound update failed", e);
                    enabled = false;
                }
            }
        }
    }

    /// <summary>The filter on each music AudioSource: runs a <see cref="SoundProcessor"/> on the audio thread.</summary>
    public sealed class MusicEffects : MonoBehaviour
    {
        private static readonly List<MusicEffects> All = new List<MusicEffects>();

        private readonly SoundProcessor processor = new SoundProcessor();

        /// <summary>DSP time of the last filter call, written on the audio thread.</summary>
        private double lastCall = double.NegativeInfinity;
        private bool loggedFirstCall;
        private volatile bool called;

        internal static void AttachAll(IEnumerable<AudioSource> sources)
        {
            if (sources == null) return;
            foreach (AudioSource source in sources)
            {
                if (source == null) continue;
                // A source set to bypass effects would skip the filter without a word.
                if (source.bypassEffects) source.bypassEffects = false;
                if (source.GetComponent<MusicEffects>() == null) All.Add(source.gameObject.AddComponent<MusicEffects>());
            }
        }

        /// <summary>How many filters ran within the last <paramref name="seconds"/>. Main thread.</summary>
        internal static int ActiveCount(double seconds)
        {
            double now = AudioSettings.dspTime;
            int count = 0;
            foreach (MusicEffects effects in All)
            {
                if (effects == null) continue;
                if (effects.called && !effects.loggedFirstCall)
                {
                    effects.loggedFirstCall = true;
                    Plugin.Log.Info("Equalizer and normalisation running on " + effects.gameObject.name);
                }
                if (now - effects.lastCall <= seconds) count++;
            }
            return count;
        }

        internal static void RemoveAll()
        {
            foreach (MusicEffects effects in All)
            {
                if (effects != null) Destroy(effects);
            }
            All.Clear();
        }

        private void OnDestroy()
        {
            All.Remove(this);
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            try
            {
                lastCall = AudioSettings.dspTime;
                called = true;
                processor.Process(SoundSystem.Snapshot, data, channels);
            }
            catch (Exception)
            {
                // Never throw on the audio thread; the music just plays unprocessed.
            }
        }
    }

    /// <summary>Puts the filter on the music sources whenever Puck rebuilds them (speakers attached or removed).</summary>
    [HarmonyPatch(typeof(MusicOutput), "RebuildSourceLists")]
    internal static class MusicOutputSourcesPatch
    {
        private static void Postfix(List<AudioSource> ___allSources)
        {
            try
            {
                MusicEffects.AttachAll(___allSources);
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not attach the equalizer to the music: " + e.Message);
            }
        }
    }
}
