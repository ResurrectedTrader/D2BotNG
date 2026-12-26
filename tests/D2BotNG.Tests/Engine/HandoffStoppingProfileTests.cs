using System.Diagnostics;
using D2BotNG.Core.Protos;
using D2BotNG.Engine.Handoff;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// A profile the predecessor was stopping when it handed over. The successor adopted it in
/// Stopping and did nothing more, and Stopping only ever leads to Stopped by way of the stop that
/// set it, so the profile could be neither started nor stopped and kept its key for good.
/// </summary>
public class HandoffStoppingProfileTests
{
    [Fact]
    public async Task AnAdoptedStopIsFinished()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddKeyListAsync("keys", "key1");
        await harness.AddProfileAsync("leaving", "keys");
        var game = harness.Backend.StartIdleProcess();

        await harness.Engine.RehydrateAsync(
            [
                new HandoffProfile
                {
                    ProfileName = "leaving",
                    Pid = game.Id,
                    State = RunState.Stopping,
                    KeyName = "key1",
                    StartedAt = DateTime.UtcNow
                }
            ],
            new Dictionary<int, Process> { [game.Id] = game });

        var instance = harness.Instance("leaving");
        await EngineHarness.WaitUntilAsync(() => instance.State == RunState.Stopped, "the stop to finish");
        Assert.Null(instance.KeyName);
        Assert.True(instance.Process!.WaitForExit(5000));

        // And it can be started again.
        Assert.True(await harness.Engine.StartProfileAsync("leaving"));
    }
}
