using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Services;
using Xunit;

namespace D2BotNG.Tests.Data;

/// <summary>
/// Profile counters (runs, chickens, deaths, crashes) are written by the engine while the user
/// may be saving the same profile. Both used to read the profile, change their copy and write the
/// whole profile back, so whichever wrote second undid the other: a run counted while the dialog
/// was open was lost, or a counter landing just after a save put the old settings back.
/// </summary>
public sealed class UpdateByKeyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>The profile store without ProfileRepository's d2bs.ini side effects.</summary>
    private sealed class Profiles(Paths paths) : FileRepository<Profile, ProfileCollection>(paths, new DataWriteGate(), "profiles.json")
    {
        protected override string GetKey(Profile p) => p.Name;
        protected override IList<Profile> GetItems(ProfileCollection list) => list.Profiles;

        protected override ProfileCollection CreateList(IEnumerable<Profile> items)
        {
            var list = new ProfileCollection();
            list.Profiles.AddRange(items);
            return list;
        }
    }

    private async Task<Profiles> SeedAsync()
    {
        var profiles = new Profiles(new Paths(_dir));
        await profiles.CreateAsync(new Profile { Name = "P", InfoTag = "old", Runs = 5 });
        return profiles;
    }

    private static Task<Profile?> CountRunAsync(Profiles profiles) =>
        profiles.UpdateByKeyAsync("P", p =>
        {
            p.Runs++;
            return p;
        });

    /// <summary>What ProfileServiceImpl.Update does with the profile the UI sent.</summary>
    private static Task<Profile?> SaveEditAsync(Profiles profiles, Profile edited, Action? whileHoldingStats = null) =>
        profiles.UpdateByKeyAsync("P", current =>
        {
            edited.PreserveStatsFrom(current);
            whileHoldingStats?.Invoke();
            return edited;
        });

    [Fact]
    public async Task ARunCountedWhileTheDialogWasOpenSurvivesTheSave()
    {
        var profiles = await SeedAsync();
        var edited = (await profiles.GetByKeyAsync("P"))!.Clone();
        edited.InfoTag = "new";

        await CountRunAsync(profiles);
        await SaveEditAsync(profiles, edited);

        var stored = (await new Profiles(new Paths(_dir)).GetByKeyAsync("P"))!;
        Assert.Equal(6u, stored.Runs);
        Assert.Equal("new", stored.InfoTag);
    }

    [Fact]
    public async Task ACounterRacingASaveLosesNeitherChange()
    {
        var profiles = await SeedAsync();
        var edited = new Profile { Name = "P", InfoTag = "new" };

        using var statsCopied = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        var save = Task.Run(() => SaveEditAsync(profiles, edited, () =>
        {
            statsCopied.Set();
            proceed.Wait(TimeSpan.FromSeconds(10));
        }));

        // The run is counted after the save has copied the counters but before it has stored the
        // profile: it must wait for the save and then land on the saved profile.
        Assert.True(statsCopied.Wait(TimeSpan.FromSeconds(10)));
        var count = Task.Run(() => CountRunAsync(profiles));
        await Task.Delay(100);
        proceed.Set();
        await Task.WhenAll(save, count);

        var stored = (await new Profiles(new Paths(_dir)).GetByKeyAsync("P"))!;
        Assert.Equal(6u, stored.Runs);
        Assert.Equal("new", stored.InfoTag);
    }

    [Fact]
    public async Task NoChangeWritesNothingAndAMissingKeyIsNull()
    {
        var profiles = await SeedAsync();

        var unchanged = await profiles.UpdateByKeyAsync("P", _ => null);
        Assert.Equal(5u, unchanged!.Runs);

        Assert.Null(await profiles.UpdateByKeyAsync("missing", p => p));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => profiles.UpdateByKeyAsync("P", _ => new Profile { Name = "other" }));
        Assert.Equal(["P"], (await profiles.GetAllAsync()).Select(p => p.Name));
    }
}
