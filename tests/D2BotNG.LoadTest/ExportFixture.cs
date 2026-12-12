using D2BotNG.Capture;
using D2BotNG.Core.Protos.Captures;
using D2BotNG.Data;
using D2BotNG.Utilities;
using Microsoft.Extensions.Logging.Abstractions;
using TooltipEngine = D2ItemToolkit.TooltipEngine;

namespace D2BotNG.LoadTest;

/// <summary>
/// Turns one character in a captures.db into the keyframe a d2bsng bot would send for it, for
/// the fake games to replay. Run once to (re)generate Fixtures/snapshot.json; the load test
/// itself never reads a database.
/// </summary>
/// <remarks>
/// The database is copied first and the copy opened, so the source — possibly a live manager's
/// — is never migrated or written. Everything that names a person is blanked: account, the
/// character's name, and the player names personalised items and ears carry.
/// </remarks>
internal static class ExportFixture
{
    public static int Run(Dictionary<string, string> args)
    {
        var db = Path.GetFullPath(args.GetValueOrDefault("db") ?? throw new ArgumentException("--db <captures.db> is required"));
        var output = Path.GetFullPath(args.GetValueOrDefault("out") ?? Path.Combine("Fixtures", "snapshot.json"));

        var temp = Path.Combine(Path.GetTempPath(), "d2botng-loadtest-export", Guid.NewGuid().ToString("N")[..8]);
        var dataDir = Path.Combine(temp, "data", "ng");
        Directory.CreateDirectory(dataDir);
        try
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (!File.Exists(db + suffix)) continue;
                using var from = new FileStream(db + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = File.Create(Path.Combine(dataDir, "captures.db" + suffix));
                from.CopyTo(to);
            }

            using var store = new CaptureStore(NullLogger<CaptureStore>.Instance, new Paths(temp), TooltipEngine.Embedded);
            store.Open();

            var summaries = store.ListCharacters();
            if (!args.TryGetValue("profile", out var profile) || !args.TryGetValue("name", out var name))
            {
                Console.WriteLine("Pass --profile and --name. Captured characters:");
                foreach (var s in summaries)
                    Console.WriteLine($"  --profile \"{s.Key.Profile}\" --name \"{s.Key.Name}\"  (level {s.Level}, {s.Backend})");
                return 1;
            }

            var character = store.GetCharacter(new CharacterKey { Profile = profile, Name = name })
                            ?? throw new ArgumentException($"No capture for {profile} / {name}");

            var snapshot = new Snapshot
            {
                SchemaVersion = 2,
                GameId = "fixture",
                Keyframe = true,
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Identity = character.Identity?.Clone(),
                Progression = character.Progression.FirstOrDefault(p => p.Difficulty == character.Identity?.Difficulty)
                              ?? character.Progression.FirstOrDefault(),
                Player = character.Player?.Clone(),
                Merc = character.Merc?.Clone(),
                Backend = character.Backend
            };

            if (snapshot.Identity != null) snapshot.Identity.Account = "";
            if (snapshot.Player != null)
            {
                snapshot.Player.Name = "LoadTest";
                Scrub(snapshot.Player);
            }

            if (snapshot.Merc != null) Scrub(snapshot.Merc);

            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, ProtobufJsonConfig.Formatter.Format(snapshot));
            var items = CountItems(snapshot.Player) + CountItems(snapshot.Merc);
            Console.WriteLine($"Wrote {output}: {items} items, {new FileInfo(output).Length:N0} bytes");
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
                // SQLite may still hold the copy for a moment; it is in %TEMP%.
            }
        }
    }

    private static void Scrub(Unit unit)
    {
        unit.PlayerName = "";
        foreach (var item in AllItems(unit)) Scrub(item);
        foreach (var socketed in unit.Sockets) Scrub(socketed);
    }

    private static IEnumerable<Unit> AllItems(Unit wearer)
    {
        var c = wearer.Containers;
        if (c == null) yield break;
        foreach (var container in new[] { c.Equipped, c.Inventory, c.Cube, c.Belt })
        {
            if (container == null) continue;
            foreach (var item in container.Items) yield return item;
        }

        if (c.Stash == null) yield break;
        foreach (var page in c.Stash.Pages)
            foreach (var item in page.Items)
                yield return item;
    }

    private static int CountItems(Unit? wearer) => wearer == null ? 0 : AllItems(wearer).Sum(i => 1 + i.Sockets.Count);
}
