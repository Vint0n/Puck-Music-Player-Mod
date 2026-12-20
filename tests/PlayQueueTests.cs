using System;
using System.Collections.Generic;
using System.Linq;
using PuckMusicPlayer.Player.Core;
using Xunit;

public class PlayQueueTests
{
    private static readonly string[] Songs = { "a", "b", "c", "d" };

    private static PlayQueue Queue(bool shuffle = false, LoopMode loop = LoopMode.All, int seed = 1)
    {
        PlayQueue queue = new PlayQueue(new Random(seed)) { Loop = loop, Shuffle = shuffle };
        queue.SetSongs(Songs);
        return queue;
    }

    [Fact]
    public void PlaysInOrderAndLoopsAll()
    {
        PlayQueue queue = Queue();
        Assert.Null(queue.Current);
        Assert.Equal(new[] { "a", "b", "c", "d", "a" }, Enumerable.Range(0, 5).Select(_ => queue.Next(true)));
    }

    [Fact]
    public void LoopOffStopsAtTheEndButSkipWraps()
    {
        PlayQueue queue = Queue(loop: LoopMode.Off);
        for (int i = 0; i < 4; i++)
        {
            queue.Next(true);
        }
        Assert.Equal("d", queue.Current);
        Assert.Null(queue.Next(true));
        Assert.Null(queue.Current);
        Assert.Equal("a", queue.Next(false));
    }

    [Fact]
    public void LoopOneRepeatsOnlyWhenTheSongEnds()
    {
        PlayQueue queue = Queue(loop: LoopMode.One);
        queue.Next(true);
        Assert.Equal("a", queue.Next(true));
        Assert.Equal("b", queue.Next(false));
    }

    [Fact]
    public void PreviousWrapsUnlessLoopIsOff()
    {
        PlayQueue queue = Queue();
        queue.Next(false);
        Assert.Equal("d", queue.Previous());
        PlayQueue noLoop = Queue(loop: LoopMode.Off);
        noLoop.Next(false);
        Assert.Equal("a", noLoop.Previous());
    }

    [Fact]
    public void ShufflePlaysEverySongOncePerRound()
    {
        for (int seed = 0; seed < 50; seed++)
        {
            PlayQueue queue = Queue(shuffle: true, seed: seed);
            List<string> round = Enumerable.Range(0, 4).Select(_ => queue.Next(true)).ToList();
            Assert.Equal(Songs, round.OrderBy(s => s));
            string next = queue.Next(true);
            Assert.NotEqual(round[3], next);
        }
    }

    [Fact]
    public void TurningShuffleOnKeepsTheCurrentSong()
    {
        PlayQueue queue = Queue();
        queue.Next(false);
        queue.Next(false);
        queue.Shuffle = true;
        Assert.Equal("b", queue.Current);
        queue.Shuffle = false;
        Assert.Equal("b", queue.Current);
        Assert.Equal("c", queue.Next(false));
    }

    [Fact]
    public void EditingThePlaylistKeepsTheCurrentSong()
    {
        PlayQueue queue = Queue(shuffle: true);
        queue.Next(false);
        string current = queue.Current;
        queue.SetSongs(Songs.Concat(new[] { "e" }));
        Assert.Equal(current, queue.Current);
        Assert.Equal(5, queue.Count);
        Assert.Equal(5, queue.Order.Distinct().Count());
    }

    [Fact]
    public void RemovingTheCurrentSongContinuesWithTheNextOne()
    {
        PlayQueue queue = Queue();
        queue.Select("b");
        queue.SetSongs(new[] { "a", "c", "d" });
        Assert.Equal("c", queue.Next(false));

        PlayQueue shuffled = Queue(shuffle: true);
        shuffled.Next(false);
        string current = shuffled.Current;
        string after = shuffled.Order[1];
        shuffled.SetSongs(Songs.Where(id => id != current));
        Assert.Equal(after, shuffled.Next(false));
        Assert.Equal(3, shuffled.Order.Distinct().Count());
    }

    [Fact]
    public void SelectAndJumpTo()
    {
        PlayQueue queue = Queue();
        Assert.True(queue.Select("c"));
        Assert.Equal("d", queue.Next(false));
        Assert.False(queue.Select("zzz"));

        PlayQueue shuffled = Queue(shuffle: true);
        shuffled.Next(false);
        List<string> before = shuffled.Order.ToList();
        string target = before[3];
        Assert.True(shuffled.JumpTo(target));
        Assert.Equal(target, shuffled.Current);
        Assert.Equal(before[0], shuffled.Order[0]);
        Assert.Equal(4, shuffled.Order.Distinct().Count());
    }

    [Fact]
    public void FindFromCurrentWrapsAndSkipsCurrent()
    {
        PlayQueue queue = Queue();
        queue.Select("c");
        Assert.Equal("a", queue.FindFromCurrent(id => id == "a" || id == "c", includeCurrent: false));
        Assert.Equal("c", queue.FindFromCurrent(id => id == "a" || id == "c", includeCurrent: true));
        Assert.Null(queue.FindFromCurrent(id => id == "c", includeCurrent: false));
    }

    [Fact]
    public void EmptyQueue()
    {
        PlayQueue queue = new PlayQueue();
        Assert.Null(queue.Next(true));
        Assert.Null(queue.Previous());
        Assert.Null(queue.FindFromCurrent(_ => true, false));
    }

    [Fact]
    public void DuplicateIdsAreIgnored()
    {
        PlayQueue queue = new PlayQueue();
        queue.SetSongs(new[] { "a", "a", null, "", "b" });
        Assert.Equal(new[] { "a", "b" }, queue.Order);
    }
}
