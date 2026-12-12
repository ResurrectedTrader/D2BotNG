using System.Globalization;
using D2BotNG.Core.Protos;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Grpc.Net.Client.Web;

namespace D2BotNG.LoadTest;

/// <summary>
/// Subscribes to the manager's event stream the way the UI does (gRPC-Web) and times each status
/// update from the moment the fake game sent it to the moment it arrived here. That is the user's
/// symptom itself, a UI showing "Logging In" for a bot that is in game, measured end to end.
/// </summary>
/// <remarks>
/// The fake games put their send time in the status text (<c>t=&lt;unix ms&gt;</c>). The events are
/// decoded with this repo's own protos, and their field numbers carry no compatibility promise,
/// so a manager built from a commit with a different <c>Event</c> will not decode here; the
/// probe and game info results do not depend on it.
/// </remarks>
internal sealed class EventStreamProbe : IAsyncDisposable
{
    private static readonly Method<Empty, Event> StreamEvents = new(
        MethodType.ServerStreaming, "d2bot.EventService", "StreamEvents",
        Marshallers.Create(m => m.ToByteArray(), Empty.Parser.ParseFrom),
        Marshallers.Create(e => e.ToByteArray(), Event.Parser.ParseFrom));

    private readonly GrpcChannel _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _reader;
    private readonly Lock _lock = new();
    private readonly List<long[]> _statusLag = [];
    private readonly Dictionary<string, long> _eventCounts = [];
    private long _eventBytes;
    private string? _error;
    private bool _connected;
    private readonly HashSet<(string, long)> _seen = [];

    public EventStreamProbe(int port)
    {
        _channel = GrpcChannel.ForAddress($"http://127.0.0.1:{port}", new GrpcChannelOptions
        {
            // HTTP/1.1, as a browser would use against this cleartext endpoint: HTTP/2 here would
            // need prior knowledge, which Kestrel does not accept alongside HTTP/1.1.
            HttpHandler = new GrpcWebHandler(GrpcWebMode.GrpcWeb, new HttpClientHandler()) { HttpVersion = new Version(1, 1) },
            MaxReceiveMessageSize = null
        });
        _reader = Task.Run(ReadAsync);
    }

    /// <summary>
    /// Reads until stopped, reconnecting on failure: the manager signals takeover before its web
    /// server is listening, so the first attempts are expected to be refused.
    /// </summary>
    private async Task ReadAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var call = _channel.CreateCallInvoker()
                    .AsyncServerStreamingCall(StreamEvents, null, new CallOptions(cancellationToken: _cts.Token), new Empty());
                await foreach (var evt in call.ResponseStream.ReadAllAsync(_cts.Token))
                {
                    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var kind = evt.EventCase.ToString();
                    lock (_lock)
                    {
                        _connected = true;
                        _error = null;
                        _eventCounts[kind] = _eventCounts.GetValueOrDefault(kind) + 1;
                        _eventBytes += evt.CalculateSize();
                        // Counted once per status sent: the manager re-broadcasts a profile's current
                        // status on unrelated changes, and only its first arrival is the lag.
                        if (evt.EventCase == Event.EventOneofCase.ProfileState && SentAt(evt.ProfileState.Status) is { } sent
                            && _seen.Add((evt.ProfileState.ProfileName, sent)))
                            _statusLag.Add([sent, now - sent]);
                    }
                }
            }
            catch (Exception) when (_cts.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    _error = (_connected ? "dropped: " : "could not connect: ") + ex.Message;
                }
            }

            try
            {
                await Task.Delay(500, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
    private static long? SentAt(string status)
    {
        var at = status.LastIndexOf("t=", StringComparison.Ordinal);
        return at >= 0 && long.TryParse(status.AsSpan(at + 2), NumberStyles.None, CultureInfo.InvariantCulture, out var t)
            ? t
            : null;
    }

    public StreamResult Result()
    {
        lock (_lock)
        {
            return new StreamResult
            {
                StatusLag = [.. _statusLag],
                EventCounts = new Dictionary<string, long>(_eventCounts),
                EventBytes = _eventBytes,
                Error = _error
            };
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try
        {
            await _reader.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            // Abandoned with the channel below.
        }

        _channel.Dispose();
        _cts.Dispose();
    }
}

internal sealed class StreamResult
{
    /// <summary>[sent at (Unix ms), lag (ms)] per status update that reached the stream.</summary>
    public List<long[]> StatusLag { get; init; } = [];
    public Dictionary<string, long> EventCounts { get; init; } = [];
    public long EventBytes { get; init; }
    public string? Error { get; init; }
}
