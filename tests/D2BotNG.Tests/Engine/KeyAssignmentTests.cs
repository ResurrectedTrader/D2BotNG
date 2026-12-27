using D2BotNG.Core.Protos;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// A CD key is used by one game at a time. Working out which keys are taken, picking a free one
/// and recording it used to be three separate steps, so profiles starting together could all see
/// the same key as free and launch on it.
/// </summary>
public class KeyAssignmentTests
{
    private const int Keys = 3;
    private const int Profiles = 16;

    [Fact]
    public async Task ProfilesStartingTogetherNeverShareAKey()
    {
        for (var round = 0; round < 10; round++)
        {
            await using var harness = await EngineHarness.CreateAsync();
            // Hold every launch open, so each profile keeps the key it was given.
            harness.Backend.OnLaunch = async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new OperationCanceledException(token);
            };
            await harness.AddKeyListAsync("keys", Enumerable.Range(0, Keys).Select(i => "key" + i).ToArray());
            var names = Enumerable.Range(0, Profiles).Select(i => "profile" + i).ToList();
            foreach (var name in names) await harness.AddProfileAsync(name, "keys");

            await Task.WhenAll(names.Select(name => Task.Run(() => harness.Engine.StartProfileAsync(name))));
            await EngineHarness.WaitUntilAsync(
                () => harness.Backend.Launches.Count + names.Count(n => harness.Instance(n).State == RunState.Error) == Profiles,
                "every profile to launch or fail");

            var launched = names.Select(harness.Instance).Where(i => i.State == RunState.Starting).ToList();
            var keys = launched.Select(i => i.KeyName).ToList();
            Assert.Equal(Keys, launched.Count);
            Assert.Equal(keys.Distinct().Count(), keys.Count);
            Assert.DoesNotContain(null, keys);
        }
    }

    [Fact]
    public async Task ProfilesRotatingTogetherNeverShareAKey()
    {
        for (var round = 0; round < 10; round++)
        {
            await using var harness = await EngineHarness.CreateAsync();
            await harness.AddKeyListAsync("keys", Enumerable.Range(0, Keys).Select(i => "key" + i).ToArray());
            var names = Enumerable.Range(0, Profiles).Select(i => "profile" + i).ToList();
            foreach (var name in names) await harness.AddProfileAsync(name, "keys");

            await Task.WhenAll(names.Select(name => Task.Run(() => harness.Engine.RotateKeyAsync(name))));

            var keys = names.Select(n => harness.Instance(n).KeyName).Where(k => k != null).ToList();
            Assert.Equal(Keys, keys.Count);
            Assert.Equal(keys.Distinct().Count(), keys.Count);
        }
    }
}
