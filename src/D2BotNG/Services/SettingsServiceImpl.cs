using System.Net;
using D2BotNG.Capture;
using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Engine;
using D2BotNG.Legacy.Models;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace D2BotNG.Services;

public class SettingsServiceImpl : SettingsService.SettingsServiceBase
{
    private readonly SettingsRepository _settingsRepository;
    private readonly ProfileRepository _profileRepository;
    private readonly KeyListRepository _keyListRepository;
    private readonly ProxyRepository _proxyRepository;
    private readonly FrameworkRepository _frameworkRepository;
    private readonly FrameworkBootstrap _frameworkBootstrap;
    private readonly ScheduleRepository _scheduleRepository;
    private readonly PatchRepository _patchRepository;
    private readonly ItemRepository _itemRepository;
    private readonly ProfileEngine _profileEngine;
    private readonly CaptureStore _captureStore;
    private readonly CharacterStateService _characterStateService;
    private readonly EventBroadcaster _eventBroadcaster;

    public SettingsServiceImpl(
        SettingsRepository settingsRepository,
        ProfileRepository profileRepository,
        KeyListRepository keyListRepository,
        ProxyRepository proxyRepository,
        FrameworkRepository frameworkRepository,
        FrameworkBootstrap frameworkBootstrap,
        ScheduleRepository scheduleRepository,
        PatchRepository patchRepository,
        ItemRepository itemRepository,
        ProfileEngine profileEngine,
        CaptureStore captureStore,
        CharacterStateService characterStateService,
        EventBroadcaster eventBroadcaster)
    {
        _settingsRepository = settingsRepository;
        _profileRepository = profileRepository;
        _keyListRepository = keyListRepository;
        _proxyRepository = proxyRepository;
        _frameworkRepository = frameworkRepository;
        _frameworkBootstrap = frameworkBootstrap;
        _scheduleRepository = scheduleRepository;
        _patchRepository = patchRepository;
        _itemRepository = itemRepository;
        _profileEngine = profileEngine;
        _captureStore = captureStore;
        _characterStateService = characterStateService;
        _eventBroadcaster = eventBroadcaster;
    }

    public override async Task<Empty> Update(Settings request, ServerCallContext context)
    {
        var oldSettings = await _settingsRepository.GetAsync();
        var basePathChanged = oldSettings.BasePath != request.BasePath;

        var settings = await _settingsRepository.UpdateAsync(request);

        if (basePathChanged)
        {
            // Migrate legacy data at new path if needed
            Migration.MigrateIfNeeded(request.BasePath);

            // Reload all repositories from new path
            await _profileRepository.ReloadAsync();
            await _keyListRepository.ReloadAsync();
            await _proxyRepository.ReloadAsync();
            await _frameworkRepository.ReloadAsync();
            await _scheduleRepository.ReloadAsync();
            await _patchRepository.ReloadAsync();
            // characters.json too — and the live map built from it, which would otherwise be
            // written over the new folder's file on its next persist. Sends its own snapshot.
            await _characterStateService.ReloadAsync();

            // Ensure a default framework exists at the new path and every profile
            // references one, then rebuild the item (mules) watchers for it.
            await _frameworkBootstrap.EnsureDefaultAsync();
            await _itemRepository.RefreshAsync();
        }

        // Broadcast settings event
        _eventBroadcaster.Broadcast(new Event
        {
            Timestamp = Timestamp.FromDateTime(DateTime.UtcNow),
            Settings = settings
        });

        // If base path changed, broadcast fresh snapshots of all data
        if (basePathChanged)
        {
            await _profileEngine.BroadcastProfilesSnapshotAsync();
            await _profileEngine.BroadcastKeyListsSnapshotAsync();
            await _profileEngine.BroadcastProxiesSnapshotAsync();
            await _profileEngine.BroadcastFrameworksSnapshotAsync();
            await BroadcastSchedulesSnapshotAsync();
            BroadcastCapturesSnapshot();
        }

        return new Empty();
    }

    /// <summary>
    /// The capture database lives under the data directory too, and CaptureEngine has just
    /// reopened it at the new location. Without this the clients keep the old folder's summaries —
    /// a snapshot only ever replaces them wholesale, and nothing else produces one outside the
    /// stream-open path — so the selector lists characters that are no longer there and picking
    /// one answers NotFound.
    /// </summary>
    private void BroadcastCapturesSnapshot()
    {
        var snapshot = new CapturesSnapshot();
        snapshot.Characters.AddRange(_captureStore.ListCharacters());

        _eventBroadcaster.Broadcast(new Event
        {
            Timestamp = Timestamp.FromDateTime(DateTime.UtcNow),
            CapturesSnapshot = snapshot
        });
    }

    private async Task BroadcastSchedulesSnapshotAsync()
    {
        var snapshot = new SchedulesSnapshot();
        var schedules = await _scheduleRepository.GetAllAsync();
        foreach (var schedule in schedules)
        {
            snapshot.Schedules.Add(schedule);
        }

        _eventBroadcaster.Broadcast(new Event
        {
            Timestamp = Timestamp.FromDateTime(DateTime.UtcNow),
            SchedulesSnapshot = snapshot
        });
    }

    public override async Task<TestDiscordResponse> TestDiscord(DiscordSettings request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Token))
        {
            return new TestDiscordResponse { Success = false, Message = "Bot token is required" };
        }

        if (string.IsNullOrWhiteSpace(request.ServerId) || !ulong.TryParse(request.ServerId, out var serverId))
        {
            return new TestDiscordResponse { Success = false, Message = "Valid server ID is required" };
        }

        var client = new DiscordSocketClient(new DiscordSocketConfig
        {
            LogLevel = LogSeverity.Warning,
            GatewayIntents = GatewayIntents.Guilds
        });

        try
        {
            var readyTcs = new TaskCompletionSource<bool>();
            client.Ready += () => { readyTcs.TrySetResult(true); return Task.CompletedTask; };

            await client.LoginAsync(TokenType.Bot, request.Token);
            await client.StartAsync();

            // Wait for ready with timeout
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(10), context.CancellationToken);
            var completedTask = await Task.WhenAny(readyTcs.Task, timeoutTask);

            if (completedTask == timeoutTask)
            {
                return new TestDiscordResponse { Success = false, Message = "Connection timed out" };
            }

            // Try to get the guild (server)
            var guild = client.GetGuild(serverId);
            if (guild == null)
            {
                return new TestDiscordResponse
                {
                    Success = false,
                    Message = $"Server not found. Make sure the bot has been added to the server with ID {request.ServerId}."
                };
            }

            return new TestDiscordResponse
            {
                Success = true,
                Message = $"Connected successfully to server: {guild.Name}"
            };
        }
        catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.Unauthorized)
        {
            return new TestDiscordResponse { Success = false, Message = "Invalid bot token" };
        }
        catch (Exception ex)
        {
            return new TestDiscordResponse { Success = false, Message = $"Error: {ex.Message}" };
        }
        finally
        {
            // Discord.NET can throw during disposal if connection is still active
            // Wrap in try-catch to prevent unhandled exceptions
            try
            {
                await client.LogoutAsync();
                await client.StopAsync();
            }
            catch
            {
                // Ignore disposal errors
            }

            try
            {
                await client.DisposeAsync();
            }
            catch
            {
                // Ignore disposal errors
            }
        }
    }
}
