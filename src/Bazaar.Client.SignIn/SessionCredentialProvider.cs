namespace Bazaar.Client.SignIn;

/// <summary>
/// The signed-in person's access token, kept current for every client in the process (doc 32 section 5, doc 45 section 2.6). It wraps
/// the head's session store: a sign-in or refresh that saves a session updates <see cref="Current"/> at once, and a sign-out clears it.
/// <see cref="Current"/> is synchronous because HTTP clients read it per request; when the token is about to expire it starts one
/// background refresh (single flight) and keeps answering with the token it has until the new pair is saved.
/// </summary>
public sealed class SessionCredentialProvider : ISessionStore
{
    /// <summary>How long before expiry a refresh starts.</summary>
    public static readonly TimeSpan RefreshSkew = TimeSpan.FromSeconds(60);

    private readonly ISessionStore _inner;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private ClientSession? _session;
    private Func<CancellationToken, Task<SignInResult>>? _refresh;
    private int _refreshing;

    /// <param name="inner">The head's protected session store.</param>
    /// <param name="time">Clock for expiry. Tests pass a fixed one.</param>
    public SessionCredentialProvider(ISessionStore inner, TimeProvider? time = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The access token to send now, or null when this device is signed out.</summary>
    public string? Current
    {
        get
        {
            ClientSession? session;
            Func<CancellationToken, Task<SignInResult>>? refresh;
            lock (_gate)
            {
                session = _session;
                refresh = _refresh;
            }

            if (session is null) return null;
            if (refresh is not null && session.AccessTokenExpiresAt - RefreshSkew <= _time.GetUtcNow()) StartRefresh(refresh);
            return session.AccessToken;
        }
    }

    /// <summary>Supplies the refresh call, usually <c>ISignInService.RefreshAsync</c> built over this provider as its store.</summary>
    public void AttachRefresh(Func<CancellationToken, Task<SignInResult>> refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        lock (_gate) _refresh = refresh;
    }

    /// <summary>Loads the saved session so <see cref="Current"/> answers from the first request.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var saved = await _inner.LoadAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate) _session = saved;
    }

    /// <inheritdoc />
    public Task<ClientSession?> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);

    /// <inheritdoc />
    public async Task SaveAsync(ClientSession session, CancellationToken cancellationToken = default)
    {
        await _inner.SaveAsync(session, cancellationToken).ConfigureAwait(false);
        lock (_gate) _session = session;
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _inner.ClearAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate) _session = null;
    }

    private void StartRefresh(Func<CancellationToken, Task<SignInResult>> refresh)
    {
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await refresh(budget.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or OperationCanceledException)
            {
                // The old token keeps being sent; the server answers 401 and the person signs in again.
            }
            finally
            {
                Volatile.Write(ref _refreshing, 0);
            }
        });
    }
}
