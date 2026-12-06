using System.Text.Json;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Reimport.SettingsTarget.Tests;

/// <summary>The settings re-import target (doc 76 section 6.4): every write goes through the store, floors and approval rules hold, secrets never move.</summary>
public sealed class SettingTargetTests
{
    private static readonly Principal _operator = Principal.User("operator");
    private static readonly ReimportAttribution _via = new(Guid.Parse("55555555-5555-5555-5555-555555555555"));

    private static readonly SettingKey<int> _limit = new(
        "demo.limit", 10, SettingScope.Install, SettingRole.Operator | SettingRole.Owner, "A limit with a floor.",
        validate: v => v < 5 ? "below the floor of 5" : null);

    private static readonly SettingKey<bool> _gated = new(
        "demo.gated", false, SettingScope.Install, SettingRole.Operator | SettingRole.Owner, "Needs owner approval.", ApprovalTier.Tier2);

    private static readonly SettingKey<string> _secret = new(
        "demo.api_token", "", SettingScope.Install, SettingRole.Owner, "Looks like a secret.");

    private static readonly SettingKey<string> _perUser = new(
        "demo.theme", "dark", SettingScope.User, SettingRole.Operator | SettingRole.Owner, "A user-scoped key.");

    /// <summary>A store that evaluates a write with the key's own rules, as the real store does, and keeps accepted values.</summary>
    private sealed class RuleStore(SettingRegistry registry) : ISettingStore, IInstallSettingValues
    {
        public Dictionary<string, string> Stored { get; } = [];

        public List<(string Key, SettingActor Actor)> Writes { get; } = [];

        public Task<IReadOnlyDictionary<string, string>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Stored));

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default)
        {
            Writes.Add((key, actor));
            if (!registry.TryGet(key, out var definition) || definition is null)
            {
                return Task.FromResult(new SettingWriteResult(key, SettingWriteOutcome.Rejected, ApprovalTier.None, "unknown key"));
            }

            var evaluation = definition.Evaluate(actor, value);
            if (evaluation.Outcome == SettingWriteOutcome.Accepted)
            {
                Stored[key] = evaluation.ValueJson;
            }

            return Task.FromResult(new SettingWriteResult(key, evaluation.Outcome, evaluation.ApprovalTier, evaluation.Reason));
        }
    }

    private sealed class Roles(SettingRole role) : IReimportSettingRoles
    {
        public SettingRole RolesFor(Principal principal) => role;
    }

    private static (SettingTarget Target, RuleStore Store) Rig(SettingRole role = SettingRole.Operator)
    {
        var registry = new SettingRegistry([_limit, _gated, _secret, _perUser]);
        var store = new RuleStore(registry);
        return (new SettingTarget(registry, store, store, new Roles(role)), store);
    }

    private static Dictionary<string, string?> Value(string? json) => new(StringComparer.Ordinal) { ["value"] = json };

    [Fact]
    public void The_target_declares_its_kind_and_mode()
    {
        var (target, _) = Rig();

        Assert.Equal("setting", target.Kind);
        Assert.Equal(TargetWriteMode.InPlaceVersioned, target.Mode);
    }

    [Fact]
    public async Task Ours_is_the_stored_value_or_the_keys_default()
    {
        var (target, store) = Rig();

        Assert.Equal("10", (await target.ReadOursAsync("demo.limit", CancellationToken.None))["value"]);
        store.Stored["demo.limit"] = "25";
        Assert.Equal("25", (await target.ReadOursAsync("demo.limit", CancellationToken.None))["value"]);
    }

    [Fact]
    public async Task An_unknown_user_scoped_or_secret_looking_setting_is_not_re_importable()
    {
        var (target, store) = Rig(SettingRole.Owner);

        foreach (var name in new[] { "demo.nope", "demo.theme", "demo.api_token" })
        {
            Assert.False(await target.IsWritableAsync(name, CancellationToken.None), name);
            Assert.Empty(await target.ReadOursAsync(name, CancellationToken.None));
            var result = await target.ApplyAsync(name, Value("\"x\""), _operator, _via, CancellationToken.None);
            Assert.Equal(SettingTarget.NotReimportable, result.ErrorCode);
        }

        Assert.Empty(store.Writes);
    }

    [Theory]
    [InlineData("demo.api_token", true)]
    [InlineData("vm.PASSWORD_policy", true)]
    [InlineData("github.app.private_key", true)]
    [InlineData("export.max_run_bytes", false)]
    [InlineData("reimport.session_ttl_days", false)]
    public void Secret_looking_names_are_recognised(string name, bool secret)
    {
        Assert.Equal(secret, SettingTarget.LooksSecret(name));
    }

    [Fact]
    public async Task A_valid_value_is_written_through_the_store_as_the_acting_principal_with_its_roles()
    {
        var (target, store) = Rig(SettingRole.Operator);

        var result = await target.ApplyAsync("demo.limit", Value("20"), _operator, _via, CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal("20", store.Stored["demo.limit"]);
        var (key, actor) = Assert.Single(store.Writes);
        Assert.Equal("demo.limit", key);
        Assert.Equal(_operator, actor.Principal);
        Assert.Equal(SettingRole.Operator, actor.Roles);
        Assert.Null(actor.OnBehalfOf);
    }

    [Fact]
    public async Task A_value_below_the_floor_is_rejected_as_data_and_nothing_is_stored()
    {
        var (target, store) = Rig();

        var result = await target.ApplyAsync("demo.limit", Value("2"), _operator, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(SettingTarget.Rejected, result.ErrorCode);
        Assert.Contains("floor", result.ErrorDetail, StringComparison.Ordinal);
        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task A_change_that_needs_owner_approval_is_held_not_applied()
    {
        var (target, store) = Rig(SettingRole.Operator);

        var result = await target.ApplyAsync("demo.gated", Value("true"), _operator, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(SettingTarget.PendingApproval, result.ErrorCode);
        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task A_principal_with_no_role_changes_nothing_because_the_default_grants_none()
    {
        var registry = new SettingRegistry([_limit]);
        var store = new RuleStore(registry);
        var target = new SettingTarget(registry, store, store, new FailClosedSettingRoles());

        var result = await target.ApplyAsync("demo.limit", Value("20"), _operator, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(SettingTarget.Rejected, result.ErrorCode);
        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task A_value_of_the_wrong_type_or_not_json_is_rejected()
    {
        var (target, store) = Rig();

        var wrongType = await target.ApplyAsync("demo.limit", Value("\"many\""), _operator, _via, CancellationToken.None);
        var notJson = await target.ApplyAsync("demo.limit", Value("twenty"), _operator, _via, CancellationToken.None);

        Assert.Equal(SettingTarget.Rejected, wrongType.ErrorCode);
        Assert.Equal(SettingTarget.Rejected, notJson.ErrorCode);
        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task A_missing_value_or_an_extra_field_is_refused_and_never_clears()
    {
        var (target, store) = Rig();

        Assert.Equal(SettingTarget.UnsupportedField, (await target.ApplyAsync("demo.limit", Value(null), _operator, _via, CancellationToken.None)).ErrorCode);
        var extra = new Dictionary<string, string?> { ["value"] = "20", ["scope"] = "tenant" };
        Assert.Equal(SettingTarget.UnsupportedField, (await target.ApplyAsync("demo.limit", extra, _operator, _via, CancellationToken.None)).ErrorCode);
        Assert.Empty(store.Writes);
    }

    [Theory]
    [InlineData("{ \"a\" : 1 }", "{\"a\":1}")]
    [InlineData("  true ", "true")]
    [InlineData("\"x\"", "\"x\"")]
    public void The_projection_makes_json_text_compact_so_spacing_is_not_a_change(string input, string expected)
    {
        Assert.True(JsonValueProjection.Instance.TryProject("value", input, out var projected, out _));
        Assert.Equal(expected, projected);
    }

    [Fact]
    public void The_projection_rejects_text_that_is_not_json_and_other_fields()
    {
        Assert.False(JsonValueProjection.Instance.TryProject("value", "not json", out _, out var reason));
        Assert.False(string.IsNullOrEmpty(reason));
        Assert.False(JsonValueProjection.Instance.TryProject("other", "1", out _, out _));
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_depends_on_reimport_and_settings_and_is_off_by_default()
    {
        var manifest = ReimportSettingsTargetComponent.ManifestDefinition;

        Assert.Equal("reimport-settings-target", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["reimport", "settings"], manifest.DependsOn);
        Assert.Equal(["reimport-target:setting"], manifest.Provides);
    }
}
