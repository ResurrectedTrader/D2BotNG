using System.Text;
using D2BotNG.Windows;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Windows;

/// <summary>
/// Which queued messages count as heartbeats. Any payload containing "heartBeat" used to be
/// replaced by one, so a console line or status that merely mentioned the word was lost and fed
/// the watchdog a proof of life the bot never sent.
/// </summary>
public class HeartbeatParsingTests
{
    private readonly MessageWindow _window = new(NullLogger<MessageWindow>.Instance, new NoLifetime());

    [Theory]
    [InlineData("{\"profile\":\"p\",\"func\":\"printToConsole\",\"args\":[\"Missed a heartBeat\",\"1\"]}", "printToConsole")]
    [InlineData("{\"profile\":\"p\",\"func\":\"updateStatus\",\"args\":[\"Waiting for heartBeat\"]}", "updateStatus")]
    public void AMessageMentioningHeartbeatsIsKept(string payload, string function)
    {
        var message = Parse(payload);

        Assert.Equal(function, message.Function);
        Assert.Contains("heartBeat", message.Arguments[0]);
    }

    [Theory]
    // kolbot's D2Bot.heartBeat(), when it arrives without the 0xBBBB mode.
    [InlineData("{\"profile\":\"p\",\"func\":\"heartBeat\",\"args\":[]}")]
    [InlineData("{\"func\":\"heartBeat\"}")]
    // Not an envelope at all, which D2Bot# also accepted.
    [InlineData("heartBeat")]
    [InlineData("\"heartBeat\"")]
    [InlineData("{\"profile\":\"p\",\"heartBeat\":true}")]
    public void EveryHeartbeatFormIsAHeartbeat(string payload)
    {
        Assert.Equal("heartBeat", Parse(payload).Function);
    }

    private ProfileMessage Parse(string payload)
    {
        var bytes = Encoding.UTF8.GetBytes(payload + "\0");
        var raw = D2BSRawMessage.Rent(1, MessageType.Profile, bytes.Length);
        try
        {
            bytes.CopyTo(raw.Buffer, 0);
            var message = _window.Parse(raw);
            Assert.NotNull(message);
            return message.Message;
        }
        finally
        {
            raw.Release();
        }
    }

    private sealed class NoLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
