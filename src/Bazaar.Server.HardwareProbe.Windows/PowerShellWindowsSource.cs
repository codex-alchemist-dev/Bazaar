using System.ComponentModel;
using System.Diagnostics;

namespace Bazaar.Server.HardwareProbe.Windows;

/// <summary>
/// The PowerShell fallback source of the Windows provider (doc 74 section 5.2, open question 5). Each query is one fixed script with a
/// fixed argument vector: no shell string building and no input from anywhere. A missing PowerShell, a timeout, a non-zero exit or an
/// access error is null, which the provider turns into a <c>wmi.unavailable</c> note. A managed CIM source can replace this without
/// touching the provider.
/// </summary>
public sealed class PowerShellWindowsSource(IProcessRunner runner) : IWindowsHardwareSource
{
    /// <summary>The PowerShell timeout (doc 74 section 5.2, PROPOSED).</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private const string _display = @"HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0*";

    private static readonly IReadOnlyDictionary<WindowsQuery, string> _scripts = new Dictionary<WindowsQuery, string>
    {
        [WindowsQuery.Processor] = "Get-CimInstance Win32_Processor | Select-Object Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed,VirtualizationFirmwareEnabled | ConvertTo-Json -Compress",
        [WindowsQuery.ComputerSystem] = "Get-CimInstance Win32_ComputerSystem | Select-Object TotalPhysicalMemory,HypervisorPresent | ConvertTo-Json -Compress",
        [WindowsQuery.VideoController] = "Get-CimInstance Win32_VideoController | Select-Object Name,AdapterRAM,DriverVersion,PNPDeviceID | ConvertTo-Json -Compress",
        [WindowsQuery.VideoRegistry] =
            $"Get-ItemProperty '{_display}' -ErrorAction SilentlyContinue | Where-Object {{ $_.MatchingDeviceId }} | ForEach-Object {{ [pscustomobject]@{{ MatchingDeviceId = $_.MatchingDeviceId; MemorySize = [int64]$_.'HardwareInformation.qwMemorySize' }} }} | ConvertTo-Json -Compress",
        [WindowsQuery.PhysicalDisk] = "Get-PhysicalDisk | Select-Object FriendlyName,Size,@{n='MediaType';e={\"$($_.MediaType)\"}},@{n='BusType';e={\"$($_.BusType)\"}} | ConvertTo-Json -Compress",
        [WindowsQuery.NetAdapter] = "Get-NetAdapter -Physical | Where-Object Status -eq 'Up' | Select-Object Name,@{n='Mbps';e={[int64]($_.Speed / 1000000)}} | ConvertTo-Json -Compress",
        [WindowsQuery.HyperV] = "Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All | Select-Object @{n='State';e={\"$($_.State)\"}} | ConvertTo-Json -Compress",
        [WindowsQuery.Battery] = "Get-CimInstance Win32_Battery | Select-Object BatteryStatus | ConvertTo-Json -Compress",
        [WindowsQuery.Npu] = "Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'NPU|Neural' } | Select-Object @{n='Name';e={$_.FriendlyName}} | ConvertTo-Json -Compress",
    };

    /// <inheritdoc />
    public async Task<string?> QueryJsonAsync(WindowsQuery query, CancellationToken ct)
    {
        if (!_scripts.TryGetValue(query, out var script))
        {
            return null;
        }

        var result = await runner.RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script], Timeout, ct).ConfigureAwait(false);
        return result.Succeeded ? result.StdOut : null;
    }

    /// <summary>The scripts, for tests that check they hold no placeholder or user input.</summary>
    internal static IReadOnlyCollection<string> Scripts => _scripts.Values.ToArray();
}

/// <summary>Runs a program with an argument list and a timeout. A program that is not installed is <see cref="ProcessOutput.Missing"/>.</summary>
public sealed class WindowsProcessRunner : IProcessRunner
{
    private const int _maxOutputChars = 256 * 1024;

    /// <inheritdoc />
    public async Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
        {
            info.ArgumentList.Add(a);
        }

        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return ProcessOutput.Missing;
        }

        if (process is null)
        {
            return ProcessOutput.Missing;
        }

        using (process)
        {
            process.StandardInput.Close();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = process.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                var text = await stdout.ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                return new ProcessOutput(true, false, process.ExitCode, text.Length > _maxOutputChars ? text[.._maxOutputChars] : text);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                return new ProcessOutput(true, true, -1, string.Empty);
            }
        }
    }
}
