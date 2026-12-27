using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Engine;
using D2BotNG.Legacy.Api;
using D2BotNG.Legacy.Models;
using D2BotNG.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Legacy;

/// <summary>
/// The legacy API's setTag. The tag lands on the profile the UI edits, so the UI has to hear of
/// it: a stale copy there is not just wrong on screen, saving the profile writes it back.
/// </summary>
public sealed class LegacyApiHandlerTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource _cts = new();

    [Fact]
    public async Task SetTagIsBroadcastWithTheProfile()
    {
        var gate = new DataWriteGate();
        var paths = new Paths(_directory);
        var profiles = new ProfileRepository(paths, gate, new IniWriter(NullLogger<IniWriter>.Instance), new FrameworkRepository(paths, gate));

        var settingsRepository = new SettingsRepository(gate);
        var settings = await settingsRepository.GetAsync();
        settings.LegacyApi.Users.Add(new LegacyApiUser { Name = "admin", Permissions = LegacyApiPermissions.Admin });

        var broadcaster = new EventBroadcaster(NullLogger<EventBroadcaster>.Instance);
        var engine = new ProfileEngine(NullLogger<ProfileEngine>.Instance, profiles, null!, null!, null!, broadcaster, null!, null!, null!, settingsRepository);
        await profiles.CreateAsync(new Profile { Name = "p1" });
        engine.AddProfile("p1");

        var handler = new LegacyApiHandler(engine, profiles, settingsRepository, null!, null!, null!, paths, new NotificationQueue(), null!,
            new WebhookService(null!, NullLogger<WebhookService>.Instance), NullLogger<LegacyApiHandler>.Instance);

        var client = broadcaster.AddClient();
        var response = await handler.HandleAsync(new LegacyRequest { Profile = "admin", Func = "setTag", Args = ["p1", "tag"] }, "session");
        Assert.Equal("success", response.Status);

        _cts.CancelAfter(Wait);
        ProfileState? broadcast = null;
        try
        {
            await foreach (var evt in broadcaster.Subscribe(client, _cts.Token))
            {
                if (evt.ProfileState is { ProfileName: "p1", Profile: not null } state)
                {
                    broadcast = state;
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Nothing was broadcast; asserted below.
        }

        Assert.NotNull(broadcast);
        Assert.Equal("tag", broadcast.Profile.InfoTag);
    }

    public void Dispose()
    {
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
