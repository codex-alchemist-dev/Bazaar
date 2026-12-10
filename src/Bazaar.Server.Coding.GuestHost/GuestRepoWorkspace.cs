using Bazaar.Server.Coding.Workspace;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.RepoMap;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// <see cref="IRepoWorkspaceSource"/> over the guest worktree target (doc 17, "Worktree-keyed repo workspace"): the same target and jail
/// as <c>shell</c>, so the search and the file listing run in the agent's guest and never on the server host. No target gives null.
/// </summary>
public sealed class GuestRepoWorkspaceSource(IGuestWorktreeSource worktrees) : IRepoWorkspaceSource
{
    private readonly IGuestWorktreeSource _worktrees = worktrees ?? throw new ArgumentNullException(nameof(worktrees));

    /// <inheritdoc />
    public async ValueTask<IRepoWorkspace?> ForWorktreeAsync(string agentId, string worktreeKey, CancellationToken cancellationToken)
    {
        var target = await _worktrees.ResolveAsync(agentId, worktreeKey, cancellationToken).ConfigureAwait(false);
        return target is null ? null : new GuestRepoWorkspace(target);
    }
}

/// <summary>One worktree in a guest: argv runs there with an empty environment, reads go over the guest file wire.</summary>
internal sealed class GuestRepoWorkspace(GuestWorktreeTarget target) : IRepoWorkspace
{
    /// <inheritdoc />
    public async Task<WorkspaceOutput> RunAsync(IReadOnlyList<string> argv, TimeSpan timeout, int maxOutputBytes, CancellationToken ct)
    {
        var result = await GuestCommand.RunAsync(target, argv, ".", timeout, maxOutputBytes, null, ct).ConfigureAwait(false);
        if (result.Faulted)
        {
            // Detail stays out of the message: a partial answer is never reported as complete.
            throw new RepoToolException("The guest could not run the command.");
        }

        return new WorkspaceOutput(result.ExitCode ?? -1, result.TimedOut, result.Stdout, result.Truncated);
    }

    /// <inheritdoc />
    public async Task<byte[]?> ReadFileAsync(string relativePath, int maxBytes, CancellationToken ct)
    {
        if (target.Files is null || string.IsNullOrEmpty(relativePath))
        {
            return null;
        }

        using var sink = new BoundedSink(maxBytes);
        try
        {
            // The jail: a path that leaves the worktree throws and reads as "no file".
            await target.Files.GetFileAsync(GuestPath.Resolve(target.GuestRoot, relativePath), sink, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Missing, too large or unreadable all read as "no file", as the port documents.
            return null;
        }

        return sink.ToArray();
    }

    /// <summary>A write-only stream that refuses bytes past the cap, so a huge file is never held whole.</summary>
    private sealed class BoundedSink(int max) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Check(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        private void Check(int count)
        {
            if (Length + count > max)
            {
                throw new InvalidOperationException("The file is larger than the cap.");
            }
        }
    }
}
