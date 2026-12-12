using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static D2BotNG.LoadTest.Native;

namespace D2BotNG.LoadTest;

/// <summary>
/// One fake game: a hidden top-level window of the game's class that talks to the manager the
/// way a kolbot bot does, over WM_COPYDATA, and measures how long the manager takes to answer.
/// </summary>
/// <remarks>
/// What it imitates, and where from:
/// <list type="bullet">
/// <item>Window: class "Diablo II" (how the manager finds the game window), plus a few extra
/// hidden top-level windows, since a real game owns several and the manager's replies used to
/// go to every one of them. Nothing is ever shown.</item>
/// <item>Manager handle: learned from the "Handle" message the manager pushes when it adopts a
/// running game, exactly as D2BS learns it after an update.</item>
/// <item>heartbeat: mode 0xBBBB once a second, from its own thread (kolbot threads/HeartBeat.js).</item>
/// <item>requestGameInfo: every 500ms until answered (every kolbot starter's
/// <c>while (!gameInfo) { requestGameInfo(); delay(500); }</c>).</item>
/// <item>updateStatus / printToConsole / updateRuns: kolbot's periodic status, console lines,
/// and one run per game.</item>
/// <item>characterState (optional, d2bsng): a keyframe on every game entry, then about once a
/// second the player's volatile stats plus a kills delta, and now and then the inventory
/// (d2bsng's CharacterState.cpp OnTick).</item>
/// <item>Probe: a <c>retrieve</c> every couple of seconds. Its reply is queued behind every
/// other message, so its round trip is how far behind the manager is.</item>
/// </list>
/// </remarks>
internal sealed class FakeGame
{
    private const int ModeHeartbeat = 0xBBBB;
    private const int ReplyGameInfo = 2;
    private const int ReplyDataRetrieve = 0xF124;
    private const uint WM_APP_BUSY = 0x8000 + 1;

    /// <summary>How long a send may block before it counts as a timeout (D2BS itself waits forever).</summary>
    private const uint SendTimeoutMs = 30_000;

    private readonly string _profile;
    private readonly string _statsPath;
    private readonly EventWaitHandle _stop;
    private readonly EventWaitHandle _exit;
    private readonly int _loadMs;
    private readonly int _auxWindows;
    private readonly int _statusMs;
    private readonly int _consoleMs;
    private readonly int _probeMs;
    private readonly int _gameMs;
    private readonly int _charStateMs;
    private readonly int _inventoryMs;
    private readonly JsonObject? _fixture;
    private readonly Random _random;

    // The delegate must outlive the window class.
    private static WndProc? _wndProcDelegate;

    private nint _hwnd;
    private uint _windowThreadId;
    private nint _manager;
    private readonly ManualResetEventSlim _connected = new(false);

    private int _gameInfoReplies;
    private long _firstGameInfoAt; // Stopwatch ticks of the first reply
    private long _probeSentAt; // Stopwatch ticks; 0 = none outstanding
    private long _probeSentUnixMs;
    private long _probesLost;
    private long _statusSends;
    private readonly List<long[]> _probes = [];
    private readonly Lock _probesLock = new();

    private long _sends;
    private long _sendTimeouts;
    private long _sendTicksTotal;
    private long _sendTicksMax;
    private long _bytesSent;
    private long _charStateSends;

    public FakeGame(Dictionary<string, string> args)
    {
        _profile = args["profile"];
        _statsPath = args["stats"];
        _stop = EventWaitHandle.OpenExisting(args["stop-event"]);
        _exit = EventWaitHandle.OpenExisting(args["exit-event"]);
        _loadMs = Opt(args, "load-ms", 0);
        _auxWindows = Opt(args, "aux-windows", 3);
        _statusMs = Opt(args, "status-ms", 1000);
        _consoleMs = Opt(args, "console-ms", 5000);
        _probeMs = Opt(args, "probe-ms", 2000);
        _gameMs = Opt(args, "game-sec", 180) * 1000;
        _charStateMs = Opt(args, "charstate-ms", 1000);
        _inventoryMs = Opt(args, "inventory-sec", 20) * 1000;
        if (args.TryGetValue("charstate", out var fixturePath))
            _fixture = JsonNode.Parse(File.ReadAllText(fixturePath))!.AsObject();
        _random = new Random(_profile.GetHashCode());
    }

    private static int Opt(Dictionary<string, string> args, string key, int fallback) =>
        args.TryGetValue(key, out var v) ? int.Parse(v) : fallback;

    public int Run()
    {
        using var windowReady = new ManualResetEventSlim(false);
        var windowThread = new Thread(() => WindowThread(windowReady)) { IsBackground = true, Name = "window" };
        windowThread.Start();
        windowReady.Wait();
        if (_hwnd == 0)
        {
            Console.WriteLine("FAILED window");
            return 1;
        }

        Console.WriteLine($"READY {_hwnd}");

        var connectedAt = 0L;
        if (WaitHandle.WaitAny([_connected.WaitHandle, _stop]) == 0)
        {
            connectedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Console.WriteLine("CONNECTED");

            var heartbeat = new Thread(HeartbeatLoop) { IsBackground = true, Name = "heartbeat" };
            heartbeat.Start();

            var firstGameInfoMs = RequestGameInfo(out var gameInfoRequests);
            ScriptLoop();
            heartbeat.Join();

            WriteStats(connectedAt, firstGameInfoMs, gameInfoRequests);
        }
        else
        {
            WriteStats(connectedAt, -1, 0);
        }

        // Kept alive until the driver has stopped the manager, so the manager never sees the
        // fleet exit and starts restarting it.
        Console.WriteLine("DONE");
        _exit.WaitOne(TimeSpan.FromSeconds(60));
        PostThreadMessageW(_windowThreadId, WM_QUIT, 0, 0);
        return 0;
    }

    private void WindowThread(ManualResetEventSlim ready)
    {
        try
        {
            _windowThreadId = GetCurrentThreadId();
            _wndProcDelegate = WindowProc;
            var instance = GetModuleHandleW(null);

            var gameClass = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                hInstance = instance,
                lpszClassName = "Diablo II"
            };
            RegisterClassExW(ref gameClass);
            var auxClass = gameClass with { lpszClassName = "D2BotNG.LoadTest.Aux" };
            RegisterClassExW(ref auxClass);

            // Created without WS_VISIBLE and never shown: nothing appears on screen.
            _hwnd = CreateWindowExW(0, "Diablo II", _profile, WS_OVERLAPPEDWINDOW, 0, 0, 100, 100, 0, 0, instance, 0);
            for (var i = 0; i < _auxWindows; i++)
                CreateWindowExW(0, "D2BotNG.LoadTest.Aux", "", WS_OVERLAPPEDWINDOW, 0, 0, 10, 10, 0, 0, instance, 0);
        }
        finally
        {
            ready.Set();
        }

        while (GetMessageW(out var msg, 0, 0, 0) > 0)
            DispatchMessageW(ref msg);
    }

    private nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP_BUSY && hWnd == _hwnd)
        {
            // A game loading: its window thread pumps nothing until it is done.
            Thread.Sleep((int)wParam);
            return 0;
        }

        if (msg != WM_COPYDATA || hWnd != _hwnd)
            return DefWindowProcW(hWnd, msg, wParam, lParam);

        var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
        var data = cds.cbData > 0 ? Marshal.PtrToStringAnsi(cds.lpData, cds.cbData).TrimEnd('\0') : "";

        if (data == "Handle")
        {
            _manager = cds.dwData;
            _connected.Set();
        }
        else if (cds.dwData == ReplyGameInfo)
        {
            Interlocked.CompareExchange(ref _firstGameInfoAt, Stopwatch.GetTimestamp(), 0);
            Interlocked.Increment(ref _gameInfoReplies);
        }
        else if (cds.dwData == ReplyDataRetrieve)
        {
            var sentAt = Interlocked.Exchange(ref _probeSentAt, 0);
            if (sentAt != 0)
            {
                var rtt = (long)Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
                lock (_probesLock) _probes.Add([Interlocked.Read(ref _probeSentUnixMs), rtt]);
            }
        }

        return 1;
    }

    private bool Stopping => _stop.WaitOne(0);

    private void HeartbeatLoop()
    {
        var beat = Envelope("heartBeat");
        while (!_stop.WaitOne(1000))
            Send(ModeHeartbeat, beat);
    }

    /// <returns>Milliseconds from the first request to the first reply, or -1 if none came.</returns>
    private long RequestGameInfo(out int requests)
    {
        requests = 0;
        var start = Stopwatch.GetTimestamp();
        var request = Envelope("requestGameInfo");
        while (Volatile.Read(ref _gameInfoReplies) == 0)
        {
            Send(0, request);
            requests++;
            if (_stop.WaitOne(500)) return -1;
        }

        return (long)Stopwatch.GetElapsedTime(start, Interlocked.Read(ref _firstGameInfoAt)).TotalMilliseconds;
    }

    private void ScriptLoop()
    {
        var clock = Stopwatch.StartNew();
        // Staggered, so a fleet does not tick in lockstep.
        long nextStatus = _random.Next(_statusMs);
        long nextConsole = _random.Next(_consoleMs);
        long nextProbe = _random.Next(_probeMs);
        long nextGame = _random.Next(_gameMs);
        long nextCharState = _random.Next(_charStateMs);
        long nextInventory = _random.Next(_inventoryMs);
        var level = 1 + _random.Next(80);
        long gold = _random.Next(100_000);
        long experience = _random.Next(1_000_000);
        var gameId = NewGameId();

        if (_fixture != null) SendKeyframe(gameId);

        while (!_stop.WaitOne(20))
        {
            var now = clock.ElapsedMilliseconds;

            if (now >= nextStatus)
            {
                nextStatus = now + _statusMs;
                // t= is read by the driver's event stream client to time the status end to end.
                _statusSends++;
                Send(0, Envelope("updateStatus",
                    $"lvl: {level} | gold: {gold} | Stony Field | Normal | t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"));
            }

            if (now >= nextConsole)
            {
                nextConsole = now + _consoleMs;
                var line = JsonSerializer.Serialize(new { msg = $"Picked up Hand Axe (ilvl {level}) (Gold value: 85)", color = 0 });
                Send(0, Envelope("printToConsole", line));
            }

            if (now >= nextProbe)
            {
                nextProbe = now + _probeMs;
                // One outstanding at a time. The manager gives up on a reply its target does not
                // pump within 250ms, so a reply can be lost outright (a game loading); after 10s
                // the probe is written off and a new one goes out.
                var outstanding = Interlocked.Read(ref _probeSentAt);
                if (outstanding != 0 && Stopwatch.GetElapsedTime(outstanding) > TimeSpan.FromSeconds(10)
                    && Interlocked.CompareExchange(ref _probeSentAt, 0, outstanding) == outstanding)
                {
                    Interlocked.Increment(ref _probesLost);
                }

                if (Interlocked.Read(ref _probeSentAt) == 0)
                {
                    Interlocked.Exchange(ref _probeSentUnixMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    Interlocked.Exchange(ref _probeSentAt, Stopwatch.GetTimestamp());
                    Send(0, Envelope("retrieve", "D2BotNG.LoadTest.Probe"));
                }
            }

            if (now >= nextGame)
            {
                nextGame = now + _gameMs;
                Send(0, Envelope("updateRuns"));
                if (_loadMs > 0) PostMessageW(_hwnd, WM_APP_BUSY, _loadMs, 0);
                gameId = NewGameId();
                if (_fixture != null) SendKeyframe(gameId);
            }

            if (_fixture != null && now >= nextCharState)
            {
                nextCharState = now + _charStateMs;
                gold += _random.Next(500);
                experience += _random.Next(5000);
                SendVolatile(gameId, gold, experience);
            }

            if (_fixture != null && now >= nextInventory)
            {
                nextInventory = now + _inventoryMs;
                SendInventory(gameId);
            }
        }
    }

    private static string NewGameId() => Guid.NewGuid().ToString("N")[..12];

    private void SendKeyframe(string gameId)
    {
        var snapshot = (JsonObject)_fixture!.DeepClone();
        snapshot["gameId"] = gameId;
        snapshot["keyframe"] = true;
        snapshot["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SendCharacterState(snapshot);
    }

    private void SendVolatile(string gameId, long gold, long experience)
    {
        var stats = _fixture!["player"]?["stats"]?.DeepClone() as JsonArray ?? [];
        foreach (var stat in stats.OfType<JsonObject>())
        {
            switch (stat["id"]?.GetValue<int>())
            {
                case 13: stat["value"] = experience; break;
                case 14: stat["value"] = gold; break;
            }
        }

        var snapshot = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["gameId"] = gameId,
            ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["player"] = new JsonObject { ["stats"] = stats },
            ["kills"] = new JsonObject
            {
                ["byClass"] = new JsonArray(new JsonObject
                {
                    ["id"] = 5 + _random.Next(20),
                    ["spec"] = 0,
                    ["count"] = 1 + _random.Next(4)
                })
            }
        };
        SendCharacterState(snapshot);
    }

    private void SendInventory(string gameId)
    {
        var inventory = _fixture!["player"]?["containers"]?["inventory"]?.DeepClone();
        if (inventory == null) return;

        var snapshot = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["gameId"] = gameId,
            ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["player"] = new JsonObject { ["containers"] = new JsonObject { ["inventory"] = inventory } }
        };
        SendCharacterState(snapshot);
    }

    private void SendCharacterState(JsonObject snapshot)
    {
        Interlocked.Increment(ref _charStateSends);
        Send(0, Envelope("characterState", snapshot.ToJsonString()));
    }

    private string Envelope(string func, params string[] args) =>
        JsonSerializer.Serialize(new { profile = _profile, func, args });

    private void Send(int mode, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json + '\0');
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var cds = new COPYDATASTRUCT { dwData = mode, cbData = bytes.Length, lpData = handle.AddrOfPinnedObject() };
            var start = Stopwatch.GetTimestamp();
            var ok = SendMessageTimeoutW(_manager, WM_COPYDATA, _hwnd, ref cds, SMTO_NORMAL, SendTimeoutMs, out _) != 0;
            var took = Stopwatch.GetTimestamp() - start;

            Interlocked.Increment(ref _sends);
            Interlocked.Add(ref _bytesSent, bytes.Length);
            Interlocked.Add(ref _sendTicksTotal, took);
            long max;
            while (took > (max = Interlocked.Read(ref _sendTicksMax)))
                Interlocked.CompareExchange(ref _sendTicksMax, took, max);
            if (!ok) Interlocked.Increment(ref _sendTimeouts);
        }
        finally
        {
            handle.Free();
        }
    }

    private void WriteStats(long connectedAt, long firstGameInfoMs, int gameInfoRequests)
    {
        List<long[]> probes;
        lock (_probesLock) probes = [.. _probes];

        var stats = new GameStats
        {
            Profile = _profile,
            ConnectedAtUnixMs = connectedAt,
            GameInfoRequests = gameInfoRequests,
            GameInfoReplies = Volatile.Read(ref _gameInfoReplies),
            FirstGameInfoMs = firstGameInfoMs,
            Probes = probes,
            ProbesLost = Interlocked.Read(ref _probesLost),
            StatusSends = _statusSends,
            ProbeOutstandingSinceUnixMs = Interlocked.Read(ref _probeSentAt) != 0 ? Interlocked.Read(ref _probeSentUnixMs) : 0,
            Sends = Interlocked.Read(ref _sends),
            SendTimeouts = Interlocked.Read(ref _sendTimeouts),
            SendMsTotal = Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _sendTicksTotal)).TotalMilliseconds,
            SendMsMax = Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _sendTicksMax)).TotalMilliseconds,
            BytesSent = Interlocked.Read(ref _bytesSent),
            CharStateSends = Interlocked.Read(ref _charStateSends)
        };
        File.WriteAllText(_statsPath, JsonSerializer.Serialize(stats));
    }
}

internal sealed class GameStats
{
    public string Profile { get; set; } = "";
    public long ConnectedAtUnixMs { get; set; }
    public int GameInfoRequests { get; set; }
    public int GameInfoReplies { get; set; }
    public long FirstGameInfoMs { get; set; }
    /// <summary>[sent at (Unix ms), round trip (ms)] per answered probe.</summary>
    public List<long[]> Probes { get; set; } = [];
    /// <summary>Probes given up on after 10s without a reply.</summary>
    public long ProbesLost { get; set; }
    public long StatusSends { get; set; }
    /// <summary>When the probe still unanswered at the end was sent; 0 if none.</summary>
    public long ProbeOutstandingSinceUnixMs { get; set; }
    public long Sends { get; set; }
    public long SendTimeouts { get; set; }
    public double SendMsTotal { get; set; }
    public double SendMsMax { get; set; }
    public long BytesSent { get; set; }
    public long CharStateSends { get; set; }
}
