using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.SealedStorage.AuditAnchor;

/// <summary>
/// The audit-log seal anchor (doc 61 "Audit-log anchor", doc 48 section 5.5a). Each published point is appended to the audit chain through
/// the one audit writer (Cdax.Tabula hashes it) as <c>seal.anchor.publish</c>, and a shred as <c>seal.anchor.clear</c>. The chain lives in
/// Postgres, apart from the data root, so deleting or restoring the sealed folders together with a local anchor file no longer hides a
/// rollback or a deleted scope.
/// <para>
/// It layers over a local anchor and never weakens it. A publish always reaches the local anchor first. A read returns the newer of the two
/// points. When the audit log cannot be reached (Postgres not up yet, the audit component off, a database error), the local anchor answers
/// alone and the audit leg is retried after <see cref="RetryAfter"/>. Reaching the audit log while the database credential is itself being
/// read from sealed storage would be circular, so a re-entrant call from the audit log's own start-up also falls back to the local anchor.
/// </para>
/// </summary>
public sealed partial class AuditLogSealAnchor : ISealAnchor, IAsyncDisposable, IDisposable
{
    /// <summary>Audit kind of a published point.</summary>
    public const string PublishKind = "seal.anchor.publish";

    /// <summary>Audit kind of a forgotten scope.</summary>
    public const string ClearKind = "seal.anchor.clear";

    private const string _actor = "system:sealed-storage";
    private static readonly string[] _kinds = [PublishKind, ClearKind];

    private readonly ISealAnchor _local;
    private readonly IServiceProvider _services;
    private readonly ILogger<AuditLogSealAnchor> _logger;
    private readonly TimeProvider _time;
    private readonly AsyncLocal<bool> _resolving = new();
    private readonly object _gate = new();
    private readonly AuditLogSealAnchorOptions _options;
    private readonly Dictionary<string, ScopeState> _scopes = new(StringComparer.Ordinal);
    private bool _disposed;
    private (IAuditLog Log, IAuditLogLookup Lookup)? _audit;
    private DateTimeOffset _retryAt = DateTimeOffset.MinValue;

    /// <summary>Creates the layered anchor. <paramref name="services"/> is read lazily for the audit log.</summary>
    public AuditLogSealAnchor(ISealAnchor local, IServiceProvider services, ILogger<AuditLogSealAnchor> logger, TimeProvider? time = null, AuditLogSealAnchorOptions? options = null)
    {
        _options = options ?? new AuditLogSealAnchorOptions();
        _options.Validate();
        _local = local ?? throw new ArgumentNullException(nameof(local));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>How long the audit leg stays skipped after a failure, so a down database costs one failed attempt, not one per scope open.</summary>
    public static TimeSpan RetryAfter { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether the last attempt reached the audit log. False means only the local anchor is protecting rollback right now.</summary>
    public bool AuditReachable { get; private set; }

    /// <inheritdoc />
    public async ValueTask<SealAnchorPoint?> GetAsync(string scope, CancellationToken cancellationToken)
    {
        var local = await _local.GetAsync(scope, cancellationToken).ConfigureAwait(false);
        var (_, remote) = await RunAsync<SealAnchorPoint?>(async (_, lookup) => await ReadAsync(lookup, scope, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return remote is null || local is not null && local.Generation > remote.Generation ? local : remote;
    }

    /// <inheritdoc />
    public async ValueTask PublishAsync(string scope, SealAnchorPoint point, CancellationToken cancellationToken)
    {
        await _local.PublishAsync(scope, point, cancellationToken).ConfigureAwait(false);
        var window = _options.CoalesceWindow;
        if (window == TimeSpan.Zero)
        {
            await AppendPublishAsync(scope, point, cancellationToken).ConfigureAwait(false);
            return;
        }

        TimeSpan? dueIn = null;
        var appendNow = false;
        lock (_gate)
        {
            if (_disposed)
            {
                appendNow = true;
            }
            else
            {
                var state = StateFor(scope);
                var now = _time.GetUtcNow();
                var quietFor = now - state.LastAppendAt;
                if (state.Pending is null && quietFor >= window)
                {
                    appendNow = true; // Leading edge: the first publish after a quiet window is on the chain at once.
                    state.LastAppendAt = now;
                }
                else
                {
                    if (state.Pending is null || point.Generation > state.Pending.Generation)
                    {
                        state.Pending = point; // The newest point replaces the older pending one; it is never dropped.
                    }

                    if (state.Timer is null)
                    {
                        dueIn = TimeSpan.FromTicks(Math.Max(window.Ticks - quietFor.Ticks, TimeSpan.TicksPerMillisecond));
                        state.Timer = _time.CreateTimer(_ => _ = FlushScopeAsync(scope), null, dueIn.Value, Timeout.InfiniteTimeSpan);
                    }
                }
            }
        }

        if (appendNow && !await AppendPublishAsync(scope, point, cancellationToken).ConfigureAwait(false))
        {
            HoldForRetry(scope, point);
        }
    }

    /// <summary>
    /// Appends every pending point now, newest per scope. Called when the anchor is disposed (host shutdown) and by tests. A point whose
    /// append fails stays pending and is retried on the timer.
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        string[] scopes;
        lock (_gate)
        {
            scopes = [.. _scopes.Where(kv => kv.Value.Pending is not null).Select(kv => kv.Key)];
        }

        foreach (var scope in scopes)
        {
            await FlushScopeAsync(scope, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Flushes like <see cref="DisposeAsync"/>, for a container that is disposed synchronously.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        try
        {
            await FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                foreach (var state in _scopes.Values)
                {
                    state.Timer?.Dispose();
                    state.Timer = null;
                }
            }
        }
    }

    private async Task FlushScopeAsync(string scope, CancellationToken cancellationToken = default)
    {
        SealAnchorPoint? point;
        lock (_gate)
        {
            if (!_scopes.TryGetValue(scope, out var state))
            {
                return;
            }

            state.Timer?.Dispose();
            state.Timer = null;
            point = state.Pending;
            state.Pending = null;
        }

        if (point is null)
        {
            return;
        }

        if (await AppendPublishAsync(scope, point, cancellationToken).ConfigureAwait(false))
        {
            lock (_gate)
            {
                StateFor(scope).LastAppendAt = _time.GetUtcNow();
            }
        }
        else
        {
            HoldForRetry(scope, point);
        }
    }

    /// <summary>Keeps a point whose append failed and retries it later; an append never drops the newest point.</summary>
    private void HoldForRetry(string scope, SealAnchorPoint point)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var state = StateFor(scope);
            if (state.Pending is null || point.Generation > state.Pending.Generation)
            {
                state.Pending = point;
            }

            state.Timer ??= _time.CreateTimer(_ => _ = FlushScopeAsync(scope), null, RetryAfter + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        }
    }

    private ScopeState StateFor(string scope)
    {
        if (!_scopes.TryGetValue(scope, out var state))
        {
            state = new ScopeState();
            _scopes[scope] = state;
        }

        return state;
    }

    /// <summary>Appends one publish row unless the chain already holds this generation or newer. False when the audit log is not usable now.</summary>
    private async Task<bool> AppendPublishAsync(string scope, SealAnchorPoint point, CancellationToken cancellationToken)
    {
        var (ok, _) = await RunAsync<object?>(async (log, lookup) =>
        {
            var current = await ReadAsync(lookup, scope, cancellationToken).ConfigureAwait(false);
            if (current is not null && current.Generation >= point.Generation)
            {
                return null;
            }

            var payload = new JsonObject
            {
                ["scope"] = scope,
                ["generation"] = point.Generation,
                ["manifestHash"] = Convert.ToHexStringLower(point.ManifestHash),
            };
            await log.AppendAsync(new AuditEntry(_time.GetUtcNow(), _actor, PublishKind, payload.ToJsonString()), cancellationToken).ConfigureAwait(false);
            return null;
        }, cancellationToken).ConfigureAwait(false);
        return ok;
    }

    /// <inheritdoc />
    public async ValueTask ClearAsync(string scope, CancellationToken cancellationToken)
    {
        await _local.ClearAsync(scope, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            // The scope is gone: a pending point for it would only re-announce a scope that was shredded.
            if (_scopes.Remove(scope, out var state))
            {
                state.Timer?.Dispose();
            }
        }

        await RunAsync<object?>(async (log, lookup) =>
        {
            if (await lookup.FindLatestAsync(_kinds, "scope", scope, cancellationToken).ConfigureAwait(false) is not { Kind: PublishKind })
            {
                return null; // Nothing remembered, or already cleared.
            }

            var payload = new JsonObject { ["scope"] = scope };
            await log.AppendAsync(new AuditEntry(_time.GetUtcNow(), _actor, ClearKind, payload.ToJsonString()), cancellationToken).ConfigureAwait(false);
            return null;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SealAnchorPoint?> ReadAsync(IAuditLogLookup lookup, string scope, CancellationToken cancellationToken)
    {
        var row = await lookup.FindLatestAsync(_kinds, "scope", scope, cancellationToken).ConfigureAwait(false);
        if (row is null || row.Kind == ClearKind)
        {
            return null;
        }

        using var document = JsonDocument.Parse(row.Payload);
        var generation = document.RootElement.GetProperty("generation").GetInt64();
        var hash = Convert.FromHexString(document.RootElement.GetProperty("manifestHash").GetString() ?? string.Empty);
        return new SealAnchorPoint(generation, hash);
    }

    /// <summary>Runs one audit-leg step. <c>Ok</c> is false when the audit log is not usable right now; this never throws for that.</summary>
    private async Task<(bool Ok, T? Value)> RunAsync<T>(Func<IAuditLog, IAuditLogLookup, Task<T?>> step, CancellationToken cancellationToken)
    {
        if (_time.GetUtcNow() < _retryAt || ResolveAudit() is not { } audit)
        {
            return (false, default);
        }

        try
        {
            var result = await step(audit.Log, audit.Lookup).ConfigureAwait(false);
            AuditReachable = true;
            return (true, result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AuditReachable = false;
            _retryAt = _time.GetUtcNow() + RetryAfter;
            LogAuditUnavailable(ex.GetType().Name);
            return (false, default);
        }
    }

    private (IAuditLog Log, IAuditLogLookup Lookup)? ResolveAudit()
    {
        lock (_gate)
        {
            if (_audit is not null)
            {
                return _audit;
            }
        }

        if (_resolving.Value)
        {
            return null; // The audit log's own construction is reading sealed storage: local anchor only.
        }

        _resolving.Value = true;
        try
        {
            var log = _services.GetService(typeof(IAuditLog)) as IAuditLog;
            var lookup = _services.GetService(typeof(IAuditLogLookup)) as IAuditLogLookup;
            if (log is null || lookup is null)
            {
                return null;
            }

            lock (_gate)
            {
                _audit = (log, lookup);
                return _audit;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _retryAt = _time.GetUtcNow() + RetryAfter;
            LogAuditUnavailable(ex.GetType().Name);
            return null;
        }
        finally
        {
            _resolving.Value = false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The audit log is not reachable for the sealed-storage anchor ({Reason}); the local anchor answers alone until it is.")]
    private partial void LogAuditUnavailable(string reason);

    private sealed class ScopeState
    {
        public DateTimeOffset LastAppendAt { get; set; } = DateTimeOffset.MinValue;

        public SealAnchorPoint? Pending { get; set; }

        public ITimer? Timer { get; set; }
    }
}
