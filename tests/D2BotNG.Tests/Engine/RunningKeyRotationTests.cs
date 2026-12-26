using D2BotNG.Core.Protos;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// Rotating a running profile's key picks the key its next launch uses; the game already running
/// stays logged in on the old one. Rotation used to free the old key on the spot, so another
/// profile could launch on a key a live game was still using.
/// </summary>
public class RunningKeyRotationTests
{
    [Fact]
    public async Task TheRunningGamesKeyStaysReservedUntilItExits()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddKeyListAsync("keys", "key1", "key2");
        await harness.AddProfileAsync("runner", "keys");
        await harness.AddProfileAsync("other", "keys");

        Assert.True(await harness.Engine.StartProfileAsync("runner"));
        var runner = harness.Instance("runner");
        await EngineHarness.WaitUntilAsync(() => runner.State == RunState.Running, "the runner to start");
        Assert.Equal("key1", runner.KeyName);

        // Rotation itself still works: the next launch will use key2.
        Assert.True(await harness.Engine.RotateKeysAsync(["runner"]));
        Assert.Equal("key2", runner.KeyName);

        // key1 is still in use by the running game, so there is no key for anyone else.
        Assert.False(await harness.Engine.RotateKeysAsync(["other"]));
        Assert.Null(harness.Instance("other").KeyName);

        // Once that game is gone, key1 is free again.
        Assert.True(await harness.Engine.StopProfileAsync("runner", preserveKey: true));
        Assert.True(await harness.Engine.RotateKeysAsync(["other"]));
        Assert.Equal("key1", harness.Instance("other").KeyName);
    }

    [Fact]
    public async Task ARunningProfileKeepsItsKeyWhenNoOtherIsFree()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddKeyListAsync("keys", "key1");
        await harness.AddProfileAsync("runner", "keys");

        Assert.True(await harness.Engine.StartProfileAsync("runner"));
        var runner = harness.Instance("runner");
        await EngineHarness.WaitUntilAsync(() => runner.State == RunState.Running, "the runner to start");

        Assert.True(await harness.Engine.RotateKeysAsync(["runner"]));
        Assert.Equal("key1", runner.KeyName);
    }

    [Fact]
    public async Task TheNextLaunchUsesTheRotatedKey()
    {
        await using var harness = await EngineHarness.CreateAsync();
        await harness.AddKeyListAsync("keys", "key1", "key2");
        await harness.AddProfileAsync("runner", "keys");

        Assert.True(await harness.Engine.StartProfileAsync("runner"));
        var runner = harness.Instance("runner");
        await EngineHarness.WaitUntilAsync(() => runner.State == RunState.Running, "the runner to start");
        Assert.True(await harness.Engine.RotateKeysAsync(["runner"]));

        await harness.Engine.RestartProfileAsync("runner");
        await EngineHarness.WaitUntilAsync(() => harness.Backend.Launches.Count == 2, "the relaunch");

        Assert.Equal(["key1-classic", "key2-classic"], harness.Backend.Launches.Select(l => l.ClassicKey));
        Assert.Equal("key2", runner.KeyName);
    }
}
