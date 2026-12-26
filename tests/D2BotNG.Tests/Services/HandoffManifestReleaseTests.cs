using D2BotNG.Data;
using D2BotNG.Engine.Handoff;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// The handoff manifest carries session keys, so it must not outlive the handoff in %TEMP%. Only
/// the successor deleted it, after restoring — so a successor that never adopted left it behind.
/// It must also not be deleted from under a successor that is still starting and has yet to read
/// it.
/// </summary>
public sealed class HandoffManifestReleaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"d2botng-test-manifest-{Guid.NewGuid():N}.json");

    private readonly HandoffManager _manager = new(
        NullLogger<HandoffManager>.Instance, null!, null!, [], null!, new DataWriteGate());

    public HandoffManifestReleaseTests() => File.WriteAllText(_path, "{}");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task AnAdoptedManifestIsDeleted()
    {
        // The successor read the whole file before it signalled.
        await _manager.ReleaseManifestAsync(_path, adopted: true, new TaskCompletionSource().Task);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task AManifestWhoseSuccessorExitedIsDeleted()
    {
        await _manager.ReleaseManifestAsync(_path, adopted: false, Task.CompletedTask);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task AManifestIsKeptWhileASilentSuccessorRunsAndDeletedWhenItExits()
    {
        var exited = new TaskCompletionSource();

        var release = _manager.ReleaseManifestAsync(_path, adopted: false, exited.Task);
        Assert.False(release.IsCompleted);
        Assert.True(File.Exists(_path));

        exited.SetResult();
        await release;

        Assert.False(File.Exists(_path));
    }
}
