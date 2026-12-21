using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// Small cover images for song lists. Full covers can be megabytes each once decoded, so the lists use
    /// 96 px copies, made a few per frame so a long playlist doesn't stall the game, and kept in a small cache.
    /// </summary>
    internal static class Thumbnails
    {
        private const int Size = 96;
        private const int MaxCached = 1500;
        private const float RetryFailedSeconds = 15f;
        private const int LoadsPerFrame = 2;

        private static readonly Dictionary<string, (Texture2D Texture, LinkedListNode<string> Node)> cache =
            new Dictionary<string, (Texture2D, LinkedListNode<string>)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Cached paths, most recently used first.</summary>
        private static readonly LinkedList<string> recent = new LinkedList<string>();

        /// <summary>Covers that couldn't be read, and when. They are tried again later: the file may still have been being written.</summary>
        private static readonly Dictionary<string, float> failed = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<string> pending = new Queue<string>();
        private static readonly HashSet<string> queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The song's thumbnail, or null while it loads (or if it has no cover).</summary>
        public static Texture2D Get(Song song)
        {
            return Get(song?.CoverFilePath);
        }

        /// <summary>The thumbnail of any image file, such as a playlist cover, or null while it loads.</summary>
        public static Texture2D Get(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            if (failed.TryGetValue(path, out float failedAt))
            {
                if (Time.realtimeSinceStartup - failedAt < RetryFailedSeconds)
                {
                    return null;
                }
                failed.Remove(path);
            }
            if (cache.TryGetValue(path, out var entry) && entry.Texture != null)
            {
                recent.Remove(entry.Node);
                recent.AddFirst(entry.Node);
                return entry.Texture;
            }
            if (queued.Add(path))
            {
                pending.Enqueue(path);
            }
            return null;
        }

        /// <summary>Makes a few queued thumbnails. Returns true if any were made, so the caller can redraw.</summary>
        public static bool Pump()
        {
            bool made = false;
            for (int i = 0; i < LoadsPerFrame && pending.Count > 0; i++)
            {
                string path = pending.Dequeue();
                queued.Remove(path);
                Texture2D thumbnail = Make(path);
                if (thumbnail == null)
                {
                    failed[path] = Time.realtimeSinceStartup;
                    continue;
                }
                Store(path, thumbnail);
                made = true;
            }
            return made;
        }

        /// <summary>Forgets one image, so it is read again (its file was replaced).</summary>
        public static void Forget(string path)
        {
            if (!string.IsNullOrEmpty(path) && cache.TryGetValue(path, out var entry))
            {
                recent.Remove(entry.Node);
                cache.Remove(path);
                UnityEngine.Object.Destroy(entry.Texture);
            }
        }

        public static void Clear()
        {
            foreach (var entry in cache.Values)
            {
                if (entry.Texture != null)
                {
                    UnityEngine.Object.Destroy(entry.Texture);
                }
            }
            cache.Clear();
            recent.Clear();
            failed.Clear();
            pending.Clear();
            queued.Clear();
        }

        private static void Store(string path, Texture2D thumbnail)
        {
            if (cache.TryGetValue(path, out var existing))
            {
                recent.Remove(existing.Node);
                UnityEngine.Object.Destroy(existing.Texture);
            }
            cache[path] = (thumbnail, recent.AddFirst(path));
            // Drop the least recently used. The cap is well above any list on screen, so a shown cover isn't dropped.
            while (cache.Count > MaxCached && recent.Last != null)
            {
                string oldest = recent.Last.Value;
                recent.RemoveLast();
                if (cache.TryGetValue(oldest, out var old))
                {
                    cache.Remove(oldest);
                    UnityEngine.Object.Destroy(old.Texture);
                }
            }
        }

        // ImageConversion.LoadImage is looked up at run time: its module targets netstandard 2.1, which this
        // net4.8 build can't reference directly. It is the same call the game uses to load song covers.
        private static readonly Func<Texture2D, byte[], bool> loadImage = FindLoadImage();

        private static Func<Texture2D, byte[], bool> FindLoadImage()
        {
            System.Reflection.MethodInfo method = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule")
                ?.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]) });
            return method != null ? (Func<Texture2D, byte[], bool>)Delegate.CreateDelegate(typeof(Func<Texture2D, byte[], bool>), method) : null;
        }

        private static bool LoadImage(Texture2D texture, byte[] bytes)
        {
            return loadImage != null && loadImage(texture, bytes);
        }

        private static Texture2D Make(string path)
        {
            Texture2D full = null;
            RenderTexture target = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                full = new Texture2D(2, 2);
                if (!LoadImage(full, File.ReadAllBytes(path)))
                {
                    return null;
                }
                target = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                // Crop the middle square first, so a wide or tall cover isn't squashed into the square thumbnail.
                float side = Mathf.Min(full.width, full.height);
                Vector2 scale = new Vector2(side / full.width, side / full.height);
                Graphics.Blit(full, target, scale, new Vector2((1f - scale.x) / 2f, (1f - scale.y) / 2f));
                RenderTexture.active = target;
                Texture2D thumbnail = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                thumbnail.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                thumbnail.Apply(false, true);
                return thumbnail;
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not make a thumbnail of " + path + ": " + e.Message);
                return null;
            }
            finally
            {
                RenderTexture.active = previous;
                if (target != null)
                {
                    RenderTexture.ReleaseTemporary(target);
                }
                if (full != null)
                {
                    UnityEngine.Object.Destroy(full);
                }
            }
        }
    }
}
