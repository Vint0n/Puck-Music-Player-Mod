using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PuckMusicPlayer.Share;
using Xunit;

public class JamTests
{
    /// <summary>Any number of players on one in-memory network.</summary>
    private sealed class Net
    {
        public double Time;
        public readonly Dictionary<ulong, JamSession> Players = new Dictionary<ulong, JamSession>();
        private readonly Queue<(ulong from, ulong to, byte[] data)> inFlight = new Queue<(ulong, ulong, byte[])>();
        public readonly HashSet<ulong> Offline = new HashSet<ulong>();

        private sealed class Port : IShareTransport
        {
            public Net Net; public ulong Me;
            public bool Send(ulong peer, byte[] message) { Net.inFlight.Enqueue((Me, peer, message)); return true; }
        }

        public JamSession Add(ulong id, string name)
        {
            JamSession session = new JamSession(new Port { Net = this, Me = id }, id, () => Time) { LocalName = name };
            Players[id] = session;
            return session;
        }

        public void Run()
        {
            for (int i = 0; i < 100 && inFlight.Count > 0; i++)
            {
                while (inFlight.Count > 0)
                {
                    var (from, to, data) = inFlight.Dequeue();
                    if (!Offline.Contains(from) && !Offline.Contains(to) && Players.TryGetValue(to, out JamSession target))
                    {
                        target.Receive(from, data);
                    }
                }
                foreach (JamSession s in Players.Values) s.Pump();
            }
        }

        public void Advance(double seconds)
        {
            for (double t = 0; t < seconds; t += 0.5)
            {
                Time += 0.5;
                foreach (var pair in Players) if (!Offline.Contains(pair.Key)) pair.Value.Pump();
                Run();
            }
        }
    }

    private static SharedSong Song(string id) => new SharedSong { Id = id, Artist = id.Split(' ')[0], Name = id, Size = 100 };

    private static (Net, JamSession, JamSession, JamSession) ThreeInAJam()
    {
        Net net = new Net();
        JamSession host = net.Add(1, "Hana");
        JamSession bob = net.Add(2, "Bob");
        JamSession cleo = net.Add(3, "Cleo");
        host.StartHosting();
        host.Invite(2);
        host.Invite(3);
        net.Run();
        bob.Join(bob.Invites.Single());
        cleo.Join(cleo.Invites.Single());
        net.Run();
        return (net, host, bob, cleo);
    }

    [Fact]
    public void InvitesAndJoining()
    {
        var (net, host, bob, cleo) = ThreeInAJam();
        Assert.Equal(JamRole.Host, host.Role);
        Assert.Equal(JamRole.Member, bob.Role);
        Assert.Equal(new ulong[] { 1, 2, 3 }, host.Members.Select(m => m.Id));
        Assert.Equal(new ulong[] { 1, 2, 3 }, bob.Members.Select(m => m.Id));
        Assert.Equal("Hana", cleo.HostName);
        Assert.Empty(bob.Invites);
    }

    [Fact]
    public void DeclinedInvitesGoAway()
    {
        Net net = new Net();
        JamSession host = net.Add(1, "Hana");
        JamSession bob = net.Add(2, "Bob");
        host.StartHosting();
        host.Invite(2);
        net.Run();
        bob.DeclineInvite(bob.Invites.Single());
        net.Run();
        Assert.Empty(bob.Invites);
        Assert.Single(host.Members);
        Assert.False(bob.InJam);
    }

    [Fact]
    public void EveryoneSharesOneQueue()
    {
        var (net, host, bob, cleo) = ThreeInAJam();
        host.Add(new[] { Song("A one") });
        bob.Add(new[] { Song("B two"), Song("B three") });
        net.Run();
        foreach (JamSession s in new[] { host, bob, cleo })
        {
            Assert.Equal(new[] { "A one", "B two", "B three" }, s.Queue.Select(e => e.Song.Id));
        }
        Assert.Equal(2ul, cleo.Queue[1].Owner);

        cleo.Remove(cleo.Queue[0].Id);
        net.Run();
        Assert.Equal(new[] { "B two", "B three" }, bob.Queue.Select(e => e.Song.Id));
    }

    [Fact]
    public void MembersFollowTheHostAndSendControlsToIt()
    {
        var (net, host, bob, cleo) = ThreeInAJam();
        host.Add(new[] { Song("A one") });
        net.Run();
        int entry = host.Queue[0].Id;
        List<(int, float, bool)> heard = new List<(int, float, bool)>();
        bob.PlaybackReceived += (e, p, playing) => heard.Add((e, p, playing));
        host.SetPlayback(entry, 12.5f, true);
        net.Run();
        Assert.Equal((entry, 12.5f, true), heard.Last());

        // Unchanged playback is only repeated every couple of seconds.
        int before = heard.Count;
        host.SetPlayback(entry, 12.6f, true);
        net.Run();
        Assert.Equal(before, heard.Count);
        net.Advance(JamSession.PlaybackInterval);
        Assert.True(heard.Count > before);

        List<(ulong, JamControl, float)> controls = new List<(ulong, JamControl, float)>();
        host.ControlRequested += (from, c, p, e) => controls.Add((from, c, p));
        cleo.RequestControl(JamControl.Seek, 30f);
        bob.RequestControl(JamControl.Next);
        net.Run();
        Assert.Equal(new[] { (3ul, JamControl.Seek, 30f), (2ul, JamControl.Next, 0f) }, controls);
    }

    [Fact]
    public void SongsAreFetchedFromWhoeverAddedThem()
    {
        var (net, host, bob, cleo) = ThreeInAJam();
        bob.Add(new[] { Song("B two") });
        host.Add(new[] { Song("A one") });
        net.Run();
        List<(ulong, string)> bobAsked = new List<(ulong, string)>();
        List<(ulong, string)> hostAsked = new List<(ulong, string)>();
        bob.FetchRequested += (from, entries) => entries.ForEach(e => bobAsked.Add((from, e.Song.Id)));
        host.FetchRequested += (from, entries) => entries.ForEach(e => hostAsked.Add((from, e.Song.Id)));
        // Cleo asks Bob for everything: he only answers for his own song.
        cleo.RequestFiles(2, cleo.Queue.Select(e => e.Id));
        cleo.RequestFiles(1, cleo.Queue.Select(e => e.Id));
        net.Run();
        Assert.Equal(new[] { (3ul, "B two") }, bobAsked);
        Assert.Equal(new[] { (3ul, "A one") }, hostAsked);
    }

    [Fact]
    public void LeavingEndingAndTimeouts()
    {
        var (net, host, bob, cleo) = ThreeInAJam();
        bob.Leave();
        net.Run();
        Assert.False(bob.InJam);
        Assert.Equal(new ulong[] { 1, 3 }, cleo.Members.Select(m => m.Id));

        // Cleo's game closes: the host drops her after a while.
        net.Offline.Add(3);
        net.Advance(JamSession.MemberTimeout + 2);
        Assert.Single(host.Members);

        // The host vanishes: a member notices.
        JamSession dan = net.Add(4, "Dan");
        host.Invite(4);
        net.Run();
        dan.Join(dan.Invites.Single());
        net.Run();
        string ended = null;
        dan.Ended += reason => ended = reason;
        net.Offline.Add(1);
        net.Advance(JamSession.HostTimeout + 2);
        Assert.False(dan.InJam);
        Assert.Contains("Lost the connection", ended);

        // Ending the Jam tells everyone.
        net.Offline.Clear();
        host.StartHosting();
        host.Invite(4);
        net.Run();
        dan.Join(dan.Invites.Single());
        net.Run();
        host.Leave();
        net.Run();
        Assert.False(dan.InJam);
        Assert.Contains("ended the Jam", ended);
    }

    [Fact]
    public void StrangersCantTouchTheQueue()
    {
        var (net, host, bob, cleo) = ThreeInAJam();
        JamSession eve = net.Add(9, "Eve");
        // Eve guesses nothing: she doesn't know the Jam's id, so her messages don't match.
        eve.StartHosting();
        eve.Add(new[] { Song("Spam") });
        net.Run();
        Assert.Empty(host.Queue);
        Assert.Equal(3, host.Members.Count);
    }

    [Fact]
    public void JamTransfersAreAcceptedWithoutAsking()
    {
        string root = Path.Combine(Path.GetTempPath(), "pmp-jam-" + Path.GetRandomFileName());
        string musicA = Path.Combine(root, "a"), musicB = Path.Combine(root, "b");
        string folder = Path.Combine(musicA, "A - One");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(musicB);
        File.WriteAllBytes(Path.Combine(folder, "song.mp3"), new byte[5000]);
        File.WriteAllText(Path.Combine(folder, "song.json"), PuckMusicPlayer.Import.SongFolder.Json("A", "One", null, null));

        Queue<(ulong, byte[])> ab = new Queue<(ulong, byte[])>(), ba = new Queue<(ulong, byte[])>();
        var a = new ShareProtocol(new Link(ab), new SongInstaller(musicA, Path.Combine(root, "sa")), () => new LibraryMatcher(null), () => 0);
        var b = new ShareProtocol(new Link(ba), new SongInstaller(musicB, Path.Combine(root, "sb")), () => new LibraryMatcher(null), () => 0);
        bool asked = false;
        Transfer got = null;
        b.Offered += t => asked = true;
        b.Received += t => got = t;
        b.AutoAccept = t => t.Peer == 1;

        SharedPlaylist playlist = new SharedPlaylist { Name = "Jam songs" };
        playlist.Songs.Add(SongFiles.In(folder).Describe("A - One", includeSize: true));
        a.Offer(2, playlist, new List<string> { folder }, null, jam: true);
        for (int i = 0; i < 100 && (ab.Count > 0 || ba.Count > 0 || i < 2); i++)
        {
            a.Pump(); b.Pump();
            while (ab.Count > 0) b.Receive(1, ab.Dequeue().Item2);
            while (ba.Count > 0) a.Receive(2, ba.Dequeue().Item2);
        }
        Assert.False(asked);
        Assert.True(got.IsJam);
        Assert.True(File.Exists(Path.Combine(musicB, "A - One", "song.mp3")));

        // Without AutoAccept saying yes, a Jam transfer is turned down, never shown.
        b.AutoAccept = t => false;
        got = null;
        Transfer second = a.Offer(2, playlist, new List<string> { folder }, null, jam: true);
        for (int i = 0; i < 10; i++)
        {
            a.Pump(); b.Pump();
            while (ab.Count > 0) b.Receive(1, ab.Dequeue().Item2);
            while (ba.Count > 0) a.Receive(2, ba.Dequeue().Item2);
        }
        Assert.False(asked);
        Assert.Null(got);
        Assert.Equal(TransferState.Declined, second.State);
    }

    private sealed class Link : IShareTransport
    {
        private readonly Queue<(ulong, byte[])> queue;
        public Link(Queue<(ulong, byte[])> queue) { this.queue = queue; }
        public bool Send(ulong peer, byte[] message) { queue.Enqueue((peer, message)); return true; }
    }
}

public class JamMoveTests
{
    private sealed class Port : PuckMusicPlayer.Share.IShareTransport
    {
        public readonly System.Collections.Generic.Queue<(ulong, byte[])> Out = new System.Collections.Generic.Queue<(ulong, byte[])>();
        public bool Send(ulong peer, byte[] message) { Out.Enqueue((peer, message)); return true; }
    }

    [Xunit.Fact]
    public void AnyoneCanReorderTheQueue()
    {
        Port hp = new Port(), mp = new Port();
        var host = new PuckMusicPlayer.Share.JamSession(hp, 1, () => 0) { LocalName = "H" };
        var member = new PuckMusicPlayer.Share.JamSession(mp, 2, () => 0) { LocalName = "M" };
        void Run()
        {
            for (int i = 0; i < 20; i++)
            {
                while (hp.Out.Count > 0) member.Receive(1, hp.Out.Dequeue().Item2);
                while (mp.Out.Count > 0) host.Receive(2, mp.Out.Dequeue().Item2);
            }
        }
        host.StartHosting();
        host.Invite(2);
        Run();
        member.Join(member.Invites[0]);
        Run();
        host.Add(new[] { "a", "b", "c" }.Select(id => new PuckMusicPlayer.Share.SharedSong { Id = id, Name = id }));
        Run();
        member.Move(member.Queue[2].Id, 0);
        Run();
        Xunit.Assert.Equal(new[] { "c", "a", "b" }, member.Queue.Select(e => e.Song.Id));
        host.Move(host.Queue[0].Id, 2);
        Run();
        Xunit.Assert.Equal(new[] { "a", "b", "c" }, member.Queue.Select(e => e.Song.Id));
    }
}
