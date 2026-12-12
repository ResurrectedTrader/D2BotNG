using System.Collections.Concurrent;
using D2BotNG.Windows;
using Xunit;

namespace D2BotNG.Tests.Windows;

/// <summary>
/// The outbox's lifecycle and ordering. Each running game gets one with a thread of its own, so a
/// thread that outlived its game, a reply that overtook another, or a failure nobody heard about
/// would all go unnoticed until a fleet had been up for hours.
/// </summary>
public class GameOutboxTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public void DeliversInOrderToItsWindow()
    {
        var sent = new BlockingCollection<(nint Window, MessageType Type, string Data)>();
        using var outbox = new GameOutbox("test", 42, (w, t, d) =>
        {
            sent.Add((w, t, d));
            return true;
        }, _ => { });

        for (var i = 0; i < 100; i++) Assert.True(outbox.Enqueue(MessageType.DataRetrieve, i.ToString()));

        for (var i = 0; i < 100; i++)
        {
            Assert.True(sent.TryTake(out var message, Wait));
            Assert.Equal((42, MessageType.DataRetrieve, i.ToString()), message);
        }
    }

    [Fact]
    public void ReportsWhatTheGameDidNotAccept()
    {
        var undelivered = new BlockingCollection<MessageType>();
        using var outbox = new GameOutbox("test", 1, (_, t, _) => t != MessageType.GameInfo, undelivered.Add);

        outbox.Enqueue(MessageType.Profile, "a");
        outbox.Enqueue(MessageType.GameInfo, "b");

        Assert.True(undelivered.TryTake(out var type, Wait));
        Assert.Equal(MessageType.GameInfo, type);
        Assert.False(undelivered.TryTake(out _, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void ThreadEndsOnceClosedAndRefusesMore()
    {
        var outbox = new GameOutbox("test", 1, (_, _, _) => true, _ => { });
        outbox.Dispose();

        Assert.True(outbox.Join(Wait));
        Assert.False(outbox.Enqueue(MessageType.Profile, "late"));
    }

    [Fact]
    public void ClosingDuringASendEndsAfterItWithoutReportingOrSendingTheRest()
    {
        using var inSend = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var sends = 0;
        var undelivered = 0;
        var outbox = new GameOutbox("test", 1, (_, _, _) =>
        {
            Interlocked.Increment(ref sends);
            inSend.Set();
            release.Wait(Wait);
            return false; // the game was busy and gave up, like a timeout
        }, _ => Interlocked.Increment(ref undelivered));

        outbox.Enqueue(MessageType.Profile, "first");
        outbox.Enqueue(MessageType.Profile, "dropped on close");
        Assert.True(inSend.Wait(Wait));

        outbox.Dispose();
        release.Set();

        Assert.True(outbox.Join(Wait));
        Assert.Equal(1, Volatile.Read(ref sends));
        // A game being torn down is not a fault: nothing is reported once the outbox is closed.
        Assert.Equal(0, Volatile.Read(ref undelivered));
    }

    [Fact]
    public void AThrowingSendCountsAsUndeliveredAndTheOutboxCarriesOn()
    {
        var delivered = new BlockingCollection<string>();
        var undelivered = new BlockingCollection<MessageType>();
        using var outbox = new GameOutbox("test", 1, (_, _, d) =>
        {
            if (d == "boom") throw new InvalidOperationException();
            delivered.Add(d);
            return true;
        }, undelivered.Add);

        outbox.Enqueue(MessageType.Mule, "boom");
        outbox.Enqueue(MessageType.Mule, "after");

        Assert.True(undelivered.TryTake(out _, Wait));
        Assert.True(delivered.TryTake(out var next, Wait));
        Assert.Equal("after", next);
    }
}
