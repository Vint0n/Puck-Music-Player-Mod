using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace PuckMusicPlayer.Share
{
    public enum JamRole
    {
        None,
        Host,
        Member,
    }

    /// <summary>What a member asks the host to do with the music.</summary>
    public enum JamControl : byte
    {
        TogglePlay = 1,
        Next = 2,
        Previous = 3,
        Seek = 4,
        PlayEntry = 5,
    }

    /// <summary>A song in the Jam's queue. Everyone plays their own copy; the owner sends it to those without one.</summary>
    public class JamEntry
    {
        [JsonProperty("id")]
        public int Id { get; set; }

        /// <summary>Steam id of the player who added it, who has the files.</summary>
        [JsonProperty("owner")]
        public ulong Owner { get; set; }

        [JsonProperty("song")]
        public SharedSong Song { get; set; }
    }

    public class JamMember
    {
        [JsonProperty("id")]
        public ulong Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonIgnore]
        internal double LastSeen { get; set; }
    }

    public class JamInvite
    {
        public int JamId { get; internal set; }

        public ulong Host { get; internal set; }

        public string HostName { get; internal set; }

        internal double ReceivedAt { get; set; }
    }

    /// <summary>
    /// A Jam: players with the mod listening to one shared queue at the same time, like Spotify's Jam.
    ///
    /// The host is the clock and the source of truth. Their player plays the queue as normal; the session
    /// broadcasts what's playing and where (every <see cref="PlaybackInterval"/> seconds, and on every change),
    /// and members follow it on their own copies. Members' adds, removes and play/pause/skip/seek go to the host,
    /// who applies them and broadcasts the result. A member missing a queued song fetches it from the player who
    /// added it, over the same connection as sharing (see ShareProtocol).
    ///
    /// Messages ride on the share transport with type bytes from 100 up. Every method runs on the main thread.
    /// </summary>
    public class JamSession
    {
        public const byte FirstMessageType = 100;

        public const double PlaybackInterval = 2;

        public const double KeepaliveInterval = 5;

        public const double HostTimeout = 15;

        public const double MemberTimeout = 30;

        public const double InviteTimeout = 120;

        public const int MaxQueue = 500;

        public const int MaxMembers = 16;

        private enum MessageType : byte
        {
            Invite = 100,
            Join = 101,
            DeclineInvite = 102,
            Leave = 103,
            End = 104,
            Snapshot = 105,
            Playback = 106,
            Add = 107,
            Remove = 108,
            Control = 109,
            Keepalive = 110,
            Fetch = 111,
            Move = 112,
        }

        private class Snapshot
        {
            [JsonProperty("members")]
            public List<JamMember> Members { get; set; }

            [JsonProperty("queue")]
            public List<JamEntry> Queue { get; set; }
        }

        private readonly IShareTransport transport;
        private readonly Func<double> clock;
        private readonly Action<string> log;
        private readonly List<JamInvite> invites = new List<JamInvite>();
        private readonly Random random = new Random();
        private List<JamMember> members = new List<JamMember>();
        private List<JamEntry> queue = new List<JamEntry>();
        private int nextEntryId = 1;
        private double lastPlaybackSent = double.NegativeInfinity;
        private double lastKeepalive;
        private double lastHeardHost;
        private int sentEntry = -1;
        private bool sentPlaying;

        public JamSession(IShareTransport transport, ulong localId, Func<double> clock, Action<string> log = null)
        {
            this.transport = transport;
            LocalId = localId;
            this.clock = clock;
            this.log = log;
        }

        public ulong LocalId { get; }

        public string LocalName { get; set; } = "Player";

        public JamRole Role { get; private set; }

        public int JamId { get; private set; }

        public ulong Host { get; private set; }

        public string HostName => members.FirstOrDefault(m => m.Id == Host)?.Name ?? "the host";

        /// <summary>Everyone in the Jam, the host first.</summary>
        public IReadOnlyList<JamMember> Members => members;

        public IReadOnlyList<JamEntry> Queue => queue;

        public IReadOnlyList<JamInvite> Invites => invites;

        /// <summary>The queue entry playing (as the host last said), or -1.</summary>
        public int NowEntry { get; private set; } = -1;

        public bool Playing { get; private set; }

        public bool InJam => Role != JamRole.None;

        /// <summary>Raised when members, the queue or the role change.</summary>
        public event Action Changed;

        public event Action<JamInvite> Invited;

        /// <summary>Raised when the Jam ends for the listener, with why.</summary>
        public event Action<string> Ended;

        /// <summary>
        /// Member: the host's playback. Arguments: entry id (-1 for nothing), position in seconds at the moment the
        /// host sent it, and whether it's playing. Add the one-way latency before seeking.
        /// </summary>
        public event Action<int, float, bool> PlaybackReceived;

        /// <summary>Host: a member asked to change the music.</summary>
        public event Action<ulong, JamControl, float, int> ControlRequested;

        /// <summary>Anyone: another member wants the files of queue entries the listener added.</summary>
        public event Action<ulong, List<JamEntry>> FetchRequested;

        public JamEntry Entry(int id) => queue.FirstOrDefault(e => e.Id == id);

        public bool IsMember(ulong peer) => members.Any(m => m.Id == peer);

        // ---------------------------------------------------------------- Host

        public void StartHosting()
        {
            if (InJam)
            {
                Leave();
            }
            Role = JamRole.Host;
            JamId = random.Next(1, int.MaxValue);
            Host = LocalId;
            members = new List<JamMember> { new JamMember { Id = LocalId, Name = LocalName, LastSeen = clock() } };
            queue = new List<JamEntry>();
            NowEntry = -1;
            Playing = false;
            sentEntry = -1;
            Changed?.Invoke();
        }

        public void Invite(ulong peer)
        {
            if (Role != JamRole.Host || IsMember(peer))
            {
                return;
            }
            Send(peer, MessageType.Invite, w => w.Write(LocalName ?? string.Empty));
        }

        /// <summary>
        /// Host: what the host's player is doing now. Broadcast at once when the song or play state changes,
        /// otherwise every <see cref="PlaybackInterval"/> seconds from <see cref="Pump"/>.
        /// </summary>
        public void SetPlayback(int entry, float position, bool playing)
        {
            if (Role != JamRole.Host)
            {
                return;
            }
            NowEntry = entry;
            Playing = playing;
            currentPosition = position;
            if (entry != sentEntry || playing != sentPlaying)
            {
                BroadcastPlayback();
            }
        }

        private float currentPosition;

        private void BroadcastPlayback()
        {
            sentEntry = NowEntry;
            sentPlaying = Playing;
            lastPlaybackSent = clock();
            foreach (JamMember member in members.Where(m => m.Id != LocalId))
            {
                Send(member.Id, MessageType.Playback, w => { w.Write(NowEntry); w.Write(currentPosition); w.Write(Playing); });
            }
        }

        // ---------------------------------------------------------------- Members

        public void Join(JamInvite invite)
        {
            if (!invites.Remove(invite))
            {
                return;
            }
            if (InJam)
            {
                Leave();
            }
            Role = JamRole.Member;
            JamId = invite.JamId;
            Host = invite.Host;
            members = new List<JamMember>
            {
                new JamMember { Id = invite.Host, Name = invite.HostName },
                new JamMember { Id = LocalId, Name = LocalName },
            };
            queue = new List<JamEntry>();
            NowEntry = -1;
            lastHeardHost = clock();
            lastKeepalive = clock();
            Send(Host, MessageType.Join, w => w.Write(LocalName ?? string.Empty));
            Changed?.Invoke();
        }

        public void DeclineInvite(JamInvite invite)
        {
            if (invites.Remove(invite))
            {
                Send(invite.Host, invite.JamId, MessageType.DeclineInvite, w => { });
                Changed?.Invoke();
            }
        }

        /// <summary>Leaves the Jam; the host leaving ends it for everyone.</summary>
        public void Leave()
        {
            if (Role == JamRole.Host)
            {
                foreach (JamMember member in members.Where(m => m.Id != LocalId))
                {
                    Send(member.Id, MessageType.End, w => { });
                }
            }
            else if (Role == JamRole.Member)
            {
                Send(Host, MessageType.Leave, w => { });
            }
            Reset();
        }

        /// <summary>Adds songs the listener has to the queue (through the host, for members).</summary>
        public void Add(IEnumerable<SharedSong> songs)
        {
            List<SharedSong> list = songs.Where(s => s != null).Take(100).ToList();
            if (list.Count == 0 || !InJam)
            {
                return;
            }
            if (Role == JamRole.Host)
            {
                Append(LocalId, list);
                return;
            }
            string json = JsonConvert.SerializeObject(list);
            Send(Host, MessageType.Add, w => w.Write(json));
        }

        public void Remove(int entryId)
        {
            if (Role == JamRole.Host)
            {
                if (queue.RemoveAll(e => e.Id == entryId) > 0)
                {
                    BroadcastSnapshot();
                }
            }
            else if (Role == JamRole.Member)
            {
                Send(Host, MessageType.Remove, w => w.Write(entryId));
            }
        }

        /// <summary>Moves a queue entry to <paramref name="index"/> (through the host, for members).</summary>
        public void Move(int entryId, int index)
        {
            if (Role == JamRole.Host)
            {
                JamEntry entry = Entry(entryId);
                if (entry == null || index < 0 || index >= queue.Count || queue.IndexOf(entry) == index)
                {
                    return;
                }
                queue.Remove(entry);
                queue.Insert(index, entry);
                BroadcastSnapshot();
            }
            else if (Role == JamRole.Member)
            {
                Send(Host, MessageType.Move, w => { w.Write(entryId); w.Write(index); });
            }
        }

        /// <summary>Member: asks the host to change the music.</summary>
        public void RequestControl(JamControl control, float position = 0f, int entryId = -1)
        {
            if (Role == JamRole.Member)
            {
                Send(Host, MessageType.Control, w => { w.Write((byte)control); w.Write(position); w.Write(entryId); });
            }
        }

        /// <summary>Asks the player who added these entries for their files.</summary>
        public void RequestFiles(ulong owner, IEnumerable<int> entryIds)
        {
            List<int> ids = entryIds.Distinct().Take(100).ToList();
            if (InJam && ids.Count > 0 && owner != LocalId)
            {
                Send(owner, MessageType.Fetch, w => { w.Write(ids.Count); foreach (int id in ids) w.Write(id); });
            }
        }

        // ---------------------------------------------------------------- Loop

        /// <summary>Heartbeats and timeouts. Call it every frame.</summary>
        public void Pump()
        {
            double now = clock();
            invites.RemoveAll(i => now - i.ReceivedAt > InviteTimeout);
            if (Role == JamRole.Host)
            {
                if (now - lastPlaybackSent >= PlaybackInterval)
                {
                    BroadcastPlayback();
                }
                List<JamMember> gone = members.Where(m => m.Id != LocalId && now - m.LastSeen > MemberTimeout).ToList();
                if (gone.Count > 0)
                {
                    members.RemoveAll(gone.Contains);
                    foreach (JamMember member in gone)
                    {
                        log?.Invoke(member.Name + " dropped out of the Jam");
                    }
                    BroadcastSnapshot();
                }
            }
            else if (Role == JamRole.Member)
            {
                if (now - lastHeardHost > HostTimeout)
                {
                    Reset();
                    Ended?.Invoke("Lost the connection to " + HostName + ".");
                    return;
                }
                if (now - lastKeepalive >= KeepaliveInterval)
                {
                    lastKeepalive = now;
                    Send(Host, MessageType.Keepalive, w => { });
                }
            }
        }

        /// <summary>True for messages that belong to the Jam rather than to sharing.</summary>
        public static bool IsJamMessage(byte[] data)
        {
            return data != null && data.Length > 0 && data[0] >= FirstMessageType;
        }

        public void Receive(ulong peer, byte[] data)
        {
            if (!IsJamMessage(data) || data.Length > 512 * 1024)
            {
                return;
            }
            try
            {
                using (BinaryReader r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    MessageType type = (MessageType)r.ReadByte();
                    int jamId = r.ReadInt32();
                    Handle(peer, type, jamId, r);
                }
            }
            catch (Exception e) when (e is EndOfStreamException || e is IOException || e is JsonException || e is ArgumentException || e is FormatException)
            {
                log?.Invoke("Ignored a bad Jam message from " + peer + ": " + e.Message);
            }
        }

        private void Handle(ulong peer, MessageType type, int jamId, BinaryReader r)
        {
            double now = clock();
            if (type == MessageType.Invite)
            {
                string name = SharedSong.Clean(r.ReadString(), 32) ?? "A player";
                if ((Role == JamRole.Member && Host == peer && JamId == jamId) || invites.Any(i => i.Host == peer && i.JamId == jamId))
                {
                    return;
                }
                invites.RemoveAll(i => i.Host == peer);
                JamInvite invite = new JamInvite { JamId = jamId, Host = peer, HostName = name, ReceivedAt = now };
                invites.Add(invite);
                Invited?.Invoke(invite);
                Changed?.Invoke();
                return;
            }
            if (!InJam || jamId != JamId)
            {
                return;
            }

            if (Role == JamRole.Host)
            {
                JamMember member = members.FirstOrDefault(m => m.Id == peer);
                if (member != null)
                {
                    member.LastSeen = now;
                }
                switch (type)
                {
                    case MessageType.Join:
                        {
                            string name = SharedSong.Clean(r.ReadString(), 32) ?? "A player";
                            if (member == null)
                            {
                                if (members.Count >= MaxMembers)
                                {
                                    Send(peer, MessageType.End, w => { });
                                    return;
                                }
                                members.Add(new JamMember { Id = peer, Name = name, LastSeen = now });
                                log?.Invoke(name + " joined the Jam");
                            }
                            BroadcastSnapshot();
                            BroadcastPlayback();
                            return;
                        }
                    case MessageType.DeclineInvite:
                        return;
                    case MessageType.Fetch:
                        break; // below: anyone can be asked for files
                    default:
                        if (member == null)
                        {
                            return;
                        }
                        break;
                }
                switch (type)
                {
                    case MessageType.Leave:
                        members.Remove(member);
                        log?.Invoke(member.Name + " left the Jam");
                        BroadcastSnapshot();
                        return;
                    case MessageType.Add:
                        Append(peer, JsonConvert.DeserializeObject<List<SharedSong>>(r.ReadString()) ?? new List<SharedSong>());
                        return;
                    case MessageType.Remove:
                        Remove(r.ReadInt32());
                        return;
                    case MessageType.Move:
                        {
                            int entryId = r.ReadInt32();
                            Move(entryId, r.ReadInt32());
                            return;
                        }
                    case MessageType.Control:
                        {
                            JamControl control = (JamControl)r.ReadByte();
                            float position = r.ReadSingle();
                            int entry = r.ReadInt32();
                            if (Enum.IsDefined(typeof(JamControl), control) && !float.IsNaN(position))
                            {
                                ControlRequested?.Invoke(peer, control, position, entry);
                            }
                            return;
                        }
                }
            }
            else if (peer == Host)
            {
                lastHeardHost = now;
                switch (type)
                {
                    case MessageType.End:
                        Reset();
                        Ended?.Invoke(HostNameOr(peer) + " ended the Jam.");
                        return;
                    case MessageType.Snapshot:
                        {
                            Snapshot snapshot = JsonConvert.DeserializeObject<Snapshot>(r.ReadString());
                            if (snapshot?.Members == null || snapshot.Queue == null)
                            {
                                return;
                            }
                            if (!snapshot.Members.Any(m => m?.Id == LocalId))
                            {
                                // The host let us go (we timed out, or the Jam is full).
                                Reset();
                                Ended?.Invoke("You're no longer in the Jam.");
                                return;
                            }
                            members = snapshot.Members.Where(m => m != null).Take(MaxMembers).ToList();
                            members.ForEach(m => m.Name = SharedSong.Clean(m.Name, 32) ?? "A player");
                            queue = snapshot.Queue.Where(e => e?.Song != null).Take(MaxQueue).ToList();
                            queue.ForEach(e => e.Song.Sanitize());
                            Changed?.Invoke();
                            return;
                        }
                    case MessageType.Playback:
                        {
                            int entry = r.ReadInt32();
                            float position = r.ReadSingle();
                            bool playing = r.ReadBoolean();
                            if (float.IsNaN(position) || float.IsInfinity(position))
                            {
                                return;
                            }
                            NowEntry = entry;
                            Playing = playing;
                            PlaybackReceived?.Invoke(entry, Math.Max(0f, position), playing);
                            return;
                        }
                }
            }

            if (type == MessageType.Fetch && IsMember(peer))
            {
                int count = r.ReadInt32();
                if (count < 0 || count > 100)
                {
                    return;
                }
                List<JamEntry> wanted = new List<JamEntry>();
                for (int i = 0; i < count; i++)
                {
                    JamEntry entry = Entry(r.ReadInt32());
                    if (entry != null && entry.Owner == LocalId && !wanted.Contains(entry))
                    {
                        wanted.Add(entry);
                    }
                }
                if (wanted.Count > 0)
                {
                    FetchRequested?.Invoke(peer, wanted);
                }
            }
        }

        private void Append(ulong owner, List<SharedSong> songs)
        {
            int added = 0;
            foreach (SharedSong song in songs)
            {
                if (song == null || queue.Count >= MaxQueue)
                {
                    continue;
                }
                song.Sanitize();
                song.Size = Math.Max(0, song.Size);
                queue.Add(new JamEntry { Id = nextEntryId++, Owner = owner, Song = song });
                added++;
            }
            if (added > 0)
            {
                BroadcastSnapshot();
            }
        }

        private void BroadcastSnapshot()
        {
            string json = JsonConvert.SerializeObject(new Snapshot { Members = members, Queue = queue });
            foreach (JamMember member in members.Where(m => m.Id != LocalId))
            {
                Send(member.Id, MessageType.Snapshot, w => w.Write(json));
            }
            Changed?.Invoke();
        }

        private string HostNameOr(ulong peer) => members.FirstOrDefault(m => m.Id == peer)?.Name ?? "The host";

        private void Reset()
        {
            Role = JamRole.None;
            JamId = 0;
            Host = 0;
            members = new List<JamMember>();
            queue = new List<JamEntry>();
            NowEntry = -1;
            Playing = false;
            Changed?.Invoke();
        }

        private void Send(ulong peer, MessageType type, Action<BinaryWriter> body)
        {
            Send(peer, JamId, type, body);
        }

        private void Send(ulong peer, int jamId, MessageType type, Action<BinaryWriter> body)
        {
            byte[] message;
            using (MemoryStream stream = new MemoryStream())
            {
                using (BinaryWriter w = new BinaryWriter(stream, Encoding.UTF8))
                {
                    w.Write((byte)type);
                    w.Write(jamId);
                    body(w);
                }
                message = stream.ToArray();
            }
            if (!transport.Send(peer, message))
            {
                log?.Invoke("Jam message to " + peer + " dropped: send buffer full");
            }
        }
    }
}
