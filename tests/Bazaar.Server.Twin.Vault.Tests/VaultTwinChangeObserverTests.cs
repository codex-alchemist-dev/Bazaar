using Bazaar.Server.Git;
using Bazaar.Server.Twin;
using Bazaar.Server.Twin.Vault;

namespace Bazaar.Server.Twin.Vault.Tests;

public sealed class VaultTwinChangeObserverTests
{
    private sealed class Signal : ITwinChangeSignal
    {
        public List<(string Project, TwinChangeKind Kind)> Calls { get; } = [];

        public bool Throws { get; init; }

        public Task NotifyAsync(string projectId, TwinChangeKind kind, CancellationToken ct)
        {
            if (Throws)
            {
                throw new InvalidOperationException("signal down");
            }

            Calls.Add((projectId, kind));
            return Task.CompletedTask;
        }
    }

    private static VaultDiff Diff(params DiffEntry[] entries) => (_, _, _) => Task.FromResult<IReadOnlyList<DiffEntry>>(entries);

    private static DiffEntry Mod(string path) => new(path, null, DiffChangeKind.Modified);

    [Fact]
    public async Task A_commit_under_a_project_area_signals_that_project_once()
    {
        var signal = new Signal();
        var observer = new VaultTwinChangeObserver(Diff(Mod("projects/alpha/Plan.md"), Mod("projects/alpha/research/x.md")), () => signal);

        await observer.OnCommitAsync("a", "b", CancellationToken.None);

        Assert.Equal([("alpha", TwinChangeKind.VaultChanged)], signal.Calls);
    }

    [Fact]
    public async Task The_twin_own_pages_and_other_areas_never_signal()
    {
        var signal = new Signal();
        var observer = new VaultTwinChangeObserver(
            Diff(Mod("twin/alpha/architecture.md"), Mod("company/rules.md"), Mod("projects/alpha.md"), Mod("agents/x/notes.md")),
            () => signal);

        await observer.OnCommitAsync("a", "b", CancellationToken.None);

        Assert.Empty(signal.Calls);
    }

    [Fact]
    public async Task A_move_between_projects_signals_both()
    {
        var signal = new Signal();
        var move = new DiffEntry("projects/beta/Plan.md", "projects/alpha/Plan.md", DiffChangeKind.Renamed);
        var observer = new VaultTwinChangeObserver(Diff(move), () => signal);

        await observer.OnCommitAsync("a", "b", CancellationToken.None);

        Assert.Equal(["alpha", "beta"], signal.Calls.Select(c => c.Project).OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_failing_diff_or_signal_never_fails_the_vault_write()
    {
        var boom = new VaultTwinChangeObserver((_, _, _) => throw new InvalidOperationException("git down"), () => new Signal());
        await boom.OnCommitAsync("a", "b", CancellationToken.None);

        var downSignal = new VaultTwinChangeObserver(Diff(Mod("projects/alpha/Plan.md")), () => new Signal { Throws = true });
        await downSignal.OnCommitAsync("a", "b", CancellationToken.None);
    }

    [Fact]
    public async Task Without_the_twin_or_a_diff_the_observer_does_nothing()
    {
        await new VaultTwinChangeObserver(Diff(Mod("projects/alpha/Plan.md")), () => null).OnCommitAsync("a", "b", CancellationToken.None);
        await new VaultTwinChangeObserver(null, () => new Signal()).OnCommitAsync("a", "b", CancellationToken.None);
    }

    [Theory]
    [InlineData("projects/alpha/Plan.md", "alpha")]
    [InlineData("projects\\alpha\\Plan.md", "alpha")]
    [InlineData("projects/alpha.md", null)]
    [InlineData("twin/alpha/x.md", null)]
    [InlineData("", null)]
    public void The_slug_is_the_second_segment_of_a_project_path(string path, string? expected) =>
        Assert.Equal(expected, VaultTwinChangeObserver.ProjectSlugOf(path));
}
