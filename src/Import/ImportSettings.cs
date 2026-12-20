using System;
using System.IO;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Import
{
    /// <summary>
    /// The importer's own settings, kept in Puck/MusicPlayer/importer.json, separate from
    /// the player's settings.json. Read and written from any thread.
    /// </summary>
    public static class ImportSettings
    {
        private static readonly object Gate = new object();
        private static Data data;

        private sealed class Data
        {
            [JsonProperty("lookUpOnline")]
            public bool LookUpOnline { get; set; } = true;
        }

        private static string FilePath => Path.Combine(Plugin.ModDirectory, "importer.json");

        /// <summary>
        /// When an imported song has no embedded cover or link, ask iTunes, Deezer and Odesli
        /// (song.link) for a cover and a Spotify link. Sends the song's artist and title to them.
        /// </summary>
        public static bool LookUpOnline
        {
            get
            {
                lock (Gate)
                {
                    return Load().LookUpOnline;
                }
            }
            set
            {
                lock (Gate)
                {
                    Data current = Load();
                    if (current.LookUpOnline == value) return;
                    current.LookUpOnline = value;
                    Save(current);
                }
            }
        }

        private static Data Load()
        {
            if (data != null) return data;
            try
            {
                if (File.Exists(FilePath))
                {
                    data = JsonConvert.DeserializeObject<Data>(File.ReadAllText(FilePath));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not read " + FilePath + ", using defaults: " + e.Message);
            }
            if (data == null)
            {
                data = new Data();
                Save(data);
            }
            return data;
        }

        private static void Save(Data value)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, JsonConvert.SerializeObject(value, Formatting.Indented));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(temp, FilePath);
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not save " + FilePath + ": " + e.Message);
            }
        }
    }
}
