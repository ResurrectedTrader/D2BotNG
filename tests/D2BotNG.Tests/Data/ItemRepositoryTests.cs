using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace D2BotNG.Tests.Data;

/// <summary>
/// Mule items are reloaded whenever a mule file changes, and read without a lock (the item
/// browser, search, the legacy API's query). A reader must see the whole old set or the whole
/// new one, never the set half rebuilt.
/// </summary>
public sealed class ItemRepositoryTests : IDisposable
{
    private const int Files = 200;
    private const string ItemLine = """{"title":"Shako","description":"Harlequin Crest$1:2:3:4:5","image":"cap","textColor":4,"itemColor":-1,"header":"","sockets":[]}""";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task AReloadNeverShowsAPartialSet()
    {
        var d2bs = Path.Combine(_directory, "d2bs");
        var mules = Path.Combine(d2bs, "kolbot", "mules", "realm", "account");
        Directory.CreateDirectory(mules);
        for (var i = 0; i < Files; i++)
            await File.WriteAllTextAsync(Path.Combine(mules, $"Char{i}.sel.txt"), ItemLine + "\n");

        var gate = new DataWriteGate();
        var frameworks = new FrameworkRepository(new Paths(Path.Combine(_directory, "base")), gate);
        await frameworks.CreateAsync(new Framework { Name = "f", D2BsPath = d2bs });

        using var repository = new ItemRepository(frameworks, NullLogger<ItemRepository>.Instance, new EventBroadcaster(NullLogger<EventBroadcaster>.Instance));
        await repository.InitializeAsync();
        Assert.Equal(Files, repository.GetEntities().Count(e => e.IsLeaf));

        var reloading = Task.Run(async () =>
        {
            for (var i = 0; i < 10; i++) await repository.RefreshAsync();
        });

        var fewest = Files;
        while (!reloading.IsCompleted)
            fewest = Math.Min(fewest, repository.GetEntities().Count(e => e.IsLeaf));
        await reloading;

        Assert.Equal(Files, fewest);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temp directory left behind is harmless.
        }
    }
}
