using System.Security.Cryptography;
using System.Text;
using D2BotNG.Services;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// An update download replaces the running exe, so it is checked against the size and SHA-256
/// digest GitHub's release API publishes for the asset. Releases published before GitHub added
/// the digest have none, and must still install.
/// </summary>
public class UpdateDownloadCheckTests
{
    private static readonly byte[] Content = Encoding.ASCII.GetBytes("MZ pretend executable");
    private static readonly byte[] Hash = SHA256.HashData(Content);
    private static readonly string Digest = "sha256:" + Convert.ToHexString(Hash).ToLowerInvariant();

    [Fact]
    public void AMatchingDownloadPasses()
    {
        Assert.Null(UpdateManager.CheckDownload(Content.Length, Hash, Content.Length, Digest));
        Assert.Null(UpdateManager.CheckDownload(Content.Length, Hash, Content.Length, Digest.ToUpperInvariant()));
    }

    [Fact]
    public void ATruncatedDownloadFails()
    {
        Assert.NotNull(UpdateManager.CheckDownload(Content.Length - 1, Hash, Content.Length, null));
    }

    [Fact]
    public void AnAlteredDownloadFails()
    {
        var other = SHA256.HashData(Encoding.ASCII.GetBytes("MZ something else entirely"));

        Assert.NotNull(UpdateManager.CheckDownload(Content.Length, other, Content.Length, Digest));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha512:abcdef")]
    public void ADigestThatCannotBeCheckedIsNotRequired(string? digest)
    {
        Assert.Null(UpdateManager.CheckDownload(Content.Length, Hash, Content.Length, digest));
    }

    [Fact]
    public void AnUnknownSizeIsNotChecked()
    {
        Assert.Null(UpdateManager.CheckDownload(Content.Length, Hash, 0, Digest));
    }
}
