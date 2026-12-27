using D2BotNG.Services;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// Show/HideWindow are restricted to callers on this machine. The check used to search the peer
/// string for "127.0.0.1", "::1" or "localhost", which also matched remote IPv6 addresses ending
/// in "::1". It now parses the address the peer string carries.
/// </summary>
public class LoopbackPeerTests
{
    [Theory]
    [InlineData("ipv4:127.0.0.1:5000")]
    [InlineData("ipv4:127.1.2.3:5000")]
    [InlineData("ipv6:[::1]:5000")]
    [InlineData("ipv6:[::ffff:127.0.0.1]:5000")]
    public void LoopbackPeersAreAllowed(string peer)
    {
        Assert.True(ProfileServiceImpl.IsLoopbackPeer(peer));
    }

    [Theory]
    [InlineData("ipv6:[2001:db8::1]:5000")]
    [InlineData("ipv6:[fe80::1]:5000")]
    [InlineData("ipv6:[fe80::1%3]:5000")]
    [InlineData("ipv6:[::ffff:192.168.1.10]:5000")]
    [InlineData("ipv4:192.168.1.10:5000")]
    [InlineData("ipv4:10.0.0.1:5000")]
    [InlineData("unknown")]
    [InlineData("unknown:localhost:5000")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherPeersAreRefused(string? peer)
    {
        Assert.False(ProfileServiceImpl.IsLoopbackPeer(peer));
    }
}
