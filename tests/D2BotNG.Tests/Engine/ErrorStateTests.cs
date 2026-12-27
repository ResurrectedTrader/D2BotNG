using D2BotNG.Core.Protos;
using D2BotNG.Engine;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// Error is where crash recovery takes over: it counts a crash and restarts the profile. Setting
/// it used to skip the state machine, so a run that failed because the user was stopping it was
/// pulled from Stopping into Error and billed as a crash.
/// </summary>
public class ErrorStateTests
{
    [Fact]
    public async Task AProfileBeingStoppedCannotBeMarkedFailed()
    {
        using var instance = new ProfileInstance("p");
        Assert.True(await instance.TransitionToAsync(RunState.Starting));
        Assert.True(await instance.TransitionToAsync(RunState.Stopping));

        Assert.False(await instance.SetErrorAsync("boom"));
        Assert.Equal(RunState.Stopping, instance.State);
        Assert.Equal("", instance.Status);
    }

    [Fact]
    public async Task AStoppedProfileCannotBeMarkedFailed()
    {
        using var instance = new ProfileInstance("p");

        Assert.False(await instance.SetErrorAsync("boom"));
        Assert.Equal(RunState.Stopped, instance.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStartingOrRunningProfileCanBeMarkedFailed(bool running)
    {
        using var instance = new ProfileInstance("p");
        Assert.True(await instance.TransitionToAsync(RunState.Starting));
        if (running) Assert.True(await instance.TransitionToAsync(RunState.Running));

        Assert.True(await instance.SetErrorAsync("boom"));
        Assert.Equal(RunState.Error, instance.State);
        Assert.Equal("boom", instance.Status);
    }

    [Fact]
    public async Task StoppingDuringALaunchIsNotACrash()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddProfileAsync("p");
        // A launch that fails because the stop pulled the game out from under it, the way a real
        // one does when its process is killed while it waits for the game window.
        harness.Backend.OnLaunch = async (_, token) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
            }

            throw new InvalidOperationException("Game process exited with code 1");
        };

        Assert.True(await harness.Engine.StartProfileAsync("p"));
        await EngineHarness.WaitUntilAsync(() => harness.Backend.Launches.Count == 1, "the launch to begin");

        Assert.True(await harness.Engine.StopProfileAsync("p"));
        await Task.Delay(500);

        Assert.Equal(RunState.Stopped, harness.Instance("p").State);
        Assert.Equal(0u, (await harness.Profiles.GetByKeyAsync("p"))!.Crashes);
        Assert.Single(harness.Backend.Launches);
    }
}
