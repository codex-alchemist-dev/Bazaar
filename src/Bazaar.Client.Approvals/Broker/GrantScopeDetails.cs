using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Client.Approvals.Broker;

/// <summary>
/// The grant an owner is asked to approve, parsed from the canonical grant JSON that is the approval's payload (doc 48
/// section 10, "Grant route", PROPOSED). The card shows exactly these values; the same values go back to the apply route.
/// </summary>
public sealed record GrantScopeDetails(
    string AgentId,
    string Service,
    string CredentialKind,
    long InstallationId,
    IReadOnlyList<string> Repositories,
    IReadOnlyList<KeyValuePair<string, string>> Permissions)
{
    /// <summary>The tool name every grant approval is filed under (capability class <c>grant-scope</c>, doc 15).</summary>
    public const string ToolName = "credential.grant_scope";

    /// <summary>Parses the canonical grant JSON. Returns null for anything that is not exactly that shape; it never throws.</summary>
    public static GrantScopeDetails? TryParse(string? payloadText)
    {
        if (string.IsNullOrWhiteSpace(payloadText))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(payloadText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "agentId") is not { } agent
                || Text(root, "service") is not { } service
                || Text(root, "credentialKind") is not { } kind
                || !root.TryGetProperty("installationId", out var installation)
                || installation.ValueKind != JsonValueKind.Number
                || !installation.TryGetInt64(out var installationId)
                || !root.TryGetProperty("repositories", out var repos)
                || repos.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("permissions", out var perms)
                || perms.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var repositories = new List<string>();
            foreach (var repo in repos.EnumerateArray())
            {
                if (repo.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(repo.GetString()))
                {
                    return null;
                }

                repositories.Add(repo.GetString()!);
            }

            var permissions = new List<KeyValuePair<string, string>>();
            foreach (var p in perms.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(p.Value.GetString()))
                {
                    return null;
                }

                permissions.Add(new(p.Name, p.Value.GetString()!));
            }

            return new GrantScopeDetails(agent, service, kind, installationId, repositories, permissions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(v.GetString()) ? v.GetString() : null;
}

/// <summary>Wire form of the grant for the apply route (<c>POST credential-broker/grants/apply</c>).</summary>
public sealed record GrantScopeBody(string AgentId, string Service, string CredentialKind, long InstallationId, string[] Repositories, Dictionary<string, string> Permissions);

/// <summary>Body of the apply route: the approval and the grant it was filed for.</summary>
public sealed record ApplyGrantScopeBody(Guid ApprovalId, GrantScopeBody Grant);

/// <summary>Body of the key upload route. The value is held only for the one request and is never logged or echoed.</summary>
public sealed record GitHubAppKeyBody(string PrivateKeyPem);

/// <summary>Answer of the pending-uploads route.</summary>
public sealed record PendingKeyUploadsBody(string[]? Agents);

/// <summary>Source-generated JSON for the broker card routes (no reflection; the module is AOT compatible).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ApplyGrantScopeBody))]
[JsonSerializable(typeof(GitHubAppKeyBody))]
[JsonSerializable(typeof(PendingKeyUploadsBody))]
public sealed partial class BrokerCardsJsonContext : JsonSerializerContext;
