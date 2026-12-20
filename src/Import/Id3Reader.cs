using System;
using System.IO;
using System.Text;

namespace PuckMusicPlayer.Import
{
    /// <summary>The tags the importer needs from an audio file.</summary>
    public sealed class AudioTags
    {
        public string Title { get; set; }

        public string Artist { get; set; }

        /// <summary>Embedded front cover (or the first picture), if any.</summary>
        public byte[] CoverData { get; set; }

        /// <summary>The cover's file extension, ".jpg" or ".png", from its bytes.</summary>
        public string CoverExtension { get; set; }

        internal bool HasFrontCover { get; set; }
    }

    /// <summary>
    /// A small ID3 reader: ID3v2.2, 2.3 and 2.4 (title, artist, picture), with an ID3v1
    /// fallback for title and artist. Written here so the mod stays a single DLL.
    /// </summary>
    public static class Id3Reader
    {
        private const int MaxTagSize = 64 * 1024 * 1024;

        public static AudioTags Read(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                return Read(stream);
            }
        }

        public static AudioTags Read(Stream stream)
        {
            var tags = new AudioTags();
            try
            {
                ReadId3v2(stream, tags);
            }
            catch (Exception e) when (e is EndOfStreamException || e is IOException || e is ArgumentException)
            {
                // A broken tag shouldn't stop the import; fall back to what we have.
            }
            if (string.IsNullOrWhiteSpace(tags.Title) || string.IsNullOrWhiteSpace(tags.Artist))
            {
                ReadId3v1(stream, tags);
            }
            tags.Title = Clean(tags.Title);
            tags.Artist = Clean(tags.Artist);
            return tags;
        }

        private static void ReadId3v2(Stream stream, AudioTags tags)
        {
            if (!stream.CanSeek || stream.Length < 10) return;
            stream.Position = 0;
            var header = ReadExactly(stream, 10);
            if (header[0] != 'I' || header[1] != 'D' || header[2] != '3') return;

            int version = header[3];
            if (version < 2 || version > 4) return;
            byte flags = header[5];
            int size = SyncSafe(header, 6);
            if (size <= 0 || size > MaxTagSize) return;

            byte[] body = ReadExactly(stream, (int)Math.Min(size, stream.Length - 10));
            // Tag-wide unsynchronisation (v2.2/v2.3). v2.4 marks it per frame instead.
            bool tagUnsync = (flags & 0x80) != 0;
            if (tagUnsync && version < 4) body = RemoveUnsync(body, 0, body.Length);

            int pos = 0;
            if ((flags & 0x40) != 0 && version >= 3)
            {
                // Extended header: v2.3 size excludes itself, v2.4 size is sync-safe and includes itself.
                if (body.Length < 4) return;
                pos = version == 4 ? SyncSafe(body, 0) : BigEndian(body, 0, 4) + 4;
            }

            int idLength = version == 2 ? 3 : 4;
            int headerLength = version == 2 ? 6 : 10;
            while (pos + headerLength <= body.Length)
            {
                if (body[pos] == 0) break; // padding

                string id = Encoding.ASCII.GetString(body, pos, idLength);
                int frameSize = version == 2 ? BigEndian(body, pos + 3, 3)
                    : version == 4 ? SyncSafe(body, pos + 4)
                    : BigEndian(body, pos + 4, 4);
                int formatFlags = version >= 3 ? body[pos + 9] : 0;
                pos += headerLength;
                if (frameSize <= 0 || pos + frameSize > body.Length) break;

                byte[] frame = new byte[frameSize];
                Buffer.BlockCopy(body, pos, frame, 0, frameSize);
                pos += frameSize;

                if (version == 4)
                {
                    // Skip frames we can't read: compressed (0x08) or encrypted (0x04).
                    if ((formatFlags & 0x0C) != 0) continue;
                    int start = 0;
                    if ((formatFlags & 0x01) != 0) start = 4; // data length indicator
                    if ((formatFlags & 0x02) != 0 || tagUnsync) frame = RemoveUnsync(frame, start, frame.Length - start);
                    else if (start > 0) frame = Slice(frame, start);
                }
                else if (version == 3 && (formatFlags & 0xC0) != 0)
                {
                    continue; // compressed or encrypted
                }

                switch (id)
                {
                    case "TIT2":
                    case "TT2":
                        if (string.IsNullOrWhiteSpace(tags.Title)) tags.Title = ReadTextFrame(frame);
                        break;
                    case "TPE1":
                    case "TP1":
                        if (string.IsNullOrWhiteSpace(tags.Artist)) tags.Artist = ReadTextFrame(frame);
                        break;
                    case "APIC":
                        ReadPicture(frame, tags, isV22: false);
                        break;
                    case "PIC":
                        ReadPicture(frame, tags, isV22: true);
                        break;
                }
            }
        }

        private static void ReadId3v1(Stream stream, AudioTags tags)
        {
            if (!stream.CanSeek || stream.Length < 128) return;
            stream.Position = stream.Length - 128;
            byte[] tag = ReadExactly(stream, 128);
            if (tag[0] != 'T' || tag[1] != 'A' || tag[2] != 'G') return;
            if (string.IsNullOrWhiteSpace(tags.Title)) tags.Title = Latin1(tag, 3, 30).TrimEnd('\0', ' ');
            if (string.IsNullOrWhiteSpace(tags.Artist)) tags.Artist = Latin1(tag, 33, 30).TrimEnd('\0', ' ');
        }

        private static string ReadTextFrame(byte[] frame)
        {
            if (frame.Length < 2) return null;
            string text = Decode(frame, 1, frame.Length - 1, frame[0]);
            // v2.4 allows several values separated by NUL; the first one is enough.
            int nul = text.IndexOf('\0');
            return nul >= 0 ? text.Substring(0, nul) : text;
        }

        private static void ReadPicture(byte[] frame, AudioTags tags, bool isV22)
        {
            if (frame.Length < 4) return;
            int encoding = frame[0];
            int pos = 1;
            if (isV22)
            {
                pos += 3; // 3-byte image format, e.g. "JPG"
            }
            else
            {
                int mimeEnd = Array.IndexOf(frame, (byte)0, pos);
                if (mimeEnd < 0) return;
                pos = mimeEnd + 1;
            }
            if (pos >= frame.Length) return;
            byte pictureType = frame[pos++];
            pos = SkipEncodedString(frame, pos, encoding);
            if (pos < 0 || pos >= frame.Length) return;

            byte[] data = Slice(frame, pos);
            string extension = ImageExtension(data);
            if (extension == null) return; // only formats Puck can load

            // Prefer the front cover (type 3); otherwise keep the first picture.
            bool isFront = pictureType == 3;
            if (tags.CoverData == null || (isFront && !tags.HasFrontCover))
            {
                tags.CoverData = data;
                tags.CoverExtension = extension;
            }
            if (isFront) tags.HasFrontCover = true;
        }

        /// <summary>Returns ".jpg" or ".png" for image bytes, or null for anything else.</summary>
        public static string ImageExtension(byte[] data)
        {
            if (data == null || data.Length < 4) return null;
            if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ".jpg";
            if (data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G') return ".png";
            return null;
        }

        private static int SkipEncodedString(byte[] data, int pos, int encoding)
        {
            bool wide = encoding == 1 || encoding == 2;
            if (!wide)
            {
                int end = Array.IndexOf(data, (byte)0, pos);
                return end < 0 ? -1 : end + 1;
            }
            for (int i = pos; i + 1 < data.Length; i += 2)
            {
                if (data[i] == 0 && data[i + 1] == 0) return i + 2;
            }
            return -1;
        }

        private static string Decode(byte[] data, int offset, int count, int encoding)
        {
            if (count <= 0) return string.Empty;
            switch (encoding)
            {
                case 1: // UTF-16 with BOM
                    if (count >= 2 && data[offset] == 0xFE && data[offset + 1] == 0xFF)
                        return Encoding.BigEndianUnicode.GetString(data, offset + 2, (count - 2) & ~1);
                    if (count >= 2 && data[offset] == 0xFF && data[offset + 1] == 0xFE)
                        return Encoding.Unicode.GetString(data, offset + 2, (count - 2) & ~1);
                    return Encoding.Unicode.GetString(data, offset, count & ~1);
                case 2: // UTF-16BE, no BOM
                    return Encoding.BigEndianUnicode.GetString(data, offset, count & ~1);
                case 3:
                    return Encoding.UTF8.GetString(data, offset, count);
                default:
                    return Latin1(data, offset, count);
            }
        }

        /// <summary>
        /// ISO-8859-1, decoded by hand: every byte is the same code point. Unity's Mono
        /// doesn't ship the encoding tables Encoding.GetEncoding(28591) can need.
        /// </summary>
        private static string Latin1(byte[] data, int offset, int count)
        {
            var chars = new char[count];
            for (int i = 0; i < count; i++) chars[i] = (char)data[offset + i];
            return new string(chars);
        }

        private static string Clean(string value)
        {
            if (value == null) return null;
            value = value.Replace("\0", string.Empty).Trim();
            return value.Length == 0 ? null : value;
        }

        private static byte[] RemoveUnsync(byte[] data, int offset, int count)
        {
            var result = new byte[count];
            int length = 0;
            for (int i = offset; i < offset + count; i++)
            {
                result[length++] = data[i];
                if (data[i] == 0xFF && i + 1 < offset + count && data[i + 1] == 0x00) i++;
            }
            Array.Resize(ref result, length);
            return result;
        }

        private static byte[] Slice(byte[] data, int start)
        {
            var result = new byte[data.Length - start];
            Buffer.BlockCopy(data, start, result, 0, result.Length);
            return result;
        }

        private static int SyncSafe(byte[] b, int i)
        {
            return ((b[i] & 0x7F) << 21) | ((b[i + 1] & 0x7F) << 14) | ((b[i + 2] & 0x7F) << 7) | (b[i + 3] & 0x7F);
        }

        private static int BigEndian(byte[] b, int i, int count)
        {
            int value = 0;
            for (int k = 0; k < count; k++) value = (value << 8) | b[i + k];
            return value;
        }

        private static byte[] ReadExactly(Stream stream, int count)
        {
            var buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0) throw new EndOfStreamException();
                read += n;
            }
            return buffer;
        }
    }
}
