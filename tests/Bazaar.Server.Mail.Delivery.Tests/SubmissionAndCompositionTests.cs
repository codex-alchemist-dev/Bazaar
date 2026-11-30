using Bazaar.Server.Gc.Write;
using Bazaar.Server.Mail.BuiltIn;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PipelineSink = Bazaar.Server.Mail.Inbound.IInboundMailSink;

namespace Bazaar.Server.Mail.Delivery.Tests;

/// <summary>The submission sink (doc 22 outbound flow, WP6), the shipped gate, the GC router and the composition.</summary>
public class SubmissionAndCompositionTests
{
    private static OutboundMail Mail(string to = "friend@outside.example", string key = "k1") =>
        new(key, Samples.Box, [to], "Hello", "plain text");

    private static SubmissionDeliverySink Build(IOutboundTierGate gate, IMailBackend? backend, ISendLedger? ledger = null, params string[] bazaar) =>
        new(new FakeAddresses(bazaar), gate, new FixedResolver(backend), ledger ?? new SendLedger(), NullLogger<SubmissionDeliverySink>.Instance);

    [Fact]
    public async Task An_allowed_message_is_sent_once_through_the_back_end()
    {
        var backend = new FakeBackend();
        var sink = Build(new FakeGate(OutboundGateOutcome.Allow), backend);

        var result = await sink.SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        Assert.Equal(1, backend.Sends);
    }

    [Fact]
    public async Task A_resubmission_with_the_same_key_sends_once()
    {
        var backend = new FakeBackend();
        var sink = Build(new FakeGate(OutboundGateOutcome.Allow), backend);

        await sink.SubmitAsync(Mail(), TestContext.Current.CancellationToken);
        var again = await sink.SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, again.Outcome);
        Assert.Equal(1, backend.Sends);
    }

    [Fact]
    public async Task The_shipped_gate_fails_closed_and_nothing_is_sent()
    {
        var backend = new FakeBackend();
        var sink = Build(new ApprovalRequiredTierGate(), backend);

        var result = await sink.SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task A_refusing_gate_gives_a_permanent_refusal_and_nothing_is_sent()
    {
        var backend = new FakeBackend();

        var result = await Build(new FakeGate(OutboundGateOutcome.Refuse), backend).SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Rejected, result.Outcome);
        Assert.Equal(0, backend.Sends);
    }

    [Theory]
    [InlineData("Friend@Bazaar.Test")]
    [InlineData("friend@bazaar.test")]
    public async Task Mail_to_a_bazaar_address_is_refused_before_the_gate_and_the_send(string to)
    {
        var backend = new FakeBackend();
        var sink = Build(new FakeGate(OutboundGateOutcome.Allow), backend, null, "friend@bazaar.test");

        var result = await sink.SubmitAsync(Mail(to), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Rejected, result.Outcome);
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task One_bazaar_recipient_among_several_refuses_the_whole_message()
    {
        var backend = new FakeBackend();
        var sink = Build(new FakeGate(OutboundGateOutcome.Allow), backend, null, "friend@bazaar.test");
        var mail = Mail() with { To = ["ok@outside.example", "friend@bazaar.test"] };

        var result = await sink.SubmitAsync(mail, TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Rejected, result.Outcome);
        Assert.Equal(0, backend.Sends);
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("@x.example")]
    [InlineData("x@")]
    public async Task An_unparseable_recipient_is_refused(string to)
    {
        var result = await Build(new FakeGate(OutboundGateOutcome.Allow), new FakeBackend()).SubmitAsync(Mail(to), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Rejected, result.Outcome);
    }

    [Fact]
    public async Task No_back_end_means_try_later()
    {
        var result = await Build(new FakeGate(OutboundGateOutcome.Allow), null).SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
    }

    [Fact]
    public async Task A_failed_send_means_try_later_and_a_retry_may_send_again()
    {
        var ledger = new SendLedger();
        var failing = new FakeBackend(fail: true);
        var first = await Build(new FakeGate(OutboundGateOutcome.Allow), failing, ledger).SubmitAsync(Mail(), TestContext.Current.CancellationToken);
        var working = new FakeBackend();
        var retry = await Build(new FakeGate(OutboundGateOutcome.Allow), working, ledger).SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, first.Outcome);
        Assert.Equal(MailHandOverOutcome.Accepted, retry.Outcome);
        Assert.Equal(1, working.Sends);
    }

    [Fact]
    public void The_shipped_resolver_names_a_back_end_only_when_exactly_one_is_registered()
    {
        var one = new FakeBackend();

        Assert.Same(one, new SingleBackendResolver([one]).Resolve(Samples.Box));
        Assert.Null(new SingleBackendResolver([]).Resolve(Samples.Box));
        Assert.Null(new SingleBackendResolver([one, new FakeBackend()]).Resolve(Samples.Box));
    }

    [Fact]
    public async Task The_router_finds_or_creates_the_inbox_gc_under_a_stable_id()
    {
        var agent = Guid.NewGuid();
        var provisioner = new FakeProvisioner();
        var router = new GcMailInboxRouter(new FakeDirectory(agent), provisioner);
        var mailbox = new DeliveryMailbox(Guid.NewGuid(), Guid.NewGuid(), Samples.Box);

        var first = await router.ResolveAsync(mailbox, TestContext.Current.CancellationToken);
        var second = await router.ResolveAsync(mailbox, TestContext.Current.CancellationToken);

        Assert.NotNull(first);
        Assert.Equal(agent, first.AgentId);
        Assert.Equal(first, second);
        Assert.Equal(GcMailInboxRouter.InboxIdFor(agent, "ada@bazaar.test"), first.InboxGcId);
        Assert.All(provisioner.Created, c => Assert.Equal("inbox", c.Type));
        Assert.Equal("ada@bazaar.test", provisioner.Created[0].Metadata!["mailbox"]);
    }

    [Fact]
    public async Task The_router_uses_an_existing_inbox_gc()
    {
        var existing = Guid.NewGuid();
        var provisioner = new FakeProvisioner { Existing = existing };
        var router = new GcMailInboxRouter(new FakeDirectory(Guid.NewGuid()), provisioner);

        var route = await router.ResolveAsync(new DeliveryMailbox(Guid.NewGuid(), Guid.NewGuid(), Samples.Box), TestContext.Current.CancellationToken);

        Assert.Equal(existing, route!.InboxGcId);
        Assert.Empty(provisioner.Created);
    }

    [Fact]
    public async Task The_router_has_no_route_for_an_owner_address_or_an_unbound_soul()
    {
        var provisioner = new FakeProvisioner();

        Assert.Null(await new GcMailInboxRouter(new FakeDirectory(Guid.NewGuid()), provisioner)
            .ResolveAsync(new DeliveryMailbox(Guid.NewGuid(), null, Samples.Box), TestContext.Current.CancellationToken));
        Assert.Null(await new GcMailInboxRouter(new FakeDirectory(null), provisioner)
            .ResolveAsync(new DeliveryMailbox(Guid.NewGuid(), Guid.NewGuid(), Samples.Box), TestContext.Current.CancellationToken));
        Assert.Empty(provisioner.Created);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Registration_replaces_the_deferring_sinks_in_either_call_order(bool deliveryFirst)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IMailDeliveryStore>(new FakeStore());
        services.AddSingleton<PipelineSink>(new FakePipeline(_ => Samples.Delivered()));
        services.AddSingleton<IMailboxStore>(new FakeAddresses());
        services.AddSingleton<ISendLedger>(new SendLedger());
        if (deliveryFirst)
        {
            services.AddBazaarMailDelivery();
            services.AddBazaarMailBuiltIn();
        }
        else
        {
            services.AddBazaarMailBuiltIn();
            services.AddBazaarMailDelivery();
        }

        using var provider = services.BuildServiceProvider();

        Assert.IsType<InboundDeliverySink>(provider.GetRequiredService<Bazaar.Server.Mail.BuiltIn.IInboundMailSink>());
        Assert.IsType<SubmissionDeliverySink>(provider.GetRequiredService<IMailSubmissionSink>());
        Assert.IsType<ApprovalRequiredTierGate>(provider.GetRequiredService<IOutboundTierGate>());
    }

    [Fact]
    public void Without_the_pipeline_or_the_store_the_deferring_sinks_stay()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBazaarMailBuiltIn();
        services.AddBazaarMailDelivery();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<DeferringMailSink>(provider.GetRequiredService<Bazaar.Server.Mail.BuiltIn.IInboundMailSink>());
        Assert.IsType<DeferringMailSink>(provider.GetRequiredService<IMailSubmissionSink>());
    }

    [Fact]
    public async Task With_a_gc_writer_and_a_directory_the_composed_sink_uses_the_gc_route()
    {
        var agent = Guid.NewGuid();
        var writer = new FakeLogWriter();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IMailDeliveryStore>(new FakeStore());
        services.AddSingleton<PipelineSink>(new FakePipeline(_ => Samples.Delivered()));
        services.AddSingleton<IMailTriage>(new FakeTriage(FakeTriage.Accepted));
        services.AddSingleton<IMailboxAgentDirectory>(new FakeDirectory(agent));
        services.AddSingleton<IGcProvisioner>(new FakeProvisioner());
        services.AddSingleton<IGcLogWriter>(writer);
        services.AddBazaarMailBuiltIn();
        services.AddBazaarMailDelivery();
        using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<Bazaar.Server.Mail.BuiltIn.IInboundMailSink>().DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        Assert.Equal(GcMailInboxRouter.InboxIdFor(agent, "ada@bazaar.test"), Assert.Single(writer.Requests).GcId);
    }

    [Fact]
    public void The_manifests_are_not_default_installed_and_describe_themselves()
    {
        Assert.False(MailDeliveryComponent.ManifestDefinition.EnabledByDefault);
        Assert.False(string.IsNullOrWhiteSpace(MailDeliveryComponent.ManifestDefinition.Description));
        Assert.NotEmpty(MailDeliveryComponent.ManifestDefinition.Tags ?? []);
    }
}
