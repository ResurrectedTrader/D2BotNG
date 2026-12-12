using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using static D2BotNG.LoadTest.Native;

namespace D2BotNG.LoadTest;

/// <summary>
/// Runs one load test: N fake games, handed to a real manager build through the update
/// takeover path, for a fixed duration; then reports how far behind the manager fell.
/// </summary>
/// <remarks>
/// Takeover is what makes this possible without real games. A manager started with
/// <c>--takeover &lt;manifest&gt;</c> adopts the processes and windows the manifest lists, exactly
/// as it does after an in-place update, and pushes its window handle to each — so the fake games
/// need no launch, injection or patching, and the manager runs its real routing, monitoring and
/// message handling against them. This process plays the predecessor: it owns the job handle the
/// successor duplicates and the event it signals.
/// <para>
/// Everything is headless: the manager runs with --headless, no child gets a console, and the
/// fake games' windows are never shown. The manager is a copy in a scratch directory with its
/// own settings, data and port, so it cannot touch an installed manager's files.
/// </para>
/// </remarks>
internal sealed class Driver
{
    private readonly Dictionary<string, string> _args;
    private readonly string _managerDir;
    private readonly int _profiles;
    private readonly TimeSpan _duration;
    private readonly string _outDir;
    private readonly string? _fixture;
    private readonly bool _keep;

    public Driver(Dictionary<string, string> args)
    {
        _args = args;
        _managerDir = Path.GetFullPath(args.GetValueOrDefault("manager") ?? DefaultManagerDir()
            ?? throw new ArgumentException("--manager <dir with D2BotNG.exe> is required"));
        if (!File.Exists(Path.Combine(_managerDir, "D2BotNG.exe")))
            throw new ArgumentException($"No D2BotNG.exe in {_managerDir}");
        _profiles = int.Parse(args.GetValueOrDefault("profiles") ?? "150");
        _duration = TimeSpan.FromSeconds(int.Parse(args.GetValueOrDefault("duration") ?? "120"));
        var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        _outDir = Path.GetFullPath(args.GetValueOrDefault("out") ?? Path.Combine("loadtest-results", runId));
        _keep = args.ContainsKey("keep");

        if (args.TryGetValue("charstate", out var cs))
        {
            _fixture = cs == "true" ? Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshot.json") : Path.GetFullPath(cs);
            if (!File.Exists(_fixture)) throw new ArgumentException($"No character state fixture at {_fixture}");
        }
    }

    /// <summary>The repo's own manager build, when run from the repo.</summary>
    private static string? DefaultManagerDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "D2BotNG", "bin", "Release", "net10.0-windows", "win-x64");
            if (File.Exists(Path.Combine(candidate, "D2BotNG.exe"))) return candidate;
        }

        return null;
    }

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(_outDir);
        var work = Path.Combine(Path.GetTempPath(), "d2botng-loadtest", Guid.NewGuid().ToString("N")[..8]);
        var managerCopy = Path.Combine(work, "manager");
        var basePath = Path.Combine(work, "base");
        var statsDir = Path.Combine(work, "stats");
        Directory.CreateDirectory(statsDir);

        Log($"Manager:  {_managerDir}");
        Log($"Profiles: {_profiles}, duration {_duration.TotalSeconds:F0}s, character state {(_fixture != null ? "on (d2bsng)" : "off")}");
        Log($"Scratch:  {work}");

        CopyManager(_managerDir, managerCopy);
        var port = FreePort();
        WriteManagerData(managerCopy, basePath, port);

        // Everything this run starts dies with it, even if the driver is killed.
        var cleanupJob = CreateKillOnCloseJob();
        // The job the manifest hands over. The successor duplicates it and assigns its own launches
        // to it; it must not be the cleanup job, which the manager would then keep alive.
        var handoffJob = CreateJobObjectW(0, null);

        var runTag = Guid.NewGuid().ToString("N")[..8];
        using var stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, $"D2BotNG.LoadTest.Stop.{runTag}");
        using var exitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, $"D2BotNG.LoadTest.Exit.{runTag}");
        var games = StartGames(cleanupJob, statsDir, runTag);
        Process? manager = null;
        EventStreamProbe? stream = null;
        try
        {
            if (games.Count < _profiles)
                Log($"Only {games.Count}/{_profiles} fake games came up");

            var adoptedName = $"D2BotNG.LoadTest.Adopted.{runTag}";
            using var adopted = new EventWaitHandle(false, EventResetMode.ManualReset, adoptedName);
            var manifestPath = Path.Combine(work, "manifest.json");
            WriteManifest(manifestPath, handoffJob, adoptedName, games);

            manager = StartManager(managerCopy, manifestPath, cleanupJob);
            if (!adopted.WaitOne(TimeSpan.FromSeconds(60)))
                throw new InvalidOperationException("Manager did not take over within 60s; see manager.log");
            stream = new EventStreamProbe(port);

            var connectStart = Stopwatch.StartNew();
            var allConnected = Task.WhenAll(games.Select(g => g.Connected.Task)).Wait(TimeSpan.FromSeconds(120));
            var connected = games.Count(g => g.Connected.Task.IsCompleted);
            Log($"{connected}/{games.Count} games connected after {connectStart.Elapsed.TotalSeconds:F1}s" +
                (allConnected ? "" : " (gave up waiting)"));

            var loadStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            manager.Refresh();
            var cpuAtStart = manager.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            var peakWorkingSet = 0L;
            while (wall.Elapsed < _duration)
            {
                Thread.Sleep(TimeSpan.FromSeconds(Math.Min(5, Math.Max(0.1, (_duration - wall.Elapsed).TotalSeconds))));
                if (manager.HasExited)
                {
                    Log($"Manager exited early with code {manager.ExitCode}");
                    break;
                }

                manager.Refresh();
                peakWorkingSet = Math.Max(peakWorkingSet, manager.WorkingSet64);
                Log($"  t+{wall.Elapsed.TotalSeconds,4:F0}s  manager CPU {manager.TotalProcessorTime.TotalSeconds:F0}s, " +
                    $"working set {manager.WorkingSet64 / (1024 * 1024)} MB");
            }

            var cpu = manager.HasExited ? TimeSpan.Zero : manager.TotalProcessorTime - cpuAtStart;
            var elapsed = wall.Elapsed;

            // Games stop sending and write their stats, but stay alive until the manager is gone:
            // a fleet exiting under a live manager reads to it as 150 crashes.
            stopEvent.Set();
            Task.WhenAll(games.Select(g => g.Done.Task)).Wait(TimeSpan.FromSeconds(60));
            var streamResult = stream.Result();
            await stream.DisposeAsync();
            stream = null;

            var stats = games
                .Select(g => g.StatsPath)
                .Where(File.Exists)
                .Select(p => JsonSerializer.Deserialize<GameStats>(File.ReadAllText(p))!)
                .ToList();

            if (!manager.HasExited) manager.Kill(entireProcessTree: true);
            manager.WaitForExit(10_000);
            exitEvent.Set();

            var managerLog = ReadManagerLog(managerCopy);
            File.WriteAllText(Path.Combine(_outDir, "manager.log"), managerLog);
            var report = Report.Build(new RunInfo
            {
                ManagerDir = _managerDir,
                Profiles = _profiles,
                GamesStarted = games.Count,
                GamesConnected = connected,
                Duration = elapsed,
                CharacterState = _fixture != null,
                LoadStartedUnixMs = loadStartedUnixMs,
                ManagerCpu = cpu,
                ManagerPeakWorkingSet = peakWorkingSet,
                ManagerLog = managerLog
            }, stats, streamResult);

            File.WriteAllText(Path.Combine(_outDir, "report.txt"), report.Text);
            File.WriteAllText(Path.Combine(_outDir, "report.json"), report.Json);
            CopyIfExists(Path.Combine(work, "manager.log"), Path.Combine(_outDir, "manager-console.log"));
            Console.WriteLine();
            Console.WriteLine(report.Text);
            Log($"Results in {_outDir}");
            return 0;
        }
        finally
        {
            if (stream != null) await stream.DisposeAsync();
            stopEvent.Set();
            exitEvent.Set();
            if (manager is { HasExited: false }) manager.Kill(entireProcessTree: true);
            foreach (var game in games)
            {
                if (!game.Process.HasExited) game.Process.Kill();
            }

            CloseJob(handoffJob);
            CloseJob(cleanupJob);
            if (!_keep) TryDelete(work);
        }
    }

    private sealed class FakeGameProcess
    {
        public required Process Process { get; init; }
        public required string Profile { get; init; }
        public required string StatsPath { get; init; }
        public nint Hwnd { get; set; }
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private List<FakeGameProcess> StartGames(nint job, string statsDir, string runTag)
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot resolve own exe");
        var passThrough = new[]
        {
            "aux-windows", "status-ms", "console-ms", "probe-ms", "game-sec", "charstate-ms", "inventory-sec", "load-ms"
        };
        var games = new List<FakeGameProcess>();
        var started = Stopwatch.StartNew();

        // Every redirected stdout is read on a thread-pool thread that blocks (anonymous pipes
        // cannot do overlapped reads), so N games hold N pool threads for the whole run. Left to
        // the pool's own injection rate, starting 150 took a minute and a half.
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, _profiles + 64), io);

        // All started at once and then awaited: each is a .NET process with its own startup cost,
        // and one at a time that was a minute and a half for 150.
        for (var i = 1; i <= _profiles; i++)
        {
            var profile = ProfileName(i);
            var statsPath = Path.Combine(statsDir, profile + ".json");
            var psi = new ProcessStartInfo(self)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            psi.ArgumentList.Add("game");
            foreach (var (k, v) in new[]
                     {
                         ("profile", profile), ("stats", statsPath),
                         ("stop-event", $"D2BotNG.LoadTest.Stop.{runTag}"), ("exit-event", $"D2BotNG.LoadTest.Exit.{runTag}")
                     })
            {
                psi.ArgumentList.Add("--" + k);
                psi.ArgumentList.Add(v);
            }

            foreach (var key in passThrough)
            {
                if (!_args.TryGetValue(key, out var v)) continue;
                psi.ArgumentList.Add("--" + key);
                psi.ArgumentList.Add(v);
            }

            if (_fixture != null)
            {
                psi.ArgumentList.Add("--charstate");
                psi.ArgumentList.Add(_fixture);
            }

            var process = Process.Start(psi)!;
            Lower(process);
            AssignProcessToJobObject(job, process.Handle);
            var game = new FakeGameProcess { Process = process, Profile = profile, StatsPath = statsPath };
            games.Add(game);

            process.OutputDataReceived += (_, e) =>
            {
                switch (e.Data)
                {
                    case null:
                        return;
                    case "CONNECTED":
                        game.Connected.TrySetResult();
                        break;
                    case "DONE":
                        game.Done.TrySetResult();
                        break;
                    default:
                        if (e.Data.StartsWith("READY ", StringComparison.Ordinal))
                        {
                            game.Hwnd = nint.Parse(e.Data[6..]);
                            game.Ready.TrySetResult();
                        }

                        break;
                }
            };
            process.BeginOutputReadLine();
        }

        Log($"Launched {games.Count} fake games in {started.Elapsed.TotalSeconds:F1}s, waiting for their windows");
        if (!Task.WhenAll(games.Select(g => g.Ready.Task)).Wait(TimeSpan.FromSeconds(180)))
        {
            var missing = games.Where(g => !g.Ready.Task.IsCompleted).Select(g => g.Profile).ToList();
            throw new InvalidOperationException($"{missing.Count} fake games did not create their window, e.g. {missing[0]}");
        }

        Log($"Started {games.Count} fake games in {started.Elapsed.TotalSeconds:F1}s");
        return games;
    }
    private static string ProfileName(int i) => $"LoadTest-{i:D3}";

    private static void CopyManager(string from, string to)
    {
        // The installed manager's own state stays behind: settings, data, logs and update leftovers.
        var skipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "data", "logs", "images" };
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            var top = relative.Split(Path.DirectorySeparatorChar)[0];
            if (skipDirs.Contains(top) && relative.Contains(Path.DirectorySeparatorChar)) continue;
            var name = Path.GetFileName(file);
            if (name.StartsWith("d2botng.json", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase)) continue;

            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private void WriteManagerData(string managerDir, string basePath, int port)
    {
        // analyticsDisabled: a local build may carry an analytics key, and a load test is not usage.
        // Every section is written, empty if need be: the manager reads some of them without a null
        // check, and a crash at startup shows a message box even in headless mode.
        var settings = new
        {
            server = new { host = "127.0.0.1", port },
            discord = new { enabled = false },
            display = new { },
            legacyApi = new { },
            window = new { },
            startup = new { },
            basePath,
            schemaVersion = 1,
            analyticsDisabled = true,
            startMinimized = true
        };
        File.WriteAllText(Path.Combine(managerDir, "d2botng.json"), JsonSerializer.Serialize(settings));

        var dataDir = Path.Combine(basePath, "data", "ng");
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(Path.Combine(dataDir, "frameworks.json"),
            JsonSerializer.Serialize(new { frameworks = new[] { new { name = "Default" } } }));

        // A game path that does not exist: should the manager ever decide to relaunch a fake
        // game, the launch fails rather than starting something.
        var noGame = Path.Combine(basePath, "no-game", "Game.exe");
        var profiles = Enumerable.Range(1, _profiles).Select(i => new
        {
            name = ProfileName(i),
            framework = "Default",
            d2Path = noGame,
            gameName = "lt",
            gamePass = "lt"
        });
        File.WriteAllText(Path.Combine(dataDir, "profiles.json"), JsonSerializer.Serialize(new { profiles }));
    }

    private static void WriteManifest(string path, nint job, string adoptedEventName, List<FakeGameProcess> games)
    {
        var manifest = new
        {
            schemaVersion = 1,
            oldPid = Environment.ProcessId,
            jobHandle = (long)job,
            adoptedEventName,
            profiles = games.Select(g => new
            {
                profileName = g.Profile,
                pid = g.Process.Id,
                state = "Running",
                status = "",
                launchFailureCount = 0,
                startedAt = DateTime.UtcNow,
                handle = (long)g.Hwnd
            }),
            payloads = new { }
        };
        File.WriteAllText(path, JsonSerializer.Serialize(manifest));
    }

    /// <summary>
    /// Runs a load test at idle priority, so hundreds of processes don't make the desktop it
    /// runs on lag. Everything is measured against other test processes, all at the same priority.
    /// </summary>
    public static void Lower(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.Idle;
        }
        catch (Exception)
        {
            // It exited already; its own failure is reported elsewhere.
        }
    }

    private static Process StartManager(string managerDir, string manifestPath, nint job)
    {
        var psi = new ProcessStartInfo(Path.Combine(managerDir, "D2BotNG.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = managerDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("--headless");
        psi.ArgumentList.Add("--takeover");
        psi.ArgumentList.Add(manifestPath);

        var process = Process.Start(psi)!;
        Lower(process);
        AssignProcessToJobObject(job, process.Handle);
        WatchForDialogs(process);

        // Drained to a file: an unread pipe would eventually block the manager's console sink.
        var log = new StreamWriter(Path.Combine(Path.GetDirectoryName(managerDir)!, "manager.log"), append: false, Encoding.UTF8)
        {
            AutoFlush = true
        };
        var gate = new Lock();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (gate) log.WriteLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (gate) log.WriteLine(e.Data); };
        process.Exited += (_, _) => { lock (gate) log.Dispose(); };
        process.EnableRaisingEvents = true;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>
    /// Kills the manager the moment it puts up a dialog. A manager that fails at startup shows a
    /// "Fatal Error" message box even when headless, and a load test must not leave one on screen
    /// waiting for a click; the cause is in its log either way.
    /// </summary>
    private static void WatchForDialogs(Process manager)
    {
        var pid = (uint)manager.Id;
        var thread = new Thread(() =>
        {
            var name = new StringBuilder(256);
            while (!manager.HasExited)
            {
                string? dialog = null;
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out var owner);
                    if (owner != pid || !IsWindowVisible(hwnd)) return true;
                    name.Clear();
                    GetClassNameW(hwnd, name, name.Capacity);
                    if (name.ToString() != "#32770") return true;
                    name.Clear();
                    GetWindowTextW(hwnd, name, name.Capacity);
                    dialog = name.ToString();
                    return false;
                }, 0);

                if (dialog != null)
                {
                    Log($"Manager showed a dialog (\"{dialog}\"); killing it. See manager.log for the cause");
                    try
                    {
                        manager.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                        // Already gone.
                    }

                    return;
                }

                Thread.Sleep(100);
            }
        })
        { IsBackground = true, Name = "dialog-watch" };
        thread.Start();
    }

    private static string ReadManagerLog(string managerDir)
    {
        var logs = Path.Combine(managerDir, "logs");
        if (!Directory.Exists(logs)) return "";
        var sb = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(logs, "*.log").Order())
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            sb.Append(reader.ReadToEnd());
        }

        return sb.ToString();
    }

    private static nint CreateKillOnCloseJob()
    {
        var job = CreateJobObjectW(0, null);
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE }
        };
        SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info,
            (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
        return job;
    }

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    private static void CloseJob(nint job)
    {
        if (job != 0) CloseHandle(job);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void CopyIfExists(string from, string to)
    {
        try
        {
            if (File.Exists(from)) File.Copy(from, to, overwrite: true);
        }
        catch (IOException)
        {
            // Still held by a dying manager; the report does not depend on it.
        }
    }

    private static void TryDelete(string dir)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                return;
            }
            catch (Exception) when (attempt < 4)
            {
                Thread.Sleep(1000);
            }
            catch (Exception ex)
            {
                Log($"Could not delete {dir}: {ex.Message}");
            }
        }
    }

    private static void Log(string line) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {line}");
}
