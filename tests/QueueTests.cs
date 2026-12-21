using System;
using System.Collections.Generic;
using System.Linq;
using PuckMusicPlayer.Player.Core;
using Xunit;

public class QueueTests
{
    private static PlayQueue Queue(bool shuffle = false, int seed = 1)
    {
        PlayQueue queue = new PlayQueue(new Random(seed)) { Loop = LoopMode.All, Shuffle = shuffle };
        queue.SetSongs(new[] { "a", "b", "c", "d" });
        return queue;
    }

    [Fact]
    public void QueuedSongsPlayFirstThenThePlaylistCarriesOn()
    {
        PlayQueue queue = Queue();
        queue.Next(false); // a
        queue.Enqueue("x");
        queue.Enqueue("y");
        Assert.Equal(new[] { "x", "y" }, queue.UpNext);
        Assert.Equal(new[] { "b", "c", "d" }, queue.Upcoming);
        Assert.Equal(new[] { "x", "y", "b", "c" }, Enumerable.Range(0, 4).Select(_ => queue.Next(true)));
        Assert.Empty(queue.UpNext);
    }

    [Fact]
    public void QueuedSongWorksWithPreviousAndLoopOne()
    {
        PlayQueue queue = Queue();
        queue.Next(false); // a
        queue.Enqueue("x");
        Assert.Equal("x", queue.Next(true));
        Assert.True(queue.IsPlayingQueued);
        queue.Loop = LoopMode.One;
        Assert.Equal("x", queue.Next(true));
        queue.Loop = LoopMode.All;
        Assert.Equal("a", queue.Previous());
        Assert.False(queue.IsPlayingQueued);
        Assert.Equal("b", queue.Next(true));
    }

    [Fact]
    public void ReorderAndRemove()
    {
        PlayQueue queue = Queue();
        queue.Next(false); // a
        queue.Enqueue("x");
        queue.Enqueue("y");
        queue.Enqueue("z");
        Assert.True(queue.MoveUpNext(2, 0));
        Assert.Equal(new[] { "z", "x", "y" }, queue.UpNext);
        Assert.True(queue.RemoveUpNext(1));
        Assert.Equal(new[] { "z", "y" }, queue.UpNext);
        Assert.False(queue.MoveUpNext(0, 5));

        Assert.True(queue.MoveUpcoming(2, 0));
        Assert.Equal(new[] { "d", "b", "c" }, queue.Upcoming);
        Assert.True(queue.RemoveUpcoming(1));
        Assert.Equal(new[] { "d", "c" }, queue.Upcoming);
        Assert.Equal(new[] { "z", "y", "d", "c" }, Enumerable.Range(0, 4).Select(_ => queue.Next(true)));
    }

    [Fact]
    public void EditingThePlaylistKeepsTheQueueAndAQueuedSongPlaying()
    {
        PlayQueue queue = Queue();
        queue.Next(false); // a
        queue.Enqueue("x");
        queue.Next(true); // x, not in the playlist
        queue.SetSongs(new[] { "a", "b", "c", "d", "e" });
        Assert.Equal("x", queue.Current);
        Assert.Equal("b", queue.Next(true));
    }

    [Fact]
    public void ShuffleIsAVisibleOrderThatReshufflesEachLoop()
    {
        PlayQueue queue = Queue(shuffle: true, seed: 7);
        string first = queue.Next(false);
        List<string> upcoming = queue.Upcoming;
        Assert.Equal(3, upcoming.Count);
        // What the queue shows is what plays.
        Assert.Equal(upcoming, Enumerable.Range(0, 3).Select(_ => queue.Next(true)));
        List<string> round1 = new[] { first }.Concat(upcoming).ToList();
        Assert.Equal(new[] { "a", "b", "c", "d" }, round1.OrderBy(s => s));

        // Each loop is a new shuffle of every song; check a few rounds aren't all the same.
        HashSet<string> rounds = new HashSet<string> { string.Join(",", round1) };
        for (int r = 0; r < 5; r++)
        {
            List<string> round = Enumerable.Range(0, 4).Select(_ => queue.Next(true)).ToList();
            Assert.Equal(new[] { "a", "b", "c", "d" }, round.OrderBy(s => s));
            rounds.Add(string.Join(",", round));
        }
        Assert.True(rounds.Count > 1);
    }

    [Fact]
    public void QueueingIntoAnEmptyPlayerStartsThere()
    {
        PlayQueue queue = Queue();
        queue.Enqueue("x");
        Assert.Equal("x", queue.Next(false));
        Assert.Equal("a", queue.Next(true));
    }
}
