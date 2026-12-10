using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Server.Skimmer.Digest;
using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Scoring;
using Bazaar.Server.Skimmer.Shadow;

namespace Bazaar.Server.Tests.Skimmer.Shadow;

/// <summary>
/// Doc 13, "Measurement": runs the real shadow gate, real prompt builder and real closed-schema parser against a live
/// OpenAI-compatible local model (docs/design/05, provider kind <c>local</c>) over a labelled corpus, and computes
/// <see cref="ShadowMetrics"/> exactly as the promotion gate does. Skipped unless
/// <c>BAZAAR_SKIMMER_LIVE_MODEL=&lt;loopback base url&gt;|&lt;model id&gt;</c> and <c>BAZAAR_SKIMMER_CORPUS=&lt;corpus.json&gt;</c> are set.
/// Optional <c>BAZAAR_SKIMMER_CACHE</c> names a directory that keeps each raw scorer reply by seq, so an interrupted run resumes.
/// Optional <c>BAZAAR_SKIMMER_RESULT</c> names a file that receives the per-decision results and the metrics.
/// Labels in the corpus are synthetic ground truth, not owner-review or outcome labels, so a pass here never replaces the owner's gate.
/// </summary>
public sealed class LiveShadowMeasurementTests
{
    private static readonly Guid _gc = Guid.Parse("0196a1f0-0000-7000-8000-0000000000c1");

    [Fact]
    public async Task Shadow_gate_metrics_on_a_labelled_corpus_with_a_live_model()
    {
        var spec = Environment.GetEnvironmentVariable("BAZAAR_SKIMMER_LIVE_MODEL");
        var corpusPath = Environment.GetEnvironmentVariable("BAZAAR_SKIMMER_CORPUS");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(spec) && !string.IsNullOrWhiteSpace(corpusPath),
            "Set BAZAAR_SKIMMER_LIVE_MODEL=<url>|<model> and BAZAAR_SKIMMER_CORPUS=<file> to run the live Skimmer measurement.");
        var parts = spec!.Split('|', 2);
        var baseUrl = new Uri(parts[0].TrimEnd('/') + "/");
        Assert.True(baseUrl.IsLoopback, "The live model must be on loopback.");
        var ct = TestContext.Current.CancellationToken;

        var corpus = JsonNode.Parse(await File.ReadAllTextAsync(corpusPath!, ct))!;
        var agents = corpus["agents"]!.AsArray()
            .Select((a, i) => new AgentProfile(
                Guid.Parse($"0196a1f0-0000-7000-8000-00000000d{i:D3}"),
                a!["name"]!.GetValue<string>(),
                a["subscriptions"]!.AsArray().Select(s => s!.GetValue<string>()).ToList()))
            .ToList();

        using var http = new HttpClient { BaseAddress = baseUrl, Timeout = TimeSpan.FromMinutes(10) };
        var cacheDir = Environment.GetEnvironmentVariable("BAZAAR_SKIMMER_CACHE");
        var scorer = new LiveScorer(http, parts.Length > 1 ? parts[1] : "default", cacheDir);
        var gate = new ShadowGate(scorer);
        var settings = new ShadowSettings(ScorerTimeout: TimeSpan.FromMinutes(5));

        var labelled = new List<LabelledDecision>();
        var rows = new JsonArray();
        long seq = 0;
        foreach (var m in corpus["messages"]!.AsArray())
        {
            seq++;
            var sender = m!["sender"]!.GetValue<string>();
            var message = new GcMessageRef(_gc, seq, m["text"]!.GetValue<string>(), sender == "owner" ? "owner" : "member_agent");
            var shadowAgents = agents.Select(a => new ShadowAgent(
                new GcMessageFacts(_gc, seq, a.AgentId, new HashSet<string>([a.Name]), [], false, sender == "owner", false, false), a)).ToList();
            var decisions = await gate.DecideAsync(message, shadowAgents, settings, ct);
            var watch = scorer.LastMilliseconds;
            for (var i = 0; i < agents.Count; i++)
            {
                var should = m["labels"]![agents[i].Name]!.GetValue<bool>();
                labelled.Add(new LabelledDecision(decisions[i], should));
                rows.Add(new JsonObject
                {
                    ["id"] = m["id"]!.GetValue<int>(),
                    ["agent"] = agents[i].Name,
                    ["path"] = decisions[i].Path,
                    ["decision"] = decisions[i].Decision,
                    ["score_bp"] = decisions[i].ScoreBasisPoints,
                    ["category"] = decisions[i].Category,
                    ["should_wake"] = should,
                    ["scorer_ms"] = watch,
                });
            }
        }

        var all = ShadowMetrics.Compute(labelled);
        var scoredPath = labelled.Where(l => l.Decision.Path is GatePaths.Scored or GatePaths.Default or GatePaths.ScorerFailed).ToList();
        var scoredOnly = ShadowMetrics.Compute(scoredPath);
        var failed = labelled.Count(l => l.Decision.Path == GatePaths.ScorerFailed);
        var ruleFalseWakes = labelled.Count(l => l.Decision.Path is GatePaths.Critical or GatePaths.Mention or GatePaths.Dm && !l.ShouldWake);

        var result = new JsonObject
        {
            ["model"] = parts.Length > 1 ? parts[1] : "default",
            ["prompt_version"] = ScorePromptBuilder.PromptVersion,
            ["all"] = JsonSerializer.SerializeToNode(all),
            ["scored_path_only"] = JsonSerializer.SerializeToNode(scoredOnly),
            ["scorer_failed"] = failed,
            ["rule_false_wakes"] = ruleFalseWakes,
            ["rows"] = rows,
        };
        var resultPath = Environment.GetEnvironmentVariable("BAZAAR_SKIMMER_RESULT");
        if (!string.IsNullOrWhiteSpace(resultPath))
        {
            await File.WriteAllTextAsync(resultPath, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
        }

        // Shape only: the measurement is the output, and a small model's numbers are not asserted as passing.
        Assert.Equal(corpus["messages"]!.AsArray().Count * agents.Count, labelled.Count);
    }

    /// <summary>The same prompt and parser as the gateway scorer, sent straight to a local OpenAI-compatible server.</summary>
    private sealed class LiveScorer(HttpClient http, string model, string? cacheDir) : IRelevanceScorer
    {
        public long LastMilliseconds { get; private set; }

        public async Task<IReadOnlyList<RelevanceResult>> ScoreAsync(ScoreRequest request, CancellationToken ct)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var cacheFile = cacheDir is null ? null : Path.Combine(cacheDir, $"{request.Message.Seq}.txt");
            string text;
            if (cacheFile is not null && File.Exists(cacheFile))
            {
                text = await File.ReadAllTextAsync(cacheFile, ct);
                return Parse(text, request);
            }

            using var response = await http.PostAsJsonAsync("chat/completions", new
            {
                model,
                temperature = 0,
                max_tokens = 400,
                messages = new[] { new { role = "user", content = ScorePromptBuilder.Build(request) } },
            }, ct);
            response.EnsureSuccessStatusCode();
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
            text = body["choices"]![0]!["message"]!["content"]!.GetValue<string>();
            LastMilliseconds = started.ElapsedMilliseconds;
            if (cacheFile is not null)
            {
                Directory.CreateDirectory(cacheDir!);
                await File.WriteAllTextAsync(cacheFile, text, ct);
            }

            return Parse(text, request);
        }

        private static IReadOnlyList<RelevanceResult> Parse(string text, ScoreRequest request)
        {
            var parsed = ScorerOutputParser.Parse(text, request.Agents.Select(a => a.AgentId).ToList());
            return parsed.Success
                ? parsed.Results
                : throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"scorer output rejected: {parsed.Reason}"));
        }
    }
}
