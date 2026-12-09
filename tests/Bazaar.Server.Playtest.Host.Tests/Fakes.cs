using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Vault.Writes;

namespace Bazaar.Server.Playtest.Host.Tests;

internal sealed class FakeGuest : IPlaytestGuest
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public List<string> Dirs { get; } = [];
    public IReadOnlyList<string> Stdout { get; set; } = [];
    public int ExitCode { get; set; }
    public bool TimedOut { get; set; }
    public bool Hang { get; set; }
    public IReadOnlyList<string>? LastArgv { get; private set; }
    public bool Killed { get; private set; }

    public async Task<PlaytestGuestExecResult> ExecAsync(IReadOnlyList<string> argv, TimeSpan timeout, Func<string, bool> onStdout, CancellationToken ct)
    {
        LastArgv = argv;
        if (Hang)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        foreach (var chunk in Stdout)
        {
            if (!onStdout(chunk))
            {
                Killed = true;
                return new PlaytestGuestExecResult(-1, false);
            }
        }

        return new PlaytestGuestExecResult(ExitCode, TimedOut);
    }

    public Task<IReadOnlyList<PlaytestGuestEntry>> ListAsync(string relativeDir, CancellationToken ct)
    {
        var prefix = relativeDir.Length == 0 ? "" : relativeDir + "/";
        var entries = new Dictionary<string, PlaytestGuestEntry>(StringComparer.Ordinal);
        foreach (var (path, data) in Files)
        {
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = path[prefix.Length..];
            var slash = rest.IndexOf('/');
            if (slash < 0)
            {
                entries[rest] = new PlaytestGuestEntry(rest, data.Length, false);
            }
            else
            {
                var name = rest[..slash];
                entries[name] = new PlaytestGuestEntry(name, 0, true);
            }
        }

        // Deliberately unsorted (reversed) so the hasher must sort for itself.
        return Task.FromResult<IReadOnlyList<PlaytestGuestEntry>>(entries.Values.Reverse().ToList());
    }

    public Task<Stream> OpenReadAsync(string relativePath, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(Files[relativePath]));
}

internal sealed class FakeProvider(FakeGuest guest, HostProfile? profile = null) : IPlaytestGuestProvider
{
    public HostProfile Profile { get; } = profile ?? HostProfile.Required;
    public Task<IPlaytestGuest> GetGuestAsync(string buildRef, CancellationToken ct) => Task.FromResult<IPlaytestGuest>(guest);
}

internal sealed class RecordingPageWriter : IVaultPageWriter
{
    public Dictionary<string, VaultPageDraft> Pages { get; } = new(StringComparer.Ordinal);
    public int Commits { get; private set; }

    public Task<VaultPageResult> CreateOrUpdatePageAsync(VaultPageDraft draft, CancellationToken ct)
    {
        var same = Pages.TryGetValue(draft.Path, out var old) && old.Body == draft.Body && old.DocId == draft.DocId;
        Pages[draft.Path] = draft;
        if (!same)
        {
            Commits++;
        }

        return Task.FromResult(new VaultPageResult(same ? VaultPageOutcome.UpToDate : VaultPageOutcome.Created, "a", "b"));
    }
}
