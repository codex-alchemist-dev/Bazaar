using Bazaar.CodingBench.Cli;
using Bazaar.Server.CodingBench;
using Bazaar.Server.CodingBench.Abstractions;

if (args.Contains("--help") || args.Length == 0)
{
    Console.WriteLine("""
        Bazaar coding benchmark (doc 17). Runs the pinned tasks against an OpenAI-compatible endpoint with the harness's edit tools.

          --endpoint <url>       base URL, e.g. http://localhost:1234/v1   (or BAZAAR_BENCH_ENDPOINT)
          --api-key <key>        optional                                  (or BAZAAR_BENCH_API_KEY)
          --model <name>         model name; repeat for several
          --tasks <file>         default: bench/tasks.json next to this tool
          --fixtures <dir>       default: bench/fixtures next to this tool
          --out <dir>            report folder (default: bench-out)
          --formats <list>       whole-file,line-anchored,search-replace (default: all three)
          --seeds <list>         default: 1
          --task <id>            run only this task id; repeat for several
          --max-runs <n>         run quota per model (default 360)
          --python <cmd>         Python command for verification (default python3)
          --allow-shell          offer the shell tool. It runs on THIS machine: use only inside a container or VM.
          --approved             the owner has approved the first benchmark run (doc 17 settings)
        """);
    return 0;
}

string? Opt(string name, string? fallback = null)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

List<string> Opts(string name)
{
    var list = new List<string>();
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (args[i] == name)
        {
            list.Add(args[i + 1]);
        }
    }

    return list;
}

var endpoint = Opt("--endpoint", Environment.GetEnvironmentVariable("BAZAAR_BENCH_ENDPOINT"));
var models = Opts("--model");
if (endpoint is null || models.Count == 0)
{
    Console.Error.WriteLine("Both --endpoint and at least one --model are required. See --help.");
    return 2;
}

var bench = Path.Combine(AppContext.BaseDirectory, "bench");
var tasksFile = Opt("--tasks", Path.Combine(bench, "tasks.json"))!;
var fixtures = Opt("--fixtures", Path.Combine(bench, "fixtures"))!;
var outDir = Opt("--out", "bench-out")!;
var formats = (Opt("--formats", "whole-file,line-anchored,search-replace")!).Split(',').Select(f => f.Trim() switch
{
    "whole-file" => BenchEditFormat.WholeFile,
    "line-anchored" => BenchEditFormat.LineAnchored,
    "search-replace" => BenchEditFormat.SearchReplace,
    var other => throw new ArgumentException($"Unknown format '{other}'."),
}).ToList();
var seeds = (Opt("--seeds", "1")!).Split(',').Select(x => int.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToList();
var only = Opts("--task");

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
var chat = new OpenAiChatClient(http, endpoint, Opt("--api-key", Environment.GetEnvironmentVariable("BAZAAR_BENCH_API_KEY")));
var session = new LiveBenchSession(chat, new LiveBenchOptions(fixtures, args.Contains("--allow-shell"), Opt("--python", "python3")!));
var runner = new CodingBenchRunner(new FilteredTaskSource(new JsonCodingBenchTaskSource(tasksFile), only), session, session, new FlagApproval(args.Contains("--approved")));

try
{
    var report = await runner.RunAsync(new CodingBenchOptions(models, int.Parse(Opt("--max-runs", "360")!, System.Globalization.CultureInfo.InvariantCulture), formats, seeds), CancellationToken.None);
    var writer = new CodingBenchReportWriter();
    Directory.CreateDirectory(outDir);
    await File.WriteAllTextAsync(Path.Combine(outDir, "report.md"), writer.ToMarkdown(report));
    await File.WriteAllTextAsync(Path.Combine(outDir, "report.json"), writer.ToJson(report));
    Console.WriteLine(writer.ToMarkdown(report));
    Console.WriteLine($"Report written to {Path.GetFullPath(outDir)}");
    return 0;
}
catch (CodingBenchNotApprovedException)
{
    Console.Error.WriteLine("The first benchmark run needs the owner's approval. Pass --approved once they have given it.");
    return 3;
}

internal sealed class FlagApproval(bool approved) : ICodingBenchApproval
{
    public Task<bool> IsApprovedAsync(CodingBenchOptions options, CancellationToken ct) => Task.FromResult(approved);
}

internal sealed class FilteredTaskSource(ICodingBenchTaskSource inner, IReadOnlyList<string> ids) : ICodingBenchTaskSource
{
    public async Task<IReadOnlyList<CodingTask>> LoadAsync(CancellationToken ct)
    {
        var all = await inner.LoadAsync(ct);
        return ids.Count == 0 ? all : all.Where(t => ids.Contains(t.Id)).ToList();
    }
}
