using System.Diagnostics;
using Bazaar.Server.Providers;

namespace Bazaar.Server.SleepWake.Systemd;

/// <summary>What the provider needs to know about the machine. A seam so the probe is tested without a Linux host.</summary>
public interface ISystemdEnvironment
{
    /// <summary>True on Linux.</summary>
    bool IsLinux { get; }

    /// <summary>True when systemd is the running init (the <c>sd_booted</c> test).</summary>
    bool SystemdBooted { get; }

    /// <summary>True when the process may install system units (root).</summary>
    bool IsPrivileged { get; }

    /// <summary>True when <c>systemctl</c> answers.</summary>
    ValueTask<bool> SystemctlResponsiveAsync(CancellationToken ct);
}

/// <summary>Writes and removes unit files. Installing system units needs a privilege step that doc 75 leaves open (Q6), so none ships.</summary>
public interface ISystemdUnitSink
{
    /// <summary>Installs and starts the socket for <paramref name="units"/>.</summary>
    ValueTask InstallAsync(string serviceId, SystemdUnits units, CancellationToken ct);

    /// <summary>Stops and removes the units of a service.</summary>
    ValueTask RemoveAsync(string serviceId, CancellationToken ct);
}

/// <summary>
/// The Linux socket-unit provider (doc 75 section 5.4, <see cref="ActivationMode.SocketUnit"/>): unit text and an availability probe.
/// <see cref="ProbeAsync"/> reports unusable on a host that is not Linux, is not booted by systemd, has no responsive
/// <c>systemctl</c>, runs unprivileged (installing socket units needs root, doc 75 Q6; the relay provider serves those installs), or
/// has no <see cref="ISystemdUnitSink"/> registered, so the coordinator never selects a mode it cannot install. No installer ships
/// in this module: that is the privileged step still open.
/// </summary>
public sealed class SystemdActivationProvider(ISystemdEnvironment environment, ISystemdUnitSink? sink = null, string proxydPath = SystemdUnitGenerator.DefaultProxydPath)
    : IActivationProvider
{
    /// <inheritdoc />
    public ActivationMode Mode => ActivationMode.SocketUnit;

    /// <inheritdoc />
    public async ValueTask<ProviderStatus> ProbeAsync(CancellationToken ct)
    {
        string? why = null;
        if (!environment.IsLinux)
        {
            why = "not a Linux host";
        }
        else if (!environment.SystemdBooted)
        {
            why = "systemd is not the running init";
        }
        else if (!environment.IsPrivileged)
        {
            why = "installing socket units needs privilege; this process is unprivileged (doc 75 Q6)";
        }
        else if (sink is null)
        {
            why = "no unit installer is registered (doc 75 Q6)";
        }
        else if (!await environment.SystemctlResponsiveAsync(ct).ConfigureAwait(false))
        {
            why = "systemctl did not answer";
        }

        return why is null
            ? new ProviderStatus("systemd-socket", true, ["socket-proxyd"], null)
            : new ProviderStatus("systemd-socket", false, [], why);
    }

    /// <inheritdoc />
    public async ValueTask InstallAsync(ActivationSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var units = SystemdUnitGenerator.Generate(spec, proxydPath);
        if (sink is null)
        {
            throw new InvalidOperationException("No unit installer is registered, so socket units cannot be installed.");
        }

        await sink.InstallAsync(spec.ServiceId, units, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask RemoveAsync(string serviceId, CancellationToken ct)
    {
        if (sink is not null)
        {
            await sink.RemoveAsync(serviceId, ct).ConfigureAwait(false);
        }
    }
}

/// <summary>The real machine. Reads only: the init test, the effective user and a two second <c>systemctl --version</c>.</summary>
public sealed class HostSystemdEnvironment : ISystemdEnvironment
{
    /// <inheritdoc />
    public bool IsLinux => OperatingSystem.IsLinux();

    /// <inheritdoc />
    public bool SystemdBooted => IsLinux && Directory.Exists("/run/systemd/system");

    /// <inheritdoc />
    public bool IsPrivileged => Environment.IsPrivilegedProcess;

    /// <inheritdoc />
    public async ValueTask<bool> SystemctlResponsiveAsync(CancellationToken ct)
    {
        if (!SystemdBooted)
        {
            return false;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo("systemctl", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return false;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
    }
}
