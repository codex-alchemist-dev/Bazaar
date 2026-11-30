using System.Text.Json;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Reimport.SettingsTarget;

/// <summary>Maps a principal to the roles it holds for a settings change. The owner module implements it; the default grants none.</summary>
public interface IReimportSettingRoles
{
    /// <summary>The roles <paramref name="principal"/> holds when it changes a setting.</summary>
    SettingRole RolesFor(Principal principal);
}

/// <summary>The default role source: nobody holds a role, so every re-imported setting change is rejected by the registry (fail closed).</summary>
public sealed class FailClosedSettingRoles : IReimportSettingRoles
{
    /// <inheritdoc />
    public SettingRole RolesFor(Principal principal) => SettingRole.None;
}

/// <summary>
/// The settings re-import target, <see cref="TargetWriteMode.InPlaceVersioned"/> (doc 76 section 6.4, doc 44 section 8.2). Each install-scope
/// setting is one object whose id is the setting name and whose one field, <c>value</c>, is the setting's JSON text. Writes go only through
/// <see cref="ISettingStore.SetJsonAsync"/>, so the registry's type check, validator, floors, role rule and approval tier apply to a
/// re-import exactly as to anyone else: a value below a floor is rejected, a change that needs the owner's approval is held and not applied,
/// and either comes back as data for the human. A setting that looks like a secret is never read or written here, and neither is a key
/// the registry does not know or a key that is not install scoped.
/// </summary>
public sealed class SettingTarget(
    SettingRegistry registry, IInstallSettingValues values, ISettingStore store, IReimportSettingRoles roles) : IReimportTarget
{
    /// <summary>The target kind.</summary>
    public const string TargetKind = "setting";

    /// <summary>The one field of a setting object.</summary>
    public const string ValueField = "value";

    /// <summary>The registry rejected the value (unknown type, floor, role).</summary>
    public const string Rejected = "setting_rejected";

    /// <summary>The change is valid but needs owner approval, so nothing was applied.</summary>
    public const string PendingApproval = "setting_pending_approval";

    /// <summary>The setting is not re-importable (unknown, not install scoped, or secret).</summary>
    public const string NotReimportable = "setting_not_reimportable";

    /// <summary>The offered field is not <see cref="ValueField"/>, or its value is missing.</summary>
    public const string UnsupportedField = "setting_unsupported_field";

    private static readonly string[] _secretWords =
        ["secret", "password", "passphrase", "token", "credential", "apikey", "api_key", "api-key", "private_key", "privatekey", "signing_key", "bearer", "cookie"];

    /// <inheritdoc />
    public string Kind => TargetKind;

    /// <inheritdoc />
    public TargetWriteMode Mode => TargetWriteMode.InPlaceVersioned;

    /// <inheritdoc />
    public IFieldProjection Projection => JsonValueProjection.Instance;

    /// <inheritdoc />
    public IReadOnlySet<ConflictChoice> ConflictChoices { get; } =
        new HashSet<ConflictChoice> { ConflictChoice.TakeTheirs, ConflictChoice.KeepOurs, ConflictChoice.ManualValue };

    /// <summary>True when the name looks like a secret. Such a setting is never applied or read by a re-import.</summary>
    public static bool LooksSecret(string name) =>
        _secretWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public ValueTask<bool> IsWritableAsync(string targetId, CancellationToken ct) => ValueTask.FromResult(Definition(targetId) is not null);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, string?>> ReadOursAsync(string targetId, CancellationToken ct)
    {
        if (Definition(targetId) is not { } definition)
        {
            return new Dictionary<string, string?>();
        }

        var stored = await values.ReadAllAsync(ct).ConfigureAwait(false);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [ValueField] = stored.TryGetValue(definition.Name, out var json) ? json : definition.DefaultValueJson,
        };
    }

    /// <inheritdoc />
    public async ValueTask<WriteResult> ApplyAsync(
        string targetId, IReadOnlyDictionary<string, string?> fields, Principal actor, ReimportAttribution attribution, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(attribution);
        if (fields.Count != 1 || !fields.TryGetValue(ValueField, out var json) || json is null)
        {
            return WriteResult.Refused(UnsupportedField, "A setting has one field, value, and a re-import never clears it.");
        }

        if (Definition(targetId) is not { } definition)
        {
            return WriteResult.Refused(NotReimportable, "Unknown, not install scoped, or secret.");
        }

        JsonElement element;
        try
        {
            using var document = JsonDocument.Parse(json);
            element = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return WriteResult.Refused(Rejected, "The value is not valid JSON.");
        }

        var result = await store.SetJsonAsync(definition.Name, element, new SettingActor(actor, roles.RolesFor(actor)), string.Empty, ct).ConfigureAwait(false);
        return result.Outcome switch
        {
            SettingWriteOutcome.Accepted => WriteResult.Written(),
            SettingWriteOutcome.PendingApproval => WriteResult.Refused(PendingApproval, result.Reason),
            _ => WriteResult.Refused(Rejected, result.Reason),
        };
    }

    private SettingDefinition? Definition(string targetId) =>
        registry.TryGet(targetId, out var definition) && definition is not null && definition.Scope == SettingScope.Install && !LooksSecret(definition.Name)
            ? definition
            : null;
}

/// <summary>
/// Brings a setting's JSON text into one canonical compact form, so a value that differs only in spacing is not a change. A value that is not
/// JSON is rejected as data; it is never guessed at.
/// </summary>
public sealed class JsonValueProjection : IFieldProjection
{
    /// <summary>The shared instance.</summary>
    public static JsonValueProjection Instance { get; } = new();

    /// <inheritdoc />
    public bool TryProject(string field, string? value, out string? projected, out string? reason)
    {
        projected = null;
        reason = null;
        if (field != SettingTarget.ValueField)
        {
            reason = "A setting has one field, value.";
            return false;
        }

        if (value is null)
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                document.RootElement.WriteTo(writer);
            }

            projected = System.Text.Encoding.UTF8.GetString(stream.ToArray());
            return true;
        }
        catch (JsonException)
        {
            reason = "The value is not valid JSON.";
            return false;
        }
    }
}
