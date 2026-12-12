using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using D2BotNG.Capture;
using D2BotNG.Core.Protos.Captures;
using D2BotNG.Data;
using D2BotNG.Utilities;
using D2BotNG.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using TooltipEngine = D2ItemToolkit.TooltipEngine;

namespace D2BotNG.LoadTest;

/// <summary>
/// Times each stage a d2bsng character-state message goes through in the manager, in process and
/// one at a time as the handler does it: the envelope, the schema peek, the protobuf parse and
/// the store. Answers where the time goes when a whole fleet sends its keyframes at once.
/// </summary>
internal static class BenchIngest
{
    public static int Run(Dictionary<string, string> args)
    {
        var count = int.Parse(args.GetValueOrDefault("count") ?? "150");
        var fixture = args.GetValueOrDefault("charstate") is { } path && path != "true"
            ? path
            : Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshot.json");
        var template = JsonNode.Parse(File.ReadAllText(fixture))!.AsObject();

        // What the wire carries: one envelope per character, each a different character, the
        // keyframe escaped inside it as a string argument.
        var envelopes = Enumerable.Range(0, count).Select(i =>
        {
            var snapshot = (JsonObject)template.DeepClone();
            snapshot["gameId"] = $"bench{i}";
            snapshot["player"]!["name"] = $"Bench{i:D3}";
            return JsonSerializer.Serialize(new
            {
                profile = $"Bench-{i:D3}",
                func = "characterState",
                args = new[] { snapshot.ToJsonString() }
            });
        }).ToList();

        var volatileEnvelopes = Enumerable.Range(0, count).Select(i => JsonSerializer.Serialize(new
        {
            profile = $"Bench-{i:D3}",
            func = "characterState",
            args = new[]
            {
                new JsonObject
                {
                    ["schemaVersion"] = 2, ["gameId"] = $"bench{i}", ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["player"] = new JsonObject { ["stats"] = template["player"]!["stats"]!.DeepClone() }
                }.ToJsonString()
            }
        })).ToList();

        var inventoryEnvelopes = Enumerable.Range(0, count).Select(i => JsonSerializer.Serialize(new
        {
            profile = $"Bench-{i:D3}",
            func = "characterState",
            args = new[]
            {
                new JsonObject
                {
                    ["schemaVersion"] = 2, ["gameId"] = $"bench{i}", ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["player"] = new JsonObject
                    {
                        ["containers"] = new JsonObject { ["inventory"] = template["player"]!["containers"]!["inventory"]!.DeepClone() }
                    }
                }.ToJsonString()
            }
        })).ToList();

        var temp = Path.Combine(Path.GetTempPath(), "d2botng-loadtest-bench", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(temp, "data", "ng"));
        try
        {
            using var store = new CaptureStore(NullLogger<CaptureStore>.Instance, new Paths(temp), TooltipEngine.Embedded);
            store.Open();

            Console.WriteLine($"{count} keyframes of {envelopes[0].Length / 1024} KB, then {count} stats-only updates");
            Measure("keyframe", envelopes, store);
            Measure("stats-only", volatileEnvelopes, store);
            Measure("inventory", inventoryEnvelopes, store);
            return 0;
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (IOException)
            {
                // SQLite may still hold the file for a moment; it is in %TEMP%.
            }
        }
    }

    private static void Measure(string label, List<string> envelopes, CaptureStore store)
    {
        long envelope = 0, peek = 0, parse = 0, apply = 0;
        var total = Stopwatch.StartNew();
        foreach (var json in envelopes)
        {
            var t0 = Stopwatch.GetTimestamp();
            var message = JsonSerializer.Deserialize<ProfileMessage>(json)!;
            var t1 = Stopwatch.GetTimestamp();
            var snapshotJson = message.Arguments[0];
            _ = CaptureEngine.PeekSchemaVersion(snapshotJson);
            var t2 = Stopwatch.GetTimestamp();
            var snapshot = ProtobufJsonConfig.Parser.Parse<Snapshot>(snapshotJson);
            var t3 = Stopwatch.GetTimestamp();
            store.Apply(message.Profile!, snapshot);
            var t4 = Stopwatch.GetTimestamp();

            envelope += t1 - t0;
            peek += t2 - t1;
            parse += t3 - t2;
            apply += t4 - t3;
        }

        var n = envelopes.Count;
        string Ms(long ticks) => $"{Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds / n,7:F2}ms";
        Console.WriteLine($"{label,-11} per message: envelope {Ms(envelope)}  peek {Ms(peek)}  protobuf parse {Ms(parse)}  " +
                          $"store {Ms(apply)}  | all {n}: {total.Elapsed.TotalMilliseconds:F0}ms");
    }
}
