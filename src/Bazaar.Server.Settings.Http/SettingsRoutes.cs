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
/// actor, for the settings pane. Owner only, read-only; no write route exists (deferred until the owner signs off). Fails closed: only
/// names a module declared client-visible (<see cref="IClientVisibleSettings"/>) are returned, definition and value. The
/// secret-name filter stays as an extra net that can only remove more.
/// </summary>
public static class SettingsRoutes
{
    /// <summary>The route path.</summary>
    public const string Path = "/settings";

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
        return routes;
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
            settings.Add(Describe(definition, stored.TryGetValue(definition.Name, out var json) ? json : null));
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

    private static JsonObject Describe(SettingDefinition definition, string? valueJson)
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
        foreach (var role in new[] { SettingRole.Operator, SettingRole.Owner, SettingRole.Agent })
        {
            if ((definition.WhoMayChange & role) != SettingRole.None)
            {
                roles.Add(Name(role));
            }
        }

        return new JsonObject
        {
            ["name"] = definition.Name,
            ["scope"] = Name(definition.Scope),
            ["whoMayChange"] = roles,
            ["approvalTier"] = Name(definition.ApprovalTier),
            ["description"] = definition.Description,
            ["valueType"] = KindOf(type),
            ["choices"] = choices,
            ["defaultJson"] = definition.DefaultValueJson,
            ["valueJson"] = definition.Scope == SettingScope.Install ? valueJson : null,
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
