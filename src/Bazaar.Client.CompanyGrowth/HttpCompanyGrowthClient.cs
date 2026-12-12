using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.CompanyGrowth;

internal sealed record AddAgentBody(string Name, string Prompt, string? Role, string[]? Tools, string[]? Models);

internal sealed record AddAgentReply(string? Status, string? TemplateId, int Version, string? AgentId);

internal sealed record OpenChatBody(string? Title, string Kind, Guid[] AgentIds);

internal sealed record OpenChatReply(Guid GcId, Guid[]? Added);

/// <summary>Source-generated JSON for the growth routes.</summary>
[JsonSerializable(typeof(AddAgentBody))]
[JsonSerializable(typeof(AddAgentReply))]
[JsonSerializable(typeof(OpenChatBody))]
[JsonSerializable(typeof(OpenChatReply))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
internal sealed partial class CompanyGrowthJsonContext : JsonSerializerContext;

/// <summary>
/// The owner's growth routes over HTTP (doc 45 section 1.15b, PROPOSED): <c>POST company/agents</c> and <c>POST company/chats</c>, with the
/// same bearer link as the other pane clients. A transport failure is <c>Unavailable</c>; nothing is retried, since the server does not
/// deduplicate a chat.
/// </summary>
public sealed class HttpCompanyGrowthClient(HttpClient http, Func<string?> credential) : ICompanyGrowthPort
{
    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpCompanyGrowthClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpCompanyGrowthClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    /// <inheritdoc />
    public async Task<AddAgentOutcome> AddAgentAsync(AddAgentInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var body = new AddAgentBody(
            input.Name,
            input.Prompt,
            string.IsNullOrWhiteSpace(input.Role) ? null : input.Role,
            input.Tools.Count == 0 ? null : [.. input.Tools],
            input.Models.Count == 0 ? null : [.. input.Models]);
        try
        {
            using var request = Authorized(new HttpRequestMessage(HttpMethod.Post, "company/agents")
            {
                Content = JsonContent.Create(body, CompanyGrowthJsonContext.Default.AddAgentBody),
            });
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Created or HttpStatusCode.Accepted:
                    var reply = await response.Content.ReadFromJsonAsync(CompanyGrowthJsonContext.Default.AddAgentReply, cancellationToken).ConfigureAwait(false);
                    if (reply is null)
                    {
                        return new AddAgentOutcome(AddAgentStatus.Unavailable);
                    }

                    return response.StatusCode == HttpStatusCode.Created
                        ? new AddAgentOutcome(AddAgentStatus.Hired, reply.TemplateId, reply.Version, reply.AgentId)
                        : new AddAgentOutcome(AddAgentStatus.AwaitingToolGrant, reply.TemplateId, reply.Version);
                case HttpStatusCode.BadRequest:
                    return new AddAgentOutcome(AddAgentStatus.Invalid);
                case HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized:
                    return new AddAgentOutcome(AddAgentStatus.NotOwner);
                case HttpStatusCode.Conflict:
                    return new AddAgentOutcome(AddAgentStatus.Refused);
                default:
                    return new AddAgentOutcome(AddAgentStatus.Unavailable);
            }
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return new AddAgentOutcome(AddAgentStatus.Unavailable);
        }
    }

    /// <inheritdoc />
    public async Task<OpenChatOutcome> OpenChatAsync(OpenChatInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ids = new List<Guid>();
        foreach (var id in input.AgentIds)
        {
            if (!Guid.TryParse(id, out var parsed))
            {
                return new OpenChatOutcome(OpenChatStatus.Invalid);
            }

            ids.Add(parsed);
        }

        var body = new OpenChatBody(string.IsNullOrWhiteSpace(input.Title) ? null : input.Title, input.Direct ? "dm" : "project", [.. ids]);
        try
        {
            using var request = Authorized(new HttpRequestMessage(HttpMethod.Post, "company/chats")
            {
                Content = JsonContent.Create(body, CompanyGrowthJsonContext.Default.OpenChatBody),
            });
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Created or HttpStatusCode.OK:
                    var reply = await response.Content.ReadFromJsonAsync(CompanyGrowthJsonContext.Default.OpenChatReply, cancellationToken).ConfigureAwait(false);
                    return reply is null
                        ? new OpenChatOutcome(OpenChatStatus.Unavailable)
                        : new OpenChatOutcome(OpenChatStatus.Opened, reply.GcId.ToString("D"), [.. (reply.Added ?? []).Select(a => a.ToString("D"))]);
                case HttpStatusCode.BadRequest:
                    return new OpenChatOutcome(OpenChatStatus.Invalid);
                case HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized:
                    return new OpenChatOutcome(OpenChatStatus.NotOwner);
                case HttpStatusCode.NotFound:
                    return new OpenChatOutcome(OpenChatStatus.AgentNotFound);
                default:
                    return new OpenChatOutcome(OpenChatStatus.Unavailable);
            }
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return new OpenChatOutcome(OpenChatStatus.Unavailable);
        }
    }

    private static bool IsTransport(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested;

    private HttpRequestMessage Authorized(HttpRequestMessage request)
    {
        if (credential() is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }
}
