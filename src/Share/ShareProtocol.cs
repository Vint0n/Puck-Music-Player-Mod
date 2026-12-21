using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Share
{
    /// <summary>Sends messages straight to another player. In game this is Steam's peer-to-peer networking.</summary>
    public interface IShareTransport
    {
        /// <summary>
        /// Queues a reliable, in-order message for <paramref name="peer"/>. Returns false if the send buffer is
        /// full, in which case the caller tries the same message again later.
        /// </summary>
        bool Send(ulong peer, byte[] message);
    }

    public enum TransferState
    {
        /// <summary>Offered; waiting for the receiver to answer.</summary>
        Offered,
        Sending,
        Done,
        Declined,
        Failed,
    }

    /// <summary>A playlist offered to or by another player, and the songs going along with it.</summary>
    public class Transfer
    {
        internal Transfer(int id, ulong peer, string peerName, SharedPlaylist playlist, bool incoming, double now)
        {
            Id = id;
            Peer = peer;
            PeerName = peerName;
            Playlist = playlist;
            Incoming = incoming;
            LastActivity = now;
        }

        public int Id { get; }

        public ulong Peer { get; }

        public string PeerName { get; }

        public SharedPlaylist Playlist { get; }

        public bool Incoming { get; }

        /// <summary>Songs for a Jam's queue: accepted without asking, and not made into a playlist.</summary>
        public bool IsJam { get; internal set; }

        public TransferState State { get; internal set; } = TransferState.Offered;

        /// <summary>Why it failed, for the listener.</summary>
        public string Error { get; internal set; }

        /// <summary>Songs the receiver asked for, as indexes into <see cref="Playlist"/>.</summary>
        public List<int> Wanted { get; internal set; } = new List<int>();

        public long TotalBytes { get; internal set; }

        public long DoneBytes { get; internal set; }

        public int SongsDone { get; internal set; }

        /// <summary>Incoming: the listener's ids for the playlist's songs, filled in as songs arrive or match.</summary>
        public Dictionary<int, string> LocalIds { get; } = new Dictionary<int, string>();

        public bool IsFinished => State == TransferState.Done || State == TransferState.Declined || State == TransferState.Failed;

        public float Progress => TotalBytes <= 0 ? (State == TransferState.Done ? 1f : 0f) : (float)Math.Min(1.0, DoneBytes / (double)TotalBytes);

        internal double LastActivity { get; set; }

        // Sending side.
        internal List<string> Folders { get; set; }
        internal Queue<byte[]> Outbox { get; } = new Queue<byte[]>();
        internal int SendSong { get; set; } = -1;
        internal Queue<SongFile> SendFiles { get; set; }
        internal FileStream SendStream { get; set; }
        internal bool SendKindIsAudio { get; set; }
        internal string CoverPath { get; set; }
        internal bool CoverSent { get; set; }
        internal bool PendingFinish { get; set; }

        // Receiving side.
        internal int ReceiveSong { get; set; } = -1;
        internal string ReceiveFolder { get; set; }
        internal FileStream ReceiveStream { get; set; }
        internal long ReceiveLeft { get; set; }
        internal bool ReceiveHasAudio { get; set; }
        internal bool ReceiveKindIsAudio { get; set; }
        internal string CoverFolder { get; set; }

        /// <summary>Both sides: whether the playlist's own cover image goes along.</summary>
        public bool WantCover { get; internal set; }

        /// <summary>Incoming: the playlist's cover image once it arrived, until <see cref="ShareProtocol.Received"/> returns.</summary>
        public string ReceivedCoverPath { get; internal set; }

        internal struct SongFile
        {
            public FileKind Kind;
            public string Path;
        }
    }

    internal enum FileKind : byte
    {
        Audio = 0,
        Json = 1,
        Cover = 2,
    }

    /// <summary>
    /// Sharing playlists and songs straight between players who have the mod.
    ///
    /// 1. Each side says <c>Hello</c> to the players it might share with; whoever answers has the mod.
    /// 2. The sender offers a playlist (each song's json fields and audio size, never the files).
    /// 3. The receiver sees the offer, matches it against their library, and accepts the songs they're
    ///    missing, or just the playlist, or declines. Nothing is sent without that answer.
    /// 4. The sender streams the files song by song. The receiver builds each song in a staging folder and
    ///    moves it into Puck/Music once complete, then makes the playlist.
    ///
    /// Every method runs on the game's main thread.
    /// </summary>
    public class ShareProtocol
    {
        public const int Version = 1;

        public const int ChunkSize = 64 * 1024;

        /// <summary>Bytes queued per <see cref="Pump"/>, so a big send doesn't stall a frame.</summary>
        public const int BytesPerPump = 1024 * 1024;

        public const double OfferTimeout = 180;

        public const double IdleTimeout = 45;

        /// <summary>Most songs in one offer: the offer is one Steam message, which holds at most 512 KB.</summary>
        public const int MaxOfferSongs = 1000;

        private const int MaxMessageBytes = 512 * 1024;

        private enum MessageType : byte
        {
            Hello = 1,
            HelloReply = 2,
            Offer = 10,
            Accept = 11,
            Decline = 12,
            FileStart = 20,
            Chunk = 21,
            Done = 23,
            Cancel = 30,
        }

        private readonly IShareTransport transport;
        private readonly SongInstaller installer;
        private readonly Func<LibraryMatcher> library;
        private readonly Func<double> clock;
        private readonly Action<string> log;
        private readonly Dictionary<ulong, Peer> peers = new Dictionary<ulong, Peer>();
        private readonly List<Transfer> transfers = new List<Transfer>();
        private int nextId = new Random().Next(1, int.MaxValue / 2);

        public ShareProtocol(IShareTransport transport, SongInstaller installer, Func<LibraryMatcher> library, Func<double> clock, Action<string> log = null)
        {
            this.transport = transport;
            this.installer = installer;
            this.library = library;
            this.clock = clock;
            this.log = log;
        }

        /// <summary>The name other players see for the listener.</summary>
        public string LocalName { get; set; } = "Player";

        public class Peer
        {
            public ulong Id;
            public string Name;
            public double LastSeen;
        }

        /// <summary>Raised when another player offers a playlist. Answer with <see cref="Accept"/> or <see cref="Decline"/>.</summary>
        public event Action<Transfer> Offered;

        /// <summary>Raised when a transfer changes state (not on every chunk).</summary>
        public event Action<Transfer> Changed;

        /// <summary>Raised when an incoming transfer is done: make the playlist from <see cref="Transfer.LocalIds"/>.</summary>
        public event Action<Transfer> Received;

        /// <summary>Asked about a Jam transfer; return true to accept it without asking the listener.</summary>
        public Func<Transfer, bool> AutoAccept { get; set; }

        public IReadOnlyList<Transfer> Transfers => transfers;

        /// <summary>Players known to have the mod, by Steam id.</summary>
        public IReadOnlyDictionary<ulong, Peer> Peers => peers;

        public bool HasMod(ulong peer) => peers.ContainsKey(peer);

        public void SayHello(ulong peer)
        {
            SendNow(peer, Message(MessageType.Hello, w => { w.Write(Version); w.Write(LocalName ?? string.Empty); }));
        }

        /// <summary>
        /// Offers <paramref name="playlist"/> to <paramref name="peer"/>. <paramref name="folders"/> are the songs'
        /// folders in Puck/Music, in the same order; each song's Size must be set for files to be sent.
        /// </summary>
        public Transfer Offer(ulong peer, SharedPlaylist playlist, List<string> folders, string coverImage = null, bool jam = false)
        {
            playlist.CoverImageSize = 0;
            if (coverImage != null && File.Exists(coverImage) && new FileInfo(coverImage).Length <= PlaylistCoverRules.MaxBytes)
            {
                playlist.CoverImageSize = new FileInfo(coverImage).Length;
            }
            else
            {
                coverImage = null;
            }
            if (playlist.Songs.Count > MaxOfferSongs)
            {
                throw new ArgumentException("A playlist can have at most " + MaxOfferSongs + " songs to send.");
            }
            string name = peers.TryGetValue(peer, out Peer known) ? known.Name : null;
            Transfer transfer = new Transfer(nextId++, peer, name, playlist, incoming: false, clock()) { Folders = folders, CoverPath = coverImage, IsJam = jam };
            transfers.Add(transfer);
            string json = JsonConvert.SerializeObject(playlist);
            transfer.Outbox.Enqueue(Message(MessageType.Offer, w => { w.Write(transfer.Id); w.Write(json); w.Write(jam); }));
            Pump();
            Changed?.Invoke(transfer);
            return transfer;
        }

        /// <summary>Accepts an offer. <paramref name="wanted"/> are the songs to send (indexes into the playlist); empty means just the playlist.</summary>
        public void Accept(Transfer transfer, IList<int> wanted)
        {
            if (!transfer.Incoming || transfer.State != TransferState.Offered)
            {
                return;
            }
            List<int> songs = wanted.Where(i => i >= 0 && i < transfer.Playlist.Songs.Count).Distinct().ToList();
            transfer.Wanted = songs;
            transfer.WantCover = transfer.Playlist.CoverImageSize > 0 && transfer.Playlist.CoverImageSize <= PlaylistCoverRules.MaxBytes;
            transfer.TotalBytes = songs.Sum(i => Math.Max(0, transfer.Playlist.Songs[i].Size));
            transfer.State = TransferState.Sending;
            transfer.LastActivity = clock();
            SendNow(transfer.Peer, Message(MessageType.Accept, w =>
            {
                w.Write(transfer.Id);
                w.Write(songs.Count);
                foreach (int i in songs) w.Write(i);
                w.Write(transfer.WantCover);
            }));
            Changed?.Invoke(transfer);
            if (songs.Count == 0 && !transfer.WantCover)
            {
                // Nothing to wait for: the sender sends Done straight away, but there's no need to wait for it.
                Finish(transfer);
            }
        }

        public void Decline(Transfer transfer)
        {
            if (transfer.State != TransferState.Offered || !transfer.Incoming)
            {
                return;
            }
            SendNow(transfer.Peer, Message(MessageType.Decline, w => w.Write(transfer.Id)));
            transfer.State = TransferState.Declined;
            Changed?.Invoke(transfer);
        }

        /// <summary>Stops a transfer from either side.</summary>
        public void Cancel(Transfer transfer, string reason = "Cancelled")
        {
            if (transfer.IsFinished)
            {
                return;
            }
            SendNow(transfer.Peer, Message(MessageType.Cancel, w => { w.Write(transfer.Id); w.Write(reason ?? string.Empty); }));
            Fail(transfer, reason);
        }

        /// <summary>Removes finished transfers from <see cref="Transfers"/>.</summary>
        public void ClearFinished()
        {
            transfers.RemoveAll(t => t.IsFinished);
        }

        /// <summary>Handles one message from <paramref name="peer"/>. Malformed messages are ignored.</summary>
        public void Receive(ulong peer, byte[] data)
        {
            if (data == null || data.Length == 0 || data.Length > MaxMessageBytes)
            {
                return;
            }
            try
            {
                using (BinaryReader r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    Handle(peer, (MessageType)r.ReadByte(), r);
                }
            }
            catch (Exception e) when (e is EndOfStreamException || e is IOException || e is JsonException || e is FormatException || e is ArgumentException)
            {
                log?.Invoke("Ignored a bad share message from " + peer + ": " + e.Message);
            }
        }

        /// <summary>Sends what's queued and checks timeouts. Call it every frame.</summary>
        public void Pump()
        {
            double now = clock();
            foreach (Transfer transfer in transfers.ToList())
            {
                if (transfer.IsFinished)
                {
                    continue;
                }
                double timeout = transfer.State == TransferState.Offered ? OfferTimeout : IdleTimeout;
                if (now - transfer.LastActivity > timeout)
                {
                    string reason = transfer.State == TransferState.Offered
                        ? (transfer.Incoming ? "The offer expired" : "No answer")
                        : "The connection was lost";
                    Cancel(transfer, reason);
                    continue;
                }
                if (!transfer.Incoming)
                {
                    try
                    {
                        PumpSend(transfer);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Cancel(transfer, "Could not read a song: " + e.Message);
                    }
                }
            }
        }

        /// <summary>Closes every file and fails every transfer still running, e.g. when the mod is turned off.</summary>
        public void Shutdown()
        {
            foreach (Transfer transfer in transfers.ToList())
            {
                Cancel(transfer, "The other player closed the game");
            }
        }

        private void Handle(ulong peer, MessageType type, BinaryReader r)
        {
            switch (type)
            {
                case MessageType.Hello:
                case MessageType.HelloReply:
                    {
                        r.ReadInt32(); // version: every version so far understands every other
                        string name = Clean(r.ReadString(), 32);
                        bool isNew = !peers.ContainsKey(peer);
                        peers[peer] = new Peer { Id = peer, Name = name, LastSeen = clock() };
                        if (type == MessageType.Hello)
                        {
                            SendNow(peer, Message(MessageType.HelloReply, w => { w.Write(Version); w.Write(LocalName ?? string.Empty); }));
                        }
                        if (isNew)
                        {
                            log?.Invoke(name + " has the music player mod");
                        }
                        return;
                    }
                case MessageType.Offer:
                    {
                        int id = r.ReadInt32();
                        SharedPlaylist playlist = JsonConvert.DeserializeObject<SharedPlaylist>(r.ReadString());
                        if (playlist?.Songs == null || playlist.Songs.Count > MaxOfferSongs || Find(peer, id, incoming: true) != null)
                        {
                            return;
                        }
                        playlist.Name = Clean(playlist.Name, Player.Core.PlaylistStore.MaxNameLength);
                        playlist.Songs.RemoveAll(s => s == null);
                        playlist.Songs.ForEach(s => s.Sanitize());
                        if (!peers.TryGetValue(peer, out Peer known))
                        {
                            peers[peer] = known = new Peer { Id = peer, Name = "A player", LastSeen = clock() };
                        }
                        Transfer transfer = new Transfer(id, peer, known.Name, playlist, incoming: true, clock())
                        {
                            IsJam = r.BaseStream.Position < r.BaseStream.Length && r.ReadBoolean(),
                        };
                        transfers.Add(transfer);
                        if (transfer.IsJam && (AutoAccept?.Invoke(transfer) ?? false))
                        {
                            // Songs for a Jam the listener is in: take the ones they don't have, no questions.
                            LibraryMatcher matcher = library();
                            Accept(transfer, Enumerable.Range(0, playlist.Songs.Count).Where(i => matcher.Find(playlist.Songs[i]) == null).ToList());
                            return;
                        }
                        if (transfer.IsJam)
                        {
                            Decline(transfer);
                            return;
                        }
                        Offered?.Invoke(transfer);
                        Changed?.Invoke(transfer);
                        return;
                    }
                case MessageType.Accept:
                    {
                        Transfer transfer = Find(peer, r.ReadInt32(), incoming: false);
                        if (transfer == null || transfer.State != TransferState.Offered)
                        {
                            return;
                        }
                        int count = r.ReadInt32();
                        if (count < 0 || count > transfer.Playlist.Songs.Count)
                        {
                            return;
                        }
                        List<int> wanted = new List<int>();
                        for (int i = 0; i < count; i++)
                        {
                            int index = r.ReadInt32();
                            if (index >= 0 && index < transfer.Playlist.Songs.Count && !wanted.Contains(index))
                            {
                                wanted.Add(index);
                            }
                        }
                        transfer.Wanted = wanted;
                        transfer.WantCover = r.BaseStream.Position < r.BaseStream.Length && r.ReadBoolean() && transfer.CoverPath != null;
                        transfer.TotalBytes = wanted.Sum(i => Math.Max(0, transfer.Playlist.Songs[i].Size));
                        transfer.State = TransferState.Sending;
                        transfer.LastActivity = clock();
                        Changed?.Invoke(transfer);
                        return;
                    }
                case MessageType.Decline:
                    {
                        Transfer transfer = Find(peer, r.ReadInt32(), incoming: false);
                        if (transfer != null && transfer.State == TransferState.Offered)
                        {
                            transfer.State = TransferState.Declined;
                            Changed?.Invoke(transfer);
                        }
                        return;
                    }
                case MessageType.FileStart:
                    {
                        Transfer transfer = Find(peer, r.ReadInt32(), incoming: true);
                        if (transfer == null || transfer.State != TransferState.Sending)
                        {
                            return;
                        }
                        int song = r.ReadInt32();
                        FileKind kind = (FileKind)r.ReadByte();
                        string extension = r.ReadString();
                        long length = r.ReadInt64();
                        try
                        {
                            StartFile(transfer, song, kind, extension, length);
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                            Cancel(transfer, "Could not save the song: " + e.Message);
                        }
                        return;
                    }
                case MessageType.Chunk:
                    {
                        Transfer transfer = Find(peer, r.ReadInt32(), incoming: true);
                        if (transfer == null || transfer.State != TransferState.Sending)
                        {
                            return;
                        }
                        int length = r.ReadInt32();
                        byte[] bytes = r.ReadBytes(length);
                        if (bytes.Length != length || transfer.ReceiveStream == null || length > transfer.ReceiveLeft)
                        {
                            Cancel(transfer, "The song arrived damaged");
                            return;
                        }
                        try
                        {
                            transfer.ReceiveStream.Write(bytes, 0, length);
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                            Cancel(transfer, "Could not save the song: " + e.Message);
                            return;
                        }
                        transfer.ReceiveLeft -= length;
                        transfer.DoneBytes += transfer.ReceiveKindIsAudio ? length : 0;
                        transfer.LastActivity = clock();
                        if (transfer.ReceiveLeft == 0)
                        {
                            transfer.ReceiveStream.Dispose();
                            transfer.ReceiveStream = null;
                        }
                        return;
                    }
                case MessageType.Done:
                    {
                        Transfer transfer = Find(peer, r.ReadInt32(), incoming: true);
                        if (transfer == null || transfer.State != TransferState.Sending)
                        {
                            return;
                        }
                        if (transfer.ReceiveStream != null)
                        {
                            Cancel(transfer, "A file arrived incomplete");
                            return;
                        }
                        try
                        {
                            CompleteSong(transfer);
                        }
                        catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
                        {
                            Cancel(transfer, "Could not add the song: " + e.Message);
                            return;
                        }
                        Finish(transfer);
                        return;
                    }
                case MessageType.Cancel:
                    {
                        int id = r.ReadInt32();
                        string reason = Clean(r.ReadString(), 120);
                        Transfer transfer = transfers.FirstOrDefault(t => t.Peer == peer && t.Id == id && !t.IsFinished);
                        if (transfer != null)
                        {
                            Fail(transfer, string.IsNullOrEmpty(reason) ? "Cancelled" : reason);
                        }
                        return;
                    }
            }
        }

        private void StartFile(Transfer transfer, int song, FileKind kind, string extension, long length)
        {
            if (song == -1)
            {
                StartCover(transfer, kind, extension, length);
                return;
            }
            if (!transfer.Wanted.Contains(song) || length < 0)
            {
                throw new IOException("unexpected file");
            }
            long limit;
            string name;
            switch (kind)
            {
                case FileKind.Audio:
                    limit = Math.Min(transfer.Playlist.Songs[song].Size, SongInstaller.MaxSongBytes);
                    name = extension == ".ogg" ? "song.ogg" : extension == ".mp3" ? "song.mp3" : null;
                    break;
                case FileKind.Json:
                    limit = SongInstaller.MaxJsonBytes;
                    name = "song.json";
                    break;
                case FileKind.Cover:
                    limit = SongInstaller.MaxCoverBytes;
                    name = extension == ".png" ? "cover.png" : "cover.jpg";
                    break;
                default:
                    throw new IOException("unexpected file");
            }
            if (name == null || length > limit)
            {
                throw new IOException("unexpected file");
            }
            if (transfer.ReceiveStream != null)
            {
                throw new IOException("a file arrived incomplete");
            }
            if (song != transfer.ReceiveSong)
            {
                CompleteSong(transfer);
                transfer.ReceiveSong = song;
                transfer.ReceiveFolder = installer.NewStagingFolder();
                transfer.ReceiveHasAudio = false;
            }
            string path = Path.Combine(transfer.ReceiveFolder, name);
            if (File.Exists(path))
            {
                throw new IOException("a file arrived twice");
            }
            transfer.ReceiveHasAudio |= kind == FileKind.Audio;
            transfer.ReceiveKindIsAudio = kind == FileKind.Audio;
            transfer.ReceiveStream = File.Create(path);
            transfer.ReceiveLeft = length;
            transfer.LastActivity = clock();
            if (length == 0)
            {
                transfer.ReceiveStream.Dispose();
                transfer.ReceiveStream = null;
            }
        }

        private void StartCover(Transfer transfer, FileKind kind, string extension, long length)
        {
            if (kind != FileKind.Cover || !transfer.WantCover || transfer.CoverFolder != null || transfer.ReceiveStream != null
                || length <= 0 || length > Math.Min(transfer.Playlist.CoverImageSize, PlaylistCoverRules.MaxBytes))
            {
                throw new IOException("unexpected file");
            }
            transfer.CoverFolder = installer.NewStagingFolder();
            string path = Path.Combine(transfer.CoverFolder, "playlist-cover" + (extension == ".png" ? ".png" : ".jpg"));
            transfer.ReceivedCoverPath = path;
            transfer.ReceiveKindIsAudio = false;
            transfer.ReceiveStream = File.Create(path);
            transfer.ReceiveLeft = length;
            transfer.LastActivity = clock();
        }

        /// <summary>Moves the song received so far into Puck/Music.</summary>
        private void CompleteSong(Transfer transfer)
        {
            if (transfer.ReceiveSong < 0)
            {
                return;
            }
            if (transfer.ReceiveStream != null)
            {
                throw new IOException("a file arrived incomplete");
            }
            int song = transfer.ReceiveSong;
            string folder = transfer.ReceiveFolder;
            transfer.ReceiveSong = -1;
            transfer.ReceiveFolder = null;
            try
            {
                if (!transfer.ReceiveHasAudio)
                {
                    throw new InvalidDataException("a song arrived without its audio");
                }
                SharedSong shared = transfer.Playlist.Songs[song];
                LibraryMatcher matcher = library();
                // The listener may have imported it meanwhile.
                LocalSong existing = matcher.Find(shared);
                string id = existing?.Id ?? installer.Install(folder, shared.Id ?? shared.DisplayName);
                transfer.LocalIds[song] = id;
                transfer.SongsDone++;
                log?.Invoke("Received \"" + id + "\" from " + transfer.PeerName);
            }
            finally
            {
                SongInstaller.TryDeleteDirectory(folder);
            }
        }

        private void PumpSend(Transfer transfer)
        {
            if (transfer.PendingFinish)
            {
                FlushAndFinish(transfer);
                return;
            }
            int budget = BytesPerPump;
            while (budget > 0)
            {
                if (transfer.Outbox.Count > 0)
                {
                    byte[] next = transfer.Outbox.Peek();
                    if (!transport.Send(transfer.Peer, next))
                    {
                        return; // buffer full: same message next time
                    }
                    transfer.Outbox.Dequeue();
                    budget -= next.Length;
                    transfer.LastActivity = clock();
                    continue;
                }
                if (transfer.State != TransferState.Sending)
                {
                    return;
                }
                if (!QueueNext(transfer))
                {
                    return;
                }
            }
        }

        /// <summary>Queues the next message of a send. Returns false once everything is queued.</summary>
        private bool QueueNext(Transfer transfer)
        {
            if (transfer.WantCover && !transfer.CoverSent && transfer.SendSong < 0 && transfer.SendStream == null)
            {
                // The playlist's cover goes first: it's small, and the playlist can show it straight away.
                transfer.CoverSent = true;
                FileStream cover = File.OpenRead(transfer.CoverPath);
                long coverLength = cover.Length;
                if (coverLength != transfer.Playlist.CoverImageSize)
                {
                    cover.Dispose();
                    return true; // changed since the offer: just leave it out
                }
                transfer.SendStream = cover;
                transfer.SendKindIsAudio = false;
                string coverExtension = PlaylistCoverRules.Extension(transfer.CoverPath);
                transfer.Outbox.Enqueue(Message(MessageType.FileStart, w =>
                {
                    w.Write(transfer.Id);
                    w.Write(-1);
                    w.Write((byte)FileKind.Cover);
                    w.Write(coverExtension);
                    w.Write(coverLength);
                }));
                return true;
            }
            if (transfer.SendStream != null)
            {
                byte[] buffer = new byte[(int)Math.Min(ChunkSize, transfer.SendStream.Length - transfer.SendStream.Position)];
                int read = buffer.Length == 0 ? 0 : transfer.SendStream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    transfer.SendStream.Dispose();
                    transfer.SendStream = null;
                    return true;
                }
                transfer.Outbox.Enqueue(Message(MessageType.Chunk, w => { w.Write(transfer.Id); w.Write(read); w.Write(buffer, 0, read); }));
                if (transfer.SendKindIsAudio)
                {
                    transfer.DoneBytes += read;
                }
                return true;
            }
            if (transfer.SendFiles != null && transfer.SendFiles.Count > 0)
            {
                Transfer.SongFile file = transfer.SendFiles.Dequeue();
                FileStream stream = File.OpenRead(file.Path);
                long length = stream.Length;
                if (file.Kind == FileKind.Audio && length != transfer.Playlist.Songs[transfer.SendSong].Size)
                {
                    stream.Dispose();
                    throw new IOException(Path.GetFileName(Path.GetDirectoryName(file.Path)) + " changed since it was offered");
                }
                transfer.SendStream = stream;
                transfer.SendKindIsAudio = file.Kind == FileKind.Audio;
                int song = transfer.SendSong;
                string extension = Path.GetExtension(file.Path).ToLowerInvariant();
                transfer.Outbox.Enqueue(Message(MessageType.FileStart, w =>
                {
                    w.Write(transfer.Id);
                    w.Write(song);
                    w.Write((byte)file.Kind);
                    w.Write(extension);
                    w.Write(length);
                }));
                return true;
            }
            if (transfer.SendSong >= 0)
            {
                transfer.SongsDone++;
            }
            int position = transfer.SendSong < 0 ? 0 : transfer.Wanted.IndexOf(transfer.SendSong) + 1;
            if (position >= transfer.Wanted.Count)
            {
                transfer.Outbox.Enqueue(Message(MessageType.Done, w => w.Write(transfer.Id)));
                transfer.SendSong = int.MaxValue;
                transfer.SendFiles = null;
                // Done is queued; the transfer finishes once it's handed to the transport.
                FlushAndFinish(transfer);
                return false;
            }
            transfer.SendSong = transfer.Wanted[position];
            transfer.SendFiles = FilesOf(transfer.Folders[transfer.SendSong]);
            return true;
        }

        private void FlushAndFinish(Transfer transfer)
        {
            while (transfer.Outbox.Count > 0)
            {
                if (!transport.Send(transfer.Peer, transfer.Outbox.Peek()))
                {
                    // Try again next pump: keep the state as Sending until the last message is out.
                    transfer.PendingFinish = true;
                    return;
                }
                transfer.Outbox.Dequeue();
            }
            Finish(transfer);
        }

        private static Queue<Transfer.SongFile> FilesOf(string folder)
        {
            SongFiles files = SongFiles.In(folder);
            Queue<Transfer.SongFile> queue = new Queue<Transfer.SongFile>();
            if (files.Audio == null)
            {
                throw new IOException(Path.GetFileName(folder) + " has no audio file any more");
            }
            if (files.Json != null && new FileInfo(files.Json).Length <= SongInstaller.MaxJsonBytes)
            {
                queue.Enqueue(new Transfer.SongFile { Kind = FileKind.Json, Path = files.Json });
            }
            if (files.Cover != null && new FileInfo(files.Cover).Length <= SongInstaller.MaxCoverBytes)
            {
                queue.Enqueue(new Transfer.SongFile { Kind = FileKind.Cover, Path = files.Cover });
            }
            // Audio last, so the receiver has everything else by the time the song is complete.
            queue.Enqueue(new Transfer.SongFile { Kind = FileKind.Audio, Path = files.Audio });
            return queue;
        }

        private void Finish(Transfer transfer)
        {
            CloseFiles(transfer);
            transfer.State = TransferState.Done;
            transfer.DoneBytes = transfer.TotalBytes;
            if (transfer.Incoming)
            {
                // Songs not sent are the ones the listener already had: match them now.
                LibraryMatcher matcher = library();
                for (int i = 0; i < transfer.Playlist.Songs.Count; i++)
                {
                    if (!transfer.LocalIds.ContainsKey(i))
                    {
                        LocalSong local = matcher.Find(transfer.Playlist.Songs[i]);
                        if (local != null)
                        {
                            transfer.LocalIds[i] = local.Id;
                        }
                    }
                }
                try
                {
                    Received?.Invoke(transfer);
                }
                finally
                {
                    DeleteCover(transfer);
                }
            }
            Changed?.Invoke(transfer);
        }

        private static void DeleteCover(Transfer transfer)
        {
            if (transfer.CoverFolder != null)
            {
                SongInstaller.TryDeleteDirectory(transfer.CoverFolder);
                transfer.CoverFolder = null;
            }
            transfer.ReceivedCoverPath = null;
        }

        private void Fail(Transfer transfer, string reason)
        {
            CloseFiles(transfer);
            DeleteCover(transfer);
            transfer.State = TransferState.Failed;
            transfer.Error = reason;
            Changed?.Invoke(transfer);
        }

        private static void CloseFiles(Transfer transfer)
        {
            transfer.SendStream?.Dispose();
            transfer.SendStream = null;
            transfer.ReceiveStream?.Dispose();
            transfer.ReceiveStream = null;
            if (transfer.ReceiveFolder != null)
            {
                SongInstaller.TryDeleteDirectory(transfer.ReceiveFolder);
                transfer.ReceiveFolder = null;
            }
            transfer.Outbox.Clear();
        }

        private Transfer Find(ulong peer, int id, bool incoming)
        {
            return transfers.FirstOrDefault(t => t.Peer == peer && t.Id == id && t.Incoming == incoming && !t.IsFinished);
        }

        private void SendNow(ulong peer, byte[] message)
        {
            // Control messages are tiny; if the buffer is full they're dropped, and the timeouts recover.
            if (!transport.Send(peer, message))
            {
                log?.Invoke("Share message to " + peer + " dropped: send buffer full");
            }
        }

        private static byte[] Message(MessageType type, Action<BinaryWriter> body)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                using (BinaryWriter w = new BinaryWriter(stream, Encoding.UTF8))
                {
                    w.Write((byte)type);
                    body(w);
                }
                return stream.ToArray();
            }
        }

        private static string Clean(string text, int max)
        {
            text = (text ?? string.Empty).Trim();
            StringBuilder sb = new StringBuilder(Math.Min(text.Length, max));
            foreach (char c in text)
            {
                if (sb.Length >= max) break;
                // No control characters, and no rich-text tags in names shown on the panel.
                if (!char.IsControl(c) && c != '<' && c != '>') sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
