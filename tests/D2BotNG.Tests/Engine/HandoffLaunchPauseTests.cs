using D2BotNG.Core.Protos;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// A handoff snapshots the running games into its manifest and then waits up to 30s for the
/// successor. A game launched in that window was in neither manager's care: the predecessor does
/// not kill games on its way out, and the successor adopts only what the manifest lists. Launches
/// are now held back from before the snapshot, and resume if the handoff fails.
/// </summary>
public class HandoffLaunchPauseTests
{
    [Fact]
    public async Task NoGameStartsWhilePausedAndStartsGoAheadOnResume()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddProfileAsync("late");

        await harness.Engine.PauseLaunchesForHandoffAsync();
        Assert.True(await harness.Engine.StartProfileAsync("late"));

        var instance = harness.Instance("late");
        await EngineHarness.WaitUntilAsync(() => instance.Status == "Waiting for the update to finish", "the start to be held");
        await Task.Delay(300);
        Assert.Empty(harness.Backend.Launches);
        Assert.Empty(harness.Engine.SnapshotInstances());

        // The handoff failed: this manager carries on, and so does the start.
        harness.Engine.ResumeLaunches();
        await EngineHarness.WaitUntilAsync(() => instance.State == RunState.Running, "the start to go ahead");
        Assert.Single(harness.Backend.Launches);
    }

    [Fact]
    public async Task APauseWaitsForALaunchUnderWaySoTheSnapshotListsIt()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddProfileAsync("early");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Backend.OnLaunch = async (_, _) =>
        {
            await release.Task;
            return harness.Backend.StartIdleProcess();
        };

        Assert.True(await harness.Engine.StartProfileAsync("early"));
        await EngineHarness.WaitUntilAsync(() => harness.Backend.Launches.Count == 1, "the launch to begin");

        var pause = harness.Engine.PauseLaunchesForHandoffAsync();
        await Task.Delay(300);
        Assert.False(pause.IsCompleted);

        release.SetResult();
        await pause.WaitAsync(TimeSpan.FromSeconds(10));

        var snapshot = Assert.Single(harness.Engine.SnapshotInstances());
        Assert.Equal("early", snapshot.ProfileName);
        Assert.Equal(harness.Instance("early").Process!.Id, snapshot.Pid);
        harness.Engine.ResumeLaunches();
    }

    [Fact]
    public async Task AWaitingLaunchStopsWithItsProfile()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddProfileAsync("late");

        await harness.Engine.PauseLaunchesForHandoffAsync();
        Assert.True(await harness.Engine.StartProfileAsync("late"));
        var instance = harness.Instance("late");
        await EngineHarness.WaitUntilAsync(() => instance.Status == "Waiting for the update to finish", "the start to be held");

        Assert.True(await harness.Engine.StopProfileAsync("late"));
        harness.Engine.ResumeLaunches();
        await Task.Delay(300);

        Assert.Equal(RunState.Stopped, instance.State);
        Assert.Empty(harness.Backend.Launches);
    }

    [Fact]
    public async Task ClosingWithNothingUnderWayCompletesAtOnce()
    {
        var gate = new D2BotNG.Engine.LaunchGate();
        Assert.True(gate.CloseAsync(CancellationToken.None).IsCompleted);
        Assert.True(gate.IsClosed);
        gate.Open();
        Assert.False(gate.IsClosed);
        var pass = gate.EnterAsync(CancellationToken.None);
        Assert.True(pass.IsCompleted);
        (await pass).Dispose();
    }
}
