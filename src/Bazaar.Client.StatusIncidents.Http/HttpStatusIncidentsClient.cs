using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.StatusIncidents;

namespace Bazaar.Client.StatusIncidents.Http;

/// <summary>
/// The StatusIncidents pane's server link (docs/design/77 sections 6, 7 and 11.2): the <c>status/*</c> authoring routes over the
/// authenticated connection with the bearer credential. It implements the pane's port and never throws for a server problem. The outcome
/// follows the status: 403 denied, 404 not found, 202 approval pending, 422 lint blocked (with the rule names), 400 or 409 invalid
/// (a 409 is also how the server says the preview hash is stale), anything else or no connection unavailable.
/// </summary>
public sealed class HttpStatusIncidentsClient(HttpClient http, Func<string?> credential) : IStatusIncidentsPort
{
    private static readonly StatusIncidentsContractsJsonContext _json = StatusIncidentsContractsJsonContext.Default;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpStatusIncidentsClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpStatusIncidentsClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<StatusResult<StatusOverview>> OverviewAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync(HttpMethod.Get, StatusRoutes.Overview, null, _json.StatusOverviewDto, cancellationToken).ConfigureAwait(false);
        return Result(reply, Overview);
    }

    public async ValueTask<StatusResult<LintReport>> LintAsync(Guid incidentId, string message, CancellationToken cancellationToken)
    {
        var content = JsonContent.Create(new LintRequestDto(message), _json.LintRequestDto);
        var reply = await SendAsync(HttpMethod.Post, StatusRoutes.Lint(incidentId), content, _json.LintReportDto, cancellationToken).ConfigureAwait(false);
        return Result(reply, d => new LintReport(d.Passed, d.Rules));
    }

    public async ValueTask<StatusResult<DraftIncident>> SaveUpdateAsync(Guid incidentId, int seq, PhaseKind phase, string message, CancellationToken cancellationToken)
    {
        var content = JsonContent.Create(new SaveUpdateDto(PhaseToken(phase), message), _json.SaveUpdateDto);
        var reply = await SendAsync(HttpMethod.Put, StatusRoutes.Update(incidentId, seq), content, _json.DraftIncidentDto, cancellationToken).ConfigureAwait(false);
        return Result(reply, Draft);
    }

    public async ValueTask<StatusResult<PublishPreview>> PreviewAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(HttpMethod.Get, StatusRoutes.Preview(incidentId), null, _json.PublishPreviewDto, cancellationToken).ConfigureAwait(false);
        return Result(reply, d => new PublishPreview(
            d.IncidentId, d.ContentHash, d.PublicText, [.. d.Diff.Select(l => new DiffLine(l.Kind.Length == 1 ? l.Kind[0] : ' ', l.Text))], d.GeneratedAt, d.ValidUntil));
    }

    public async ValueTask<StatusResult<DraftIncident>> PublishAsync(Guid incidentId, string contentHash, CancellationToken cancellationToken)
    {
        var content = JsonContent.Create(new PublishRequestDto(contentHash), _json.PublishRequestDto);
        var reply = await SendAsync(HttpMethod.Post, StatusRoutes.Publish(incidentId), content, _json.DraftIncidentDto, cancellationToken).ConfigureAwait(false);
        return Result(reply, Draft);
    }

    private sealed record Reply<T>(StatusOutcome Outcome, T? Value, IReadOnlyList<string>? Rules)
        where T : class;

    private async Task<Reply<T>> SendAsync<T>(HttpMethod method, string path, HttpContent? content, JsonTypeInfo<T> info, CancellationToken cancellationToken)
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
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var value = await response.Content.ReadFromJsonAsync(info, cancellationToken).ConfigureAwait(false);
                return value is null ? new Reply<T>(StatusOutcome.Unavailable, null, null) : new Reply<T>(StatusOutcome.Ok, value, null);
            }

            var rules = response.StatusCode == HttpStatusCode.UnprocessableEntity ? await ReadRulesAsync(response, cancellationToken).ConfigureAwait(false) : null;
            return new Reply<T>(OutcomeOf(response.StatusCode), null, rules);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new Reply<T>(StatusOutcome.Unavailable, null, null);
        }
        finally
        {
            content?.Dispose();
        }
    }

    private static async Task<IReadOnlyList<string>?> ReadRulesAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync(_json.StatusErrorDto, cancellationToken).ConfigureAwait(false);
            return error?.Rules;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static StatusOutcome OutcomeOf(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden => StatusOutcome.Denied,
        HttpStatusCode.NotFound => StatusOutcome.NotFound,
        HttpStatusCode.Accepted => StatusOutcome.ApprovalPending,
        HttpStatusCode.UnprocessableEntity => StatusOutcome.LintBlocked,
        HttpStatusCode.BadRequest or HttpStatusCode.Conflict => StatusOutcome.Invalid,
        _ => StatusOutcome.Unavailable,
    };

    private static StatusResult<TOut> Result<TIn, TOut>(Reply<TIn> reply, Func<TIn, TOut> map)
        where TIn : class =>
        reply.Outcome == StatusOutcome.Ok && reply.Value is not null ? StatusResult.Ok(map(reply.Value)) : StatusResult.Of<TOut>(reply.Outcome, reply.Rules);

    private static StatusOverview Overview(StatusOverviewDto d) => new(
        [.. d.Components.Select(c => new ComponentLine(c.Id, c.Name, ParseState(c.State), c.Reason, c.Overridden))],
        [.. d.Drafts.Select(Draft)],
        [.. d.Maintenance.Select(m => new MaintenanceLine(m.Id, m.Title, m.StartsAt, m.EndsAt, m.ComponentNames))],
        [.. d.Sinks.Select(s => new SinkFreshness(s.SinkId, s.LastSuccessAt, s.ConsecutiveFailures, s.LastErrorCode, s.RetainsHistory))],
        new StatusRights(d.Rights.CanDraft, d.Rights.CanPublish, d.Rights.CanManageComponents),
        TimeSpan.FromSeconds(d.SnapshotValidForSeconds));

    private static DraftIncident Draft(DraftIncidentDto d) => new(
        d.Id, d.Title, ParseOrigin(d.Origin), d.ComponentNames, [.. d.Updates.Select(u => new DraftUpdate(u.Seq, ParsePhase(u.Phase), u.Message))]);

    private static ComponentStateKind ParseState(string token) => token switch
    {
        StatusTokens.Operational => ComponentStateKind.Operational,
        StatusTokens.Degraded => ComponentStateKind.Degraded,
        StatusTokens.Outage => ComponentStateKind.Outage,
        // Anything the client does not know is shown as degraded, never as operational (doc 77 section 8.2).
        StatusTokens.Maintenance => ComponentStateKind.Maintenance,
        _ => ComponentStateKind.Degraded,
    };

    private static PhaseKind ParsePhase(string token) => token switch
    {
        StatusTokens.Investigating => PhaseKind.Investigating,
        StatusTokens.Identified => PhaseKind.Identified,
        StatusTokens.Monitoring => PhaseKind.Monitoring,
        _ => PhaseKind.Resolved,
    };

    private static string PhaseToken(PhaseKind phase) => phase switch
    {
        PhaseKind.Investigating => StatusTokens.Investigating,
        PhaseKind.Identified => StatusTokens.Identified,
        PhaseKind.Monitoring => StatusTokens.Monitoring,
        _ => StatusTokens.Resolved,
    };

    private static DraftOrigin ParseOrigin(string token) => token switch
    {
        StatusTokens.OriginAgent => DraftOrigin.Agent,
        StatusTokens.OriginKodoSuggestion => DraftOrigin.KodoSuggestion,
        StatusTokens.OriginPolicy => DraftOrigin.Policy,
        _ => DraftOrigin.User,
    };
}
