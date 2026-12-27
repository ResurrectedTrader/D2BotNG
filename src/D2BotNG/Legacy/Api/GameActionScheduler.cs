using System.Collections.Concurrent;
using System.Text.Json;
using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Engine;
using D2BotNG.Engine.Handoff;
using D2BotNG.Legacy.Models;
using D2BotNG.Services;

namespace D2BotNG.Legacy.Api;

public class GameActionScheduler : BackgroundService, IHandoffParticipant
{
    private readonly EventBroadcaster _eventBroadcaster;
    private readonly ProfileEngine _profileEngine;
    private readonly ProfileRepository _profileRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly NotificationQueue _notificationQueue;
    private readonly ILogger<GameActionScheduler> _logger;

    private readonly ConcurrentQueue<string> _actionQueue = new();

    // Serialises dispatch between the Stopped-event loop and the enqueue path, so two
    // actions are never written to one profile's InfoTag.
    private readonly SemaphoreSlim _dispatchLock = new(1, 1);

    public GameActionScheduler(
        EventBroadcaster eventBroadcaster,
        ProfileEngine profileEngine,
        ProfileRepository profileRepository,
        SettingsRepository settingsRepository,
        NotificationQueue notificationQueue,
        ILogger<GameActionScheduler> logger)
    {
        _eventBroadcaster = eventBroadcaster;
        _profileEngine = profileEngine;
        _profileRepository = profileRepository;
        _settingsRepository = settingsRepository;
        _notificationQueue = notificationQueue;
        _logger = logger;
    }

    public void EnqueueAction(string actionJson)
    {
        _actionQueue.Enqueue(actionJson);

        // A profile that is already stopped sends no Stopped event to react to, so offer
        // the action to the idle profiles now instead of waiting for one to stop.
        _ = DispatchToIdleProfilesAsync();
    }

    /// <summary>
    /// Hands queued actions to legacy profiles that are stopped right now. Pending actions
    /// are not restarted here; that stays with the profile's own Stopped event.
    /// </summary>
    internal async Task DispatchToIdleProfilesAsync()
    {
        try
        {
            var settings = await _settingsRepository.GetAsync();
            if (!settings.LegacyApi.Enabled)
                return;

            foreach (var profileName in settings.LegacyApi.Profiles.ToList())
            {
                if (_actionQueue.IsEmpty)
                    return;

                await DispatchAsync(profileName, restartPending: false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error dispatching game actions to idle profiles");
        }
    }

    /// <summary>Starts a profile to run its game action. Virtual so tests can stand in for the launch.</summary>
    internal virtual Task<bool> StartProfileAsync(string profileName) =>
        _profileEngine.StartProfileAsync(profileName, nameof(DispatchAsync));

    public string HandoffKey => "actionQueue";

    public Task<object?> SnapshotAsync() => Task.FromResult<object?>(_actionQueue.ToList());

    public Task RestoreAsync(JsonElement payload, JsonSerializerOptions options)
    {
        var actions = payload.Deserialize<List<string>>(options) ?? [];
        foreach (var a in actions) _actionQueue.Enqueue(a);
        return Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var clientId = _eventBroadcaster.AddClient();

        // Actions carried over a handoff wait for an idle profile just like new ones.
        if (!_actionQueue.IsEmpty)
            _ = DispatchToIdleProfilesAsync();

        try
        {
            await foreach (var evt in _eventBroadcaster.Subscribe(clientId, stoppingToken))
            {
                if (evt.EventCase == Event.EventOneofCase.ProfileState)
                    await HandleProfileStateAsync(evt.ProfileState);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing events in GameActionScheduler");
        }
    }

    private async Task HandleProfileStateAsync(ProfileState state)
    {
        if (state.State != RunState.Stopped)
            return;

        await DispatchAsync(state.ProfileName, restartPending: true);
    }

    private async Task DispatchAsync(string profileName, bool restartPending)
    {
        await _dispatchLock.WaitAsync();
        try
        {
            // Judge by the state now, not the one an event reported: the event may be stale,
            // and the other dispatch path may already have started this profile.
            if (_profileEngine.GetInstance(profileName)?.State != RunState.Stopped)
                return;

            await DispatchStoppedAsync(profileName, restartPending);
        }
        finally
        {
            _dispatchLock.Release();
        }
    }

    private async Task DispatchStoppedAsync(string profileName, bool restartPending)
    {
        var settings = await _settingsRepository.GetAsync();
        if (!settings.LegacyApi.Enabled)
            return;

        if (!settings.LegacyApi.Profiles.Contains(profileName))
            return;

        var profile = await _profileRepository.GetByKeyAsync(profileName);
        if (profile == null)
            return;

        // Check if the profile's InfoTag contains a completed game action
        if (!string.IsNullOrEmpty(profile.InfoTag))
        {
            try
            {
                var gameAction = JsonSerializer.Deserialize<LegacyGameAction>(profile.InfoTag);
                if (gameAction is { Action: "done" })
                {
                    _notificationQueue.Enqueue(gameAction.Profile, new LegacyResponse
                    {
                        Request = "GameActionNotify",
                        Status = "success",
                        Body = profile.InfoTag
                    });

                    profile.InfoTag = "";
                    await _profileRepository.UpdateAsync(profile);
                    await _profileEngine.NotifyProfileStateChangedAsync(profileName, includeProfile: true);
                }
            }
            catch (JsonException)
            {
                // InfoTag is not a game action, ignore
            }
        }

        // If there are queued actions and the profile's InfoTag is empty, assign the next one
        if (string.IsNullOrEmpty(profile.InfoTag) && _actionQueue.TryDequeue(out var actionJson))
        {
            profile.InfoTag = actionJson;
            await _profileRepository.UpdateAsync(profile);
            await _profileEngine.NotifyProfileStateChangedAsync(profileName, includeProfile: true);
            await StartProfileAsync(profileName);
        }
        // Restart profile if InfoTag contains a pending game action (not an arbitrary script tag)
        else if (restartPending && !string.IsNullOrEmpty(profile.InfoTag))
        {
            try
            {
                var pendingAction = JsonSerializer.Deserialize<LegacyGameAction>(profile.InfoTag);
                if (pendingAction is { Action.Length: > 0, Action: not "done" })
                {
                    await StartProfileAsync(profileName);
                }
            }
            catch (JsonException)
            {
                // InfoTag is not a game action, don't restart
            }
        }
    }
}
