using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.HyperV.PowerShell;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Vms.HyperV.Tests;

/// <summary>Tests the Hyper-V guest peer id against the in-memory host, and the PowerShell calls behind the new host operations.</summary>
public sealed class HyperVGuestPeerIdsTests : IDisposable
{
    private static readonly string _vm = HyperVNames.Vm(Guid.Parse("11111111-2222-3333-4444-555555555555"));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-peer-tests-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static GuestOpenTarget Target(string backendRef) =>
        new(Guid.NewGuid(), Guid.NewGuid().ToString("D"), backendRef, GuestOs.Linux, "nonce-not-used-here");

    [Fact]
    public async Task The_peer_id_is_the_hypervisor_guid_in_the_d_format()
    {
        var host = new FakeHyperVHost();
        host.VmIds[_vm] = Guid.Parse("ABCDEF01-2345-6789-ABCD-EF0123456789");

        var peer = await new HyperVGuestPeerIds(host).ResolveAsync(Target(_vm), Ct);

        Assert.Equal("abcdef01-2345-6789-abcd-ef0123456789", peer);
        Assert.Equal($"vmid:{_vm}", Assert.Single(host.Calls));
    }

    [Fact]
    public async Task A_vm_that_does_not_exist_resolves_to_null()
    {
        var host = new FakeHyperVHost();

        Assert.Null(await new HyperVGuestPeerIds(host).ResolveAsync(Target(_vm), Ct));
    }

    [Theory]
    [InlineData("web-server")]
    [InlineData("bazaar-ABCDEF")]
    [InlineData("")]
    public async Task A_backend_ref_this_provider_did_not_create_is_refused(string backendRef)
    {
        var host = new FakeHyperVHost();

        await Assert.ThrowsAsync<ArgumentException>(() => new HyperVGuestPeerIds(host).ResolveAsync(Target(backendRef), Ct).AsTask());

        Assert.Empty(host.Calls);
    }

    [Fact]
    public async Task A_null_target_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => new HyperVGuestPeerIds(new FakeHyperVHost()).ResolveAsync(null!, Ct).AsTask());
    }

    [Fact]
    public async Task The_adapter_copy_passes_the_paths_as_separate_arguments()
    {
        var runner = new RecordingRunner();
        using var host = new PowerShellHyperVHost(runner, Path.Combine(_root, "scripts"), Path.Combine(_root, "vms"));
        var source = Path.Combine(_root, "nonce.tmp");

        await host.CopyFileToGuestAsync(_vm, source, "/run/bazaar/nonce", Ct);

        var call = Assert.Single(runner.Calls);
        Assert.Equal<string>(
            ["-Operation", "CopyFile", "-Name", _vm, "-SourcePath", source, "-DestinationPath", "/run/bazaar/nonce"],
            call.Skip(6).ToArray());
    }

    [Theory]
    [InlineData("nonce.tmp")]
    [InlineData(@"\\server\share\nonce.tmp")]
    [InlineData(@"C:\temp\*.tmp")]
    [InlineData(@"C:\temp\..\secret")]
    public async Task The_adapter_refuses_a_host_source_that_is_not_a_plain_local_file(string source)
    {
        var runner = new RecordingRunner();
        using var host = new PowerShellHyperVHost(runner, Path.Combine(_root, "scripts"), Path.Combine(_root, "vms"));

        await Assert.ThrowsAsync<ArgumentException>(() => host.CopyFileToGuestAsync(_vm, source, "/run/bazaar/nonce", Ct));

        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("nonce")]
    [InlineData("/run/../etc/passwd")]
    [InlineData("/run/bazaar/nonce\n-Force")]
    [InlineData(@"C:\ProgramData\..\Windows\nonce")]
    public async Task The_adapter_refuses_a_guest_destination_that_is_not_an_absolute_guest_path(string destination)
    {
        var runner = new RecordingRunner();
        using var host = new PowerShellHyperVHost(runner, Path.Combine(_root, "scripts"), Path.Combine(_root, "vms"));

        await Assert.ThrowsAsync<ArgumentException>(() => host.CopyFileToGuestAsync(_vm, Path.Combine(_root, "nonce.tmp"), destination, Ct));

        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("Missing", null)]
    [InlineData("ABCDEF01-2345-6789-ABCD-EF0123456789\r\n", "abcdef01-2345-6789-abcd-ef0123456789")]
    public async Task The_adapter_maps_the_vm_id_output(string printed, string? expected)
    {
        var runner = new RecordingRunner { Next = new HyperVCommandResult(0, printed, "") };
        using var host = new PowerShellHyperVHost(runner, Path.Combine(_root, "scripts"), Path.Combine(_root, "vms"));

        var id = await host.GetVmIdAsync(_vm, Ct);

        Assert.Equal(expected, id?.ToString("D"));
        Assert.Equal("VmId", runner.Calls[0][7]);
    }

    [Theory]
    [InlineData("not a guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("")]
    public async Task The_adapter_refuses_vm_id_output_that_is_not_a_guid(string printed)
    {
        var runner = new RecordingRunner { Next = new HyperVCommandResult(0, printed, "") };
        using var host = new PowerShellHyperVHost(runner, Path.Combine(_root, "scripts"), Path.Combine(_root, "vms"));

        await Assert.ThrowsAsync<HyperVCommandException>(() => host.GetVmIdAsync(_vm, Ct));
    }

    [Fact]
    public async Task The_adapter_refuses_a_vm_name_it_did_not_create_for_the_vm_id_and_copy()
    {
        var runner = new RecordingRunner();
        using var host = new PowerShellHyperVHost(runner, Path.Combine(_root, "scripts"), Path.Combine(_root, "vms"));

        await Assert.ThrowsAsync<ArgumentException>(() => host.GetVmIdAsync("web-server", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => host.CopyFileToGuestAsync("web-server", Path.Combine(_root, "n.tmp"), "/run/bazaar/nonce", Ct));

        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void The_script_has_the_copy_and_vm_id_operations_with_the_documented_copy_switches()
    {
        Assert.Contains("'CopyFile'", HyperVScript.Text, StringComparison.Ordinal);
        Assert.Contains("'VmId'", HyperVScript.Text, StringComparison.Ordinal);
        Assert.Contains("Copy-VMFile -Name $Name -SourcePath $SourcePath -DestinationPath $DestinationPath -FileSource Host -CreateFullPath -Force", HyperVScript.Text, StringComparison.Ordinal);
    }

    /// <summary>Records the arguments of each PowerShell call and returns a fixed result.</summary>
    private sealed class RecordingRunner : IHyperVCommandRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public HyperVCommandResult? Next { get; set; }

        public Task<HyperVCommandResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Calls.Add(arguments.ToArray());
            return Task.FromResult(Next ?? new HyperVCommandResult(0, "", ""));
        }
    }
}
