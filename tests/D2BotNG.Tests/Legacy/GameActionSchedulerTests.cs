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
    private const string Action = """{"hash":"h","profile":"user","action":"mule","data":""}""";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource _cts = new();
    private readonly EventBroadcaster _broadcaster = new(NullLogger<EventBroadcaster>.Instance);
    private ProfileRepository _profiles = null!;
    private ProfileEngine _engine = null!;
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
        private int _starts;

        public BlockingCollection<string> Started { get; } = [];
        public int ThrowOnStarts { get; set; }

        public Task Run(CancellationToken token) => ExecuteAsync(token);

        internal override async Task<bool> StartProfileAsync(string profileName)
        {
            if (Interlocked.Increment(ref _starts) <= ThrowOnStarts)
                throw new InvalidOperationException("launch failed");

            var started = await _engine.GetInstance(profileName)!.TransitionToAsync(RunState.Starting);
            Started.Add(profileName);
            return started;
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

        _engine = new ProfileEngine(NullLogger<ProfileEngine>.Instance, _profiles, null!, null!, null!, _broadcaster, null!, null!, null!, settingsRepository);
        foreach (var name in legacyProfiles)
        {
            await _profiles.CreateAsync(new Profile { Name = name });
            _engine.AddProfile(name);
        }

        _scheduler = new Scheduler(_broadcaster, _engine, _profiles, settingsRepository);
        // ExecuteAsync subscribes before its first await, so nothing broadcast after this is missed.
        _loop = _scheduler.Run(_cts.Token);
    }

    private void BroadcastStopped(string profileName) => _broadcaster.Broadcast(new Event
    {
        ProfileState = new ProfileState { ProfileName = profileName, State = RunState.Stopped }
    });

    [Fact]
    public async Task AFailedEventDoesNotEndTheQueue()
    {
        await SetUpAsync("a");
        _scheduler.ThrowOnStarts = 1;
        _scheduler.EnqueueAction(Action);

        // The first start throws; the action is already in the InfoTag, so the next stop retries it.
        BroadcastStopped("a");
        BroadcastStopped("a");

        Assert.True(_scheduler.Started.TryTake(out var started, Wait), "the queue stopped after one failed event");
        Assert.Equal("a", started);
        Assert.Equal(Action, (await _profiles.GetByKeyAsync("a"))!.InfoTag);
        Assert.False(_loop.IsCompleted);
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
