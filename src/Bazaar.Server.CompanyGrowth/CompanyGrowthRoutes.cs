using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Contracts.Gc;
using Bazaar.Degradation;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TalentPool;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CompanyGrowth;

internal sealed record GrowthError(string Error);

/// <summary>Source-generated JSON for the routes.</summary>
[JsonSerializable(typeof(AddAgentRequest))]
[JsonSerializable(typeof(AddAgentResponse))]
[JsonSerializable(typeof(CreateChatRequest))]
[JsonSerializable(typeof(CreateChatResponse))]
[JsonSerializable(typeof(GrowthError))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
internal sealed partial class CompanyGrowthJson : JsonSerializerContext;

/// <summary>
/// The owner's run-time growth routes (docs/design/45 section 1.15b, PROPOSED). Owner only: any other principal gets 403. The host passes
/// the HTTP surface guard as <c>guard</c> so this module never references the server project.
/// <list type="bullet">
/// <item><c>POST /company/agents</c>: submit a template and hire it as the owner (no Council vote, doc 25). 201, or 202 while a tool grant is missing.</item>
/// <item><c>POST /company/chats</c>: open a project chat, or a direct chat with one agent.</item>
/// </list>
/// </summary>
public static class CompanyGrowthRoutes
{
    /// <summary>The module id in degradation notes.</summary>
    internal const string Module = "company-growth";

    private const string _actor = "company-growth";
    private const int _maxBodyBytes = 64 * 1024;
    private const int _maxTitleChars = 200;
    private const int _maxAgentsPerChat = 32;
    private const int _maxNameChars = 80;
    private const string _profile = "balanced";

    /// <summary>Maps both routes behind <paramref name="guard"/>.</summary>
    public static IEndpointRouteBuilder MapBazaarCompanyGrowth(this IEndpointRouteBuilder app, Func<RouteHandlerBuilder, RouteHandlerBuilder> guard)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(guard);
        guard(app.MapPost("/company/agents", (Func<HttpContext, Task<IResult>>)AddAgentAsync));
        guard(app.MapPost("/company/chats", (Func<HttpContext, Task<IResult>>)CreateChatAsync));
        return app;
    }

    internal static async Task<IResult> AddAgentAsync(HttpContext http)
    {
        var (owner, refusal) = await RequireOwnerAsync(http).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        var services = http.RequestServices;
        var pool = services.GetOptional<ITalentPool>(Module, "add-agent");
        if (pool is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var body = await ReadAsync(http, CompanyGrowthJson.Default.AddAgentRequest).ConfigureAwait(false);
        if (body is null || string.IsNullOrWhiteSpace(body.Name) || body.Name.Trim().Length > _maxNameChars || string.IsNullOrWhiteSpace(body.Prompt))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        var ct = http.RequestAborted;
        var models = body.Models is { Length: > 0 } given ? [.. given] : await DefaultModelsAsync(services, ct).ConfigureAwait(false);
        if (models.Count == 0)
        {
            return Error(StatusCodes.Status409Conflict, "refused");
        }

        var manifest = new SoulManifest(body.Name.Trim(), body.Prompt, [.. body.Tools ?? []], models, []);
        TemplateSubmitResult submit;
        try
        {
            submit = await pool.SubmitAsync(manifest, _actor, ct).ConfigureAwait(false);
        }
        catch (ManifestRejectedException)
        {
            return Error(StatusCodes.Status400BadRequest, "manifest_rejected");
        }

        string agentId;
        try
        {
            agentId = await pool.HireByOwnerAsync(submit.TemplateId, submit.Version, owner!.Id.ToString("D"), ct).ConfigureAwait(false);
        }
        catch (InstantiationRefusedException refused) when (refused.Cause == InstantiationRefusal.ToolsNotApproved && manifest.ToolAllowlist.Count > 0)
        {
            // The template is released and listed as pending; the owner signs the grant, then repeats this request.
            return Results.Json(new AddAgentResponse("awaiting_tool_grant", submit.TemplateId, submit.Version, null), CompanyGrowthJson.Default.AddAgentResponse, statusCode: StatusCodes.Status202Accepted);
        }
        catch (InstantiationRefusedException)
        {
            return Error(StatusCodes.Status409Conflict, "refused");
        }

        if (!string.IsNullOrWhiteSpace(body.Role) && Guid.TryParse(agentId, out var id) && services.GetService<IAgentRoleWriter>() is { } roles)
        {
            try
            {
                await roles.SetRoleIfUnsetAsync(id, body.Role.Trim(), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The hire is recorded; a role that could not be written is not worth undoing it.
            }
        }

        await AuditAsync(services, owner, "company.agent_added", $"{{\"templateId\":\"{submit.TemplateId}\",\"version\":{submit.Version},\"agentId\":\"{agentId}\",\"tools\":{manifest.ToolAllowlist.Count}}}", ct).ConfigureAwait(false);
        return Results.Json(new AddAgentResponse("hired", submit.TemplateId, submit.Version, agentId), CompanyGrowthJson.Default.AddAgentResponse, statusCode: StatusCodes.Status201Created);
    }

    internal static async Task<IResult> CreateChatAsync(HttpContext http)
    {
        var (owner, refusal) = await RequireOwnerAsync(http).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        var services = http.RequestServices;
        var gcs = services.GetOptional<IGcProvisioner>(Module, "create-chat");
        if (gcs is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var body = await ReadAsync(http, CompanyGrowthJson.Default.CreateChatRequest).ConfigureAwait(false);
        var kind = body?.Kind?.Trim().ToLowerInvariant() ?? "project";
        var agentIds = body?.AgentIds?.Distinct().ToArray() ?? [];
        var title = body?.Title?.Trim() ?? string.Empty;
        var isDm = kind == "dm";
        if (body is null || kind is not ("project" or "dm") || agentIds.Length > _maxAgentsPerChat || title.Length > _maxTitleChars
            || (isDm ? agentIds.Length != 1 : title.Length == 0))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        var ct = http.RequestAborted;
        var agents = services.GetService<IAgentStore>();
        var principals = new List<GcPrincipal>();
        foreach (var agentId in agentIds)
        {
            // An agent that does not exist, or has left the company, cannot be added. Without the Agents module nothing can be checked.
            if (agents is null)
            {
                return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
            }

            if (await agents.GetAsync(agentId, ct).ConfigureAwait(false) is not { } record || record.State == AgentState.Retired)
            {
                return Error(StatusCodes.Status404NotFound, "agent_not_found");
            }

            principals.Add(new GcPrincipal(agentId, PrincipalKind.Agent, record.Name));
        }

        var ownerPrincipal = new GcPrincipal(owner!.Id, PrincipalKind.Owner, "Owner");
        if (isDm)
        {
            var dm = await gcs.EnsureDmAsync(ownerPrincipal, principals[0], ct).ConfigureAwait(false);
            await AuditAsync(services, owner, "company.chat_created", $"{{\"gcId\":\"{dm:D}\",\"kind\":\"dm\"}}", ct).ConfigureAwait(false);
            return Results.Json(new CreateChatResponse(dm, [principals[0].Id]), CompanyGrowthJson.Default.CreateChatResponse, statusCode: StatusCodes.Status201Created);
        }

        var gcId = Guid.NewGuid();
        await gcs.CreateProjectGcAsync(gcId, title, ownerPrincipal, ct).ConfigureAwait(false);
        var added = new List<Guid>();
        foreach (var member in principals)
        {
            if (await gcs.AddMemberAsync(gcId, member, ct).ConfigureAwait(false))
            {
                added.Add(member.Id);
            }
        }

        await AuditAsync(services, owner, "company.chat_created", $"{{\"gcId\":\"{gcId:D}\",\"kind\":\"project\",\"agents\":{added.Count}}}", ct).ConfigureAwait(false);
        return Results.Json(new CreateChatResponse(gcId, [.. added]), CompanyGrowthJson.Default.CreateChatResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<(Bazaar.Server.Wire.Connection.PrincipalRef? Owner, IResult? Refusal)> RequireOwnerAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http).ConfigureAwait(false);
        if (failure is not null)
        {
            return (null, failure);
        }

        return principal is { Kind: "owner" }
            ? (principal, null)
            : (null, Error(StatusCodes.Status403Forbidden, "forbidden"));
    }

    private static async Task<IReadOnlyList<string>> DefaultModelsAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetOptional<IDefaultAgentRoutes>(Module, "add-agent") is { } routes
            ? await routes.GetWhitelistAsync([], _profile, ct).ConfigureAwait(false)
            : [];

    private static async Task AuditAsync(IServiceProvider services, Bazaar.Server.Wire.Connection.PrincipalRef owner, string kind, string payload, CancellationToken ct)
    {
        if (services.GetService<IAuditLog>() is { } audit)
        {
            await audit.AppendAsync(new AuditEntry(services.GetService<TimeProvider>()?.GetUtcNow() ?? DateTimeOffset.UtcNow, _actor, kind, payload, "owner:" + owner.Id.ToString("D")), ct).ConfigureAwait(false);
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        var buffer = new byte[_maxBodyBytes + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await http.Request.Body.ReadAsync(buffer.AsMemory(read), http.RequestAborted).ConfigureAwait(false)) > 0)
        {
            read += n;
        }

        if (read is 0 or > _maxBodyBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(buffer.AsSpan(0, read), info);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult Error(int status, string code) => Results.Json(new GrowthError(code), CompanyGrowthJson.Default.GrowthError, statusCode: status);
}
