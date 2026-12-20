using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;

namespace PuckMusicPlayer.Import
{
    /// <summary>
    /// Plain HTTPS GETs for <see cref="SongInfoLookup"/>, on the import thread. Keeps to each
    /// service's free rate limit by spacing requests per host (Odesli allows 10 a minute).
    /// </summary>
    internal sealed class GameWebFetcher : IWebFetcher
    {
        private const int TimeoutMs = 10000;
        private const int MaxBytes = 8 * 1024 * 1024;

        private static readonly Dictionary<string, TimeSpan> MinGapByHost = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase)
        {
            { "api.song.link", TimeSpan.FromSeconds(6.5) },
            { "itunes.apple.com", TimeSpan.FromSeconds(3) },
            { "api.deezer.com", TimeSpan.FromSeconds(0.5) },
        };

        private readonly Dictionary<string, DateTime> lastRequestByHost = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly object gate = new object();

        static GameWebFetcher()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch (NotSupportedException)
            {
                // Older runtimes negotiate TLS 1.2 on their own.
            }
        }

        public byte[] Get(string url)
        {
            try
            {
                var uri = new Uri(url);
                WaitForTurn(uri.Host);

                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = "GET";
                request.Timeout = TimeoutMs;
                request.ReadWriteTimeout = TimeoutMs;
                request.UserAgent = "PuckMusicPlayer/" + typeof(GameWebFetcher).Assembly.GetName().Version;
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (var response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[16384];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        memory.Write(buffer, 0, read);
                        if (memory.Length > MaxBytes) return null;
                    }
                    return memory.ToArray();
                }
            }
            catch (Exception e)
            {
                // Not found, offline, rate limited, blocked: the import just goes ahead without it.
                Plugin.Log.Warning("Lookup request failed (" + SafeHost(url) + "): " + e.Message);
                return null;
            }
        }

        private void WaitForTurn(string host)
        {
            TimeSpan wait = TimeSpan.Zero;
            lock (gate)
            {
                DateTime now = DateTime.UtcNow;
                if (MinGapByHost.TryGetValue(host, out TimeSpan gap) && lastRequestByHost.TryGetValue(host, out DateTime last))
                {
                    DateTime next = last + gap;
                    if (next > now) wait = next - now;
                }
                lastRequestByHost[host] = now + wait;
            }
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        }

        private static string SafeHost(string url)
        {
            try { return new Uri(url).Host; } catch (UriFormatException) { return "?"; }
        }
    }
}
