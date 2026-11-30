using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Support;

namespace Bazaar.Client.Support.Http;

/// <summary>
/// The Support pane's server link (docs/design/77 section 9 and 11.1): the <c>support/*</c> routes over the authenticated connection with
/// the bearer credential. It implements the pane's ports and never throws for a server problem: a refused or failed call comes back as the
/// outcome (403 denied, 404 not found, 400, 409, 422 or 429 refused, anything else or no connection unavailable). A denied thread read is
/// therefore an error outcome, never an empty thread.
/// </summary>
public sealed class HttpSupportClient(HttpClient http, Func<string?> credential) : ISupportPort, IOpenIncidentSource
{
    private static readonly SupportContractsJsonContext _json = SupportContractsJsonContext.Default;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpSupportClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpSupportClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<SupportResult<SupportAccess>> AccessAsync(CancellationToken cancellationToken)
    {
        var (outcome, dto) = await SendAsync(HttpMethod.Get, SupportRoutes.Access, null, _json.SupportAccessDto, cancellationToken).ConfigureAwait(false);
        return Result(outcome, dto, d => new SupportAccess(d.Me, d.IsStaff, d.CanReassign));
    }

    public async ValueTask<SupportResult<IReadOnlyList<TicketSummary>>> ListAsync(CancellationToken cancellationToken)
    {
        var (outcome, rows) = await SendAsync(HttpMethod.Get, SupportRoutes.Tickets, null, _json.TicketSummaryDtoArray, cancellationToken).ConfigureAwait(false);
        return Result(outcome, rows, r => (IReadOnlyList<TicketSummary>)[.. r.Select(Summary)]);
    }

    public async ValueTask<SupportResult<TicketThread>> ThreadAsync(string ticketId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(ticketId);
        var (outcome, dto) = await SendAsync(HttpMethod.Get, SupportRoutes.Ticket(ticketId), null, _json.TicketThreadDto, cancellationToken).ConfigureAwait(false);
        return Result(outcome, dto, d => new TicketThread(
            Summary(d.Ticket),
            [.. d.Messages.Select(Message)],
            [.. d.Links.Select(l => new TicketLinkChip(l.Kind, l.Reference, l.Title, l.CanOpen))]));
    }

    public async ValueTask<SupportResult<TicketSummary>> CreateAsync(NewTicket ticket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var body = new NewTicketDto(CategoryToken(ticket.Category), ticket.Subject, ticket.Body, [.. ticket.Links.Select(l => new TicketLinkRefDto(l.Kind, l.Reference))]);
        var (outcome, dto) = await SendAsync(HttpMethod.Post, SupportRoutes.Tickets, JsonContent.Create(body, _json.NewTicketDto), _json.TicketSummaryDto, cancellationToken).ConfigureAwait(false);
        return Result(outcome, dto, Summary);
    }

    public async ValueTask<SupportResult<TicketMessageLine>> PostAsync(string ticketId, string body, bool internalNote, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(ticketId);
        var content = JsonContent.Create(new PostMessageDto(body, internalNote), _json.PostMessageDto);
        var (outcome, dto) = await SendAsync(HttpMethod.Post, SupportRoutes.Messages(ticketId), content, _json.TicketMessageDto, cancellationToken).ConfigureAwait(false);
        return Result(outcome, dto, Message);
    }

    public async ValueTask<SupportResult<TicketSummary>> ChangeStatusAsync(string ticketId, TicketStatus target, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(ticketId);
        var content = JsonContent.Create(new ChangeStatusDto(StatusToken(target)), _json.ChangeStatusDto);
        var (outcome, dto) = await SendAsync(HttpMethod.Post, SupportRoutes.Status(ticketId), content, _json.TicketSummaryDto, cancellationToken).ConfigureAwait(false);
        return Result(outcome, dto, Summary);
    }

    public async ValueTask<SupportResult<TicketSummary>> AssignAsync(string ticketId, string? assignee, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(ticketId);
        var content = JsonContent.Create(new AssignDto(assignee), _json.AssignDto);
        var (outcome, dto) = await SendAsync(HttpMethod.Post, SupportRoutes.Assign(ticketId), content, _json.TicketSummaryDto, cancellationToken).ConfigureAwait(false);
        return Result(outcome, dto, Summary);
    }

    /// <summary>The open public incidents, or null when the server cannot say (the status module is not installed, or the call failed).</summary>
    public async ValueTask<IReadOnlyList<KnownIncident>?> OpenAsync(CancellationToken cancellationToken)
    {
        var (outcome, rows) = await SendAsync(HttpMethod.Get, SupportRoutes.OpenIncidents, null, _json.KnownIncidentDtoArray, cancellationToken).ConfigureAwait(false);
        return outcome == SupportOutcome.Ok && rows is not null ? [.. rows.Select(r => new KnownIncident(r.Title, r.Phase))] : null;
    }

    private async Task<(SupportOutcome Outcome, T? Value)> SendAsync<T>(
        HttpMethod method, string path, HttpContent? content, JsonTypeInfo<T> info, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            if (_credential() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (OutcomeOf(response.StatusCode), null);
            }

            var value = await response.Content.ReadFromJsonAsync(info, cancellationToken).ConfigureAwait(false);
            return value is null ? (SupportOutcome.Unavailable, null) : (SupportOutcome.Ok, value);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (SupportOutcome.Unavailable, null);
        }
        finally
        {
            content?.Dispose();
        }
    }

    private static SupportOutcome OutcomeOf(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden => SupportOutcome.Denied,
        HttpStatusCode.NotFound => SupportOutcome.NotFound,
        HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.TooManyRequests => SupportOutcome.Refused,
        _ => SupportOutcome.Unavailable,
    };

    private static SupportResult<TOut> Result<TIn, TOut>(SupportOutcome outcome, TIn? value, Func<TIn, TOut> map)
        where TIn : class =>
        outcome == SupportOutcome.Ok && value is not null ? SupportResult.Ok(map(value)) : SupportResult.Of<TOut>(outcome);

    private static TicketSummary Summary(TicketSummaryDto d) => new(
        d.Id, d.Subject, ParseCategory(d.Category), ParseStatus(d.Status), d.CreatedBy, d.AssignedTo, d.CreatedAt, d.UpdatedAt, d.AgentOrigin);

    private static TicketMessageLine Message(TicketMessageDto d) => new(d.Seq, d.Author, d.Internal, d.Body, d.Revision, d.PostedAt);

    private static string StatusToken(TicketStatus status) => status switch
    {
        TicketStatus.Open => SupportTokens.Open,
        TicketStatus.InProgress => SupportTokens.InProgress,
        TicketStatus.Resolved => SupportTokens.Resolved,
        _ => SupportTokens.Closed,
    };

    private static TicketStatus ParseStatus(string token) => token switch
    {
        SupportTokens.Open => TicketStatus.Open,
        SupportTokens.InProgress => TicketStatus.InProgress,
        SupportTokens.Resolved => TicketStatus.Resolved,
        _ => TicketStatus.Closed,
    };

    private static string CategoryToken(TicketCategory category) => category switch
    {
        TicketCategory.Problem => SupportTokens.Problem,
        TicketCategory.Question => SupportTokens.Question,
        TicketCategory.AccessRequest => SupportTokens.AccessRequest,
        TicketCategory.PlatformProblem => SupportTokens.PlatformProblem,
        _ => SupportTokens.Feedback,
    };

    private static TicketCategory ParseCategory(string token) => token switch
    {
        SupportTokens.Problem => TicketCategory.Problem,
        SupportTokens.Question => TicketCategory.Question,
        SupportTokens.AccessRequest => TicketCategory.AccessRequest,
        SupportTokens.PlatformProblem => TicketCategory.PlatformProblem,
        _ => TicketCategory.Feedback,
    };
}
