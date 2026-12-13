using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.Processes;
using Bazaar.Server.SealedStorage;

namespace Bazaar.Server.SealedGit;

/// <summary>
/// The long-lived mount (doc 61 "Vault adoption"). A mount keeps the git dir and a checkout of HEAD under an
/// operator-chosen mount root (tmpfs or the doc 63 encrypted volume only, owner ruling 2026-11-20) for as long as the engine needs them, holds
/// the scope lease for that whole time, and reseals the git dir after each mutating operation through the same batch path as
/// <see cref="WithWorkingTreeAsync{T}"/>.
/// </summary>
public sealed partial class SealedGitRepo
{
    /// <summary>Suffix of the marker file next to a mounted folder: the folder is ours. A stale one is wiped only when it holds no unsealed refs.</summary>
    internal const string MountMarkerSuffix = ".bazaar-sealed-mount";

    /// <summary>The time and output limits of every git process this repo starts (<see cref="SealedGitOptions.CommandTimeout"/>).</summary>
    private BoundedProcessOptions GitLimits => new(_options.CommandTimeout, _options.CommandOutputMaxChars);

    private const string _noHooksName = "bazaar-nohooks";

    /// <summary>Git-dir paths a mount never seals: per-checkout state the next mount rebuilds, and anything that is configuration.</summary>
    private static readonly HashSet<string> _mountLocalFiles = new(StringComparer.Ordinal)
    {
        "config", "index", "description", "COMMIT_EDITMSG", "ORIG_HEAD", "FETCH_HEAD", "AUTO_MERGE",
        "MERGE_HEAD", "MERGE_MSG", "MERGE_MODE", "MERGE_RR", "CHERRY_PICK_HEAD", "REVERT_HEAD",
    };

    private static readonly string[] _mountLocalPrefixes =
        ["worktrees/", "info/", "logs/", "modules/", "sequencer/", "rebase-merge/", "rebase-apply/", "BISECT_", _noHooksName + "/", "bazaar-"];

    private int _mounted;

    [GeneratedRegex(@"^objects/(?:[0-9a-f]{2}/[0-9a-f]{38,62}|pack/pack-[0-9a-f]{40,64}\.(?:pack|idx|rev|bitmap))$", RegexOptions.CultureInvariant)]
    private static partial Regex ImmutableObject();

    private static bool IsImmutableObject(string logical) => ImmutableObject().IsMatch(logical);

    /// <summary>What a mount seals: <see cref="Sealable"/> minus per-checkout state, config, reflogs and worktree metadata.</summary>
    internal static bool MountSealable(string logical) =>
        Sealable(logical)
        && !_mountLocalFiles.Contains(logical)
        && !_mountLocalPrefixes.Any(p => logical.StartsWith(p, StringComparison.Ordinal));

    private static bool IsRefFile(string logical) => logical is "HEAD" or "packed-refs" || logical.StartsWith("refs/", StringComparison.Ordinal);

    private void ThrowIfMounted()
    {
        if (Volatile.Read(ref _mounted) != 0)
        {
            throw new InvalidOperationException($"Sealed repo {Scope} is mounted; use the mount, or dispose it first.");
        }
    }

    public async Task<ISealedGitMount> MountAsync(SealedGitMountRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Verifier);
        var (root, checkout, scratch) = ValidateMountRequest(request);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfMounted();
            PrepareMountRoot(root);
            await RequireProtectedRootAsync(root, request.Verifier).ConfigureAwait(false);

            var scope = await _store.OpenScopeAsync(Scope, cancellationToken).ConfigureAwait(false);
            ISealedLease? lease = null;
            var owned = new List<string>();
            try
            {
                lease = await scope.AcquireLeaseAsync(_options.LeaseTimeout, cancellationToken).ConfigureAwait(false);
                AuditUnknownMarkers(root, scratch is null ? [checkout] : [checkout, scratch]);
                await HandleStaleCheckoutAsync(scope, checkout, request.AdoptStaleMount).ConfigureAwait(false);

                var folders = scratch is null ? new[] { checkout } : [checkout, scratch];
                foreach (var dir in folders)
                {
                    await ClaimMountFolderAsync(root, dir).ConfigureAwait(false);
                    owned.Add(dir);
                }

                var gitDir = Path.Combine(checkout, ".git");
                var snapshot = await MaterialiseAsync(scope, gitDir, cancellationToken).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(gitDir, "config"), MountConfig(), cancellationToken).ConfigureAwait(false);
                await CheckoutHeadAsync(gitDir, checkout, snapshot, cancellationToken).ConfigureAwait(false);

                await _audit.RecordAsync(new SealAuditEvent(DateTimeOffset.UtcNow, "sealgit.mount", Scope, null, $"Mounted in plaintext at {checkout} under mount root {root}"), CancellationToken.None).ConfigureAwait(false);
                Volatile.Write(ref _mounted, 1);
                return new Mount(this, scope, lease, checkout, gitDir, scratch, snapshot);
            }
            catch (Exception ex)
            {
                // Only folders this call claimed are wiped; a folder with plaintext we did not mount, or with unsealed refs, is left for the operator.
                foreach (var dir in owned)
                {
                    WipeMountFolder(dir);
                }

                lease?.Dispose();
                scope.Dispose();
                AuditSafe(_audit, "sealgit.mount.failed", Scope, $"Mount at {checkout} failed: {ex.GetType().Name}");
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The commit HEAD points to, or null only for an unborn branch: HEAD is a symref whose target is in neither the loose refs nor packed-refs
    /// (of <paramref name="snapshot"/> when given, else of the folder). Any other git failure throws.
    /// </summary>
    private async Task<string?> ResolveHeadAsync(string gitDir, Dictionary<string, (long Generation, byte[] Hash)>? snapshot, string noHooks, CancellationToken ct)
    {
        var headFile = Path.Combine(gitDir, "HEAD");
        var head = File.Exists(headFile) ? (await File.ReadAllTextAsync(headFile, ct).ConfigureAwait(false)).Trim() : string.Empty;
        if (head.StartsWith("ref: ", StringComparison.Ordinal))
        {
            var target = head["ref: ".Length..].Trim();
            var loose = snapshot is not null ? snapshot.ContainsKey(target) : File.Exists(Path.Combine(gitDir, target.Replace('/', Path.DirectorySeparatorChar)));
            if (!loose && !PackedRefsContain(gitDir, target))
            {
                return null;
            }
        }

        var r = await GitCommand.RunWithHooksDirAsync(gitDir, ["rev-parse", "--verify", "HEAD^{commit}"], null, _options.GitPath, noHooks, ct, _platform.NullDevice, GitLimits).ConfigureAwait(false);
        if (r.ExitCode != 0)
        {
            throw new InvalidOperationException($"HEAD of {Scope} does not resolve to a commit: {r.StandardError.Trim()}");
        }

        return r.StandardOutput.Trim();
    }

    private static bool PackedRefsContain(string gitDir, string refName)
    {
        var packed = Path.Combine(gitDir, "packed-refs");
        return File.Exists(packed) && File.ReadLines(packed).Any(line => line.Length > 41 && line[0] != '#' && line[0] != '^' && line[41..].Trim() == refName);
    }

    private async Task CheckoutHeadAsync(string gitDir, string checkout, Dictionary<string, (long Generation, byte[] Hash)> snapshot, CancellationToken ct)
    {
        var noHooks = Path.Combine(gitDir, _noHooksName);
        if (await ResolveHeadAsync(gitDir, snapshot, noHooks, ct).ConfigureAwait(false) is null)
        {
            return;
        }

        var r = await GitCommand.RunWithHooksDirAsync(gitDir, ["read-tree", "--reset", "-u", "HEAD"], checkout, _options.GitPath, noHooks, ct, _platform.NullDevice, GitLimits).ConfigureAwait(false);
        if (r.ExitCode != 0)
        {
            throw new InvalidOperationException($"Checking out HEAD into the mount failed: {r.StandardError.Trim()}");
        }
    }

    /// <summary>
    /// M1: a stale mount (marker present) may hold commits made before a crash but never resealed. Its refs are compared with the sealed ones;
    /// when a ref is new or different the mount is refused and audited (<c>sealgit.stale_unsealed</c>), unless the operator asked to adopt it,
    /// in which case its git dir is resealed under the held lease with generation checks (<c>sealgit.stale_adopted</c>).
    /// </summary>
    private async Task HandleStaleCheckoutAsync(ISealedScope scope, string checkout, bool adopt)
    {
        var staleGit = Path.Combine(checkout, ".git");
        if (!File.Exists(checkout + MountMarkerSuffix) || !Directory.Exists(staleGit) || SecureTemp.IsLink(new DirectoryInfo(staleGit)))
        {
            return;
        }

        var snapshot = await SnapshotAsync(scope).ConfigureAwait(false);
        var (files, links, _) = SecureTemp.Walk(staleGit);
        var differing = new List<string>();
        foreach (var file in files)
        {
            var logical = Path.GetRelativePath(staleGit, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
            if (!IsRefFile(logical) || !Sealable(logical))
            {
                continue;
            }

            var bytes = await File.ReadAllBytesAsync(file.FullName).ConfigureAwait(false);
            if (!snapshot.TryGetValue(logical, out var sealedFile) || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), sealedFile.Hash))
            {
                differing.Add(logical);
            }
        }

        if (differing.Count == 0 && links.Count == 0)
        {
            return;
        }

        var detail = $"Stale mount at {checkout} has refs that are not sealed: {string.Join(", ", differing.Order(StringComparer.Ordinal).Take(20))}{(links.Count > 0 ? " (and links)" : string.Empty)}";
        if (!adopt)
        {
            AuditSafe(_audit, "sealgit.stale_unsealed", Scope, detail + "; left untouched.");
            throw new InvalidOperationException(detail + ". It was left untouched: inspect it, then set the adopt-stale-mount option to reseal it, or move it away.");
        }

        // Links make ResealCoreAsync throw before anything is written.
        await ResealCoreAsync(scope, staleGit, snapshot, MountSealable, trustImmutableObjects: false, CancellationToken.None).ConfigureAwait(false);
        AuditSafe(_audit, "sealgit.stale_adopted", Scope, detail + "; resealed by operator choice.");
    }

    private static async Task<Dictionary<string, (long Generation, byte[] Hash)>> SnapshotAsync(ISealedScope scope)
    {
        var all = await scope.ReadAllAsync(CancellationToken.None).ConfigureAwait(false);
        var snapshot = new Dictionary<string, (long Generation, byte[] Hash)>(StringComparer.Ordinal);
        foreach (var file in all.Files)
        {
            snapshot[file.Path] = (file.Generation, SHA256.HashData(file.Content));
            CryptographicOperations.ZeroMemory(file.Content);
        }

        return snapshot;
    }

    /// <summary>The config a mount writes. Fixed and never sealed from a mount: a non-bare repo, no symlinks in the checkout, no reflogs.</summary>
    private string MountConfig() =>
        "[core]\n\trepositoryformatversion = 0\n\tfilemode = " + (_platform.SupportsUnixFileModes ? "true" : "false")
        + "\n\tbare = false\n\tlogallrefupdates = false\n\tsymlinks = false\n";

    /// <summary>M4: the mount root must have no link in any component; the result is its canonical path.</summary>
    private static string ValidateRoot(string mountRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountRoot);
        var canonical = SealedPaths.Canonicalize(mountRoot);
        if (SealedPaths.HasLinkComponent(mountRoot) || !SealedPaths.PathEquals(canonical, Path.TrimEndingDirectorySeparator(Path.GetFullPath(mountRoot))))
        {
            throw new InvalidOperationException("The mount root must not be or sit below a link.");
        }

        return canonical;
    }

    private static (string Root, string Checkout, string? Scratch) ValidateMountRequest(SealedGitMountRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CheckoutPath);
        var root = ValidateRoot(request.MountRoot);
        var checkout = SealedPaths.Canonicalize(request.CheckoutPath);
        var scratch = request.ScratchPath is null ? null : SealedPaths.Canonicalize(request.ScratchPath);
        if (!SealedPaths.IsStrictlyInside(checkout, root))
        {
            throw new InvalidOperationException("The mount checkout must be inside the mount root.");
        }

        if (scratch is not null && (!SealedPaths.IsStrictlyInside(scratch, root) || SealedPaths.PathEquals(scratch, checkout)
            || SealedPaths.IsStrictlyInside(scratch, checkout) || SealedPaths.IsStrictlyInside(checkout, scratch)))
        {
            throw new InvalidOperationException("The mount scratch folder must be inside the mount root and outside the checkout.");
        }

        return (root, checkout, scratch);
    }

    private void PrepareMountRoot(string root)
    {
        var info = new DirectoryInfo(root);
        if (SealedPaths.HasLinkComponent(root))
        {
            throw new InvalidOperationException("The mount root must not be or sit below a link.");
        }

        if (!info.Exists)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(root)!);
            _platform.CreateOwnerOnly(root);
            return;
        }

        if (!_platform.IsOwnerOnly(root))
        {
            throw new InvalidOperationException("The mount root must be owner-only (mode 0700).");
        }
    }

    /// <summary>Owner ruling 2026-11-20 (DECIDED): plaintext of a mount may live only on tmpfs or the doc 63 encrypted volume.</summary>
    private async Task RequireProtectedRootAsync(string root, IMountRootVerifier verifier)
    {
        var verdict = verifier.Verify(root);
        if (!verdict.IsProtected)
        {
            await _audit.RecordAsync(new SealAuditEvent(DateTimeOffset.UtcNow, "sealgit.mount_unverified", Scope, null, $"Mount root {root} refused: {verdict.Reason}"), CancellationToken.None).ConfigureAwait(false);
            throw new InvalidOperationException($"The mount root {root} is not confirmed as tmpfs or the encrypted volume ({verdict.Reason}); plaintext may only live there.");
        }
    }

    /// <summary>L6: every marker under the mount root that is not one of this mount's folders is audited (never wiped: it is not ours to judge).</summary>
    private void AuditUnknownMarkers(string root, string[] known)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var marker in Directory.EnumerateFiles(root, "*" + MountMarkerSuffix, options))
        {
            var folder = marker[..^MountMarkerSuffix.Length];
            if (!known.Any(k => SealedPaths.PathEquals(k, folder)))
            {
                AuditSafe(_audit, "sealgit.mount.unknown_marker", Scope, $"Mount marker {marker} under {root} belongs to no folder of this mount; left in place for the operator.");
            }
        }
    }

    /// <summary>
    /// Makes <paramref name="dir"/> an empty owner-only folder that this repo owns. A folder with our marker is a stale mount and is wiped (its
    /// refs were checked first); an empty folder without one is replaced; a link or a non-empty folder without one is refused.
    /// </summary>
    private async Task ClaimMountFolderAsync(string root, string dir)
    {
        var marker = dir + MountMarkerSuffix;
        var info = new DirectoryInfo(dir);
        if (SecureTemp.IsLink(info) || SecureTemp.IsLink(new FileInfo(marker)))
        {
            throw new InvalidOperationException($"Mount folder {dir} or its marker is a link; refused.");
        }

        if (File.Exists(marker))
        {
            if (SecureTemp.WipeAndDelete(_platform, dir) is { } failure)
            {
                throw new IOException($"The stale mount at {dir} could not be wiped.", failure);
            }

            await _audit.RecordAsync(new SealAuditEvent(DateTimeOffset.UtcNow, "sealgit.mount.stale_wiped", Scope, null, $"Stale mount at {dir} wiped"), CancellationToken.None).ConfigureAwait(false);
        }
        else if (info.Exists)
        {
            if (info.EnumerateFileSystemInfos().Any())
            {
                throw new InvalidOperationException($"{dir} holds files this sealed repo did not mount; move them away. Nothing was changed.");
            }

            info.Delete();
        }

        // L7: missing folders between the root and the marker are created owner-only first.
        var missing = new Stack<string>();
        for (var parent = Path.GetDirectoryName(dir)!; !SealedPaths.PathEquals(parent, root) && !Directory.Exists(parent); parent = Path.GetDirectoryName(parent)!)
        {
            missing.Push(parent);
        }

        while (missing.Count > 0)
        {
            _platform.CreateOwnerOnly(missing.Pop());
        }

        await File.WriteAllBytesAsync(marker, []).ConfigureAwait(false);
        _platform.CreateOwnerOnly(dir);
    }

    /// <summary>Wipes a mount folder, then removes its marker. Returns the failure, or null; on failure the marker stays so the next mount sweeps it.</summary>
    private Exception? WipeMountFolder(string dir)
    {
        var failure = SecureTemp.WipeAndDelete(_platform, dir);
        if (failure is null)
        {
            try
            {
                File.Delete(dir + MountMarkerSuffix);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failure = ex;
            }
        }

        if (failure is not null)
        {
            AuditSafe(_audit, "sealgit.wipe_failed", Scope, $"Wipe of mount folder {dir} failed: {failure.Message}");
        }

        return failure;
    }

    private sealed class Mount : ISealedGitMount
    {
        private readonly SealedGitRepo _repo;
        private readonly ISealedScope _scope;
        private readonly ISealedLease _lease;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private Dictionary<string, (long Generation, byte[] Hash)> _snapshot;
        private bool _disposed;
        private volatile bool _faulted;

        public Mount(SealedGitRepo repo, ISealedScope scope, ISealedLease lease, string path, string gitDir, string? scratch, Dictionary<string, (long Generation, byte[] Hash)> snapshot)
        {
            _repo = repo;
            _scope = scope;
            _lease = lease;
            Path = path;
            GitDir = gitDir;
            ScratchPath = scratch;
            _snapshot = snapshot;
        }

        public string Scope => _repo.Scope;

        public string Path { get; }

        public string GitDir { get; }

        public string? ScratchPath { get; }

        public bool IsFaulted => _faulted;

        public async Task ResealAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_faulted)
                {
                    throw new InvalidOperationException($"The mount of {Scope} is faulted after a failed reseal; remount to continue from the sealed state.");
                }

                try
                {
                    // Not cancellable once started, or refs and packs could be left half sealed.
                    _snapshot = await ResealCoreAsync(_scope, GitDir, _snapshot, MountSealable, trustImmutableObjects: true, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _faulted = true;
                    AuditSafe(_repo._audit, "sealgit.mount.reseal_failed", Scope, $"Reseal of the mount at {Path} failed: {ex.GetType().Name}: {ex.Message}");
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                var failures = new List<string>();
                if (_repo.WipeMountFolder(Path) is { } checkoutFailure)
                {
                    failures.Add($"{Path}: {checkoutFailure.Message}");
                }

                if (ScratchPath is not null && _repo.WipeMountFolder(ScratchPath) is { } scratchFailure)
                {
                    failures.Add($"{ScratchPath}: {scratchFailure.Message}");
                }

                foreach (var (_, hash) in _snapshot.Values)
                {
                    CryptographicOperations.ZeroMemory(hash);
                }

                _lease.Dispose();
                _scope.Dispose();
                Volatile.Write(ref _repo._mounted, 0);
                AuditSafe(
                    _repo._audit,
                    failures.Count == 0 ? "sealgit.unmount" : "sealgit.unmount.wipe_failed",
                    Scope,
                    failures.Count == 0
                        ? $"Mount at {Path} wiped{(ScratchPath is null ? string.Empty : " with scratch " + ScratchPath)}; faulted={_faulted}"
                        : $"Mount at {Path} unmounted but not fully wiped (markers kept for the next sweep): {string.Join("; ", failures)}");
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
