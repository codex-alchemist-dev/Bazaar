using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Bazaar.Server.Mail.BuiltIn.Net;
using Bazaar.Server.Mail.Parsing;
using Microsoft.Extensions.Logging;
using SmtpServer;
using SmtpServer.ComponentModel;

namespace Bazaar.Server.Mail.BuiltIn.Smtp;

/// <summary>What one listener needs from the rest of the server. Shared limiters and gate are passed in so both listeners count together.</summary>
internal sealed record SmtpListenerServices(
    IMailboxStore Store,
    IMailboxAuthenticator Authenticator,
    IInboundMailSink InboundSink,
    IMailSubmissionSink SubmissionSink,
    IMailParser? Parser,
    ConnectionGate Gate,
    AuthFailureLimiter AuthLimiter,
    TimeProvider Clock,
    ILogger Logger);

/// <summary>
/// One SMTP listener (port 25 receive or port 587 submission): the engine, the module's own accept loop, the rules of
/// <see cref="SessionGuard"/> and the handlers. Receive offers STARTTLS and never AUTH; submission offers AUTH only after TLS and
/// refuses everything else before it. The certificate is required: there is no plaintext-only mode.
/// </summary>
internal sealed class BuiltInSmtpListener : IAsyncDisposable
{
    private readonly BuiltInListenerOptions _options;
    private readonly SmtpListenerServices _services;
    private readonly GuardedListenerFactory _listeners;
    private readonly SmtpServer.SmtpServer _server;
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;

    public BuiltInSmtpListener(BuiltInListenerOptions options, X509Certificate certificate, SmtpListenerServices services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(services);
        _options = options;
        _services = services;

        var isSubmission = options.Role == MailListenerRole.Submission;
        _listeners = new GuardedListenerFactory(
            options.Address.ToString(),
            options.Port,
            services.Gate,
            options.MaxLineBytes,
            options.CommandWait + TimeSpan.FromSeconds(5),
            services.Logger);

        var serverOptions = new SmtpServerOptionsBuilder()
            .ServerName("bazaar")
            .MaxMessageSize((int)Math.Min(options.MaxMessageBytes, int.MaxValue), MaxMessageSizeHandling.Strict)
            .CommandWaitTimeout(options.CommandWait)
            .MaxRetryCount(5)
            .MaxAuthenticationAttempts(options.MaxFailedAuthPerConnection)
            .Endpoint(e => e
                .Port(options.Port)
                .Certificate(certificate)
                .SupportedSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13)
                .IsSecure(false)
                .AuthenticationRequired(isSubmission)
                .AllowUnsecureAuthentication(false)
                .SessionTimeout(TimeSpan.FromMinutes(10)))
            .Build();

        var provider = new ServiceProvider();
        provider.Add(_listeners);
        if (isSubmission)
        {
            provider.Add(new SubmissionMailboxFilter(services.Store, services.Logger));
            provider.Add(new SubmissionMessageStore(services.Parser, services.SubmissionSink, services.Logger));
            provider.Add((SmtpServer.Authentication.IUserAuthenticator)new SubmissionUserAuthenticator(
                services.Authenticator, services.Store, services.AuthLimiter, options, services.Logger));
        }
        else
        {
            provider.Add(new ReceiveMailboxFilter(services.Store, services.Logger));
            provider.Add(new ReceiveMessageStore(services.Store, services.InboundSink, services.Clock, services.Logger));
        }

        _server = new SmtpServer.SmtpServer(serverOptions, isSubmission ? provider : new NoAuthServiceProvider(provider));
        var guard = new SessionGuard(options, services.Logger);
        _server.SessionCreated += (_, e) => guard.Attach(e.Context);
        _server.SessionFaulted += (_, e) =>
        {
            var error = e.Exception.GetType().Name;
            services.Logger.SessionError(error);
        };
    }

    /// <summary>The bound endpoint. Valid once <see cref="StartAsync"/> returned; port 0 resolves to the real port.</summary>
    public IPEndPoint LocalEndPoint => _listeners.LocalEndPoint ?? throw new InvalidOperationException("The listener is not started.");

    /// <summary>Binds and starts accepting. Returns once the socket is bound.</summary>
    public async Task StartAsync()
    {
        _running = _server.StartAsync(_stop.Token);
        // The engine creates the listener on its own task; wait (briefly) until the socket is bound so the caller can connect.
        var deadline = Environment.TickCount64 + 5000;
        while (_listeners.LocalEndPoint is null)
        {
            if (_running.IsFaulted)
            {
                throw new InvalidOperationException("The mail listener could not start.", _running.Exception);
            }

            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("The mail listener did not bind in time.");
            }

            await Task.Delay(5).ConfigureAwait(false);
        }

        _services.Logger.ListenerStarted(_options.Role, _listeners.LocalEndPoint);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _server.Shutdown();
        _listeners.Stop();
        if (_running is not null)
        {
            try
            {
                await _running.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or AggregateException)
            {
                // Shutting down: the engine's cancellation surfaces here.
            }
        }

        _stop.Dispose();
    }
}

/// <summary>
/// Hides every authenticator from the engine, so the receive listener never advertises AUTH (the engine otherwise offers it after
/// STARTTLS, whatever the endpoint says). Everything else passes through.
/// </summary>
internal sealed class NoAuthServiceProvider(IServiceProvider inner) : IServiceProvider
{
    public object? GetService(Type serviceType) =>
        serviceType == typeof(SmtpServer.Authentication.IUserAuthenticator) || serviceType == typeof(SmtpServer.Authentication.IUserAuthenticatorFactory)
            ? null
            : inner.GetService(serviceType);
}
