using System.Net;
using Bazaar.Server.Mail.BuiltIn.Imap;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Bazaar.Server.Mail.BuiltIn.Smtp;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.Tls;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// Starts and stops the two SMTP listeners and the IMAP listener. They run only while the operator's choice says so (<c>mail.enabled</c> true and
/// <c>mail.backend</c> <c>builtin_server</c>, read through <see cref="IBuiltInMailActivation"/>; no implementation means off), with a
/// usable TLS certificate (<see cref="ICertificateProvider"/>) and, for a non-loopback bind, the owner's approval flag. Anything missing
/// leaves the listeners down and the module unhealthy, never half open. The choice is re-read on an interval, so turning the back end
/// off or on takes effect without a restart. The certificate is loaded when the listeners start; a renewed one needs a restart of them.
/// </summary>
internal sealed class BuiltInMailHostedService(
    IServiceProvider services,
    IOptions<BuiltInMailHostOptions> hostOptions,
    BuiltInMailState state,
    ILogger<BuiltInMailHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(30);

    private Running? _running;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await ReconcileAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(_pollInterval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            await StopListenersAsync().ConfigureAwait(false);
        }
    }

    /// <summary>One look at the choice: start, stop or keep the listeners. Public to the module so tests drive it without waiting.</summary>
    internal async Task ReconcileAsync(CancellationToken ct)
    {
        try
        {
            var activation = services.GetService<IBuiltInMailActivation>();
            var choice = activation is null ? new BuiltInMailActivation(false, 0) : await activation.GetAsync(ct).ConfigureAwait(false);
            if (!choice.Active)
            {
                await StopListenersAsync().ConfigureAwait(false);
                state.Set(BuiltInMailStatus.Inactive, "mail is off or another back end is chosen");
                return;
            }

            var plan = await ReadPlanAsync(choice, ct).ConfigureAwait(false);
            if (plan.Address is null || (!IPAddress.IsLoopback(plan.Address) && !hostOptions.Value.OwnerApprovedWideBind))
            {
                await StopListenersAsync().ConfigureAwait(false);
                state.Set(BuiltInMailStatus.WideBindNotApproved, "the bind is not loopback and the owner has not approved a wide bind");
                return;
            }

            if (_running is { } current && current.Plan == plan)
            {
                return;
            }

            await StopListenersAsync().ConfigureAwait(false);
            await StartListenersAsync(plan, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.ReconcileFailed(ex);
            await StopListenersAsync().ConfigureAwait(false);
            state.Set(BuiltInMailStatus.Failed, "the listeners could not be started");
        }
    }

    private async Task StartListenersAsync(Plan plan, CancellationToken ct)
    {
        var store = services.GetService<IMailboxStore>();
        if (store is null)
        {
            state.Set(BuiltInMailStatus.Failed, "no mailbox store is registered");
            return;
        }

        var provider = services.GetService<ICertificateProvider>();
        if (provider is null)
        {
            state.Set(BuiltInMailStatus.NoCertificate, "no TLS certificate provider is registered; the listeners are not started");
            return;
        }

        ServerCertificate certificate;
        try
        {
            certificate = await provider.LoadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.CertificateFailed(ex);
            state.Set(BuiltInMailStatus.NoCertificate, "the TLS certificate could not be loaded; the listeners are not started");
            return;
        }

        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var shared = new SmtpListenerServices(
            store,
            services.GetService<IMailboxAuthenticator>() ?? new DenyAllMailboxAuthenticator(),
            services.GetService<IInboundMailSink>() ?? new DeferringMailSink(),
            new GatedMailSubmissionSink(services.GetService<IMailSubmissionSink>() ?? new DeferringMailSink(), services.GetServices<IMailSendGate>()),
            services.GetService<IMailParser>(),
            new ConnectionGate(plan.GlobalConnections, plan.ConnectionsPerIp),
            new AuthFailureLimiter(plan.AuthFailuresPerIpHour, TimeSpan.FromHours(1), clock),
            clock,
            logger);

        var receive = new BuiltInSmtpListener(plan.Options(MailListenerRole.Receive, plan.SmtpPort), certificate.Certificate, shared);
        var submission = new BuiltInSmtpListener(plan.Options(MailListenerRole.Submission, plan.SubmissionPort), certificate.Certificate, shared);
        try
        {
            await receive.StartAsync().ConfigureAwait(false);
            await submission.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.BindFailed(ex);
            await receive.DisposeAsync().ConfigureAwait(false);
            await submission.DisposeAsync().ConfigureAwait(false);
            certificate.Dispose();
            state.Set(BuiltInMailStatus.Failed, "the listeners could not bind their ports");
            return;
        }

        var imap = TryStartImap(plan, shared, store, certificate);
        _running = new Running(plan, receive, submission, imap, certificate);
        if (imap is null)
        {
            state.Set(BuiltInMailStatus.ImapUnavailable, "the IMAP listener is not running: no mailbox read store, or its port could not be bound");
            return;
        }

        state.Set(BuiltInMailStatus.Running, "listening");
    }

    /// <summary>
    /// Starts the IMAP listener on the same bind address, sharing the connection gate and the failed-login limiter with SMTP. It needs
    /// the mailbox read store; without one, or when its port is taken, only IMAP stays down (the SMTP listeners keep running) and the
    /// module reports itself unhealthy.
    /// </summary>
    private ImapListener? TryStartImap(Plan plan, SmtpListenerServices shared, IMailboxStore store, ServerCertificate certificate)
    {
        var readStore = services.GetService<IMailboxReadStore>();
        if (readStore is null)
        {
            return null;
        }

        var options = plan.ImapOptions();
        var imap = new ImapListener(
            options,
            certificate.Certificate,
            new ImapServices(store, readStore, shared.Authenticator, shared.Gate, shared.AuthLimiter, logger, services.GetService<IImapMessageStructureReader>(), services.GetService<IImapMessagePartReader>()));
        try
        {
            imap.Start();
            return imap;
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or InvalidOperationException)
        {
            logger.BindFailed(ex);
            _ = imap.DisposeAsync().AsTask();
            return null;
        }
    }

    private async Task StopListenersAsync()
    {
        if (_running is not { } running)
        {
            return;
        }

        _running = null;
        await running.Receive.DisposeAsync().ConfigureAwait(false);
        await running.Submission.DisposeAsync().ConfigureAwait(false);
        if (running.Imap is not null)
        {
            await running.Imap.DisposeAsync().ConfigureAwait(false);
        }

        running.Certificate.Dispose();
    }

    private async Task<Plan> ReadPlanAsync(BuiltInMailActivation choice, CancellationToken ct)
    {
        var store = services.GetService<ISettingStore>();
        async Task<T> Read<T>(SettingKey<T> key) => store is null ? key.Default : await store.GetAsync(key, cancellationToken: ct).ConfigureAwait(false);

        return new Plan(
            BuiltInMailSettings.ParseBind(await Read(BuiltInMailSettings.Bind).ConfigureAwait(false)),
            await Read(BuiltInMailSettings.SmtpPort).ConfigureAwait(false),
            await Read(BuiltInMailSettings.SubmissionPort).ConfigureAwait(false),
            choice.MaxMessageBytes,
            await Read(BuiltInMailSettings.MaxRecipients).ConfigureAwait(false),
            await Read(BuiltInMailSettings.AuthFailuresPerIpHour).ConfigureAwait(false),
            await Read(BuiltInMailSettings.ConnectionsPerIp).ConfigureAwait(false),
            BuiltInMailFloors.MaxConnectionsGlobal,
            await Read(BuiltInMailSettings.ImapPort).ConfigureAwait(false),
            await Read(BuiltInMailSettings.ImapMaxFetchMessages).ConfigureAwait(false),
            await Read(BuiltInMailSettings.ImapMaxSessionMinutes).ConfigureAwait(false));
    }

    /// <summary>Everything that decides how the listeners look. A changed plan restarts them.</summary>
    private sealed record Plan(
        IPAddress? Address,
        int SmtpPort,
        int SubmissionPort,
        long MaxMessageBytes,
        int MaxRecipients,
        int AuthFailuresPerIpHour,
        int ConnectionsPerIp,
        int GlobalConnections,
        int ImapPort,
        int ImapMaxFetchMessages,
        int ImapMaxSessionMinutes)
    {
        public BuiltInListenerOptions Options(MailListenerRole role, int port) => BuiltInListenerOptions.Create(
            role, Address!, port, MaxMessageBytes, MaxRecipients, AuthFailuresPerIpHour, ConnectionsPerIp, GlobalConnections);

        public ImapListenerOptions ImapOptions() => ImapListenerOptions.Create(
            Address!, ImapPort, AuthFailuresPerIpHour, ConnectionsPerIp, GlobalConnections,
            maxSession: TimeSpan.FromMinutes(Math.Max(1, ImapMaxSessionMinutes)), maxFetchMessages: ImapMaxFetchMessages);
    }

    private sealed record Running(Plan Plan, BuiltInSmtpListener Receive, BuiltInSmtpListener Submission, ImapListener? Imap, ServerCertificate Certificate);
}
