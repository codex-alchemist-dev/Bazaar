using Bazaar.Server.Vault.Reads;
using Bazaar.Server.Vault.Writes;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls.Charter;

/// <summary>
/// Reads the charter of the Soul an agent runs under: agent to bound Soul to current <c>soul_versions</c> row (doc 07), then the
/// Vault file <c>agents/&lt;agent-id&gt;/charter.md</c> (doc 18), checked against the row's SHA-256.
/// </summary>
public sealed class VaultSoulCharterSource(ISoulBindings bindings, ISoulVersioning versions, IVaultPageReader pages) : ISoulCharterSource
{
    /// <inheritdoc />
    public async ValueTask<string?> ReadCharterAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var bound = await bindings.ResolveAsync(agentId, cancellationToken).ConfigureAwait(false);
        if (bound is not { } soul)
            return null;
        var version = await versions.GetAsync(soul.SoulId, soul.Version, cancellationToken).ConfigureAwait(false);
        if (version is null)
            return null;
        var page = await pages.ReadPageAsync(SoulCharterHash.PathFor(agentId), cancellationToken).ConfigureAwait(false);
        if (page is null)
            return null;
        var text = SoulCharterPage.Body(page);
        if (!string.Equals(SoulCharterHash.Compute(text), version.CharterSha256, StringComparison.Ordinal))
            throw new SoulCharterIntegrityException($"The charter file of agent {agentId:D} does not match Soul version {soul.Version}.");
        return SoulCharterHash.Normalize(text);
    }
}

/// <summary>Writes charters as Vault pages through <see cref="IVaultPageWriter"/>.</summary>
public sealed class VaultSoulCharterWriter(IVaultPageWriter pages) : ISoulCharterWriter
{
    /// <inheritdoc />
    public async Task<string> WriteCharterAsync(Guid agentId, string charterText, string author, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(charterText);
        ArgumentException.ThrowIfNullOrWhiteSpace(author);
        var body = SoulCharterHash.Normalize(charterText);
        await pages.CreateOrUpdatePageAsync(
            new VaultPageDraft(agentId, SoulCharterHash.PathFor(agentId), "Charter", "charter", body, author), cancellationToken).ConfigureAwait(false);
        return SoulCharterHash.Compute(body);
    }
}

/// <summary>Strips the front matter the Vault writes around a page.</summary>
internal static class SoulCharterPage
{
    public static string Body(string page)
    {
        var text = page.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
            return text;
        var end = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        return end < 0 ? text : text[(end + 5)..].TrimStart('\n');
    }
}
