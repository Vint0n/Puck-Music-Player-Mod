using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PuckMusicPlayer.Share
{
    /// <summary>
    /// Just enough zip for song packs, written for the mod so it stays one DLL. The writer stores files
    /// uncompressed (mp3s and jpgs don't shrink anyway). The reader takes stored and deflated entries, so
    /// zips made with Windows' "Send to compressed folder" or 7-Zip work too. No zip64, no encryption.
    /// </summary>
    public sealed class ZipWriter : IDisposable
    {
        private readonly Stream output;
        private readonly List<Entry> entries = new List<Entry>();
        private readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private struct Entry
        {
            public byte[] Name;
            public uint Crc;
            public uint Size;
            public uint Offset;
            public ushort Time;
            public ushort Date;
        }

        public ZipWriter(Stream output)
        {
            this.output = output;
        }

        public void AddFile(string entryName, string path)
        {
            using (FileStream file = File.OpenRead(path))
            {
                Add(entryName, file, File.GetLastWriteTime(path));
            }
        }

        public void AddText(string entryName, string text)
        {
            using (MemoryStream data = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            {
                Add(entryName, data, DateTime.Now);
            }
        }

        /// <summary>Adds <paramref name="data"/>, which must be seekable: it's read twice (crc, then copy).</summary>
        public void Add(string entryName, Stream data, DateTime modified)
        {
            entryName = entryName.Replace('\\', '/');
            if (!names.Add(entryName))
            {
                throw new InvalidOperationException("Duplicate zip entry " + entryName);
            }
            long length = data.Length - data.Position;
            if (length > uint.MaxValue || output.Position > uint.MaxValue)
            {
                throw new IOException("The pack is too big (over 4 GB).");
            }
            long start = data.Position;
            uint crc = Crc32.Compute(data);
            data.Position = start;

            Entry entry = new Entry
            {
                Name = Encoding.UTF8.GetBytes(entryName),
                Crc = crc,
                Size = (uint)length,
                Offset = (uint)output.Position,
            };
            DosTime(modified, out entry.Time, out entry.Date);

            BinaryWriter w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            w.Write(0x04034b50u);
            w.Write((ushort)20);      // version needed
            w.Write((ushort)0x0800);  // flags: names are UTF-8
            w.Write((ushort)0);       // stored
            w.Write(entry.Time);
            w.Write(entry.Date);
            w.Write(entry.Crc);
            w.Write(entry.Size);
            w.Write(entry.Size);
            w.Write((ushort)entry.Name.Length);
            w.Write((ushort)0);
            w.Write(entry.Name);
            w.Flush();
            data.CopyTo(output);
            entries.Add(entry);
        }

        public void Dispose()
        {
            long directoryStart = output.Position;
            BinaryWriter w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            foreach (Entry entry in entries)
            {
                w.Write(0x02014b50u);
                w.Write((ushort)20);      // made by
                w.Write((ushort)20);      // version needed
                w.Write((ushort)0x0800);
                w.Write((ushort)0);
                w.Write(entry.Time);
                w.Write(entry.Date);
                w.Write(entry.Crc);
                w.Write(entry.Size);
                w.Write(entry.Size);
                w.Write((ushort)entry.Name.Length);
                w.Write((ushort)0);       // extra
                w.Write((ushort)0);       // comment
                w.Write((ushort)0);       // disk
                w.Write((ushort)0);       // internal attributes
                w.Write(0u);              // external attributes
                w.Write(entry.Offset);
                w.Write(entry.Name);
            }
            long directoryEnd = output.Position;
            w.Write(0x06054b50u);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write((ushort)entries.Count);
            w.Write((ushort)entries.Count);
            w.Write((uint)(directoryEnd - directoryStart));
            w.Write((uint)directoryStart);
            w.Write((ushort)0);
            w.Flush();
        }

        private static void DosTime(DateTime time, out ushort dosTime, out ushort dosDate)
        {
            if (time.Year < 1980)
            {
                time = new DateTime(1980, 1, 1);
            }
            dosTime = (ushort)((time.Hour << 11) | (time.Minute << 5) | (time.Second / 2));
            dosDate = (ushort)(((time.Year - 1980) << 9) | (time.Month << 5) | time.Day);
        }
    }

    /// <summary>Reads the entries of a zip file. See <see cref="ZipWriter"/> for what it supports.</summary>
    public sealed class ZipReader : IDisposable
    {
        private readonly Stream input;

        public ZipReader(Stream input)
        {
            this.input = input;
            Entries = ReadDirectory();
        }

        public IReadOnlyList<ZipEntry> Entries { get; }

        public static ZipReader Open(string path)
        {
            return new ZipReader(File.OpenRead(path));
        }

        /// <summary>Copies an entry's contents to <paramref name="destination"/>, checking its size and crc.</summary>
        public void Extract(ZipEntry entry, Stream destination)
        {
            input.Position = entry.LocalHeaderOffset;
            BinaryReader r = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            if (r.ReadUInt32() != 0x04034b50u)
            {
                throw new InvalidDataException("Damaged zip: bad entry header for " + entry.Name);
            }
            input.Position += 22;
            int nameLength = r.ReadUInt16();
            int extraLength = r.ReadUInt16();
            input.Position += nameLength + extraLength;

            Stream raw = new SubStream(input, input.Position, entry.CompressedSize);
            Stream data;
            switch (entry.Method)
            {
                case 0: data = raw; break;
                case 8: data = new DeflateStream(raw, CompressionMode.Decompress); break;
                default: throw new InvalidDataException(entry.Name + " uses a zip compression the mod can't read (method " + entry.Method + "). Zip it again with Windows or 7-Zip.");
            }
            using (data)
            {
                byte[] buffer = new byte[81920];
                uint crc = Crc32.Seed;
                long total = 0;
                int read;
                while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > entry.Size)
                    {
                        throw new InvalidDataException("Damaged zip: " + entry.Name + " is bigger than it says");
                    }
                    crc = Crc32.Update(crc, buffer, 0, read);
                    destination.Write(buffer, 0, read);
                }
                if (total != entry.Size || Crc32.Finish(crc) != entry.Crc)
                {
                    throw new InvalidDataException("Damaged zip: " + entry.Name + " doesn't check out");
                }
            }
        }

        public void ExtractToFile(ZipEntry entry, string path)
        {
            using (FileStream file = File.Create(path))
            {
                Extract(entry, file);
            }
        }

        public string ReadText(ZipEntry entry, int maxBytes = 1 << 20)
        {
            if (entry.Size > maxBytes)
            {
                throw new InvalidDataException(entry.Name + " is too big");
            }
            using (MemoryStream data = new MemoryStream())
            {
                Extract(entry, data);
                return Encoding.UTF8.GetString(data.ToArray());
            }
        }

        public void Dispose()
        {
            input.Dispose();
        }

        private List<ZipEntry> ReadDirectory()
        {
            long length = input.Length;
            if (length < 22)
            {
                throw new InvalidDataException("Not a zip file");
            }
            // The end record is in the last 22 + 65535 (comment) bytes.
            int tail = (int)Math.Min(length, 22 + 65535);
            byte[] buffer = new byte[tail];
            input.Position = length - tail;
            ReadFully(buffer);
            int end = -1;
            for (int i = tail - 22; i >= 0; i--)
            {
                if (buffer[i] == 0x50 && buffer[i + 1] == 0x4b && buffer[i + 2] == 0x05 && buffer[i + 3] == 0x06)
                {
                    end = i;
                    break;
                }
            }
            if (end < 0)
            {
                throw new InvalidDataException("Not a zip file");
            }
            int count = BitConverter.ToUInt16(buffer, end + 10);
            uint directorySize = BitConverter.ToUInt32(buffer, end + 12);
            uint directoryOffset = BitConverter.ToUInt32(buffer, end + 16);
            if (count == 0xFFFF || directoryOffset == 0xFFFFFFFF)
            {
                throw new InvalidDataException("This zip is too big for the mod (zip64)");
            }
            if (directoryOffset + (long)directorySize > length)
            {
                throw new InvalidDataException("Damaged zip");
            }

            List<ZipEntry> entries = new List<ZipEntry>(count);
            input.Position = directoryOffset;
            BinaryReader r = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            for (int i = 0; i < count; i++)
            {
                if (r.ReadUInt32() != 0x02014b50u)
                {
                    throw new InvalidDataException("Damaged zip directory");
                }
                r.ReadUInt16(); // made by
                r.ReadUInt16(); // needed
                ushort flags = r.ReadUInt16();
                ushort method = r.ReadUInt16();
                r.ReadUInt32(); // time and date
                uint crc = r.ReadUInt32();
                uint compressed = r.ReadUInt32();
                uint size = r.ReadUInt32();
                int nameLength = r.ReadUInt16();
                int extraLength = r.ReadUInt16();
                int commentLength = r.ReadUInt16();
                r.ReadUInt16(); // disk
                r.ReadUInt16(); // internal
                r.ReadUInt32(); // external
                uint offset = r.ReadUInt32();
                byte[] name = r.ReadBytes(nameLength);
                input.Position += extraLength + commentLength;
                if ((flags & 1) != 0)
                {
                    throw new InvalidDataException("Password-protected zips aren't supported");
                }
                if (compressed == 0xFFFFFFFF || size == 0xFFFFFFFF || offset == 0xFFFFFFFF)
                {
                    throw new InvalidDataException("This zip is too big for the mod (zip64)");
                }
                // Bit 11 marks UTF-8 names. Without it, names are in the old DOS code page; UTF-8 is
                // still the best guess for anything outside ASCII.
                string entryName = Encoding.UTF8.GetString(name).Replace('\\', '/');
                entries.Add(new ZipEntry(entryName, method, crc, compressed, size, offset));
            }
            return entries;
        }

        private void ReadFully(byte[] buffer)
        {
            int done = 0;
            while (done < buffer.Length)
            {
                int read = input.Read(buffer, done, buffer.Length - done);
                if (read <= 0)
                {
                    throw new EndOfStreamException();
                }
                done += read;
            }
        }

        /// <summary>A read-only window onto part of another stream.</summary>
        private sealed class SubStream : Stream
        {
            private readonly Stream inner;
            private readonly long start;
            private readonly long length;
            private long position;

            public SubStream(Stream inner, long start, long length)
            {
                this.inner = inner;
                this.start = start;
                this.length = length;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => length;

            public override long Position
            {
                get => position;
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                long left = length - position;
                if (left <= 0)
                {
                    return 0;
                }
                inner.Position = start + position;
                int read = inner.Read(buffer, offset, (int)Math.Min(count, left));
                position += read;
                return read;
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            // Leaves the zip's own stream open.
            protected override void Dispose(bool disposing) { }
        }
    }

    public sealed class ZipEntry
    {
        public ZipEntry(string name, int method, uint crc, long compressedSize, long size, long localHeaderOffset)
        {
            Name = name;
            Method = method;
            Crc = crc;
            CompressedSize = compressedSize;
            Size = size;
            LocalHeaderOffset = localHeaderOffset;
        }

        /// <summary>The path inside the zip, with forward slashes.</summary>
        public string Name { get; }

        public bool IsDirectory => Name.EndsWith("/", StringComparison.Ordinal);

        public int Method { get; }

        public uint Crc { get; }

        public long CompressedSize { get; }

        public long Size { get; }

        public long LocalHeaderOffset { get; }
    }

    internal static class Crc32
    {
        public const uint Seed = 0xFFFFFFFFu;

        private static readonly uint[] Table = BuildTable();

        public static uint Compute(Stream data)
        {
            byte[] buffer = new byte[81920];
            uint crc = Seed;
            int read;
            while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
            {
                crc = Update(crc, buffer, 0, read);
            }
            return Finish(crc);
        }

        public static uint Update(uint crc, byte[] buffer, int offset, int count)
        {
            for (int i = offset; i < offset + count; i++)
            {
                crc = Table[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
            }
            return crc;
        }

        public static uint Finish(uint crc) => crc ^ 0xFFFFFFFFu;

        private static uint[] BuildTable()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                table[i] = c;
            }
            return table;
        }
    }
}
