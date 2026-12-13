using System.Globalization;
using System.Text;
using Bazaar.Secrets;

namespace Bazaar.Server.Identity.GitLab;

/// <summary>
/// The GitLab token store over the one secret store (doc 14: "One secret store"). Each agent's token is one installation-scope secret,
/// <c>gitlab-token.&lt;agent id&gt;</c>, whose value is the access token, and optionally a newline and the token's expiry in ISO 8601.
/// The owner-class merge credential is <c>gitlab-token.owner-merge</c>. Host component <c>identity</c> makes every call;
/// <see cref="IdentitySecretPolicy"/> grants exactly these names. Nothing here holds a data key or a KEK: custody is the store's.
/// </summary>
public sealed class SecretStoreGitLabKeyStore(ISecretStore store, TimeProvider? time = null) : IGitLabKeyStore
{
    /// <summary>The host component name the store sees (the same component as the GitHub App store).</summary>
    public const string Component = "identity";

    /// <summary>The purpose of a read, so policy can grant it apart from writes.</summary>
    public const string ReadPurposeValue = "gitlab-token.read";

    /// <summary>The name prefix of every GitLab token secret.</summary>
    public const string NamePrefix = "gitlab-token.";

    private static readonly HostCaller _caller = new(Component);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The secret name for an agent, or null when the id cannot form one (it then has no token).</summary>
    public static SecretName? NameFor(string agentId)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return null;
        }

        try
        {
            return new SecretName(NamePrefix + agentId);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Stores or replaces the token for the agent.</summary>
    public async ValueTask SetTokenAsync(string agentId, GitLabCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentials.Token);
        if (credentials.Token.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException("A GitLab token has no line break.", nameof(credentials));
        }

        var name = NameFor(agentId) ?? throw new ArgumentException("The agent id cannot name a secret.", nameof(agentId));
        var text = credentials.ExpiresAt is { } expiry
            ? credentials.Token + "\n" + expiry.ToString("O", CultureInfo.InvariantCulture)
            : credentials.Token;
        using var value = SecretValue.FromText(text);
        await store.PutAsync(_caller, SecretScope.Installation, name, value, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<GitLabCredentials> GetTokenAsync(string agentId, CancellationToken cancellationToken)
    {
        var name = NameFor(agentId) ?? throw new GitLabKeyNotFoundException(agentId ?? string.Empty);
        SecretValue value;
        try
        {
            value = await store.GetAsync(_caller, SecretScope.Installation, name, new SecretPurpose(ReadPurposeValue), cancellationToken).ConfigureAwait(false);
        }
        catch (SecretNotFoundException)
        {
            throw new GitLabKeyNotFoundException(agentId);
        }

        using (value)
        {
            var text = Encoding.UTF8.GetString(value.Bytes);
            var newline = text.IndexOf('\n', StringComparison.Ordinal);
            string token;
            DateTimeOffset? expiresAt = null;
            if (newline < 0)
            {
                token = text;
            }
            else
            {
                token = text[..newline];
                if (!DateTimeOffset.TryParse(text.AsSpan(newline + 1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                {
                    throw new InvalidOperationException("The stored GitLab token record is malformed.");
                }

                expiresAt = parsed;
            }

            if (token.Length == 0)
            {
                throw new InvalidOperationException("The stored GitLab token record is malformed.");
            }

            if (expiresAt is { } e && e <= _time.GetUtcNow())
            {
                throw new GitLabKeyNotFoundException(agentId);
            }

            return new GitLabCredentials(token, expiresAt);
        }
    }
}
