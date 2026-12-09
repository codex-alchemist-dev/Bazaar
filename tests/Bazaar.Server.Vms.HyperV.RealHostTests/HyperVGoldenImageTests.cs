using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.VmTransport;
using Bazaar.Server.VmTransport.HyperVSocket;
using Bazaar.Vms.Sockets;

namespace Bazaar.Server.Vms.HyperV.RealHostTests;

/// <summary>
/// An agent hire on the real host: create a VM from a golden image that has the guest agent baked in, start it, deliver the nonce, wait for the
/// guest's Hello on a Hyper-V socket and run one command over the channel (doc 16 "Guest nonce", "Channel opener"). Needs
/// <c>BAZAAR_HYPERV_GOLDEN_IMAGE</c> and the service GUID registered under <c>GuestCommunicationServices</c> (docs/spikes/S-HYPERV-REALHOST.md).
/// The image's boot unit must start the agent with <c>--nonce-file</c>, <c>--nonce-wait-seconds</c> and <c>--vm-id</c> set to the hypervisor VM id.
/// </summary>
public sealed class HyperVGoldenImageTests
{
    [GoldenImageFact]
    public async Task A_hired_vm_boots_and_answers_a_guest_channel_ping()
    {
        var ct = TestContext.Current.CancellationToken;
        var golden = Environment.GetEnvironmentVariable(RealHostGate.GoldenImageVariable)!;
        var os = string.Equals(Environment.GetEnvironmentVariable(RealHostGate.GoldenOsVariable), "Windows", StringComparison.OrdinalIgnoreCase) ? VmOs.Windows : VmOs.Linux;
        Assert.True(File.Exists(golden), "The golden image does not exist.");

        await using var scratch = new RealHostScratch();
        var backend = scratch.Backend(new FixedParent(golden));
        var vm = scratch.Track(await backend.CreateChildAsync(new ImageVersionId(Guid.NewGuid()), new VmSpec(os, 2, os == VmOs.Windows ? 4096 : 2048, 30), ct));

        var hypervisorId = await scratch.Host.GetVmIdAsync(vm.BackendRef, ct) ?? throw new InvalidOperationException("The VM has no id.");
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        await using var listener = new HvSocketListener(HvSocketListenerOptions.Default);
        await backend.StartAsync(vm, ct);
        Assert.Equal(VmState.Running, await backend.GetStateAsync(vm, ct));

        // The Guest Service Interface is on for one copy only (HyperVGuestNonceDelivery).
        await new HyperVGuestNonceDelivery(scratch.Host, allowGuestService: true).DeliverAsync(vm.BackendRef, os, nonce, ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var connection = await listener.AcceptAsync(hypervisorId.ToString("D"), timeout.Token);
        await using var channel = await GuestChannel.OpenAsync(connection, new GuestHandshake(hypervisorId.ToString("D"), nonce), ct: timeout.Token);

        var output = new StringBuilder();
        var result = await channel.ExecAsync(
            new ExecRequest(os == VmOs.Windows ? [@"C:\Windows\System32\cmd.exe", "/c", "echo", "bazaar-ping"] : ["/bin/echo", "bazaar-ping"], os == VmOs.Windows ? @"C:\Windows\Temp" : "/tmp", [], TimeSpan.FromSeconds(30)),
            chunk =>
            {
                output.Append(chunk.Text);
                return Task.CompletedTask;
            },
            timeout.Token);

        Assert.True(result.ExitCode == 0 && !result.TimedOut);
        Assert.Contains("bazaar-ping", output.ToString(), StringComparison.Ordinal);

        await backend.StopAsync(vm, StopMode.Force, ct);
        await backend.RetireAsync(vm, ct);
    }

    private sealed class FixedParent(string path) : IHyperVParentResolver
    {
        public string ResolveParentDisk(ImageVersionId parent) => path;
    }
}
