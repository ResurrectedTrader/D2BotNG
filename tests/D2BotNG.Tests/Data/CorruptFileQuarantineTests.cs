using D2BotNG.Data;
using Xunit;

namespace D2BotNG.Tests.Data;

/// <summary>
/// A data file that does not parse is moved aside to ".corrupt" so the app starts empty instead
/// of failing every read. Malformed JSON surfaces as InvalidJsonException, which is an
/// IOException and NOT an InvalidProtocolBufferException — catching only the latter let a
/// truncated or zero-filled file through. A file that is merely locked must not be quarantined.
/// </summary>
public sealed class CorruptFileQuarantineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));

    public CorruptFileQuarantineTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    public static TheoryData<string> MalformedJson() => new()
    {
        "{\"schedules\": [",   // truncated
        "\0\0\0\0\0\0\0\0",    // zero-filled (crash before the data reached the disk)
        "not json at all",
    };

    private string SchedulesPath => Path.Combine(_dir, "data", "ng", "schedules.json");

    private ScheduleRepository NewScheduleRepository() => new(new Paths(_dir), new DataWriteGate());

    [Theory]
    [MemberData(nameof(MalformedJson))]
    public async Task RepositoryQuarantinesMalformedJson(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SchedulesPath)!);
        await File.WriteAllTextAsync(SchedulesPath, content);

        var schedules = await NewScheduleRepository().GetAllAsync();

        Assert.Empty(schedules);
        Assert.False(File.Exists(SchedulesPath));
        Assert.Equal(content, await File.ReadAllTextAsync(SchedulesPath + ".corrupt"));
    }

    [Fact]
    public async Task RepositoryQuarantinesSchemaMismatch()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SchedulesPath)!);
        await File.WriteAllTextAsync(SchedulesPath, "{\"schedules\": 5}");

        Assert.Empty(await NewScheduleRepository().GetAllAsync());
        Assert.True(File.Exists(SchedulesPath + ".corrupt"));
    }

    [Fact]
    public async Task RepositoryDoesNotQuarantineLockedFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SchedulesPath)!);
        await File.WriteAllTextAsync(SchedulesPath, "{\"schedules\": [{\"name\": \"a\"}]}");

        var repository = NewScheduleRepository();
        await using (new FileStream(SchedulesPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(repository.GetAllAsync);
        }

        Assert.False(File.Exists(SchedulesPath + ".corrupt"));
        // Once the lock is gone the data is still there.
        Assert.Equal("a", Assert.Single(await repository.GetAllAsync()).Name);
    }

    [Theory]
    [MemberData(nameof(MalformedJson))]
    public async Task SettingsQuarantinesMalformedJson(string content)
    {
        var path = Path.Combine(_dir, "d2botng.json");
        await File.WriteAllTextAsync(path, content);

        var settings = await new SettingsRepository(new DataWriteGate(), path).GetAsync();

        Assert.Equal(5000u, settings.Server.Port);
        Assert.False(File.Exists(path));
        Assert.Equal(content, await File.ReadAllTextAsync(path + ".corrupt"));
    }

    [Fact]
    public async Task SettingsDoesNotQuarantineLockedFile()
    {
        var path = Path.Combine(_dir, "d2botng.json");
        await File.WriteAllTextAsync(path, "{\"server\": {\"port\": 6000}}");

        var repository = new SettingsRepository(new DataWriteGate(), path);
        await using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(repository.GetAsync);
        }

        Assert.False(File.Exists(path + ".corrupt"));
        Assert.Equal(6000u, (await repository.GetAsync()).Server.Port);
    }
}
