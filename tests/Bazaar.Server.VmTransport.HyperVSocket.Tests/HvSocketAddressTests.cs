using Bazaar.Guest.Agent;
using Bazaar.Server.VmTransport.HyperVSocket;
using Bazaar.Vms.Sockets;

namespace Bazaar.Server.VmTransport.HyperVSocket.Tests;

/// <summary>
/// Hyper-V socket address encoding, platform guards and the real listener. Real AF_HYPERV needs a Hyper-V host, so the socket test carries a
/// Category trait and skips itself where the OS lacks the family.
/// </summary>
public class HvSocketAddressTests
{
    [Fact]
    public void The_hyperv_address_has_the_sockaddr_hv_layout()
    {
        var vm = new Guid("11111111-2222-3333-4444-555555555555");
        var service = HvSocketAddress.ServiceIdForPort(5000);
        var bytes = new byte[HvSocketAddress.Size];

        HvSocketAddress.Encode(vm, service, bytes);

        Assert.Equal(36, bytes.Length);
        Assert.Equal(new byte[] { 34, 0, 0, 0 }, bytes.AsSpan(0, 4).ToArray());
        Assert.Equal(vm.ToByteArray(), bytes.AsSpan(4, 16).ToArray());
        Assert.Equal(service.ToByteArray(), bytes.AsSpan(20, 16).ToArray());
        Assert.True(HvSocketAddress.TryDecode(bytes, out var decodedVm, out var decodedService));
        Assert.Equal((vm, service), (decodedVm, decodedService));
    }

    [Fact]
    public void The_default_service_id_is_the_hyperv_template_for_port_5000_so_one_listener_serves_both_guest_kinds()
    {
        Assert.Equal(new Guid("00001388-facb-11e6-bd58-64006a7986d3"), HvSocketAddress.DefaultServiceId);
        Assert.Equal(HvSocketAddress.DefaultServiceId, HvSocketAddress.ServiceIdForPort(HvSocketAddress.DefaultPort));
        Assert.Equal(5000u, HvSocketAddress.DefaultPort);
        Assert.Equal(HvSocketAddress.DefaultServiceId, HvSocketListenerOptions.Default.ServiceId);
        Assert.Equal(Guid.Empty, HvSocketListenerOptions.Default.BindVmId);
        Assert.Equal(HvSocketAddress.DefaultServiceId, new GuestAgentOptions { VmId = "v", Nonce = "n", AllowedRoots = ["/"] }.HvSocketServiceId);
    }

    [Fact]
    public void A_hyperv_address_that_is_short_or_of_another_family_is_not_decoded()
    {
        var bytes = new byte[HvSocketAddress.Size];
        HvSocketAddress.Encode(Guid.NewGuid(), Guid.NewGuid(), bytes);

        Assert.False(HvSocketAddress.TryDecode(bytes.AsSpan(0, 35), out _, out _));
        bytes[0] = 2;
        Assert.False(HvSocketAddress.TryDecode(bytes, out _, out _));
        Assert.Throws<ArgumentException>(() => HvSocketAddress.Encode(Guid.Empty, Guid.Empty, new byte[10]));
    }

    [Fact]
    public void A_listener_without_a_fake_refuses_to_start_on_a_host_that_lacks_the_family()
    {
        if (!HvSocketListener.IsSupported)
        {
            Assert.Throws<PlatformNotSupportedException>(() => new HvSocketListener());
        }
    }

    [Fact]
    public async Task The_hyperv_guest_transport_fails_with_platform_not_supported_off_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<PlatformNotSupportedException>(
                () => HvSocketGuestTransport.ConnectAsync(HvSocketAddress.DefaultServiceId, TimeSpan.FromSeconds(1), TextWriter.Null, CancellationToken.None));
        }
    }

    [Fact]
    [Trait("Category", "HvSocket")]
    public async Task Real_hyperv_listener_binds_and_waits_on_a_windows_host()
    {
        Assert.SkipUnless(HvSocketListener.IsSupported, "Hyper-V sockets need a Windows host.");
        await using var listener = new HvSocketListener(new HvSocketListenerOptions(Guid.NewGuid()));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => listener.AcceptAsync("6f1c3b7a-2d48-4f6e-9a35-1b2c3d4e5f60", cts.Token).AsTask());
    }
}
