using System.Collections.Concurrent;
using System.Text.Json;

namespace Bazaar.Release.Sbom.Osv;

/// <summary>
/// The live advisory source (doc 49 section 3.2, PROPOSED): OSV.dev, no key. Packages go out in batches (<c>/v1/querybatch</c>, ecosystem
/// <c>NuGet</c>), then each distinct advisory id is read once (<c>/v1/vulns/{id}</c>) for its severity. Answers are cached for a time to live. Every
/// failure (timeout, HTTP error, bad body, paged answer, cap exceeded) throws <see cref="SbomException"/>, so the promotion gate holds the ring and
/// never reads silence as clean. Only package ids and versions are sent.
/// </summary>
public sealed class OsvAdvisorySource(HttpClient http, OsvOptions options, TimeProvider time) : IAdvisorySource
{
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, string[] Ids)> _byPackage = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, AdvisorySeverity Severity, string Summary)> _byId = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Advisory>> FindAsync(IReadOnlyList<SbomComponent> components, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(components);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(options.TotalBudget);
        try
        {
            return await ScanAsync(components, budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SbomException("the OSV scan ran out of time");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new SbomException("the OSV advisory feed failed: " + e.Message);
        }
    }

    private async Task<IReadOnlyList<Advisory>> ScanAsync(IReadOnlyList<SbomComponent> components, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var distinct = components.GroupBy(c => Key(c), StringComparer.Ordinal).Select(g => g.First()).ToArray();
        var misses = distinct.Where(c => !_byPackage.TryGetValue(Key(c), out var e) || now - e.At > options.CacheTtl).ToArray();
        foreach (var chunk in misses.Chunk(options.BatchSize))
        {
            var results = await QueryBatchAsync(chunk, ct).ConfigureAwait(false);
            for (var i = 0; i < chunk.Length; i++)
            {
                _byPackage[Key(chunk[i])] = (now, results[i]);
            }
        }

        var ids = distinct.SelectMany(c => _byPackage[Key(c)].Ids).Distinct(StringComparer.Ordinal).ToArray();
        var needed = ids.Where(id => !_byId.TryGetValue(id, out var e) || now - e.At > options.CacheTtl).ToArray();
        if (needed.Length > options.MaxDetailLookups)
        {
            throw new SbomException($"the scan needs {needed.Length} advisory lookups, over the cap of {options.MaxDetailLookups}");
        }

        using var gate = new SemaphoreSlim(options.DetailConcurrency);
        await Task.WhenAll(needed.Select(async id =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var detail = await DetailAsync(id, ct).ConfigureAwait(false);
                _byId[id] = (now, detail.Severity, detail.Summary);
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        var found = new List<Advisory>();
        foreach (var c in distinct)
        {
            foreach (var id in _byPackage[Key(c)].Ids)
            {
                var d = _byId[id];
                found.Add(new Advisory(id, d.Severity, c.Name, c.Version, d.Summary));
            }
        }

        return found;
    }

    private async Task<(AdvisorySeverity Severity, string Summary)> DetailAsync(string id, CancellationToken ct)
    {
        if (id.Length > 100 || !id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':'))
        {
            throw new SbomException("the advisory feed returned an unsafe advisory id");
        }

        using var doc = await SendAsync(HttpMethod.Get, "v1/vulns/" + Uri.EscapeDataString(id), null, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        var severity = AdvisorySeverity.Unknown;
        if (root.TryGetProperty("database_specific", out var db) && db.ValueKind == JsonValueKind.Object && db.TryGetProperty("severity", out var word))
        {
            severity = word.GetString()?.ToUpperInvariant() switch
            {
                "CRITICAL" => AdvisorySeverity.Critical,
                "HIGH" => AdvisorySeverity.High,
                "MODERATE" or "MEDIUM" => AdvisorySeverity.Medium,
                "LOW" => AdvisorySeverity.Low,
                _ => AdvisorySeverity.Unknown,
            };
        }

        if (severity == AdvisorySeverity.Unknown && root.TryGetProperty("severity", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.TryGetProperty("score", out var score) && Cvss.BaseScore(score.GetString()) is { } s && Cvss.Rate(s) > severity)
                {
                    severity = Cvss.Rate(s);
                }
            }
        }

        var summary = root.TryGetProperty("summary", out var sum) && sum.ValueKind == JsonValueKind.String ? sum.GetString() ?? "" : "";
        return (severity, summary.Length > 300 ? summary[..300] : summary);
    }

    private async Task<string[][]> QueryBatchAsync(SbomComponent[] chunk, CancellationToken ct)
    {
        using var body = new MemoryStream();
        using (var w = new Utf8JsonWriter(body))
        {
            w.WriteStartObject();
            w.WriteStartArray("queries");
            foreach (var c in chunk)
            {
                w.WriteStartObject();
                w.WriteStartObject("package");
                w.WriteString("name", c.Name);
                w.WriteString("ecosystem", "NuGet");
                w.WriteEndObject();
                w.WriteString("version", c.Version);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        using var doc = await SendAsync(HttpMethod.Post, "v1/querybatch", body.ToArray(), ct).ConfigureAwait(false);
        var results = doc.RootElement.GetProperty("results");
        if (results.GetArrayLength() != chunk.Length)
        {
            throw new SbomException("the advisory feed answered a different number of results than asked");
        }

        var output = new string[chunk.Length][];
        var index = 0;
        foreach (var r in results.EnumerateArray())
        {
            if (r.TryGetProperty("next_page_token", out _))
            {
                throw new SbomException("the advisory feed paged an answer; the scan holds");
            }

            output[index++] = r.TryGetProperty("vulns", out var v) && v.ValueKind == JsonValueKind.Array
                ? [.. v.EnumerateArray().Select(x => x.GetProperty("id").GetString() ?? "").Where(s => s.Length > 0)]
                : [];
        }

        return output;
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, byte[]? json, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.RequestTimeout);
        using var request = new HttpRequestMessage(method, new Uri(options.BaseUrl, path));
        if (json is not null)
        {
            request.Content = new ByteArrayContent(json);
            request.Content.Headers.ContentType = new("application/json");
        }

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new SbomException($"the advisory feed answered HTTP {(int)response.StatusCode}");
            }

            if (response.Content.Headers.ContentLength > options.MaxResponseBytes)
            {
                throw new SbomException("the advisory feed answer is too large");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > options.MaxResponseBytes)
                {
                    throw new SbomException("the advisory feed answer is too large");
                }

                buffer.Write(chunk, 0, read);
            }

            return JsonDocument.Parse(buffer.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SbomException("the advisory feed did not answer in time");
        }
    }

    private static string Key(SbomComponent c) => c.Name.ToLowerInvariant() + "@" + c.Version;
}
