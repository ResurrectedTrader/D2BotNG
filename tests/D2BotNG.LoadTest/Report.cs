using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace D2BotNG.LoadTest;

internal sealed class RunInfo
{
    public required string ManagerDir { get; init; }
    public required int Profiles { get; init; }
    public required int GamesStarted { get; init; }
    public required int GamesConnected { get; init; }
    public required TimeSpan Duration { get; init; }
    public required bool CharacterState { get; init; }
    public required long LoadStartedUnixMs { get; init; }
    public required TimeSpan ManagerCpu { get; init; }
    public required long ManagerPeakWorkingSet { get; init; }
    public required string ManagerLog { get; init; }
}

/// <summary>
/// Summarises a run. The headline is the probe round trip over time: a manager that keeps up
/// holds it flat; one that is falling behind shows it climbing bucket by bucket, and the probes
/// still unanswered at the end say by how much.
/// </summary>
internal sealed partial class Report
{
    public required string Text { get; init; }
    public required string Json { get; init; }

    private const int Buckets = 10;

    public static Report Build(RunInfo run, List<GameStats> games, StreamResult stream)
    {
        var endUnixMs = run.LoadStartedUnixMs + (long)run.Duration.TotalMilliseconds;
        var bucketMs = Math.Max(1, (long)run.Duration.TotalMilliseconds / Buckets);

        var probes = games.SelectMany(g => g.Probes).ToList();
        var buckets = Bucketise(probes, run.LoadStartedUnixMs, bucketMs);
        var statusLag = stream.StatusLag.Where(s => s[0] >= run.LoadStartedUnixMs && s[0] < endUnixMs).ToList();
        var statusSends = games.Sum(g => g.StatusSends);

        var outstanding = games.Where(g => g.ProbeOutstandingSinceUnixMs != 0)
            .Select(g => (double)(endUnixMs - g.ProbeOutstandingSinceUnixMs)).ToList();
        var firstGameInfo = games.Where(g => g.FirstGameInfoMs >= 0).Select(g => (double)g.FirstGameInfoMs).ToList();
        var seconds = Math.Max(1, run.Duration.TotalSeconds);

        var (warnings, errors, topMessages) = ScanLog(run.ManagerLog);

        var summary = new Summary
        {
            ManagerDir = run.ManagerDir,
            Profiles = run.Profiles,
            GamesStarted = run.GamesStarted,
            GamesConnected = run.GamesConnected,
            GamesReported = games.Count,
            DurationSeconds = Math.Round(run.Duration.TotalSeconds, 1),
            CharacterState = run.CharacterState,
            Status = new StatusSummary
            {
                Sent = statusSends,
                Delivered = stream.StatusLag.Count,
                P50Ms = Percentile(statusLag.Select(s => (double)s[1]).ToList(), 50),
                P95Ms = Percentile(statusLag.Select(s => (double)s[1]).ToList(), 95),
                P99Ms = Percentile(statusLag.Select(s => (double)s[1]).ToList(), 99),
                MaxMs = statusLag.Count > 0 ? statusLag.Max(s => s[1]) : 0,
                Buckets = Bucketise(statusLag, run.LoadStartedUnixMs, bucketMs),
                StreamEvents = stream.EventCounts,
                StreamMegabytes = Math.Round(stream.EventBytes / (1024.0 * 1024), 1),
                StreamError = stream.Error
            },
            Probe = new ProbeSummary
            {
                Lost = games.Sum(g => g.ProbesLost),
                Count = probes.Count,
                P50Ms = Percentile(probes.Select(p => (double)p[1]).ToList(), 50),
                P95Ms = Percentile(probes.Select(p => (double)p[1]).ToList(), 95),
                P99Ms = Percentile(probes.Select(p => (double)p[1]).ToList(), 99),
                MaxMs = probes.Count > 0 ? probes.Max(p => p[1]) : 0,
                UnansweredAtEnd = outstanding.Count,
                OldestUnansweredMs = outstanding.Count > 0 ? outstanding.Max() : 0,
                Buckets = buckets
            },
            GameInfo = new GameInfoSummary
            {
                Requests = games.Sum(g => g.GameInfoRequests),
                Replies = games.Sum(g => g.GameInfoReplies),
                ExtraReplies = games.Sum(g => Math.Max(0, g.GameInfoReplies - 1)),
                NeverAnswered = games.Count(g => g.FirstGameInfoMs < 0 && g.ConnectedAtUnixMs != 0),
                FirstReplyP50Ms = Percentile(firstGameInfo, 50),
                FirstReplyP95Ms = Percentile(firstGameInfo, 95),
                FirstReplyMaxMs = firstGameInfo.Count > 0 ? firstGameInfo.Max() : 0
            },
            Sends = new SendSummary
            {
                Messages = games.Sum(g => g.Sends),
                PerSecond = Math.Round(games.Sum(g => g.Sends) / seconds, 1),
                MegabytesPerSecond = Math.Round(games.Sum(g => g.BytesSent) / seconds / (1024 * 1024), 2),
                CharacterStateMessages = games.Sum(g => g.CharStateSends),
                Timeouts = games.Sum(g => g.SendTimeouts),
                MaxBlockMs = games.Count > 0 ? Math.Round(games.Max(g => g.SendMsMax), 1) : 0,
                AvgBlockMs = games.Sum(g => g.Sends) > 0
                    ? Math.Round(games.Sum(g => g.SendMsTotal) / games.Sum(g => g.Sends), 3) : 0
            },
            Manager = new ManagerSummary
            {
                CpuSeconds = Math.Round(run.ManagerCpu.TotalSeconds, 1),
                AvgCores = Math.Round(run.ManagerCpu.TotalSeconds / seconds, 2),
                PeakWorkingSetMb = run.ManagerPeakWorkingSet / (1024 * 1024),
                LogWarnings = warnings,
                LogErrors = errors,
                TopLogMessages = topMessages
            }
        };

        return new Report
        {
            Text = Render(summary),
            Json = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true })
        };
    }

    private static string Render(Summary s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Manager:     {s.ManagerDir}");
        sb.AppendLine($"Load:        {s.GamesConnected}/{s.Profiles} games connected, {s.DurationSeconds:F0}s, " +
                      $"character state {(s.CharacterState ? "on" : "off")}");
        sb.AppendLine();
        sb.AppendLine("Status lag (game sends updateStatus -> event arrives on the UI stream)");
        sb.AppendLine($"  overall  delivered {s.Status.Delivered}/{s.Status.Sent}  p50={s.Status.P50Ms:F0}ms  p95={s.Status.P95Ms:F0}ms  " +
                      $"p99={s.Status.P99Ms:F0}ms  max={s.Status.MaxMs}ms");
        foreach (var b in s.Status.Buckets) AppendBucket(sb, b);
        sb.AppendLine($"  stream: {s.Status.StreamMegabytes} MB, " +
                      string.Join(", ", s.Status.StreamEvents.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")));
        if (s.Status.StreamError != null) sb.AppendLine($"  stream error: {s.Status.StreamError}");
        sb.AppendLine();
        sb.AppendLine("Probe round trip (retrieve -> reply; how far behind the manager's queue is)");
        sb.AppendLine($"  overall  n={s.Probe.Count}  p50={s.Probe.P50Ms:F0}ms  p95={s.Probe.P95Ms:F0}ms  " +
                      $"p99={s.Probe.P99Ms:F0}ms  max={s.Probe.MaxMs}ms");
        sb.AppendLine($"  unanswered at end: {s.Probe.UnansweredAtEnd} (oldest {s.Probe.OldestUnansweredMs / 1000:F1}s), " +
                      $"lost (no reply in 10s): {s.Probe.Lost}");
        foreach (var b in s.Probe.Buckets) AppendBucket(sb, b);

        sb.AppendLine();
        sb.AppendLine("Game info (kolbot re-asks every 500ms until answered)");
        sb.AppendLine($"  first reply  p50={s.GameInfo.FirstReplyP50Ms:F0}ms  p95={s.GameInfo.FirstReplyP95Ms:F0}ms  " +
                      $"max={s.GameInfo.FirstReplyMaxMs:F0}ms  never answered: {s.GameInfo.NeverAnswered}");
        sb.AppendLine($"  requests={s.GameInfo.Requests}  replies={s.GameInfo.Replies}  " +
                      $"extra replies (\"Recieved Game Info\" spam)={s.GameInfo.ExtraReplies}");
        sb.AppendLine();
        sb.AppendLine("Sends (game -> manager)");
        sb.AppendLine($"  {s.Sends.Messages} messages ({s.Sends.PerSecond}/s, {s.Sends.MegabytesPerSecond} MB/s), " +
                      $"{s.Sends.CharacterStateMessages} characterState");
        sb.AppendLine($"  blocked per send avg={s.Sends.AvgBlockMs}ms max={s.Sends.MaxBlockMs}ms  timeouts={s.Sends.Timeouts}");
        sb.AppendLine();
        sb.AppendLine("Manager");
        sb.AppendLine($"  CPU {s.Manager.CpuSeconds}s ({s.Manager.AvgCores} cores avg), peak working set {s.Manager.PeakWorkingSetMb} MB");
        sb.AppendLine($"  log: {s.Manager.LogWarnings} warnings, {s.Manager.LogErrors} errors");
        foreach (var m in s.Manager.TopLogMessages) sb.AppendLine($"    {m}");
        return sb.ToString();
    }

    private static void AppendBucket(StringBuilder sb, ProbeBucket b) =>
        sb.AppendLine($"  {b.FromSeconds,5:F0}-{b.ToSeconds,-5:F0}s  n={b.Count,6}  p50={b.P50Ms,7:F0}ms  " +
                      $"p95={b.P95Ms,7:F0}ms  max={b.MaxMs,7:F0}ms");

    /// <summary>Samples of [sent at (Unix ms), milliseconds], split by send time into equal buckets.</summary>
    private static List<ProbeBucket> Bucketise(List<long[]> samples, long startUnixMs, long bucketMs) =>
        Enumerable.Range(0, Buckets).Select(i =>
        {
            var from = startUnixMs + i * bucketMs;
            var values = samples.Where(p => p[0] >= from && p[0] < from + bucketMs).Select(p => (double)p[1]).ToList();
            return new ProbeBucket
            {
                FromSeconds = i * bucketMs / 1000.0,
                ToSeconds = (i + 1) * bucketMs / 1000.0,
                Count = values.Count,
                P50Ms = Percentile(values, 50),
                P95Ms = Percentile(values, 95),
                MaxMs = values.Count > 0 ? values.Max() : 0
            };
        }).ToList();

    private static double Percentile(List<double> values, int p)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        var rank = (int)Math.Ceiling(p / 100.0 * values.Count) - 1;
        return values[Math.Clamp(rank, 0, values.Count - 1)];
    }

    /// <summary>Counts WRN/ERR lines and lists the most frequent, with numbers folded so repeats group.</summary>
    private static (int Warnings, int Errors, List<string> Top) ScanLog(string log)
    {
        var warnings = 0;
        var errors = 0;
        var counts = new Dictionary<string, int>();
        foreach (var line in log.Split('\n'))
        {
            var level = line.Contains("[WRN]") ? "WRN" : line.Contains("[ERR]") || line.Contains("[FTL]") ? "ERR" : null;
            if (level == null) continue;
            if (level == "WRN") warnings++;
            else errors++;

            var at = line.IndexOf($"[{level}]", StringComparison.Ordinal);
            var message = Numbers().Replace(line[(at + 5)..].Trim(), "#");
            if (message.Length > 140) message = message[..140];
            message = $"[{level}] {message}";
            counts[message] = counts.GetValueOrDefault(message) + 1;
        }

        var top = counts.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Value,6}x {kv.Key}").ToList();
        return (warnings, errors, top);
    }

    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex Numbers();
}

internal sealed class Summary
{
    public string ManagerDir { get; set; } = "";
    public int Profiles { get; set; }
    public int GamesStarted { get; set; }
    public int GamesConnected { get; set; }
    public int GamesReported { get; set; }
    public double DurationSeconds { get; set; }
    public bool CharacterState { get; set; }
    public StatusSummary Status { get; set; } = new();
    public ProbeSummary Probe { get; set; } = new();
    public GameInfoSummary GameInfo { get; set; } = new();
    public SendSummary Sends { get; set; } = new();
    public ManagerSummary Manager { get; set; } = new();
}

internal sealed class StatusSummary
{
    public long Sent { get; set; }
    public long Delivered { get; set; }
    public double P50Ms { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public long MaxMs { get; set; }
    public List<ProbeBucket> Buckets { get; set; } = [];
    public Dictionary<string, long> StreamEvents { get; set; } = [];
    public double StreamMegabytes { get; set; }
    public string? StreamError { get; set; }
}

internal sealed class ProbeSummary
{
    public long Lost { get; set; }
    public int Count { get; set; }
    public double P50Ms { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public long MaxMs { get; set; }
    public int UnansweredAtEnd { get; set; }
    public double OldestUnansweredMs { get; set; }
    public List<ProbeBucket> Buckets { get; set; } = [];
}

internal sealed class ProbeBucket
{
    public double FromSeconds { get; set; }
    public double ToSeconds { get; set; }
    public int Count { get; set; }
    public double P50Ms { get; set; }
    public double P95Ms { get; set; }
    public double MaxMs { get; set; }
}

internal sealed class GameInfoSummary
{
    public int Requests { get; set; }
    public int Replies { get; set; }
    public int ExtraReplies { get; set; }
    public int NeverAnswered { get; set; }
    public double FirstReplyP50Ms { get; set; }
    public double FirstReplyP95Ms { get; set; }
    public double FirstReplyMaxMs { get; set; }
}

internal sealed class SendSummary
{
    public long Messages { get; set; }
    public double PerSecond { get; set; }
    public double MegabytesPerSecond { get; set; }
    public long CharacterStateMessages { get; set; }
    public long Timeouts { get; set; }
    public double MaxBlockMs { get; set; }
    public double AvgBlockMs { get; set; }
}

internal sealed class ManagerSummary
{
    public double CpuSeconds { get; set; }
    public double AvgCores { get; set; }
    public long PeakWorkingSetMb { get; set; }
    public int LogWarnings { get; set; }
    public int LogErrors { get; set; }
    public List<string> TopLogMessages { get; set; } = [];
}
