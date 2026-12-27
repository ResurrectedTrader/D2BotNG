using System.Diagnostics;
using D2BotNG.Core.Protos;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// A stopped profile keeps its last process object, and the game window is looked up by pid. Once
/// that game has exited the pid can belong to another process — on a busy machine, another
/// profile's game — so a stopped profile's Show or Hide could act on someone else's window.
/// </summary>
public class StaleGameWindowTests
{
    [Fact]
    public async Task AnExitedGameHasNoWindow()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddProfileAsync("p");
        var instance = harness.Instance("p");
        instance.SetGameProcess(await ExitedProcessAsync(harness));

        // Counts lookups but finds nothing, so nothing is ever shown or hidden even if one happens.
        var lookedUp = 0;
        instance.FindGameWindow = _ =>
        {
            Interlocked.Increment(ref lookedUp);
            return 0;
        };

        Assert.Equal(0, instance.LiveGameWindow());
        await harness.Engine.ShowWindowAsync("p");
        await harness.Engine.HideWindowAsync("p");
        Assert.False(instance.GetState().WindowVisible);
        Assert.Equal(0, lookedUp);
    }

    [Fact]
    public async Task ARunningGameIsLookedUp()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddProfileAsync("p");
        var instance = harness.Instance("p");
        instance.SetGameProcess(harness.Backend.StartIdleProcess());
        instance.FindGameWindow = _ => 0x1234;

        Assert.Equal(0x1234, instance.LiveGameWindow());
    }

    private static async Task<Process> ExitedProcessAsync(EngineHarness harness)
    {
        var process = harness.Backend.StartIdleProcess();
        process.Kill();
        await process.WaitForExitAsync();
        Assert.Equal(RunState.Stopped, harness.Instance("p").State);
        return process;
    }
}
