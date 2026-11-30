using System.Globalization;
using System.Text;
using Bazaar.Secrets;

namespace Bazaar.Server.Identity.GitHubApp;

/// <summary>
/// The GitHub App key store over the one secret store (doc 14: "One secret store"). Each agent's App is one installation-scope secret,
/// <c>github-app.&lt;agent id&gt;</c>, whose value is the App id, a newline and the private key PEM. Host component <c>identity</c> makes
/// every call; <see cref="IdentitySecretPolicy"/> grants exactly these names. Nothing here holds a data key or a KEK: custody is the store's.
/// </summary>
public sealed class SecretStoreGitHubAppKeyStore(ISecretStore store) : IGitHubAppKeyStore
{
    /// <summary>The host component name the store sees.</summary>
    public const string Component = "identity";

    /// <summary>The purpose of a read, so policy can grant it apart from writes.</summary>
    public const string ReadPurposeValue = "github-app.read";

    /// <summary>The name prefix of every App secret.</summary>
    public const string NamePrefix = "github-app.";

    private static readonly HostCaller _caller = new(Component);

    /// <summary>The secret name for an agent, or null when the id cannot form one (it then has no App).</summary>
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

    /// <summary>Stores or replaces the App for the agent.</summary>
    public async ValueTask SetAppAsync(string agentId, GitHubAppCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var name = NameFor(agentId) ?? throw new ArgumentException("The agent id cannot name a secret.", nameof(agentId));
        using var value = SecretValue.FromText(credentials.AppId.ToString(CultureInfo.InvariantCulture) + "\n" + credentials.PrivateKeyPem);
        await store.PutAsync(_caller, SecretScope.Installation, name, value, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<GitHubAppCredentials> GetAppAsync(string agentId, CancellationToken cancellationToken)
    {
        var name = NameFor(agentId) ?? throw new GitHubAppKeyNotFoundException(agentId ?? string.Empty);
        SecretValue value;
        try
        {
            value = await store.GetAsync(_caller, SecretScope.Installation, name, new SecretPurpose(ReadPurposeValue), cancellationToken).ConfigureAwait(false);
        }
        catch (SecretNotFoundException)
        {
            throw new GitHubAppKeyNotFoundException(agentId);
        }

        using (value)
        {
            var text = Encoding.UTF8.GetString(value.Bytes);
            var newline = text.IndexOf('\n', StringComparison.Ordinal);
            if (newline <= 0
                || !long.TryParse(text.AsSpan(0, newline), NumberStyles.None, CultureInfo.InvariantCulture, out var appId))
            {
                throw new InvalidOperationException("The stored GitHub App record is malformed.");
            }

            return new GitHubAppCredentials(appId, text[(newline + 1)..]);
        }
    }
}
