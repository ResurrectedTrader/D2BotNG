namespace D2BotNG.Windows;

/// <summary>
/// Everything the manager sends to one game, delivered in order on a thread of its own.
/// </summary>
/// <remarks>
/// WM_COPYDATA can only be sent synchronously — Windows marshals the payload across processes
/// for <c>SendMessage</c>/<c>SendMessageTimeout</c> alone — so a send takes as long as the game
/// takes to pump it, and a game loading a new area pumps nothing for seconds. Sent from the
/// message handler, that wait was charged to every other bot: their statuses queued behind it,
/// replies timed out and were dropped, and kolbot, which re-asks for game info every 500ms
/// until it gets it, added more requests to the queue it was waiting in. Measured with
/// tests/D2BotNG.LoadTest, 150 games each pausing 3s per game put the UI more than 30s behind.
/// <para>
/// Here a busy game delays only its own replies. A thread rather than a task because the wait is
/// a blocking native call: on the thread pool, a few dozen games loading at once would hold every
/// pool thread, and the pool grows by about one thread a second. A thread per game is cheap —
/// it sleeps on a monitor until there is something to send — and it ends on its own once
/// <see cref="Dispose"/> is called, as soon as any send in flight returns.
/// </para>
/// </remarks>
public sealed class GameOutbox : IDisposable
{
    /// <summary>
    /// How long one send may wait for the game. Long, because only this game waits on it now:
    /// the 250ms that was right when every bot shared the wait dropped replies to any game busy
    /// longer than that. A hung window still fails at once (SMTO_ABORTIFHUNG).
    /// </summary>
    public const uint SendTimeoutMs = 5000;

    /// <summary>Backstop against a game that never pumps; the oldest are dropped past this.</summary>
    private const int MaxPending = 1000;

    private readonly Func<nint, MessageType, string, bool> _send;
    private readonly Action<MessageType> _onUndelivered;
    private readonly Queue<(MessageType Type, string Data, bool AllWindows)> _pending = [];
    private readonly Func<IReadOnlyList<nint>>? _allWindows;
    private readonly Thread _thread;
    private bool _closed;

    /// <param name="name">For the thread name: the profile.</param>
    /// <param name="window">The game window every message goes to.</param>
    /// <param name="send">Sends one message to a window; false when it was not accepted.</param>
    /// <param name="onUndelivered">Called on the outbox thread for a message the game did not
    /// accept or that was dropped; not called once the outbox is closed.</param>
    /// <param name="allWindows">Every top-level window of the game, for
    /// <see cref="EnqueueToAllWindows" />; read on the outbox thread at send time.</param>
    public GameOutbox(string name, nint window, Func<nint, MessageType, string, bool> send,
        Action<MessageType> onUndelivered, Func<IReadOnlyList<nint>>? allWindows = null)
    {
        Window = window;
        _allWindows = allWindows;
        _send = send;
        _onUndelivered = onUndelivered;
        _thread = new Thread(Run) { IsBackground = true, Name = $"Outbox {name}" };
        _thread.Start();
    }

    public nint Window { get; }

    /// <summary>Queues a message.</summary>
    /// <returns>False once the outbox is closed.</returns>
    public bool Enqueue(MessageType type, string data) => Enqueue(type, data, false);

    /// <summary>
    /// Queues a message for every top-level window of the game rather than the registered one,
    /// for what must reach D2BS whichever window it hooked: this manager's handle (see
    /// Extensions.SendMessage).
    /// </summary>
    /// <returns>False once the outbox is closed.</returns>
    public bool EnqueueToAllWindows(MessageType type, string data) => Enqueue(type, data, true);

    private bool Enqueue(MessageType type, string data, bool allWindows)
    {
        var dropped = false;
        lock (_pending)
        {
            if (_closed) return false;

            _pending.Enqueue((type, data, allWindows));
            if (_pending.Count > MaxPending)
            {
                _pending.Dequeue();
                dropped = true;
            }

            Monitor.Pulse(_pending);
        }

        if (dropped) _onUndelivered(type);
        return true;
    }

    private void Run()
    {
        while (true)
        {
            (MessageType Type, string Data, bool AllWindows) next;
            lock (_pending)
            {
                while (_pending.Count == 0 && !_closed) Monitor.Wait(_pending);
                if (_closed) return;
                next = _pending.Dequeue();
            }

            bool delivered;
            try
            {
                if (next.AllWindows && _allWindows != null)
                {
                    delivered = false;
                    foreach (var hwnd in _allWindows())
                        delivered |= _send(hwnd, next.Type, next.Data);
                }
                else
                {
                    delivered = _send(Window, next.Type, next.Data);
                }
            }
            catch (Exception)
            {
                delivered = false;
            }

            if (delivered) continue;
            lock (_pending)
            {
                if (_closed) return;
            }

            _onUndelivered(next.Type);
        }
    }

    /// <summary>Waits for the thread to end. For tests; nothing else needs to wait.</summary>
    public bool Join(TimeSpan timeout) => _thread.Join(timeout);

    /// <summary>
    /// Drops whatever is still waiting and lets the thread end. Does not block: a send in flight
    /// finishes (within <see cref="SendTimeoutMs"/>) and the thread exits after it.
    /// </summary>
    public void Dispose()
    {
        lock (_pending)
        {
            _closed = true;
            _pending.Clear();
            Monitor.PulseAll(_pending);
        }
    }
}
