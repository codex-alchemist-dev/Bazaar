using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using Bazaar.Server.ExportFramework;

namespace Bazaar.Server.ExportFramework.Tests;

/// <summary>A provider whose output is a script, so each registry rule can be pushed on in isolation.</summary>
internal sealed class ScriptedProvider(
    string id,
    Func<ExportContext, CancellationToken, IAsyncEnumerable<ExportChunk>> script,
    bool roundTrip = false,
    ExportScopeKinds scopes = ExportScopeKinds.All) : IExportProvider, IExportProviderSelfTest
{
    private int _calls;

    public string Id => id;

    public string FormatVersion => "1.2.3";

    public bool SupportsRoundTrip => roundTrip;

    public ExportScopeKinds SupportedScopes => scopes;

    public int Calls => Volatile.Read(ref _calls);

    public string? SelfTestProblem { get; set; }

    public ExportContext? LastContext { get; private set; }

    public IAsyncEnumerable<ExportChunk> GenerateAsync(ExportContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        LastContext = ctx;
        return script(ctx, ct);
    }

    public ValueTask<string?> SelfTestAsync(CancellationToken ct) => ValueTask.FromResult(SelfTestProblem);

    public static ScriptedProvider Text(string id, string path = "out.txt", string text = "hello\n", bool roundTrip = false) =>
        new(id, (_, ct) => One(new ExportChunk(path, "text/plain", Encoding.UTF8.GetBytes(text))), roundTrip);

    public static async IAsyncEnumerable<ExportChunk> One(ExportChunk chunk)
    {
        yield return chunk;
        await Task.CompletedTask.ConfigureAwait(false);
    }

    public static async IAsyncEnumerable<ExportChunk> Many(IEnumerable<ExportChunk> chunks, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var chunk in chunks)
        {
            ct.ThrowIfCancellationRequested();
            yield return chunk;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    public static async IAsyncEnumerable<ExportChunk> Throwing(ExportChunk first, Exception error)
    {
        yield return first;
        await Task.CompletedTask.ConfigureAwait(false);
        throw error;
    }

    public static byte[] Zip(IEnumerable<(string Name, byte[] Data)> entries, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name, level);
                using var target = entry.Open();
                target.Write(data);
            }
        }

        return stream.ToArray();
    }
}
