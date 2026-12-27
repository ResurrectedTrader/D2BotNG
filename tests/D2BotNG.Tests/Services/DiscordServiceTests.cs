using D2BotNG.Core.Protos;
using D2BotNG.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// Settings changes that reconnect the bot. A reconnect disconnects first, and the guild the bot
/// serves must survive that: slash commands and announcements are keyed on it, and nothing
/// restores it until the next restart.
/// </summary>
public class DiscordServiceTests
{
    /// <summary>Stands in for the gateway, so no client is created and nothing touches the network.</summary>
    private sealed class OfflineDiscordService() : DiscordService(NullLogger<DiscordService>.Instance, null!, null!, null!, null!)
    {
        public List<string> Started { get; } = [];

        internal override Task StartClientAsync(string token)
        {
            Started.Add(token);
            return Task.CompletedTask;
        }
    }

    private static Settings DiscordSettings(bool enabled, string token, string serverId) => new()
    {
        Discord = new DiscordSettings { Enabled = enabled, Token = token, ServerId = serverId }
    };

    [Fact]
    public async Task EnablingKeepsTheConfiguredGuild()
    {
        using var service = new OfflineDiscordService();

        await service.HandleSettingsChangeAsync(DiscordSettings(true, "token-a", "123456789"));

        Assert.Equal(["token-a"], service.Started);
        Assert.Equal(123456789UL, service.GuildId);
    }

    [Fact]
    public async Task ChangingTheTokenKeepsTheConfiguredGuild()
    {
        using var service = new OfflineDiscordService();
        await service.HandleSettingsChangeAsync(DiscordSettings(true, "token-a", "123456789"));

        await service.HandleSettingsChangeAsync(DiscordSettings(true, "token-b", "123456789"));

        Assert.Equal(["token-a", "token-b"], service.Started);
        Assert.Equal(123456789UL, service.GuildId);
    }

    [Fact]
    public async Task ReEnablingAfterDisableKeepsTheConfiguredGuild()
    {
        using var service = new OfflineDiscordService();
        await service.HandleSettingsChangeAsync(DiscordSettings(true, "token-a", "123456789"));
        await service.HandleSettingsChangeAsync(DiscordSettings(false, "token-a", "123456789"));

        await service.HandleSettingsChangeAsync(DiscordSettings(true, "token-a", "123456789"));

        Assert.Equal(["token-a", "token-a"], service.Started);
        Assert.Equal(123456789UL, service.GuildId);
    }
}
