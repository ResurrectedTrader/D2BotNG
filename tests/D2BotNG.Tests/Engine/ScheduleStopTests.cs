using D2BotNG.Core.Protos;
using D2BotNG.Engine;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// At the end of a schedule's window only Running profiles used to be stopped. One still Starting
/// went on to launch its game, and one in Error waiting out a crash-recovery delay restarted
/// itself afterwards, both outside the hours the user scheduled.
/// </summary>
public class ScheduleStopTests
{
    [Fact]
    public async Task AStartingProfileIsStoppedOutsideItsWindow()
    {
        await using var harness = await EngineHarness.CreateAsync();
        var schedule = await ScheduleOutsideNowAsync(harness);
        // A launch that only ends when cancelled, which keeps the profile Starting.
        harness.Backend.OnLaunch = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new OperationCanceledException(token);
        };

        Assert.True(await harness.Engine.StartProfileAsync("p"));
        await EngineHarness.WaitUntilAsync(() => harness.Backend.Launches.Count == 1, "the launch to begin");
        Assert.Equal(RunState.Starting, harness.Instance("p").State);

        await schedule.CheckSchedulesAsync();

        Assert.Equal(RunState.Stopped, harness.Instance("p").State);
    }

    [Fact]
    public async Task AProfileAwaitingARestartIsStoppedOutsideItsWindow()
    {
        await using var harness = await EngineHarness.CreateAsync();
        var schedule = await ScheduleOutsideNowAsync(harness);
        harness.Backend.OnLaunch = (_, _) => throw new InvalidOperationException("Failed to create suspended process");

        Assert.True(await harness.Engine.StartProfileAsync("p"));
        await EngineHarness.WaitUntilAsync(() => harness.Instance("p").State == RunState.Error, "the launch to fail");

        await schedule.CheckSchedulesAsync();
        Assert.Equal(RunState.Stopped, harness.Instance("p").State);

        // A failed launch is retried after 5s; that retry must not happen.
        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.Single(harness.Backend.Launches);
        Assert.Equal(RunState.Stopped, harness.Instance("p").State);
    }

    /// <summary>Adds profile "p" on a schedule whose only window is an hour away.</summary>
    private static async Task<ScheduleEngine> ScheduleOutsideNowAsync(EngineHarness harness)
    {
        var hour = (uint)DateTime.Now.Hour;
        var later = new Schedule { Name = "later" };
        later.Periods.Add(new TimePeriod { StartHour = (hour + 2) % 24, EndHour = (hour + 3) % 24 });
        await harness.Schedules.CreateAsync(later);

        await harness.AddProfileAsync("p");
        var profile = (await harness.Profiles.GetByKeyAsync("p"))!;
        profile.Schedule = "later";
        profile.ScheduleEnabled = true;
        await harness.Profiles.UpdateAsync(profile);

        return new ScheduleEngine(NullLogger<ScheduleEngine>.Instance, harness.Schedules, harness.Profiles,
            harness.Engine);
    }
}
