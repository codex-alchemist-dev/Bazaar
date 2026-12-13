using Bazaar.Contracts;
using Bazaar.Server.Providers;
using Bazaar.Server.Status;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Status.Http;

/// <summary>
/// The GET-only status listener (doc 03). <c>/health/live</c> says the process is up; <c>/health/ready</c> says every readiness check passes.
/// <c>/status</c> is a minimal version, uptime and provider report; the full format belongs to docs 02 and 23. There is no <c>/healthz</c>.
/// Output never carries chat, Vault text or secret values.
/// </summary>
public static class StatusEndpoints
{
    public static IEndpointRouteBuilder MapBazaarStatus(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/health/live", () => Results.Text("live"));

        routes.MapGet("/health/ready", async ([FromServices] IHostStartState state, IEnumerable<IReadinessCheck> checks, IOptions<BazaarStatusOptions> options, CancellationToken ct) =>
        {
            var results = new List<ReadinessResult> { new("startup", state.Started, state.Started ? null : "starting") };
            if (state.Started)
            {
                foreach (var check in checks)
                {
                    results.Add(await RunCheckAsync(check, options.Value.ReadinessCheckTimeout, ct));
                }
            }

            var ready = results.All(r => r.Ok);
            return Results.Json(new { ready, checks = results.Select(r => new { name = r.Name, ok = r.Ok, detail = r.Detail }) },
                statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });

        routes.MapGet("/status", ([FromServices] IHostStartState state, [FromServices] ProviderCapabilityReport providers, HttpContext http) =>
        {
            var report = new
            {
                version = ProductVersion.Informational,
                codename = ProductVersion.CurrentCodename,
                started_at = state.StartedAt,
                uptime_seconds = (long)state.Uptime.TotalSeconds,
                providers = providers.Lines,
            };

            // Doc 02: JSON, plus a minimal HTML view of the same JSON. A browser (Accept: text/html) gets the page; anything else gets JSON.
            return WantsHtml(http.Request)
                ? Results.Content(StatusPage.Render(report.version, report.codename, report.started_at, report.uptime_seconds, report.providers), "text/html; charset=utf-8")
                : Results.Json(report);
        });

        return routes;
    }

    /// <summary>
    /// Runs one check with a deadline. A frozen database (chaos: SIGSTOP on Postgres) used to hang the probe until the caller gave up,
    /// so an orchestrator saw a timeout instead of a clean 503. A check that overruns is reported not ready.
    /// </summary>
    private static async Task<ReadinessResult> RunCheckAsync(IReadinessCheck check, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await check.CheckAsync(cts.Token).WaitAsync(timeout, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is TimeoutException or OperationCanceledException)
        {
            return new ReadinessResult(check.Name, false, "timeout");
        }
    }

    private static bool WantsHtml(HttpRequest request) =>
        request.GetTypedHeaders().Accept.Any(value => string.Equals(value.MediaType.Value, "text/html", StringComparison.OrdinalIgnoreCase));

    /// <summary>The authenticated API routes that also take writes: blob uploads, the Constellation tile endpoint and recording a Company Memory decision, the owner approval decision (<c>POST /approvals/{id}/decision</c>), the owner's containment undo (<c>POST /anomaly/containments/{id}/undo</c>, doc 29 Containment undo), the device enrolment routes (<c>POST /enrol/challenge</c> and <c>/enrol/complete</c>), and community draft decisions, the Genetic Memory review routes, the Talent Pool routes and the owner-only compliance routes (<c>POST /compliance/dsr</c> and <c>/compliance/dsr/{id}/fulfil</c>, doc 48 section 12) the owner-only memory inbox routes (<c>/memory/inbox</c> and <c>POST /memory/erase</c>, doc 08 section 7.7) and the Company pane read routes (<c>POST /company/org</c>, <c>/company/calendar</c>, <c>/company/interrupts</c>, doc 24 section 5).</summary>
    private static bool IsApiRoute(PathString path) =>
        path.StartsWithSegments("/blobs")
        || path.Equals("/constellation/tiles", StringComparison.Ordinal)
        || path.Equals("/constellation/graph", StringComparison.Ordinal)
        || path.Equals("/company-memory/decisions", StringComparison.Ordinal)
        || path.Equals("/company-memory/pages", StringComparison.Ordinal)
        || path.StartsWithSegments("/community/drafts")
        || path.StartsWithSegments("/gmt")
        || path.StartsWithSegments("/talent")
        || path.StartsWithSegments("/company")
        || path.StartsWithSegments("/compliance")
        || path.StartsWithSegments("/memory/inbox")
        || path.Equals("/memory/erase", StringComparison.Ordinal)
        || IsApprovalDecisionRoute(path)
        || IsGitMergeRoute(path)
        || IsHealthReportRoute(path)
        || IsContainmentUndoRoute(path)
        || path.Equals("/enrol/challenge", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/enrol/complete", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/offline-sync/batch", StringComparison.Ordinal);

    /// <summary>The CI report push (<c>POST /projects/{id}/health/reports</c>, doc 25, PROPOSED): without it the host's method gate answers 405 and no CI job can feed project health.</summary>
    private static bool IsHealthReportRoute(PathString path) =>
        path.StartsWithSegments("/projects", StringComparison.OrdinalIgnoreCase, out var rest)
        && rest.Value is { } tail && tail.EndsWith("/health/reports", StringComparison.OrdinalIgnoreCase);

    /// <summary>The owner's containment undo route (<c>POST /anomaly/containments/{id}/undo</c>, doc 29 Containment undo, PROPOSED). It is only mapped when the anomaly HTTP module is on.</summary>
    private static bool IsContainmentUndoRoute(PathString path) =>
        path.StartsWithSegments("/anomaly/containments", StringComparison.OrdinalIgnoreCase, out var rest)
        && rest.Value is { } tail && tail.EndsWith("/undo", StringComparison.OrdinalIgnoreCase);

    /// <summary>The owner-signed merge route (<c>POST /git/{provider}/repos/{owner}/{repo}/prs/{n}/merge</c>, doc 21 Merge request path). Without it the GET-only listener answers 405 and no merge could ever be sent.</summary>
    private static bool IsGitMergeRoute(PathString path) =>
        path.StartsWithSegments("/git", StringComparison.OrdinalIgnoreCase, out var rest)
        && rest.Value is { } tail && tail.EndsWith("/merge", StringComparison.OrdinalIgnoreCase)
        && tail.Contains("/repos/", StringComparison.OrdinalIgnoreCase) && tail.Contains("/prs/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The owner approval decision route (<c>POST /approvals/{id}/decision</c> and <c>POST /approvals/{id}/revoke</c>, doc 29 Approvals, doc 15 PROPOSED); <c>GET /approvals/pending</c> is a plain GET.</summary>
    private static bool IsApprovalDecisionRoute(PathString path) =>
        path.StartsWithSegments("/approvals", StringComparison.OrdinalIgnoreCase, out var rest)
        && rest.Value is { } tail && (tail.EndsWith("/decision", StringComparison.OrdinalIgnoreCase) || tail.EndsWith("/revoke", StringComparison.OrdinalIgnoreCase));

    /// <summary>The provisioning API (doc 45 section 1.9): <c>POST /setup/plans</c>, <c>POST /setup/plans/{hash}/apply</c>, <c>GET /setup/status</c>. Each route runs its own access gate.</summary>
    private static bool IsSetupRoute(PathString path) => path.StartsWithSegments("/setup");

    /// <summary>
    /// The refresh, sign-out and handoff routes (<c>/auth/refresh</c>, <c>/auth/signout</c> and <c>/auth/handoff</c>, doc 32 sections 4 and 5). They take POST and
    /// nothing else; any other method on these paths is a 405.
    /// </summary>
    private static bool IsPostOnlyRoute(PathString path) =>
        path.Value is { } value
        && (path.Equals("/auth/refresh", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/auth/signout", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/auth/handoff", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The walkthrough preference route (<c>/prefs/walkthrough</c>, doc 45 section 2.9, PROPOSED). It takes GET and PUT and nothing else.
    /// </summary>
    private static bool IsPrefsRoute(PathString path) => path.Equals("/prefs/walkthrough", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The settings routes (<c>/settings</c> and <c>/settings/{key}</c>, doc 02, PROPOSED). The list takes GET and HEAD; one key also takes PUT
    /// (the owner-only write route). Nothing else.
    /// </summary>
    private static bool IsSettingsKeyRoute(PathString path) => path.StartsWithSegments("/settings", StringComparison.OrdinalIgnoreCase, out var rest) && rest.HasValue && rest.Value!.Length > 1;

    /// <summary>
    /// The owner-only Skills routes (<c>/skills</c>, doc 99 sections 3.7 and 3.8, PROPOSED): reads take GET, register, review, approve and revoke take POST,
    /// and a grant takes PUT and DELETE. They are only mapped when the optional <c>skills-http</c> component is on; the routes check the owner themselves.
    /// </summary>
    private static bool IsSkillsRoute(PathString path) => path.StartsWithSegments("/skills", StringComparison.Ordinal);

    /// <summary>
    /// Rejects every method the listener does not serve with 405 before routing. The status page is GET and HEAD only. The blob and
    /// Constellation API routes also take POST and PATCH. The refresh route takes POST only. No other write route is allowed here.
    /// </summary>
    public static IApplicationBuilder UseBazaarGetOnly(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        var method = context.Request.Method;
        if (path.StartsWithSegments("/admin") || path.StartsWithSegments("/signin"))
        {
            // The admin panel (doc 51) and the sign-in page (doc 32 section 4) enforce their own method tables and answer 405 themselves.
            await next();
            return;
        }

        bool allowed;
        string allow;
        if (IsPostOnlyRoute(path))
        {
            allowed = HttpMethods.IsPost(method);
            allow = "POST";
        }
        else if (IsSettingsKeyRoute(path))
        {
            allowed = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsPut(method);
            allow = "GET, HEAD, PUT";
        }
        else if (IsSkillsRoute(path))
        {
            allowed = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method);
            allow = "GET, HEAD, POST, PUT, DELETE";
        }
        else if (IsPrefsRoute(path))
        {
            allowed = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsPut(method);
            allow = "GET, HEAD, PUT";
        }
        else
        {
            var isApi = IsApiRoute(path) || IsSetupRoute(path);
            allowed = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || (isApi && (HttpMethods.IsPost(method) || HttpMethods.IsPatch(method)));
            allow = isApi ? "GET, HEAD, POST, PATCH" : "GET, HEAD";
        }

        if (!allowed)
        {
            context.Response.Headers.Allow = allow;
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        await next();
    });
}
