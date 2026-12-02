using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Reimport;

namespace Bazaar.Client.Reimport.Http;

/// <summary>
/// The re-import pane's server link (docs/design/76 sections 6.7 and 7): the <c>/api/reimport/v1</c> routes over the authenticated
/// connection with the bearer credential. It implements <see cref="IReimportPort"/> and never throws for a server problem. Every server
/// reply carries a <see cref="ReimportReplyDto"/> body, also on a refusal, so the outcome comes from the body; a missing or unreadable body
/// falls back to the status (403 denied, 404 not found, anything else unavailable). A stale or refused reply carries the fresh session so
/// the pane shows the new ours.
/// </summary>
public sealed class HttpReimportClient(HttpClient http, Func<string?> credential) : IReimportPort
{
    private static readonly ReimportJsonContext _json = ReimportJsonContext.Default;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    // The decide route is nested under the session but the port names only the conflict, so the client remembers which session
    // each conflict it has shown belongs to.
    private readonly ConcurrentDictionary<Guid, Guid> _sessionOfConflict = new();

    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpReimportClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpReimportClient(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<ReimportResult<IReadOnlyList<SessionInfo>>> OpenSessionsAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync(HttpMethod.Get, ReimportRoutes.Sessions, null, cancellationToken).ConfigureAwait(false);
        return Result<IReadOnlyList<SessionInfo>>(reply, r => r.Sessions is null ? null : [.. r.Sessions.Select(Info)]);
    }

    public async ValueTask<ReimportResult<SessionView>> GetAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(HttpMethod.Get, ReimportRoutes.Session(sessionId), null, cancellationToken).ConfigureAwait(false);
        return Result(reply, View);
    }

    public async ValueTask<ReimportResult<SessionView>> DecideAsync(Guid conflictId, ConflictChoice choice, string? manualValue, string? observedOurs, CancellationToken cancellationToken)
    {
        var sessionId = await SessionOfAsync(conflictId, cancellationToken).ConfigureAwait(false);
        if (sessionId is null)
        {
            return ReimportResult.Of<SessionView>(ReimportOutcome.NotFound);
        }

        var content = JsonContent.Create(new DecideRequestDto(ChoiceToken(choice), manualValue, observedOurs), _json.DecideRequestDto);
        var reply = await SendAsync(HttpMethod.Post, ReimportRoutes.Decide(sessionId.Value, conflictId), content, cancellationToken).ConfigureAwait(false);
        return Result(reply, View);
    }

    public async ValueTask<ReimportResult<SessionView>> DecideGroupAsync(Guid sessionId, string groupKey, ConflictChoice choice, IReadOnlyCollection<Guid> reviewedConflictIds, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(groupKey);
        ArgumentNullException.ThrowIfNull(reviewedConflictIds);
        if (choice == ConflictChoice.ManualValue)
        {
            return ReimportResult.Of<SessionView>(ReimportOutcome.Refused);
        }

        var content = JsonContent.Create(new GroupDecideRequestDto(groupKey, groupKey, ChoiceToken(choice), [.. reviewedConflictIds]), _json.GroupDecideRequestDto);
        var reply = await SendAsync(HttpMethod.Post, ReimportRoutes.DecideGroup(sessionId), content, cancellationToken).ConfigureAwait(false);
        return Result(reply, View);
    }

    public async ValueTask<ReimportResult<SessionView>> CommitAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(HttpMethod.Post, ReimportRoutes.Commit(sessionId), null, cancellationToken).ConfigureAwait(false);
        return Result(reply, View);
    }

    private async Task<Guid?> SessionOfAsync(Guid conflictId, CancellationToken cancellationToken)
    {
        if (_sessionOfConflict.TryGetValue(conflictId, out var known))
        {
            return known;
        }

        // Not seen through this client yet (a pane resumed from an earlier run): look through the open sessions.
        var open = await SendAsync(HttpMethod.Get, ReimportRoutes.Sessions, null, cancellationToken).ConfigureAwait(false);
        foreach (var session in open.Body?.Sessions ?? [])
        {
            await SendAsync(HttpMethod.Get, ReimportRoutes.Session(session.SessionId), null, cancellationToken).ConfigureAwait(false);
        }

        return _sessionOfConflict.TryGetValue(conflictId, out var found) ? found : null;
    }

    private sealed record Reply(ReimportOutcome Outcome, ReimportReplyDto? Body);

    private async Task<Reply> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            if (_credential() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            ReimportReplyDto? body = null;
            try
            {
                body = await response.Content.ReadFromJsonAsync(_json.ReimportReplyDto, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // Not a re-import reply (a proxy page, say): the status decides below.
            }

            if (body?.View is { } view)
            {
                Remember(view);
            }

            return new Reply(body is null ? FromStatus(response.StatusCode) : FromName(body.Outcome), body);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new Reply(ReimportOutcome.Unavailable, null);
        }
        finally
        {
            content?.Dispose();
        }
    }

    private void Remember(ReimportSessionViewDto view)
    {
        foreach (var conflict in view.Conflicts)
        {
            _sessionOfConflict[conflict.ConflictId] = view.Session.SessionId;
        }
    }

    private static ReimportOutcome FromName(string name) => name switch
    {
        ReimportOutcomes.Ok => ReimportOutcome.Ok,
        ReimportOutcomes.Denied => ReimportOutcome.Denied,
        ReimportOutcomes.NotFound => ReimportOutcome.NotFound,
        ReimportOutcomes.Stale => ReimportOutcome.Stale,
        ReimportOutcomes.Refused => ReimportOutcome.Refused,
        _ => ReimportOutcome.Unavailable,
    };

    private static ReimportOutcome FromStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden => ReimportOutcome.Denied,
        HttpStatusCode.NotFound => ReimportOutcome.NotFound,
        _ => ReimportOutcome.Unavailable,
    };

    private static ReimportResult<T> Result<T>(Reply reply, Func<ReimportReplyDto, T?> map)
        where T : class
    {
        var value = reply.Body is null ? null : map(reply.Body);

        // A reply that says ok but has no payload is a server problem, not a success.
        if (reply.Outcome == ReimportOutcome.Ok)
        {
            return value is null ? ReimportResult.Of<T>(ReimportOutcome.Unavailable) : ReimportResult.Ok(value);
        }

        // Stale and refused replies carry the fresh session, so the pane can show the new ours.
        return ReimportResult.Of(reply.Outcome, reply.Outcome is ReimportOutcome.Stale or ReimportOutcome.Refused ? value : null);
    }

    private static SessionView? View(ReimportReplyDto reply) =>
        reply.View is { } v ? new SessionView(Info(v.Session), [.. v.Conflicts.Select(Conflict)]) : null;

    private static SessionInfo Info(ReimportSessionDto s) => new(s.SessionId, s.Label, s.State, s.FieldsApplied, s.ConflictsTotal, s.ConflictsOpen, s.ExpiresAt);

    private static ConflictItem Conflict(ReimportConflictDto c) => new(
        c.ConflictId, c.TargetKind, c.TargetId, c.Field, c.Base, c.Ours, c.Theirs, c.GroupKey, ParseState(c.State), ParseChoice(c.Choice), c.ManualValue);

    // A state the client does not know is treated as open, so a person still decides it.
    private static ConflictState ParseState(string token) => token switch
    {
        "resolved" => ConflictState.Resolved,
        "stale" => ConflictState.Stale,
        _ => ConflictState.Open,
    };

    private static ConflictChoice? ParseChoice(string? token) => token switch
    {
        "take_theirs" => ConflictChoice.TakeTheirs,
        "keep_ours" => ConflictChoice.KeepOurs,
        "manual_value" => ConflictChoice.ManualValue,
        _ => null,
    };

    private static string ChoiceToken(ConflictChoice choice) => choice switch
    {
        ConflictChoice.TakeTheirs => "take_theirs",
        ConflictChoice.KeepOurs => "keep_ours",
        _ => "manual_value",
    };
}
