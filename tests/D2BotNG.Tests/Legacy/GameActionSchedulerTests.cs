using System.Collections.Concurrent;
using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Engine;
using D2BotNG.Legacy.Api;
using D2BotNG.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Legacy;

/// <summary>
/// The legacy API's game action queue: actions a client queues are handed to an idle legacy
/// profile through its InfoTag, and that profile is started to run them.
/// </summary>
public sealed class GameActionSchedulerTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);
    private const string First = """{"hash":"1","profile":"user","action":"mule","data":""}""";
    private const string Second = """{"hash":"2","profile":"user","action":"mule","data":""}""";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource _cts = new();
    private readonly EventBroadcaster _broadcaster = new(NullLogger<EventBroadcaster>.Instance);
    private ProfileRepository _profiles = null!;
    private Scheduler _scheduler = null!;
    private Task _loop = Task.CompletedTask;

    /// <summary>Stands in for the launch: a start moves the profile to Starting, as the engine's would.</summary>
    private sealed class Scheduler(
        EventBroadcaster broadcaster,
        ProfileEngine engine,
        ProfileRepository profiles,
        SettingsRepository settings)
        : GameActionScheduler(broadcaster, engine, profiles, settings, new NotificationQueue(), NullLogger<GameActionScheduler>.Instance)
    {
        private readonly ProfileEngine _engine = engine;

        /// <summary>Every start attempted, whether or not the profile could start.</summary>
        public BlockingCollection<string> Started { get; } = [];

        public Task Run(CancellationToken token) => ExecuteAsync(token);

        internal override async Task<bool> StartProfileAsync(string profileName)
        {
            Started.Add(profileName);
            return await _engine.GetInstance(profileName)!.TransitionToAsync(RunState.Starting);
        }
    }

    private async Task SetUpAsync(params string[] legacyProfiles)
    {
        var gate = new DataWriteGate();
        var paths = new Paths(_directory);
        _profiles = new ProfileRepository(paths, gate, new IniWriter(NullLogger<IniWriter>.Instance), new FrameworkRepository(paths, gate));

        var settingsRepository = new SettingsRepository(gate);
        var settings = await settingsRepository.GetAsync();
        settings.LegacyApi.Enabled = true;
        settings.LegacyApi.Profiles.AddRange(legacyProfiles);

        var engine = new ProfileEngine(NullLogger<ProfileEngine>.Instance, _profiles, null!, null!, null!, _broadcaster, null!, null!, null!, settingsRepository);
        foreach (var name in legacyProfiles)
        {
            await _profiles.CreateAsync(new Profile { Name = name });
            engine.AddProfile(name);
        }

        _scheduler = new Scheduler(_broadcaster, engine, _profiles, settingsRepository);
        // ExecuteAsync subscribes before its first await, so nothing broadcast after this is missed.
        _loop = _scheduler.Run(_cts.Token);
    }

    private async Task<string> InfoTagOf(string profileName) => (await _profiles.GetByKeyAsync(profileName))!.InfoTag;

    private async Task<List<string>> Queued() => (List<string>)(await _scheduler.SnapshotAsync())!;

    [Fact]
    public async Task AnIdleProfilePicksUpAQueuedAction()
    {
        await SetUpAsync("a");

        _scheduler.EnqueueAction(First);

        Assert.True(_scheduler.Started.TryTake(out var started, Wait), "an idle profile was not given the action");
        Assert.Equal("a", started);
        Assert.Equal(First, await InfoTagOf("a"));
        Assert.Empty(await Queued());
    }

    [Fact]
    public async Task ABusyProfileIsNotGivenASecondAction()
    {
        await SetUpAsync("a");

        _scheduler.EnqueueAction(First);
        _scheduler.EnqueueAction(Second);
        Assert.True(_scheduler.Started.TryTake(out _, Wait));

        // A stale Stopped event (and the scheduler's own notifications) must not start it again.
        _broadcaster.Broadcast(new Event { ProfileState = new ProfileState { ProfileName = "a", State = RunState.Stopped } });

        Assert.False(_scheduler.Started.TryTake(out _, Quiet), "the profile was started twice");
        Assert.Equal(First, await InfoTagOf("a"));
        Assert.Equal([Second], await Queued());
    }

    [Fact]
    public async Task EachIdleProfileTakesOneAction()
    {
        await SetUpAsync("a", "b");

        _scheduler.EnqueueAction(First);
        _scheduler.EnqueueAction(Second);

        var started = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            Assert.True(_scheduler.Started.TryTake(out var name, Wait), "not every idle profile was given an action");
            started.Add(name);
        }

        Assert.False(_scheduler.Started.TryTake(out _, Quiet), "a profile was started twice");
        Assert.Equal(["a", "b"], started.Order());
        Assert.Equal([First, Second], new[] { await InfoTagOf("a"), await InfoTagOf("b") }.Order());
        Assert.Empty(await Queued());
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _loop.Wait(Wait);
        }
        catch (AggregateException)
        {
            // Cancellation surfaces here; the loop's own outcome is asserted by the tests.
        }

        _cts.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temp directory left behind is harmless.
        }
    }
}
