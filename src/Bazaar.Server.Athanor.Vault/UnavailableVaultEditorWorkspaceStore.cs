using Bazaar.Degradation;
using Bazaar.Server.Athanor;

namespace Bazaar.Server.Athanor.Vault;

/// <summary>
/// The editor's workspace store while the git provider or the Vault writer is missing (docs/design/BAZAAR-COMPONENTS.md section 4.3).
/// The Vault workspace answers "unavailable" for every call (reads too, so no Vault file is read around the Vault's access rules);
/// every other workspace goes to the inner store unchanged.
/// </summary>
/// <param name="inner">The store the Vault store would have wrapped.</param>
/// <param name="options">The Vault workspace options.</param>
/// <param name="part">The degraded part, named in the refusal.</param>
public sealed class UnavailableVaultEditorWorkspaceStore(IEditorWorkspaceStore inner, VaultEditorOptions options, DegradedPart part) : IEditorWorkspaceStore
{
    private readonly IEditorWorkspaceStore _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly VaultEditorOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly DegradedPart _part = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask<EditorWorkspaceInfo?> GetWorkspaceAsync(string workspaceId, CancellationToken cancellationToken) =>
        IsVault(workspaceId) ? throw Unavailable() : _inner.GetWorkspaceAsync(workspaceId, cancellationToken);

    /// <inheritdoc />
    public ValueTask<EditorReadResult> ReadAsync(string workspaceId, string path, long maxBytes, CancellationToken cancellationToken) =>
        IsVault(workspaceId) ? throw Unavailable() : _inner.ReadAsync(workspaceId, path, maxBytes, cancellationToken);

    /// <inheritdoc />
    public ValueTask<EditorWriteResult> WriteAsync(string workspaceId, string path, string baseRevision, byte[] content, CancellationToken cancellationToken) =>
        IsVault(workspaceId) ? throw Unavailable() : _inner.WriteAsync(workspaceId, path, baseRevision, content, cancellationToken);

    /// <inheritdoc />
    public ValueTask<EditorCreateResult> CreateAsync(string workspaceId, string path, byte[] content, CancellationToken cancellationToken) =>
        IsVault(workspaceId) ? throw Unavailable() : _inner.CreateAsync(workspaceId, path, content, cancellationToken);

    private bool IsVault(string workspaceId) => string.Equals(workspaceId, _options.WorkspaceId, StringComparison.Ordinal);

    private EditorStoreUnavailableException Unavailable() => new($"The Vault workspace is {_part.Reason}.");
}
