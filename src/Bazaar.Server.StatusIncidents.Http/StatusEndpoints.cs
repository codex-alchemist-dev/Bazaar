using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Contracts.StatusIncidents;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Http;

/// <summary>
/// The StatusIncidents pane's routes (docs/design/77 sections 6, 7 and 11.2). The routes only map the wire to the module: authoring and
/// publishing go through <see cref="IIncidentService"/>, which holds every rule (capability, linter at authoring and again at publish,
/// the approval gate, immutable published text, audit before state change). The route layer adds: only a <c>user</c> (the owner or a human
/// member) reaches any route, so an agent, service or system caller is refused whatever the setting for agent drafts says; a caller
/// needs a status capability to read anything; drafts, sinks and maintenance drafts are returned only to those who hold the capability
/// for them; errors are data (<see cref="StatusErrorDto"/>); and publish refuses a content hash that no longer matches the draft, so a
/// person publishes exactly the text they previewed.
/// </summary>
public static class StatusEndpoints
{
    private const int _maxBodyBytes = 64 * 1024;
    private const int _maxMessageChars = 4000;

    /// <summary>
    /// Maps the routes behind the host's own guard (<c>HttpCallerGuard.Guarded</c>: plaintext refusal, bearer check, rate bucket), which runs
    /// the route with the signed-in principal. Services are looked up per request, so a missing or unbound one answers 503.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarStatusIncidentRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(StatusRoutes.Overview, Route(guard, OverviewAsync));
        routes.MapGet(StatusRoutes.Maintenance, Route(guard, MaintenanceAsync));
        routes.MapPost(StatusRoutes.LintTemplate, Route(guard, LintAsync));
        routes.MapPut(StatusRoutes.UpdateTemplate, Route(guard, SaveUpdateAsync));
        routes.MapGet(StatusRoutes.PreviewTemplate, Route(guard, PreviewAsync));
        routes.MapPost(StatusRoutes.PublishTemplate, Route(guard, PublishAsync));
        return routes;
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, Principal, Task<IResult>> run) =>
        async http => await (await guard(http, async (h, caller) =>
        {
            // The pane is for staff: the owner or a human member. Agents, services and the system have no route here.
            if (caller.Kind is not ("owner" or "human"))
            {
                return Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied);
            }

            try
            {
                return await run(h, Principal.User(caller.Id.ToString("N"))).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // A port with no production binding (for example no incident store) throws on resolve: the route is not available.
                return Error(StatusCodes.Status503ServiceUnavailable, StatusTokens.ErrorUnavailable);
            }
        }).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    /// <summary>What the caller may do, from the capabilities the module defines.</summary>
    private sealed record Access(bool View, bool Draft, bool Publish, bool Manage, bool Sinks);

    private static async Task<Access> AccessOfAsync(IStatusCapabilityChecker caps, Principal actor, CancellationToken ct)
    {
        var view = await caps.HasAsync(actor, StatusCapabilities.View, ct).ConfigureAwait(false);
        var draft = await caps.HasAsync(actor, StatusCapabilities.IncidentDraft, ct).ConfigureAwait(false);
        var publish = await caps.HasAsync(actor, StatusCapabilities.IncidentPublish, ct).ConfigureAwait(false);
        var manage = await caps.HasAsync(actor, StatusCapabilities.ComponentManage, ct).ConfigureAwait(false);
        var sinkManage = await caps.HasAsync(actor, StatusCapabilities.SinkManage, ct).ConfigureAwait(false);
        var settings = await caps.HasAsync(actor, StatusCapabilities.Settings, ct).ConfigureAwait(false);
        return new Access(view || draft || publish || manage || sinkManage || settings, draft || publish, publish, manage, publish || sinkManage || settings);
    }

    private static async Task<IResult> OverviewAsync(HttpContext http, Principal actor)
    {
        var sp = http.RequestServices;
        if (sp.GetService<IStatusCapabilityChecker>() is not { } caps
            || sp.GetService<IStatusIncidentStore>() is not { } incidents
            || sp.GetService<IStatusComponentStore>() is not { } components
            || sp.GetService<IStatusSnapshotStore>() is not { } snapshots
            || sp.GetService<IStatusOptionsProvider>() is not { } options
            || sp.GetService<ComponentAggregator>() is not { } aggregator)
        {
            return Unavailable();
        }

        var ct = http.RequestAborted;
        var access = await AccessOfAsync(caps, actor, ct).ConfigureAwait(false);
        if (!access.View)
        {
            return Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied);
        }

        var names = (await components.ListComponentsAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.DisplayName, StringComparer.Ordinal);

        // Evaluating records the minute sample, as the heartbeat does; the first sample of a bucket wins, so a read never disagrees with the page.
        var aggregated = await aggregator.EvaluateAsync(ct).ConfigureAwait(false);
        var lines = aggregated
            .Select(a => new ComponentLineDto(a.Component.Id, a.Component.DisplayName, StatusTokenMap.State(a.State), a.Reason, a.Reason == ComponentAggregator.OverrideReason))
            .ToArray();

        var drafts = new List<DraftIncidentDto>();
        if (access.Draft)
        {
            foreach (var incident in (await incidents.ListIncidentsAsync(ct).ConfigureAwait(false)).Where(DraftView.IsLive))
            {
                var pending = DraftView.Pending(await incidents.ListUpdatesAsync(incident.Id, ct).ConfigureAwait(false));
                if (pending.Count > 0)
                {
                    drafts.Add(DraftView.ToDto(incident, pending, names));
                }
            }
        }

        var sinks = new List<SinkFreshnessDto>();
        if (access.Sinks)
        {
            foreach (var sink in sp.GetServices<IStatusSink>().Where(s => options.Current.EnabledSinks.Contains(s.Id)).OrderBy(s => s.Id, StringComparer.Ordinal))
            {
                var state = await snapshots.GetSinkStateAsync(sink.Id, ct).ConfigureAwait(false);
                sinks.Add(new SinkFreshnessDto(sink.Id, state?.LastSuccessAt, state?.ConsecutiveFailures ?? 0, state?.LastErrorCode, sink.Capabilities.RetainsHistory));
            }
        }

        var overview = new StatusOverviewDto(
            lines,
            [.. drafts],
            await MaintenanceLinesAsync(incidents, names, access.Draft, ct).ConfigureAwait(false),
            [.. sinks],
            new StatusRightsDto(access.Draft, access.Publish, access.Manage),
            options.Current.ValidForSeconds);
        return Results.Json(overview, StatusIncidentsContractsJsonContext.Default.StatusOverviewDto);
    }

    private static async Task<IResult> MaintenanceAsync(HttpContext http, Principal actor)
    {
        var sp = http.RequestServices;
        if (sp.GetService<IStatusCapabilityChecker>() is not { } caps
            || sp.GetService<IStatusIncidentStore>() is not { } incidents
            || sp.GetService<IStatusComponentStore>() is not { } components)
        {
            return Unavailable();
        }

        var ct = http.RequestAborted;
        var access = await AccessOfAsync(caps, actor, ct).ConfigureAwait(false);
        if (!access.View)
        {
            return Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied);
        }

        var names = (await components.ListComponentsAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.DisplayName, StringComparer.Ordinal);
        return Results.Json(await MaintenanceLinesAsync(incidents, names, access.Draft, ct).ConfigureAwait(false), StatusIncidentsContractsJsonContext.Default.MaintenanceLineDtoArray);
    }

    /// <summary>Published windows for everyone who may read; drafts only for those who may author. A cancelled window is not listed.</summary>
    private static async Task<MaintenanceLineDto[]> MaintenanceLinesAsync(
        IStatusIncidentStore incidents, Dictionary<string, string> names, bool includeDrafts, CancellationToken ct) =>
        [
            .. (await incidents.ListMaintenanceAsync(ct).ConfigureAwait(false))
                .Where(m => m.State == MaintenanceState.Published || (includeDrafts && m.State == MaintenanceState.Draft))
                .OrderBy(m => m.StartsAt)
                .Select(m => new MaintenanceLineDto(m.Id, m.Title, m.StartsAt, m.EndsAt, [.. m.ComponentIds.Select(id => names.TryGetValue(id, out var n) ? n : id)])),
        ];

    /// <summary>The live lint (doc 77 section 5 layer 2): the server's linter is the only one. A blocked text is audited by rule name, never the text.</summary>
    private static async Task<IResult> LintAsync(HttpContext http, Principal actor)
    {
        var sp = http.RequestServices;
        if (sp.GetService<IStatusCapabilityChecker>() is not { } caps
            || sp.GetService<IStatusIncidentStore>() is not { } incidents
            || sp.GetService<IPublicTextLinter>() is not { } linter)
        {
            return Unavailable();
        }

        var ct = http.RequestAborted;
        if (!(await AccessOfAsync(caps, actor, ct).ConfigureAwait(false)).Draft)
        {
            return Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied);
        }

        if (!TryIncidentId(http, out var id) || await incidents.GetIncidentAsync(id, ct).ConfigureAwait(false) is null)
        {
            return NotFound();
        }

        var dto = await ReadAsync(http, StatusIncidentsContractsJsonContext.Default.LintRequestDto).ConfigureAwait(false);
        if (dto is null || string.IsNullOrWhiteSpace(dto.Message) || dto.Message.Length > _maxMessageChars)
        {
            return Error(StatusCodes.Status400BadRequest, StatusTokens.ErrorInvalid);
        }

        var rules = await LintRulesAsync([dto.Message], linter, ct).ConfigureAwait(false);
        if (rules.Length > 0 && sp.GetService<StatusAudit>() is { } audit)
        {
            await audit.AppendAsync(StatusAuditKinds.LintBlocked, actor, new Dictionary<string, string>
            {
                ["stage"] = "live",
                ["rules"] = string.Join(",", rules),
            }, ct).ConfigureAwait(false);
        }

        return Results.Json(new LintReportDto(rules.Length == 0, rules), StatusIncidentsContractsJsonContext.Default.LintReportDto);
    }

    /// <summary>The broken rule names, sorted. A deny set that cannot load is a failed lint with its own rule name, never a pass.</summary>
    private static async Task<string[]> LintRulesAsync(IEnumerable<string> texts, IPublicTextLinter linter, CancellationToken ct)
    {
        var rules = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            var lint = await linter.LintAsync(text, ct).ConfigureAwait(false);
            foreach (var violation in lint.Violations)
            {
                rules.Add(violation.Rule);
            }

            if (!lint.Passed && lint.Violations.Count == 0)
            {
                rules.Add(LintRules.DenySetUnavailable);
            }
        }

        return [.. rules];
    }

    /// <summary>
    /// Saves a draft update. An existing draft update is edited (a new revision; its phase stays, since the service keeps it and a published
    /// update cannot change); the next free seq adds an update; any other seq is refused.
    /// </summary>
    private static async Task<IResult> SaveUpdateAsync(HttpContext http, Principal actor)
    {
        var sp = http.RequestServices;
        if (sp.GetService<IStatusCapabilityChecker>() is not { } caps
            || sp.GetService<IStatusIncidentStore>() is not { } incidents
            || sp.GetService<IStatusComponentStore>() is not { } components
            || sp.GetService<IIncidentService>() is not { } service)
        {
            return Unavailable();
        }

        var ct = http.RequestAborted;
        if (!(await AccessOfAsync(caps, actor, ct).ConfigureAwait(false)).Draft)
        {
            return Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied);
        }

        if (!TryIncidentId(http, out var id) || !int.TryParse(http.Request.RouteValues["seq"]?.ToString(), out var seq))
        {
            return NotFound();
        }

        var dto = await ReadAsync(http, StatusIncidentsContractsJsonContext.Default.SaveUpdateDto).ConfigureAwait(false);
        if (dto is null || !StatusTokenMap.TryParsePhase(dto.Phase, out var phase) || string.IsNullOrWhiteSpace(dto.Message) || dto.Message.Length > _maxMessageChars)
        {
            return Error(StatusCodes.Status400BadRequest, StatusTokens.ErrorInvalid);
        }

        var incident = await incidents.GetIncidentAsync(id, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return NotFound();
        }

        var rows = await incidents.ListUpdatesAsync(id, ct).ConfigureAwait(false);
        var existing = DraftView.Latest(rows).FirstOrDefault(r => r.Seq == seq);
        IncidentResult result;
        if (existing is not null)
        {
            if (existing.Phase != phase)
            {
                return Error(StatusCodes.Status400BadRequest, StatusTokens.ErrorInvalid);
            }

            result = await service.EditDraftUpdateAsync(id, seq, dto.Message, actor, ct).ConfigureAwait(false);
        }
        else if (seq == (rows.Count == 0 ? 0 : rows.Max(r => r.Seq)) + 1)
        {
            result = await service.AddUpdateAsync(id, phase, dto.Message, actor, ct).ConfigureAwait(false);
        }
        else
        {
            return Error(StatusCodes.Status400BadRequest, StatusTokens.ErrorInvalid);
        }

        if (!result.IsOk)
        {
            return Failure(result);
        }

        var names = (await components.ListComponentsAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.DisplayName, StringComparer.Ordinal);
        var pending = DraftView.Pending(await incidents.ListUpdatesAsync(id, ct).ConfigureAwait(false));
        return Results.Json(DraftView.ToDto(incident, pending, names), StatusIncidentsContractsJsonContext.Default.DraftIncidentDto);
    }

    /// <summary>
    /// The exact public text of the draft, its hash and the diff from what is public now. The text is linted first: a draft the linter
    /// would block at publish is shown as blocked here, with the rule names, so the person fixes it before asking for approval.
    /// </summary>
    private static async Task<IResult> PreviewAsync(HttpContext http, Principal actor)
    {
        var sp = http.RequestServices;
        if (sp.GetService<IStatusCapabilityChecker>() is not { } caps
            || sp.GetService<IStatusIncidentStore>() is not { } incidents
            || sp.GetService<IPublicTextLinter>() is not { } linter
            || sp.GetService<IStatusOptionsProvider>() is not { } options)
        {
            return Unavailable();
        }

        var ct = http.RequestAborted;
        if (!(await AccessOfAsync(caps, actor, ct).ConfigureAwait(false)).Draft)
        {
            return Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied);
        }

        if (!TryIncidentId(http, out var id) || await incidents.GetIncidentAsync(id, ct).ConfigureAwait(false) is not { } incident)
        {
            return NotFound();
        }

        var rows = await incidents.ListUpdatesAsync(id, ct).ConfigureAwait(false);
        var pending = DraftView.Pending(rows);
        if (!DraftView.IsLive(incident) || pending.Count == 0)
        {
            return Error(StatusCodes.Status409Conflict, StatusTokens.ErrorInvalid);
        }

        var rules = await LintRulesAsync([incident.Title, .. pending.Select(p => p.Message)], linter, ct).ConfigureAwait(false);
        if (rules.Length > 0)
        {
            return Results.Json(new StatusErrorDto(StatusTokens.ErrorLintBlocked, rules), StatusIncidentsContractsJsonContext.Default.StatusErrorDto, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var now = (sp.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var (text, diff) = DraftView.Render(incident, rows);
        var preview = new PublishPreviewDto(id, DraftView.ContentHash(incident, pending), text, diff, now, now.AddSeconds(options.Current.ValidForSeconds));
        return Results.Json(preview, StatusIncidentsContractsJsonContext.Default.PublishPreviewDto);
    }

    /// <summary>
    /// Publishes the draft if the hash matches what is stored now. The capability is checked before the hash, so a caller who may not
    /// publish learns nothing about the draft. The service then lints again, asks the approval gate and audits.
    /// </summary>
    private static async Task<IResult> PublishAsync(HttpContext http, Principal actor)
    {
        var sp = http.RequestServices;
        if (sp.GetService<IStatusCapabilityChecker>() is not { } caps
            || sp.GetService<IStatusIncidentStore>() is not { } incidents
            || sp.GetService<IStatusComponentStore>() is not { } components
            || sp.GetService<IIncidentService>() is not { } service)
        {
            return Unavailable();
        }

        var ct = http.RequestAborted;
        if (!(await AccessOfAsync(caps, actor, ct).ConfigureAwait(false)).Publish)
        {
            return Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied);
        }

        if (!TryIncidentId(http, out var id) || await incidents.GetIncidentAsync(id, ct).ConfigureAwait(false) is not { } incident)
        {
            return NotFound();
        }

        var dto = await ReadAsync(http, StatusIncidentsContractsJsonContext.Default.PublishRequestDto).ConfigureAwait(false);
        if (dto is null || string.IsNullOrWhiteSpace(dto.ContentHash))
        {
            return Error(StatusCodes.Status400BadRequest, StatusTokens.ErrorInvalid);
        }

        var pending = DraftView.Pending(await incidents.ListUpdatesAsync(id, ct).ConfigureAwait(false));
        var current = DraftView.ContentHash(incident, pending);
        if (pending.Count == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(current), Encoding.ASCII.GetBytes(dto.ContentHash.Trim().ToLowerInvariant())))
        {
            // The draft changed after the preview, or there is nothing to publish: nothing goes out, and the person previews again.
            return Error(StatusCodes.Status409Conflict, StatusTokens.ErrorStalePreview);
        }

        var result = await service.PublishAsync(id, actor, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Failure(result);
        }

        var names = (await components.ListComponentsAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.DisplayName, StringComparer.Ordinal);
        return Results.Json(DraftView.ToDto(result.Incident ?? incident, pending, names), StatusIncidentsContractsJsonContext.Default.DraftIncidentDto);
    }

    private static bool TryIncidentId(HttpContext http, out Guid id) => Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out id);

    private static async Task<T?> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> info)
        where T : class
    {
        if (http.Request.ContentLength is > _maxBodyBytes)
        {
            return null;
        }

        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (limited.Length + read > _maxBodyBytes)
                {
                    return null;
                }

                limited.Write(buffer, 0, read);
            }

            limited.Position = 0;
            return await JsonSerializer.DeserializeAsync(limited, info, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult NotFound() => Error(StatusCodes.Status404NotFound, StatusTokens.ErrorNotFound);

    private static IResult Unavailable() => Error(StatusCodes.Status503ServiceUnavailable, StatusTokens.ErrorUnavailable);

    private static IResult Error(int status, string token, string[]? rules = null) =>
        Results.Json(new StatusErrorDto(token, rules), StatusIncidentsContractsJsonContext.Default.StatusErrorDto, statusCode: status);

    /// <summary>A refused authoring call, as data. 202 means the owner's approval is pending: nothing went out.</summary>
    private static IResult Failure(IncidentResult result) => result.Outcome switch
    {
        IncidentOutcome.Denied => Error(StatusCodes.Status403Forbidden, StatusTokens.ErrorDenied),
        IncidentOutcome.LintBlocked => Error(StatusCodes.Status422UnprocessableEntity, StatusTokens.ErrorLintBlocked, [.. result.Rules ?? []]),
        IncidentOutcome.ApprovalPending => Error(StatusCodes.Status202Accepted, StatusTokens.ErrorApprovalPending),
        IncidentOutcome.NotFound => NotFound(),
        IncidentOutcome.Invalid => Error(StatusCodes.Status409Conflict, StatusTokens.ErrorInvalid),
        _ => Unavailable(),
    };
}
