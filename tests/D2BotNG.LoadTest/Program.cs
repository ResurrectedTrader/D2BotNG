namespace D2BotNG.LoadTest;

/// <summary>
/// Load test for the manager's bot-message path. See README.md.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] argv)
    {
        Driver.Lower(System.Diagnostics.Process.GetCurrentProcess());
        if (argv.Length == 0 || argv[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "README.md")));
            return argv.Length == 0 ? 1 : 0;
        }

        var args = ParseArgs(argv.Skip(1));
        try
        {
            return argv[0] switch
            {
                "run" when !args.ContainsKey(HiddenDesktop.ChildFlag) && !args.ContainsKey("visible-desktop")
                    => HiddenDesktop.RunSelf(),
                "run" => await new Driver(args).RunAsync(),
                "game" => new FakeGame(args).Run(),
                "export-fixture" => ExportFixture.Run(args),
                "bench-ingest" => BenchIngest.Run(args),
                _ => throw new ArgumentException($"Unknown command '{argv[0]}' (run, export-fixture, bench-ingest)")
            };
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    /// <summary><c>--key value</c> pairs; a <c>--flag</c> with no value reads as "true".</summary>
    private static Dictionary<string, string> ParseArgs(IEnumerable<string> argv)
    {
        var list = argv.ToList();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            if (!list[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Unexpected argument '{list[i]}'");
            var key = list[i][2..];
            if (i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal))
                result[key] = list[++i];
            else
                result[key] = "true";
        }

        return result;
    }
}
