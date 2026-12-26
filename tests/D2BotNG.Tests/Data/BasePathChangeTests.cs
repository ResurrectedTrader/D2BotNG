using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Data;

/// <summary>
/// Changing the data folder switches Paths the moment the settings are saved, and the
/// repositories reload only afterwards. A save in between wrote the OLD folder's data over the
/// new folder's file, which the reload then read back; and characters.json was never reloaded at
/// all, so the old folder's characters were written into the new folder on the next persist.
/// </summary>
public sealed class BasePathChangeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));
    private string FolderA => Path.Combine(_root, "a");
    private string FolderB => Path.Combine(_root, "b");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static async Task<string[]> NamesInAsync(string folder) =>
        (await new ScheduleRepository(new Paths(folder), new DataWriteGate()).GetAllAsync())
        .Select(s => s.Name).ToArray();

    [Fact]
    public async Task ASaveBeforeTheReloadGoesToTheFolderTheDataCameFrom()
    {
        await new ScheduleRepository(new Paths(FolderB), new DataWriteGate()).CreateAsync(new Schedule { Name = "b" });

        var paths = new Paths(FolderA);
        var repository = new ScheduleRepository(paths, new DataWriteGate());
        await repository.CreateAsync(new Schedule { Name = "a" });

        paths.BasePath = FolderB;
        await repository.CreateAsync(new Schedule { Name = "a2" });

        Assert.Equal(["b"], await NamesInAsync(FolderB));
        Assert.Equal(["a", "a2"], await NamesInAsync(FolderA));

        await repository.ReloadAsync();
        Assert.Equal(["b"], (await repository.GetAllAsync()).Select(s => s.Name));

        await repository.CreateAsync(new Schedule { Name = "b2" });
        Assert.Equal(["b", "b2"], await NamesInAsync(FolderB));
        Assert.Equal(["a", "a2"], await NamesInAsync(FolderA));
    }

    [Fact]
    public async Task CharactersFollowTheDataFolder()
    {
        await new CharacterRepository(new Paths(FolderA), new DataWriteGate()).CreateAsync(new Character { Profile = "P1" });
        await new CharacterRepository(new Paths(FolderB), new DataWriteGate()).CreateAsync(new Character { Profile = "P2" });

        var paths = new Paths(FolderA);
        var service = new CharacterStateService(
            NullLogger<CharacterStateService>.Instance,
            new EventBroadcaster(NullLogger<EventBroadcaster>.Instance),
            new CharacterRepository(paths, new DataWriteGate()));
        await service.StartAsync(CancellationToken.None);
        Assert.Equal(["P1"], service.GetSnapshot().Characters.Select(c => c.Profile));

        service.ResetKills("P1"); // something pending for the old folder

        paths.BasePath = FolderB;
        await service.ReloadAsync();
        Assert.Equal(["P2"], service.GetSnapshot().Characters.Select(c => c.Profile));

        service.ResetKills("P2");
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(["P2"], await ProfilesInAsync(FolderB));
        Assert.Equal(["P1"], await ProfilesInAsync(FolderA));
    }

    private static async Task<string[]> ProfilesInAsync(string folder) =>
        (await new CharacterRepository(new Paths(folder), new DataWriteGate()).GetAllAsync())
        .Select(c => c.Profile).ToArray();
}
