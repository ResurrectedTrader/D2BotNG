using D2BotNG.Core.Protos;
using D2BotNG.Data;
using Xunit;

namespace D2BotNG.Tests.Data;

/// <summary>
/// Profiles, key lists and schedules used to be renamed by deleting the old entry and creating the
/// new one. Renaming onto a name already taken deleted the original and then failed to create, so
/// it was simply gone; a rename that did succeed moved the entry to the end of the list.
/// </summary>
public sealed class RenameTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private ScheduleRepository NewScheduleRepository() => new(new Paths(_dir), new DataWriteGate());

    private static async Task<ScheduleRepository> SeedAsync(ScheduleRepository repository, params string[] names)
    {
        foreach (var name in names) await repository.CreateAsync(new Schedule { Name = name });
        return repository;
    }

    private static async Task<string[]> NamesAsync(ScheduleRepository repository) =>
        (await repository.GetAllAsync()).Select(s => s.Name).ToArray();

    [Fact]
    public async Task ARenameKeepsItsPlaceAndIsSaved()
    {
        var repository = await SeedAsync(NewScheduleRepository(), "a", "b", "c");

        await repository.RenameAsync("a", new Schedule { Name = "z", Periods = { new TimePeriod { StartHour = 5 } } });

        Assert.Equal(["z", "b", "c"], await NamesAsync(repository));
        Assert.Single((await repository.GetByKeyAsync("z"))!.Periods);
        Assert.Equal(["z", "b", "c"], await NamesAsync(NewScheduleRepository()));
    }

    [Fact]
    public async Task RenamingOntoATakenNameChangesNothing()
    {
        var repository = await SeedAsync(NewScheduleRepository(), "a", "b");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repository.RenameAsync("a", new Schedule { Name = "b", Periods = { new TimePeriod { StartHour = 5 } } }));

        Assert.Equal(["a", "b"], await NamesAsync(repository));
        Assert.Empty((await repository.GetByKeyAsync("b"))!.Periods);
        Assert.Equal(["a", "b"], await NamesAsync(NewScheduleRepository()));
    }

    [Fact]
    public async Task RenamingSomethingMissingThrows()
    {
        var repository = await SeedAsync(NewScheduleRepository(), "a");

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => repository.RenameAsync("missing", new Schedule { Name = "z" }));
        Assert.Equal(["a"], await NamesAsync(repository));
    }

    [Fact]
    public async Task AKeyListKeepsItsRotationAndHeldKeysAcrossARename()
    {
        var repository = new KeyListRepository(new Paths(_dir), new DataWriteGate());
        var list = new KeyList { Name = "keys" };
        list.Keys.Add(new CDKey { Name = "k1" });
        list.Keys.Add(new CDKey { Name = "k2", Held = true });
        list.Keys.Add(new CDKey { Name = "k3" });
        await repository.CreateAsync(list);

        Assert.Equal("k1", (await repository.GetNextAvailableKeyAsync("keys", new HashSet<string>()))!.Name);

        var renamed = (await repository.GetByKeyAsync("keys"))!.Clone();
        renamed.Name = "renamed";
        await repository.RenameAsync("keys", renamed);

        // Carries on after k1, skipping the held k2.
        Assert.Equal("k3", (await repository.GetNextAvailableKeyAsync("renamed", new HashSet<string>()))!.Name);
        Assert.True((await repository.GetByKeyAsync("renamed"))!.Keys.Single(k => k.Name == "k2").Held);
    }
}
