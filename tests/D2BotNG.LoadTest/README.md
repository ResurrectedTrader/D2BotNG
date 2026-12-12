# D2BotNG.LoadTest

Measures whether the manager keeps up with a large fleet of bots. N fake games talk to a real
manager build over WM_COPYDATA, the way kolbot and d2bsng do. The report shows how long the
manager takes to answer them, and whether that time grows.

There are no real games, no injection, and no windows on screen. Everything runs at idle
priority on a desktop of its own (`--visible-desktop` opts out): a few hundred processes with
thousands of hidden windows on the user's desktop slow down typing, whatever their priority. The fake games are hidden
windows of class `Diablo II`, and the manager runs with `--headless`. The manager adopts the
fake games through the update-takeover path (`--takeover <manifest>`), the same way a new
version adopts running games after an update. It then pushes its window handle to each one,
and from that point it runs its normal routing, monitoring and message handling.

## Run

```
dotnet build src/D2BotNG -c Release -p:SkipUIBuild=true
dotnet run --project tests/D2BotNG.LoadTest -c Release -p:SkipUIBuild=true -- run --profiles 150 --duration 120
```

| Option | Default | |
|---|---|---|
| `--manager <dir>` | the repo's `src/D2BotNG/bin/Release/net10.0-windows/win-x64` | Any manager build output folder: build an older commit with `-o` to compare |
| `--profiles <n>` | 150 | Number of fake games |
| `--duration <s>` | 120 | How long to measure after the games connect |
| `--charstate` | off | Also send d2bsng's v2 `characterState`: a keyframe per game (`Fixtures/snapshot.json`), the player's stats plus kills every second, and the inventory now and then. Pass a path to use another fixture |
| `--out <dir>` | `loadtest-results/<timestamp>` | Where `report.txt`, `report.json` and the manager's log go |
| `--keep` | off | Keep the scratch folder (manager copy, data, per-game stats) |
| `--status-ms`, `--console-ms`, `--probe-ms`, `--game-sec`, `--charstate-ms`, `--inventory-sec`, `--aux-windows` | 1000, 5000, 2000, 180, 1000, 20, 3 | Per-game rates; see `FakeGame.cs` |

The manager is copied to a scratch folder under `%TEMP%` and given its own settings, data
folder and free port. It cannot touch an installed manager's files, and analytics are off.
The driver puts every process it starts in a kill-on-close job, so nothing outlives it, even
if it is killed.

## Reading the report

- **Probe round trip.** Each game sends `retrieve` every 2s and times the reply. The reply waits
  behind every other bot message, so this is how far behind the manager is. A manager that keeps
  up holds it flat across the time buckets. A manager falling behind shows it climbing, and the
  probes still unanswered at the end show by how much.
- **Status lag.** Each status a game sends carries its send time; the report times its arrival on
  the manager's UI event stream, which is what the profiles table shows.
- **Game info.** kolbot asks every 500ms until it gets an answer. "Extra replies" counts answers
  to requests that were already answered: each one shows up as a "Recieved Game Info" line in
  the bot's console.
- **Sends.** How long a game blocks in its send. D2BS uses a bare `SendMessageW`, so this time
  is taken from the game itself.
- **Manager.** CPU, memory, and the most frequent warnings and errors in its log.

## Ingest benchmark

`bench-ingest --count <n>` times what storing a character-state message costs in-process, stage by
stage (envelope, schema peek, protobuf parse, `CaptureStore.Apply`), for keyframes, stats-only
updates and inventory resends. No games and no manager are started.

## Character state fixture

`Fixtures/snapshot.json` is one real 1.14d capture with names and the account removed. To
regenerate it from a `captures.db` (the database is copied first and never written):

```
dotnet run --project tests/D2BotNG.LoadTest -c Release -p:SkipUIBuild=true -- export-fixture --db <path>\captures.db
dotnet run --project tests/D2BotNG.LoadTest -c Release -p:SkipUIBuild=true -- export-fixture --db <path>\captures.db --profile <p> --name <n> --out tests/D2BotNG.LoadTest/Fixtures/snapshot.json
```

The first command lists the characters in the database.
