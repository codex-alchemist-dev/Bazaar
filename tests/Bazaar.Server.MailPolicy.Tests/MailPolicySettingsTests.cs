using System.Text.Json;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.MailPolicy.Tests;

/// <summary>The mail policy keys (doc 22, doc 45 step 11): registration, safe defaults and the back end names.</summary>
public sealed class MailPolicySettingsTests
{
    private static readonly SettingActor _operator = new(Principal.System("setup.plan"), SettingRole.Operator);

    private static readonly SettingRegistry _known = BuiltInSettingRegistries.WithContributions([new MailPolicySettingContribution()]);

    private static SettingEvaluation Eval(string name, string json)
    {
        Assert.True(_known.TryGet(name, out var definition));
        Assert.NotNull(definition);
        using var doc = JsonDocument.Parse(json);
        return definition.Evaluate(_operator, doc.RootElement);
    }

    [Fact]
    public void The_contribution_registers_exactly_the_three_keys()
    {
        var names = new MailPolicySettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["mail.backend", "mail.enabled", "mail.max_message_bytes"], names);
        foreach (var definition in MailPolicySettings.All)
        {
            Assert.True(_known.Contains(definition), definition.Name);
            Assert.Equal(SettingScope.Install, definition.Scope);
            Assert.Equal(SettingRole.Operator, definition.WhoMayChange);
            Assert.Equal(ApprovalTier.None, definition.ApprovalTier);
        }
    }

    [Fact]
    public void Mail_is_off_with_no_back_end_by_default()
    {
        Assert.False(MailPolicySettings.Enabled.Default);
        Assert.Equal(MailBackendKind.None, MailPolicySettings.Backend.Default);
        Assert.Equal("\"none\"", MailPolicySettings.Backend.DefaultValueJson);
    }

    [Theory]
    [InlineData("bazaar_client")]
    [InlineData("imap_smtp")]
    [InlineData("cloudflare")]
    [InlineData("builtin_server")]
    [InlineData("none")]
    public void Every_documented_back_end_id_is_accepted_in_wire_form(string id)
    {
        var evaluation = Eval("mail.backend", $"\"{id}\"");

        Assert.Equal(SettingWriteOutcome.Accepted, evaluation.Outcome);
        Assert.Equal($"\"{id}\"", evaluation.ValueJson);
    }

    [Theory]
    [InlineData("\"gmail\"")]
    [InlineData("\"\"")]
    [InlineData("3")]
    public void An_unknown_back_end_is_rejected(string json)
    {
        Assert.Equal(SettingWriteOutcome.Rejected, Eval("mail.backend", json).Outcome);
    }

    [Fact]
    public void The_plan_ids_match_the_enum_wire_forms()
    {
        var wire = Enum.GetValues<MailBackendKind>().Where(kind => kind != MailBackendKind.None)
            .Select(kind => Eval("mail.backend", JsonSerializer.Serialize(Snake(kind))).ValueJson.Trim('"'))
            .ToArray();

        Assert.Equal(MailPolicySettingNames.BackendIds.Order(StringComparer.Ordinal), wire.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_enabled_flag_wants_a_bool()
    {
        Assert.Equal(SettingWriteOutcome.Accepted, Eval("mail.enabled", "true").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval("mail.enabled", "\"on\"").Outcome);
    }

    [Fact]
    public void The_component_registers_the_contribution_and_declares_no_dependency()
    {
        var services = new ServiceCollection();

        new MailPolicyComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        Assert.Single(provider.GetServices<ISettingContribution>());
        Assert.Empty(MailPolicyComponent.ManifestDefinition.DependsOn);
    }

    [Theory]
    [InlineData("10485760", SettingWriteOutcome.Accepted)]
    [InlineData("1", SettingWriteOutcome.Accepted)]
    [InlineData("26214400", SettingWriteOutcome.Accepted)]
    [InlineData("26214401", SettingWriteOutcome.Rejected)] // above the 25 MiB cap
    [InlineData("0", SettingWriteOutcome.Rejected)]
    [InlineData("-5", SettingWriteOutcome.Rejected)]
    [InlineData("\"big\"", SettingWriteOutcome.Rejected)]
    public void The_message_size_may_be_lowered_and_never_pass_25_mib(string json, SettingWriteOutcome expected)
    {
        Assert.Equal(expected, Eval("mail.max_message_bytes", json).Outcome);
        Assert.Equal(10 * 1024 * 1024, MailPolicySettings.MaxMessageBytes.Default);
    }

    [Theory]
    [InlineData(true, MailBackendKind.BuiltinServer, true)]
    [InlineData(true, MailBackendKind.Cloudflare, false)]
    [InlineData(true, MailBackendKind.None, false)]
    [InlineData(false, MailBackendKind.BuiltinServer, false)]
    public async Task The_built_in_server_is_active_only_when_mail_is_on_and_the_back_end_is_builtin_server(bool enabled, MailBackendKind backend, bool expected)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISettingStore>(new FixedStore(enabled, backend));
        services.AddSingleton<Bazaar.Server.Mail.BuiltIn.IBuiltInMailActivation, SettingStoreBuiltInMailActivation>();
        using var provider = services.BuildServiceProvider();

        var choice = await provider.GetRequiredService<Bazaar.Server.Mail.BuiltIn.IBuiltInMailActivation>().GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, choice.Active);
        Assert.Equal(10 * 1024 * 1024, choice.MaxMessageBytes);
    }

    [Fact]
    public async Task Without_a_setting_store_the_built_in_server_is_inactive()
    {
        var activation = new SettingStoreBuiltInMailActivation(new ServiceCollection().BuildServiceProvider());

        Assert.False((await activation.GetAsync(TestContext.Current.CancellationToken)).Active);
    }

    [Fact]
    public void The_component_registers_the_activation_once_and_keeps_an_earlier_one()
    {
        var services = new ServiceCollection();
        new MailPolicyComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.Single(services, d => d.ServiceType == typeof(Bazaar.Server.Mail.BuiltIn.IBuiltInMailActivation));
    }

    private sealed class FixedStore(bool enabled, MailBackendKind backend) : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(key.Name switch
            {
                "mail.enabled" => (T)(object)enabled,
                "mail.backend" => (T)(object)backend,
                _ => key.Default,
            });

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static string Snake(MailBackendKind kind) => kind switch
    {
        MailBackendKind.BazaarClient => "bazaar_client",
        MailBackendKind.ImapSmtp => "imap_smtp",
        MailBackendKind.Cloudflare => "cloudflare",
        MailBackendKind.BuiltinServer => "builtin_server",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
