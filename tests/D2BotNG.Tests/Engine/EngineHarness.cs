using System.Collections.Concurrent;
using System.Diagnostics;
using D2BotNG.Core.Protos;
using D2BotNG.Data;
using D2BotNG.Engine;
using D2BotNG.Engine.Handoff;
using D2BotNG.Services;
using D2BotNG.Windows;
using Microsoft.Extensions.Logging.Abstractions;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// A real <see cref="ProfileEngine"/> over repositories in a temp directory, launching through
/// <see cref="FakeBackend"/> instead of a game. By default a "game" is an idle, windowless child
/// process, so the engine monitors, stops and kills something real without a game, a window or
/// the network.
/// </summary>
internal sealed class EngineHarness : IAsyncDisposable
{
    public const string FrameworkName = "Test";

    private EngineHarness(string root)
    {
        Root = root;
    }

    public string Root { get; }
    public string GamePath => Path.Combine(Root, "Game.exe");
    public ProfileRepository Profiles { get; private set; } = null!;
    public KeyListRepository KeyLists { get; private set; } = null!;
    public FrameworkRepository Frameworks { get; private set; } = null!;
    public ScheduleRepository Schedules { get; private set; } = null!;
    public ProcessManager ProcessManager { get; private set; } = null!;
    public MessageWindow MessageWindow { get; private set; } = null!;
    public FakeBackend Backend { get; } = new();
    public ProfileEngine Engine { get; private set; } = null!;

    public static async Task<EngineHarness> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "d2botng-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var harness = new EngineHarness(root);

        var writeGate = new DataWriteGate();
        var settings = new SettingsRepository(writeGate);
        await settings.GetAsync();

        var paths = new Paths(root);
        harness.Frameworks = new FrameworkRepository(paths, writeGate);
        harness.Profiles = new ProfileRepository(paths, writeGate,
            new IniWriter(NullLogger<IniWriter>.Instance), harness.Frameworks);
        harness.KeyLists = new KeyListRepository(paths, writeGate);
        harness.Schedules = new ScheduleRepository(paths, writeGate);
        var proxies = new ProxyRepository(paths, writeGate);

        harness.ProcessManager = new ProcessManager(
            NullLogger<ProcessManager>.Instance,
            new DaclOverwriter(NullLogger<DaclOverwriter>.Instance),
            new HandoffContext());
        harness.MessageWindow = new MessageWindow(NullLogger<MessageWindow>.Instance, new NoLifetime());

        harness.Engine = new ProfileEngine(
            NullLogger<ProfileEngine>.Instance,
            harness.Profiles,
            harness.KeyLists,
            proxies,
            harness.Frameworks,
            new EventBroadcaster(NullLogger<EventBroadcaster>.Instance),
            new GameLauncher([harness.Backend]),
            harness.ProcessManager,
            harness.MessageWindow,
            settings);

        // Everything a launch checks for on disk before it calls the backend.
        var d2bs = Path.Combine(root, "d2bs");
        Directory.CreateDirectory(d2bs);
        await File.WriteAllTextAsync(harness.GamePath, "");
        await File.WriteAllTextAsync(Path.Combine(d2bs, "D2BS.dll"), "");
        await harness.Frameworks.CreateAsync(new Framework { Name = FrameworkName, D2BsPath = d2bs });

        return harness;
    }

    public async Task AddProfileAsync(string name, string keyList = "")
    {
        await Profiles.CreateAsync(new Profile
        {
            Name = name,
            Framework = FrameworkName,
            D2Path = GamePath,
            KeyList = keyList
        });
        Engine.AddProfile(name);
    }

    public async Task AddKeyListAsync(string name, params string[] keys)
    {
        var list = new KeyList { Name = name };
        foreach (var key in keys)
            list.Keys.Add(new CDKey { Name = key, Classic = key + "-classic", Expansion = key + "-expansion" });
        await KeyLists.CreateAsync(list);
    }

    public ProfileInstance Instance(string name) =>
        Engine.GetInstance(name) ?? throw new InvalidOperationException($"No instance {name}");

    /// <summary>Polls until the condition holds, failing after a few seconds.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Engine.StopAllAsync();
        }
        catch
        {
            // Best effort; the processes are killed below regardless.
        }

        Backend.KillAll();
        ProcessManager.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort.
        }
    }

    private sealed class NoLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}

/// <summary>
/// Stands in for the game launch. <see cref="OnLaunch"/> decides what a launch does; by default
/// it starts <see cref="StartIdleProcess"/>.
/// </summary>
internal sealed class FakeBackend : IGameBackend
{
    private readonly ConcurrentBag<Process> _started = [];

    public GameType GameType => GameType.D2;

    public ConcurrentQueue<GameLaunchConfig> Launches { get; } = new();

    public Func<GameLaunchConfig, CancellationToken, Task<Process>>? OnLaunch { get; set; }

    public Task<Process> LaunchAsync(GameLaunchConfig config, CancellationToken cancellationToken = default)
    {
        Launches.Enqueue(config);
        return OnLaunch?.Invoke(config, cancellationToken) ?? Task.FromResult(StartIdleProcess());
    }

    /// <summary>
    /// A windowless process that idles until killed: it waits on a stdin nobody writes to. The
    /// engine gets its own <see cref="Process"/> for it, since it disposes the ones it is given;
    /// the harness keeps the original, whose handle pins this process so cleanup can never kill
    /// another one that reused its pid.
    /// </summary>
    public Process StartIdleProcess()
    {
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true
        })!;
        _started.Add(process);
        return Process.GetProcessById(process.Id);
    }

    public void KillAll()
    {
        foreach (var process in _started)
        {
            try
            {
                process.Kill();
                process.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Exiting.
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
