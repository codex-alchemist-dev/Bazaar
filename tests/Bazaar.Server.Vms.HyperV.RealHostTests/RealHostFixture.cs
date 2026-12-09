using System.Diagnostics;
using Bazaar.Server.Vms.HyperV.PowerShell;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.HyperV.RealHostTests;

/// <summary>A scratch folder tree and a real <see cref="PowerShellHyperVHost"/> over it. Disposing removes every VM the test made.</summary>
internal sealed class RealHostScratch : IAsyncDisposable
{
    private readonly List<VmHandle> _vms = [];

    public RealHostScratch()
    {
        Root = Path.Combine(RealHostGate.ScratchRoot(), DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
        Images = Path.Combine(Root, "images");
        Vms = Path.Combine(Root, "vms");
        Scripts = Path.Combine(Root, "scripts");
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Vms);
        Directory.CreateDirectory(Scripts);
        Host = new PowerShellHyperVHost(new ProcessHyperVCommandRunner(), Scripts, Vms);
    }

    public string Root { get; }

    public string Images { get; }

    public string Vms { get; }

    public string Scripts { get; }

    public PowerShellHyperVHost Host { get; }

    public HyperVBackend Backend(IHyperVParentResolver parents) => new(Host, parents, new HyperVHostFacts());

    public VmHandle Track(VmHandle vm)
    {
        _vms.Add(vm);
        return vm;
    }

    /// <summary>Creates a blank dynamic parent VHDX named like a golden image (<c>&lt;32 hex&gt;.vhdx</c>). It has no OS, so a VM on it starts and then fails to boot.</summary>
    public static async Task<(ImageVersionId Id, string Path)> CreateBlankParentAsync(string imageDirectory)
    {
        var id = new ImageVersionId(Guid.NewGuid());
        var path = Path.Combine(imageDirectory, id.Value.ToString("N") + ".vhdx");
        await RunPowerShellAsync($"New-VHD -Path '{path}' -SizeBytes 64MB -Dynamic | Out-Null").ConfigureAwait(false);
        return (id, path);
    }

    public static async Task<string> RunPowerShellAsync(string command)
    {
        var info = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add(command);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"PowerShell failed ({process.ExitCode}): {await stderr.ConfigureAwait(false)}");
        }

        return await stdout.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var vm in _vms)
        {
            try
            {
                await Host.StopAsync(vm.BackendRef, force: true, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Already off or already gone.
            }

            try
            {
                await Host.RemoveAsync(vm.BackendRef, deleteDisk: true, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best effort; the scratch folder is deleted below.
            }
        }

        Host.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A locked VHDX is left for the next run's cleanup of the scratch root.
        }
    }
}
