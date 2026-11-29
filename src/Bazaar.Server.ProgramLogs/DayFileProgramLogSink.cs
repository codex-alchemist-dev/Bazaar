using Bazaar.Server.ProgramLogs.Abstractions;
using Cdax.Annales;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// File provider for program logs (doc 81 section 6.2). Appends each line to a day-rotated file under the root.
/// The library plans the relative path; this sink only resolves it safely under the root and appends.
/// Writes are serialised inside the process. Cross-process appends are not coordinated.
/// </summary>
public sealed class DayFileProgramLogSink : IProgramLogFileSink, IDisposable
{
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DayFileProgramLogSink(ProgramLogsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.RootPath));
    }

    public async ValueTask AppendLineAsync(string relativePath, ReadOnlyMemory<byte> line, CancellationToken cancellationToken = default)
    {
        var target = ResolveUnderRoot(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var stream = new FileStream(target, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous);
            await stream.WriteAsync(line, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private string ResolveUnderRoot(string relativePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        var native = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(_root, native));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Program log path escapes the log root.");
        }

        return full;
    }
}
