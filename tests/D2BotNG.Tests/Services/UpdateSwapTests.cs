using D2BotNG.Services;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// Installing an update renames the running exe aside and moves the download into its place. If
/// the second move failed, the running exe was left renamed to ".old" and the install had no exe
/// at its own path at all.
/// </summary>
public sealed class UpdateSwapTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));

    private string Current => Path.Combine(_dir, "D2BotNG.exe");
    private string Staging => Current + ".new";
    private string Old => Current + UpdateManager.OldExeSuffix;

    public UpdateSwapTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Current, "running");
        File.WriteAllText(Staging, "downloaded");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void TheDownloadReplacesTheRunningExe()
    {
        File.WriteAllText(Old, "left over from an earlier update");

        UpdateManager.SwapInStagedExe(Current, Staging, Old);

        Assert.Equal("downloaded", File.ReadAllText(Current));
        Assert.Equal("running", File.ReadAllText(Old));
        Assert.False(File.Exists(Staging));
    }

    [Fact]
    public void TheRunningExeIsPutBackWhenTheDownloadCannotBeMovedIn()
    {
        // Held open without sharing, the download cannot be moved (an antivirus scanning it, say).
        using (new FileStream(Staging, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => UpdateManager.SwapInStagedExe(Current, Staging, Old));
        }

        Assert.Equal("running", File.ReadAllText(Current));
        Assert.False(File.Exists(Old));
    }
}
