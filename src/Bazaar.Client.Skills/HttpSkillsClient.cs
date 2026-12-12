using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Approvals;
using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.Skills;

internal sealed record SkillVersionReply(string Name, string Digest, string State, string Source, string? Description, long SizeBytes, string? ApprovedBy);

internal sealed record SkillFileReply(string Path, long SizeBytes, string Sha256, string? Text);

internal sealed record SkillFilesReply(string Name, string Digest, string Source, SkillFileReply[]? Files);

internal sealed record SkillRegisterBody(string Source);

internal sealed record SkillRegisterReply(string? Outcome, string? Digest, string? Reason);

internal sealed record SkillErrorReply(string? Error);

internal sealed record SkillApprovalBody(
    string Action, Guid ApprovalId, string ArgsHashHex, Guid HumanId, string DeviceId, long IssuedAtUnixMs, long ExpiresAtUnixMs, string NonceHex, string SignatureBase64);

/// <summary>Source-generated JSON for the Skills routes.</summary>
[JsonSerializable(typeof(SkillVersionReply[]))]
[JsonSerializable(typeof(SkillFilesReply))]
[JsonSerializable(typeof(SkillRegisterBody))]
[JsonSerializable(typeof(SkillRegisterReply))]
[JsonSerializable(typeof(SkillErrorReply))]
[JsonSerializable(typeof(SkillApprovalBody))]
[JsonSerializable(typeof(string[]))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
internal sealed partial class SkillsJsonContext : JsonSerializerContext;

/// <summary>
/// The owner-only Skills routes over HTTP (doc 99 sections 3.7 and 3.8, PROPOSED), with the same bearer link as the other pane clients. Names and
/// digests go into the path escaped. A transport failure is <see cref="SkillsCallStatus.Unavailable"/>; nothing is retried.
/// </summary>
public sealed class HttpSkillsClient(HttpClient http, Func<string?> credential) : ISkillsPort
{
    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpSkillsClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpSkillsClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    /// <inheritdoc />
    public async Task<SkillsResult<IReadOnlyList<SkillVersionInfo>>> ListAsync(CancellationToken cancellationToken)
    {
        var (status, replies) = await GetAsync("skills", SkillsJsonContext.Default.SkillVersionReplyArray, cancellationToken).ConfigureAwait(false);
        if (status != SkillsCallStatus.Ok)
        {
            return new(status);
        }

        var list = new List<SkillVersionInfo>();
        foreach (var r in replies!)
        {
            if (r is null || ParseState(r.State) is not { } state || string.IsNullOrEmpty(r.Name) || r.Digest is not { Length: 64 })
            {
                // A malformed row is a bad answer, not a skill to show.
                return new(SkillsCallStatus.Unavailable);
            }

            list.Add(new SkillVersionInfo(r.Name, r.Digest, state, r.Source ?? "external", r.Description, r.SizeBytes, r.ApprovedBy));
        }

        return new(SkillsCallStatus.Ok, list);
    }

    /// <inheritdoc />
    public async Task<SkillsResult<IReadOnlyList<string>>> ListFoldersAsync(CancellationToken cancellationToken)
    {
        var (status, names) = await GetAsync("skills/folders", SkillsJsonContext.Default.StringArray, cancellationToken).ConfigureAwait(false);
        return status == SkillsCallStatus.Ok ? new(status, [.. names!.Where(n => !string.IsNullOrEmpty(n))]) : new(status);
    }

    /// <inheritdoc />
    public async Task<SkillsResult<SkillFilesView>> GetFilesAsync(string name, string digest, CancellationToken cancellationToken)
    {
        var (status, reply) = await GetAsync(VersionPath(name, digest) + "/files", SkillsJsonContext.Default.SkillFilesReply, cancellationToken).ConfigureAwait(false);
        if (status != SkillsCallStatus.Ok)
        {
            return new(status);
        }

        if (reply!.Files is null || reply.Files.Any(f => f is null || string.IsNullOrEmpty(f.Path) || f.Sha256 is null))
        {
            return new(SkillsCallStatus.Unavailable);
        }

        return new(SkillsCallStatus.Ok, new SkillFilesView(reply.Name, reply.Digest, reply.Source, [.. reply.Files.Select(f => new SkillFileView(f.Path, f.SizeBytes, f.Sha256, f.Text))]));
    }

    /// <inheritdoc />
    public async Task<SkillsResult<string>> RegisterAsync(string name, string source, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        try
        {
            using var request = Authorized(new HttpRequestMessage(HttpMethod.Post, "skills/" + Uri.EscapeDataString(name) + "/register")
            {
                Content = JsonContent.Create(new SkillRegisterBody(source), SkillsJsonContext.Default.SkillRegisterBody),
            });
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var reply = await response.Content.ReadFromJsonAsync(SkillsJsonContext.Default.SkillRegisterReply, cancellationToken).ConfigureAwait(false);
                return reply?.Digest is { Length: 64 } digest ? new(SkillsCallStatus.Ok, digest) : new(SkillsCallStatus.Unavailable);
            }

            var status = await StatusOfAsync(response, cancellationToken).ConfigureAwait(false);

            // Register answers 400 for a bad name and for a broken ceiling alike; the pane explains both.
            return new(status == SkillsCallStatus.BadRequest ? SkillsCallStatus.TooLarge : status);
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return new(SkillsCallStatus.Unavailable);
        }
    }

    /// <inheritdoc />
    public Task<SkillsCallStatus> ReviewAsync(string name, string digest, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, VersionPath(name, digest) + "/review", null, cancellationToken);

    /// <inheritdoc />
    public Task<SkillsCallStatus> RevokeAsync(string name, string digest, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, VersionPath(name, digest) + "/revoke", null, cancellationToken);

    /// <inheritdoc />
    public Task<SkillsCallStatus> ApproveAsync(string name, string digest, OwnerPayload payload, byte[] signature, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(signature);
        var body = new SkillApprovalBody(
            payload.Action,
            payload.ApprovalId,
            Convert.ToHexStringLower(payload.ArgsHash),
            payload.HumanId,
            payload.DeviceId,
            payload.IssuedAt.ToUnixTimeMilliseconds(),
            payload.ExpiresAt.ToUnixTimeMilliseconds(),
            Convert.ToHexStringLower(payload.Nonce),
            Convert.ToBase64String(signature));
        return SendAsync(HttpMethod.Post, VersionPath(name, digest) + "/approve", JsonContent.Create(body, SkillsJsonContext.Default.SkillApprovalBody), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SkillsResult<IReadOnlyList<string>>> ListAgentGrantsAsync(string agentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        var (status, names) = await GetAsync("skills/agents/" + Uri.EscapeDataString(agentId) + "/grants", SkillsJsonContext.Default.StringArray, cancellationToken).ConfigureAwait(false);
        return status == SkillsCallStatus.Ok ? new(status, [.. names!.Where(n => !string.IsNullOrEmpty(n))]) : new(status);
    }

    /// <inheritdoc />
    public Task<SkillsCallStatus> SetGrantAsync(string name, string agentId, bool granted, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        return SendAsync(granted ? HttpMethod.Put : HttpMethod.Delete, "skills/" + Uri.EscapeDataString(name) + "/grants/" + Uri.EscapeDataString(agentId), null, cancellationToken);
    }

    internal static SkillVersionState? ParseState(string? state) => state switch
    {
        "quarantined" => SkillVersionState.Quarantined,
        "reviewed" => SkillVersionState.Reviewed,
        "approved" => SkillVersionState.Approved,
        "revoked" => SkillVersionState.Revoked,
        _ => null,
    };

    private static string VersionPath(string name, string digest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(digest);
        return "skills/" + Uri.EscapeDataString(name) + "/versions/" + Uri.EscapeDataString(digest);
    }

    private async Task<(SkillsCallStatus Status, T? Value)> GetAsync<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var request = Authorized(new HttpRequestMessage(HttpMethod.Get, path));
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (await StatusOfAsync(response, cancellationToken).ConfigureAwait(false), null);
            }

            var value = await response.Content.ReadFromJsonAsync(info, cancellationToken).ConfigureAwait(false);
            return value is null ? (SkillsCallStatus.Unavailable, null) : (SkillsCallStatus.Ok, value);
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return (SkillsCallStatus.Unavailable, null);
        }
    }

    private async Task<SkillsCallStatus> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Authorized(new HttpRequestMessage(method, path) { Content = content });
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? SkillsCallStatus.Ok : await StatusOfAsync(response, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return SkillsCallStatus.Unavailable;
        }
    }

    /// <summary>Maps a non-success answer. The Skills routes always send <c>{"error": code}</c>; a 404 without one means the routes are not mapped.</summary>
    internal static async Task<SkillsCallStatus> StatusOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? code = null;
        try
        {
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                code = (await response.Content.ReadFromJsonAsync(SkillsJsonContext.Default.SkillErrorReply, cancellationToken).ConfigureAwait(false))?.Error;
            }
        }
        catch (JsonException)
        {
            code = null;
        }

        return (response.StatusCode, code) switch
        {
            (HttpStatusCode.NotFound, "not_found") => SkillsCallStatus.NotFound,
            (HttpStatusCode.NotFound, _) => SkillsCallStatus.NotServed,
            (HttpStatusCode.Conflict, "text_changed") => SkillsCallStatus.TextChanged,
            (HttpStatusCode.Conflict, "too_large") => SkillsCallStatus.TooLarge,
            (HttpStatusCode.Conflict, _) => SkillsCallStatus.WrongState,
            (HttpStatusCode.Forbidden, "agent_authored_not_allowed") => SkillsCallStatus.AgentAuthoredNotAllowed,
            (HttpStatusCode.Forbidden, "not_approved") => SkillsCallStatus.SignatureRefused,
            (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, _) => SkillsCallStatus.NotOwner,
            (HttpStatusCode.BadRequest, _) => SkillsCallStatus.BadRequest,
            _ => SkillsCallStatus.Unavailable,
        };
    }

    private static bool IsTransport(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested;

    private HttpRequestMessage Authorized(HttpRequestMessage request)
    {
        if (credential() is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }
}
