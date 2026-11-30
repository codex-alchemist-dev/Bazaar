using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;
using Cdax.Settings;

namespace Bazaar.Client.Settings;

/// <summary>
/// Reads the settings registry from <c>GET /settings</c> and writes one value with <c>PUT /settings/{key}</c> on the Bazaar server
/// (docs/design/02, Settings read and write routes, PROPOSED). <see cref="SetAsync"/> is the PUT: the server decides, and its 200, 202
/// and 422 answers map to Accepted, PendingApproval and Rejected; a key the server does not let this client write (404) is Rejected
/// with a plain reason. A non-200 answer to a list throws <see cref="HttpRequestException"/>; the pane turns any exception into its
/// status line.
/// </summary>
public sealed class HttpSettingsClient(HttpClient http, Func<string?> credential) : ISettingsClient
{
    /// <summary>The refusal text for a key the server does not accept changes to from this client.</summary>
    public const string ChangesUnavailableText = "This setting cannot be changed from here. The server serves it read-only.";

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a client bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests; the client owns its HttpClient.</summary>
    public static HttpSettingsClient Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var http = handler is null ? endpoint.CreateHttpClient() : new HttpClient(handler) { BaseAddress = endpoint.BaseAddress };
        return new HttpSettingsClient(http, () => endpoint.Credential);
    }

    /// <inheritdoc />
    public async Task<SettingsSnapshot> ListAsync(CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "settings");
        var token = _credential();
        if (!string.IsNullOrEmpty(token))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return Read(document.RootElement);
    }

    /// <inheritdoc />
    public async Task<SettingsEntry?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        var snapshot = await ListAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Entries.FirstOrDefault(e => string.Equals(e.Definition.Name, name, StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public async Task<SettingsChangeResult> SetAsync(string name, string valueJson, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(valueJson);
        using var value = JsonDocument.Parse(valueJson);
        var body = JsonSerializer.Serialize(new Dictionary<string, JsonElement> { ["value"] = value.RootElement.Clone() });
        using var message = new HttpRequestMessage(HttpMethod.Put, "settings/" + Uri.EscapeDataString(name))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        var token = _credential();
        if (!string.IsNullOrEmpty(token))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case System.Net.HttpStatusCode.NotFound:
            case System.Net.HttpStatusCode.Forbidden:
                return new SettingsChangeResult(SettingWriteOutcome.Rejected, ChangesUnavailableText);
            case System.Net.HttpStatusCode.OK:
            case System.Net.HttpStatusCode.Accepted:
            case System.Net.HttpStatusCode.UnprocessableEntity:
                break;
            default:
                response.EnsureSuccessStatusCode();
                return new SettingsChangeResult(SettingWriteOutcome.Rejected, "The server answered an unexpected status.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var reason = document.RootElement.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        var outcome = document.RootElement.TryGetProperty("outcome", out var o) ? o.GetString() : null;
        return outcome switch
        {
            "accepted" => new SettingsChangeResult(SettingWriteOutcome.Accepted, null),
            "pending_approval" => new SettingsChangeResult(SettingWriteOutcome.PendingApproval, reason),
            _ => new SettingsChangeResult(SettingWriteOutcome.Rejected, reason ?? "The server refused the change."),
        };
    }

    private static SettingsSnapshot Read(JsonElement root)
    {
        var actorElement = root.GetProperty("actor");
        var roles = SettingRole.None;
        foreach (var role in actorElement.GetProperty("roles").EnumerateArray())
        {
            roles |= ParseRole(role.GetString());
        }

        var actor = new SettingActor(actorElement.GetProperty("id").GetString() ?? string.Empty, roles);
        var entries = new List<SettingsEntry>();
        foreach (var item in root.GetProperty("settings").EnumerateArray())
        {
            var valueJson = item.TryGetProperty("valueJson", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            entries.Add(new SettingsEntry(RemoteSettingDefinition.From(item), valueJson));
        }

        return new SettingsSnapshot(actor, entries);
    }

    internal static SettingRole ParseRole(string? name) => name switch
    {
        "owner" => SettingRole.Owner,
        "operator" => SettingRole.Operator,
        "agent" => SettingRole.Agent,
        _ => SettingRole.None,
    };
}

/// <summary>
/// A registry key as the server described it. The client has no copy of the server's typed keys, so the definition carries the
/// description and the default only. <see cref="Evaluate"/> accepts a change only for a key the server marked <c>clientWritable</c>,
/// and only checks the role and the approval tier; the server stays the authority on type, range and floors. Enum keys appear as
/// text and lists as a read-only value.
/// </summary>
internal sealed class RemoteSettingDefinition : SettingDefinition
{
    private readonly Type _valueType;
    private readonly string _defaultJson;
    private readonly bool _writable;

    private RemoteSettingDefinition(string name, SettingScope scope, SettingRole who, ApprovalTier tier, string description, Type valueType, string defaultJson, bool writable)
        : base(name, scope, who, tier, description)
    {
        _valueType = valueType;
        _defaultJson = defaultJson;
        _writable = writable;
    }

    public override Type ValueType => _valueType;

    public override string DefaultValueJson => _defaultJson;

    public override SettingEvaluation Evaluate(SettingActor actor, JsonElement proposed)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var raw = proposed.GetRawText();
        if (!_writable)
        {
            return new SettingEvaluation(SettingWriteOutcome.Rejected, ApprovalTier.None, HttpSettingsClient.ChangesUnavailableText, raw);
        }

        if (!actor.Has(WhoMayChange))
        {
            return new SettingEvaluation(SettingWriteOutcome.Rejected, ApprovalTier.None, $"'{Name}' may be changed only by {WhoMayChange}.", raw);
        }

        return ApprovalTier == ApprovalTier.None
            ? new SettingEvaluation(SettingWriteOutcome.Accepted, ApprovalTier.None, null, raw)
            : new SettingEvaluation(SettingWriteOutcome.PendingApproval, ApprovalTier, $"'{Name}' needs {ApprovalTier} approval; the change is held.", raw);
    }

    public override string? CheckValue(JsonElement value) => null;

    internal static RemoteSettingDefinition From(JsonElement item)
    {
        var who = SettingRole.None;
        if (item.TryGetProperty("whoMayChange", out var roles))
        {
            foreach (var role in roles.EnumerateArray())
            {
                who |= HttpSettingsClient.ParseRole(role.GetString());
            }
        }

        var scope = item.GetProperty("scope").GetString() switch
        {
            "project" => SettingScope.Project,
            "agent" => SettingScope.Agent,
            "tenant" => SettingScope.Tenant,
            "user" => SettingScope.User,
            _ => SettingScope.Install,
        };
        var tier = item.GetProperty("approvalTier").GetString() == "tier2" ? ApprovalTier.Tier2 : ApprovalTier.None;
        var type = item.GetProperty("valueType").GetString() switch
        {
            "bool" => typeof(bool),
            "int" => typeof(int),
            "decimal" => typeof(decimal),
            "string" or "enum" => typeof(string),
            _ => typeof(IReadOnlyList<string>),
        };
        return new RemoteSettingDefinition(
            item.GetProperty("name").GetString() ?? string.Empty,
            scope,
            who,
            tier,
            item.TryGetProperty("description", out var description) ? description.GetString() ?? string.Empty : string.Empty,
            type,
            item.TryGetProperty("defaultJson", out var def) && def.ValueKind == JsonValueKind.String ? def.GetString() ?? "null" : "null",
            item.TryGetProperty("clientWritable", out var writable) && writable.ValueKind == JsonValueKind.True);
    }
}
