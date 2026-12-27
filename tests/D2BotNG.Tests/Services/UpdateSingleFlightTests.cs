using D2BotNG.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// Two StartUpdate requests (a double click, two browser windows, Discord and the UI) used to run
/// side by side, racing over one staging file and one ".old" rename. Only one may run at a time.
/// </summary>
public class UpdateSingleFlightTests
{
    private static UpdateManager NewManager() => new(
        NullLogger<UpdateManager>.Instance,
        new EventBroadcaster(NullLogger<EventBroadcaster>.Instance),
        null!);

    [Fact]
    public void ASecondUpdateIsRefusedWhileOneIsUnderWay()
    {
        var manager = NewManager();

        Assert.True(manager.TryBeginUpdate());
        Assert.False(manager.TryBeginUpdate());

        manager.EndUpdate();
        Assert.True(manager.TryBeginUpdate());
    }

    [Fact]
    public async Task OnlyOneOfManyConcurrentRequestsGetsTheSlot()
    {
        var manager = NewManager();
        using var start = new Barrier(8);

        var claims = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() =>
            {
                start.SignalAndWait();
                return manager.TryBeginUpdate();
            }))
            .ToArray();
        var results = await Task.WhenAll(claims);

        Assert.Single(results, claimed => claimed);
    }
}
