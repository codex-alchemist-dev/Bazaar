using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.InstanceIdentity;

/// <summary>
/// Makes sure the instance id exists on every start, so an install that was set up before <see cref="InstanceIdentityStep"/> existed gets
/// one without re-running setup. It only calls the idempotent <see cref="IInstanceIdProvisioner.EnsureAsync"/>, so a normal start changes
/// nothing. It never stops the host: when the database is unavailable it retries with a growing pause, and until it succeeds the id is
/// absent and consumers (the data-subject export) refuse, which is the fail-closed behaviour. No provisioner composed means no Postgres
/// provider, and the service does nothing.
/// </summary>
public sealed class InstanceIdentityStartup(IInstanceIdProvisioner? provisioner, TimeProvider? time = null) : BackgroundService
{
    private static readonly TimeSpan _firstPause = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _maxPause = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>True once the id was confirmed stored during this run.</summary>
    public bool Ensured { get; private set; }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (provisioner is null)
            return;

        var pause = _firstPause;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Ensured = !string.IsNullOrWhiteSpace(await provisioner.EnsureAsync(stoppingToken).ConfigureAwait(false));
                if (Ensured)
                    return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // An unreachable database must not stop the host; the export refuses until the id exists.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            try
            {
                await Task.Delay(pause, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, _maxPause.Ticks));
        }
    }
}
