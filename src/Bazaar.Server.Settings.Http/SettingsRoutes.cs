using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Server.Wire.Connection;
using Cdax.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Settings.Http;

/// <summary>
/// <c>GET /settings</c> (docs/design/02, Settings read route, PROPOSED): the registry's keys with their stored values and the
/// actor, for the settings pane. Owner only. Fails closed: only names a module declared client-visible
/// (<see cref="IClientVisibleSettings"/>) are returned, definition and value. The secret-name filter stays as an extra net that
/// can only remove more. <c>PUT /settings/{key}</c> (same doc, Settings write route, PROPOSED, owner sign-off pending) writes one
/// install-scope value through <see cref="ISettingStore"/>, which validates, applies the floors, holds Tier 2 changes and audits.
/// </summary>
public static class SettingsRoutes
{
    /// <summary>The route path.</summary>
    public const string Path = "/settings";

    /// <summary>The write route pattern (<c>PUT /settings/{key}</c>).</summary>
    public const string KeyPath = "/settings/{key}";

    /// <summary>Largest accepted write body, in bytes.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    private const string _ownerKind = "owner";
    private static readonly string[] _secretWords = ["secret", "token", "password", "passphrase", "apikey"];

    /// <summary>
    /// Maps <c>GET /settings</c> behind the host guard (<c>HttpSurfaceEndpoints.Guarded</c>: TLS rule, bearer check, rate bucket),
    /// which runs the route with the signed-in principal; only the owner passes (403 otherwise). A missing service answers 503.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarSettingsRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(Path, async http =>
            await (await guard(http, (h, principal) =>
                string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal)
                    ? ListAsync(h, principal)
                    : Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden))).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false));
        routes.MapPut(KeyPath, async http =>
            await (await guard(http, (h, principal) =>
                string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal)
                    ? PutAsync(h, principal)
                    : Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden))).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false));
        return routes;
    }

    /// <summary>
    /// True when a key may be written from a client: declared visible and writable, not secret-named, not <c>security.*</c>, and
    /// install scope (the only scope the route addresses). Every other case answers one 404, so an undeclared key is never revealed.
    /// </summary>
    private static bool IsClientWritable(HttpContext http, SettingRegistry registry, string key, out SettingDefinition definition)
    {
        definition = null!;
        var visible = http.RequestServices.GetService<IClientVisibleSettings>();
        var writable = http.RequestServices.GetService<IClientWritableSettings>();
        if (visible is null || writable is null || !visible.IsVisible(key) || !writable.IsWritable(key)
            || IsSecret(key) || ClientWritableSettings.IsSecurityName(key)
            || !registry.TryGet(key, out var found) || found is null || found.Scope != SettingScope.Install)
        {
            return false;
        }

        definition = found;
        return true;
    }

    private static async Task<IResult> PutAsync(HttpContext http, PrincipalRef principal)
    {
        var registry = http.RequestServices.GetService<SettingRegistry>();
        var store = http.RequestServices.GetService<ISettingStore>();
        if (registry is null || store is null)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        // The key check comes first and answers one 404 for every refusal, so no later status (400, 422) can tell whether a key exists.
        var key = http.Request.RouteValues["key"] as string ?? string.Empty;
        if (!IsClientWritable(http, registry, key, out var definition))
        {
            return Results.NotFound();
        }

        JsonDocument? body;
        try
        {
            body = await ReadBodyAsync(http.Request, http.RequestAborted).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using (body)
        {
            if (body is null || body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("value", out var value))
            {
                return Results.BadRequest(new { error = "Body must be a JSON object with a \"value\" property." });
            }

            // The owner of an install is also its operator (same actor the read route reports).
            var actor = new SettingActor(Cdax.Core.Principal.User(principal.Id.ToString("N")), SettingRole.Owner | SettingRole.Operator);
            var result = await store.SetJsonAsync(definition.Name, value, actor, string.Empty, http.RequestAborted).ConfigureAwait(false);
            // The value is never echoed; the reason comes from the validator and names the key, not the value.
            var (status, outcome) = result.Outcome switch
            {
                SettingWriteOutcome.Accepted => (StatusCodes.Status200OK, "accepted"),
                SettingWriteOutcome.PendingApproval => (StatusCodes.Status202Accepted, "pending_approval"),
                _ => (StatusCodes.Status422UnprocessableEntity, "rejected"),
            };
            var reply = new JsonObject { ["key"] = definition.Name, ["outcome"] = outcome, ["reason"] = result.Reason };
            return Results.Text(reply.ToJsonString(), "application/json", statusCode: status);
        }
    }

    private static async Task<JsonDocument?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength is > MaxBodyBytes)
        {
            throw new InvalidDataException("Body too large.");
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                throw new InvalidDataException("Body too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        try
        {
            return await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the key name marks a secret-valued setting: a dotted or underscored segment is a secret word, or it names an API or private key.</summary>
    public static bool IsSecret(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => _secretWords.Contains(segment, StringComparer.OrdinalIgnoreCase))
            || name.Contains("api_key", StringComparison.OrdinalIgnoreCase)
            || name.Contains("private_key", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<IResult> ListAsync(HttpContext http, PrincipalRef principal)
    {
        var registry = http.RequestServices.GetService<SettingRegistry>();
        var values = http.RequestServices.GetService<IInstallSettingValues>();
        // Fail closed: with no declaration registry nothing is visible.
        var visible = http.RequestServices.GetService<IClientVisibleSettings>();
        if (registry is null || values is null)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var stored = await values.ReadAllAsync(http.RequestAborted).ConfigureAwait(false);
        var settings = new JsonArray();
        foreach (var definition in registry.Definitions.Where(d => visible is not null && visible.IsVisible(d.Name) && !IsSecret(d.Name)).OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            settings.Add(Describe(definition, stored.TryGetValue(definition.Name, out var json) ? json : null, IsClientWritable(http, registry, definition.Name, out _)));
        }

        // The owner of an install is also its operator, so both roles are named (SettingRole flags).
        var actor = new JsonObject
        {
            ["id"] = principal.Id.ToString("N"),
            ["roles"] = new JsonArray(Name(SettingRole.Owner), Name(SettingRole.Operator)),
        };
        var body = new JsonObject { ["actor"] = actor, ["settings"] = settings };
        return Results.Text(body.ToJsonString(), "application/json");
    }

    private static JsonObject Describe(SettingDefinition definition, string? valueJson, bool clientWritable)
    {
        var type = definition.ValueType;
        JsonArray? choices = null;
        if (type.IsEnum)
        {
            choices = [];
            foreach (var name in Enum.GetNames(type))
            {
                choices.Add(JsonNamingPolicy.SnakeCaseLower.ConvertName(name));
            }
        }

        var roles = new JsonArray();
        foreach (var role in new[] { SettingRole.Operator, SettingRole.Owner })
        {
            if ((definition.WhoMayChange & role) != SettingRole.None)
            {
                roles.Add(Name(role));
            }
        }

        return new JsonObject
        {
            ["name"] = definition.Name,
            ["scope"] = definition.Scope.Name,
            ["whoMayChange"] = roles,
            ["approvalTier"] = Name(definition.ApprovalTier),
            ["description"] = definition.Description,
            ["valueType"] = KindOf(type),
            ["choices"] = choices,
            ["defaultJson"] = definition.DefaultValueJson,
            ["valueJson"] = definition.Scope == SettingScope.Install ? valueJson : null,
            ["clientWritable"] = clientWritable,
        };
    }

    private static string KindOf(Type type) =>
        type == typeof(bool) ? "bool"
        : type == typeof(int) || type == typeof(long) ? "int"
        : type == typeof(decimal) || type == typeof(double) ? "decimal"
        : type == typeof(string) ? "string"
        : type.IsEnum ? "enum"
        : type.IsGenericType ? "list"
        : "other";

    private static string Name<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}
