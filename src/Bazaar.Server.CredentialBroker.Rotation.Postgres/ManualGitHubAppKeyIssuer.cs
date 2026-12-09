using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Secrets;
using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>The rotation class names, as the classes in <c>Bazaar.Server.CredentialBroker.Rotation</c> declare them (this provider does not reference that module).</summary>
internal static class RotationClassNames
{
    internal const string SecretScopeKey = "secret-scope-key";
    internal const string GitHubAppKey = "github-app-key";
}

/// <summary>How an owner's key upload ended. None of these carries the key.</summary>
public enum GitHubAppKeyUploadResult
{
    /// <summary>The key was validated and stored as the staged candidate; the next rotation run tests it.</summary>
    Stored,

    /// <summary>No rotation of that agent's App is waiting for a key (or the agent id is not valid).</summary>
    NoPendingRotation,

    /// <summary>The text is not an RSA private key in PEM form. Nothing was stored.</summary>
    InvalidKey,

    /// <summary>The key is the one already active. Nothing was stored.</summary>
    KeyUnchanged,

    /// <summary>The agent has no stored GitHub App to rotate.</summary>
    UnknownApp,
}

/// <summary>The owner's side of the manual-upload issuer (doc 48 section 10). Reached only through an owner-only route.</summary>
public interface IGitHubAppKeyUploads
{
    /// <summary>Validates the PEM and stores it as the staged candidate of a pending rotation. The key is never logged, audited or returned.</summary>
    Task<GitHubAppKeyUploadResult> SubmitAsync(string agentId, string privateKeyPem, CancellationToken ct);

    /// <summary>The agents whose rotation waits for an uploaded key.</summary>
    Task<IReadOnlyList<string>> ListPendingAsync(CancellationToken ct);
}

/// <summary>
/// The manual-upload <see cref="IGitHubAppKeyIssuer"/> (doc 48 section 10). GitHub has no documented API to create an App private key, so the
/// owner generates the key on GitHub and uploads it (<see cref="IGitHubAppKeyUploads"/>). <see cref="IssueAsync"/> hands out the uploaded key, or, when
/// there is none, records a pending upload and throws <see cref="RotationWaitingForUploadException"/>, so the old key stays active. The staged key
/// lives in the secret store as <c>github-app.candidate.&lt;agent&gt;</c> (installation scope; the Identity grant covers the <c>github-app.</c> prefix; an agent id
/// has no dot, so the name never collides with an App). <see cref="RevokeAsync"/> cannot revoke anything at GitHub: it removes the staged copy
/// (after a retire, the old key is for the owner to delete in the App settings on GitHub). Nothing here logs, audits or returns a key.
/// </summary>
internal sealed class ManualGitHubAppKeyIssuer(ISecretStore secrets, IRotationCandidateLog log, IAuditLog audit, TimeProvider time) : IGitHubAppKeyIssuer, IGitHubAppKeyUploads
{
    internal const string UploadIdPrefix = "upload:";
    internal const string WaitingDetail = "waiting for upload";
    internal const string UploadedDetail = "key uploaded";
    internal const string CandidateNamePrefix = SecretStoreGitHubAppKeyStore.NamePrefix + "candidate.";
    internal const string UploadedAuditKind = "credential.rotation.key_uploaded";

    private static readonly HostCaller _caller = new(SecretStoreGitHubAppKeyStore.Component);
    private static readonly SecretPurpose _readPurpose = new(SecretStoreGitHubAppKeyStore.ReadPurposeValue);

    private readonly SecretStoreGitHubAppKeyStore _active = new(secrets);

    /// <inheritdoc />
    public async Task<IssuedGitHubAppKey> IssueAsync(string agentId, CancellationToken ct)
    {
        var staged = await ReadStagedAsync(agentId, ct).ConfigureAwait(false);
        if (staged is not null)
        {
            return staged;
        }

        await log.RecordAsync(RotationClassNames.GitHubAppKey, UploadIdPrefix + agentId, RotationCandidateState.Staged, WaitingDetail, ct).ConfigureAwait(false);
        throw new RotationWaitingForUploadException($"the owner has to upload a new private key for the App of agent '{agentId}'");
    }

    /// <inheritdoc />
    public async Task RevokeAsync(string agentId, IssuedGitHubAppKey key, CancellationToken ct)
    {
        var staged = await ReadStagedAsync(agentId, ct).ConfigureAwait(false);
        if (staged is null)
        {
            return;
        }

        // The staged copy is gone either way. It was consumed when the active key now equals it (the old key is being retired); otherwise
        // the candidate is being discarded. Anything else is left alone: it is neither.
        var consumed = false;
        try
        {
            consumed = SameKey(staged.PrivateKeyPem, (await _active.GetAppAsync(agentId, ct).ConfigureAwait(false)).PrivateKeyPem);
        }
        catch (GitHubAppKeyNotFoundException)
        {
            // No active key to compare with: treat the staged copy as discarded.
        }

        if (!consumed && !SameKey(staged.PrivateKeyPem, key.PrivateKeyPem))
        {
            return;
        }

        await DeleteStagedAsync(agentId, ct).ConfigureAwait(false);
        await log.RecordAsync(
            RotationClassNames.GitHubAppKey,
            UploadIdPrefix + agentId,
            consumed ? RotationCandidateState.Activated : RotationCandidateState.Discarded,
            null,
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GitHubAppKeyUploadResult> SubmitAsync(string agentId, string privateKeyPem, CancellationToken ct)
    {
        if (agentId is null || !AgentIdText.IsValid(agentId))
        {
            return GitHubAppKeyUploadResult.NoPendingRotation;
        }

        var pending = await log.ListOpenAsync(RotationClassNames.GitHubAppKey, ct).ConfigureAwait(false);
        if (!pending.Any(c => c.CandidateId == UploadIdPrefix + agentId))
        {
            return GitHubAppKeyUploadResult.NoPendingRotation;
        }

        // Validation comes before any write, so a refused key stores nothing. The error text never carries the key.
        try
        {
            GitHubAppKeyValidation.ValidatePrivateKeyPem(privateKeyPem);
        }
        catch (ArgumentException)
        {
            return GitHubAppKeyUploadResult.InvalidKey;
        }

        GitHubAppCredentials current;
        try
        {
            current = await _active.GetAppAsync(agentId, ct).ConfigureAwait(false);
        }
        catch (GitHubAppKeyNotFoundException)
        {
            return GitHubAppKeyUploadResult.UnknownApp;
        }

        if (SameKey(current.PrivateKeyPem, privateKeyPem))
        {
            return GitHubAppKeyUploadResult.KeyUnchanged;
        }

        var name = CandidateName(agentId);
        using (var value = SecretValue.FromText(current.AppId.ToString(CultureInfo.InvariantCulture) + "\n" + privateKeyPem))
        {
            await secrets.PutAsync(_caller, SecretScope.Installation, name, value, ct).ConfigureAwait(false);
        }

        try
        {
            await WriteAuditAsync(agentId, ct).ConfigureAwait(false);
            await log.RecordAsync(RotationClassNames.GitHubAppKey, UploadIdPrefix + agentId, RotationCandidateState.Staged, UploadedDetail, ct).ConfigureAwait(false);
        }
        catch
        {
            // Fail closed: an upload that could not be audited and recorded is not kept.
            await DeleteStagedAsync(agentId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return GitHubAppKeyUploadResult.Stored;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListPendingAsync(CancellationToken ct)
    {
        var open = await log.ListOpenAsync(RotationClassNames.GitHubAppKey, ct).ConfigureAwait(false);
        return [.. open
            .Where(c => c.CandidateId.StartsWith(UploadIdPrefix, StringComparison.Ordinal) && c.Detail == WaitingDetail)
            .Select(c => c.CandidateId[UploadIdPrefix.Length..])];
    }

    private static SecretName CandidateName(string agentId) => new(CandidateNamePrefix + agentId);

    private static bool SameKey(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a.Trim()), Encoding.UTF8.GetBytes(b.Trim()));

    private async Task<IssuedGitHubAppKey?> ReadStagedAsync(string agentId, CancellationToken ct)
    {
        if (!AgentIdText.IsValid(agentId))
        {
            throw new ArgumentException("The agent id is not valid.", nameof(agentId));
        }

        SecretValue value;
        try
        {
            value = await secrets.GetAsync(_caller, SecretScope.Installation, CandidateName(agentId), _readPurpose, ct).ConfigureAwait(false);
        }
        catch (SecretNotFoundException)
        {
            return null;
        }

        using (value)
        {
            var text = Encoding.UTF8.GetString(value.Bytes);
            var newline = text.IndexOf('\n', StringComparison.Ordinal);
            if (newline <= 0 || !long.TryParse(text.AsSpan(0, newline), NumberStyles.None, CultureInfo.InvariantCulture, out var appId))
            {
                throw new InvalidOperationException("The staged GitHub App key record is malformed.");
            }

            return new IssuedGitHubAppKey(appId, text[(newline + 1)..]);
        }
    }

    private async Task DeleteStagedAsync(string agentId, CancellationToken ct)
    {
        try
        {
            await secrets.DeleteAsync(_caller, SecretScope.Installation, CandidateName(agentId), ct).ConfigureAwait(false);
        }
        catch (SecretNotFoundException)
        {
            // Already gone.
        }
    }

    private Task WriteAuditAsync(string agentId, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("class", RotationClassNames.GitHubAppKey);
            w.WriteString("agent", agentId);
            w.WriteEndObject();
        }

        return audit.AppendAsync(new AuditEntry(time.GetUtcNow(), "credential-broker", UploadedAuditKind, Encoding.UTF8.GetString(stream.ToArray())), ct);
    }
}
