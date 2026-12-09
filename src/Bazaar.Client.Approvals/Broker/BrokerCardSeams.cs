namespace Bazaar.Client.Approvals.Broker;

/// <summary>Routes of the credential broker cards, relative to the server base address (doc 48 section 10, PROPOSED).</summary>
public static class BrokerCardRoutes
{
    /// <summary><c>POST</c>: write a grant once its approval verifies.</summary>
    public const string ApplyGrant = "credential-broker/grants/apply";

    /// <summary><c>GET</c>: the agent ids that wait for a GitHub App key.</summary>
    public const string PendingKeys = "api/broker/v1/rotation/github-app-key/pending";

    /// <summary><c>POST</c> for one agent's key upload.</summary>
    public static string UploadKey(string agentId) => $"api/broker/v1/rotation/github-app-key/{Uri.EscapeDataString(agentId)}";
}

/// <summary>What the apply route answered. No text from the server is shown.</summary>
public enum GrantApplyResult
{
    /// <summary>The grant was written (204).</summary>
    Granted,

    /// <summary>The server refused the grant as invalid (400).</summary>
    Invalid,

    /// <summary>The approval is unknown (404).</summary>
    NotFound,

    /// <summary>The approval was already used (409).</summary>
    AlreadyUsed,

    /// <summary>The approval expired (410).</summary>
    Expired,

    /// <summary>The owner check, the signature or the arguments check refused (403).</summary>
    Refused,

    /// <summary>The server is degraded or could not write; the apply may be tried again.</summary>
    Unavailable,
}

/// <summary>Calls the apply route after the owner approved a grant. The head supplies it over the authenticated connection.</summary>
public interface IGrantApplySender
{
    /// <summary>Asks the server to write the approved grant. Never throws for a server answer; throws only for a transport failure.</summary>
    ValueTask<GrantApplyResult> ApplyAsync(Guid approvalId, GrantScopeDetails grant, CancellationToken cancellationToken);
}

/// <summary>What the key upload route answered (short codes only).</summary>
public enum KeyUploadResult
{
    /// <summary>Stored as the staged candidate (200).</summary>
    Stored,

    /// <summary>The server rejected the key as invalid (400).</summary>
    InvalidKey,

    /// <summary>The key equals the current key (409).</summary>
    KeyUnchanged,

    /// <summary>No rotation waits for this agent, or the App is unknown (404).</summary>
    NotPending,

    /// <summary>The body was too large (413).</summary>
    TooLarge,

    /// <summary>The caller is not the owner (403).</summary>
    Forbidden,

    /// <summary>The server is degraded (503).</summary>
    Unavailable,

    /// <summary>Any other failure.</summary>
    Failed,
}

/// <summary>Lists pending App key uploads and sends one key. The head supplies it over the authenticated connection.</summary>
public interface IGitHubAppKeyUploadClient
{
    /// <summary>Agent ids that wait for a key. Throws <see cref="HttpRequestException"/> (with the status code) when the server refuses.</summary>
    ValueTask<IReadOnlyList<string>> ListPendingAsync(CancellationToken cancellationToken);

    /// <summary>Sends the key for one agent. The implementation must not log, store or echo <paramref name="privateKeyPem"/>.</summary>
    ValueTask<KeyUploadResult> UploadAsync(string agentId, string privateKeyPem, CancellationToken cancellationToken);
}
