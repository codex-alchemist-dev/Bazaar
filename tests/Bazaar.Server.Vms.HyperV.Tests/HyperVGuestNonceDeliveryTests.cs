using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.HyperV.PowerShell;

namespace Bazaar.Server.Vms.HyperV.Tests;

/// <summary>Tests nonce delivery against the in-memory host. No file is copied into a real guest.</summary>
public sealed class HyperVGuestNonceDeliveryTests
{
    private const string _nonce = "n0nce-Sup3rSecret-0123456789abcdefghijklmnopq";

    private static readonly string _vm = HyperVNames.Vm(Guid.Parse("11111111-2222-3333-4444-555555555555"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(VmOs.Linux, "/run/bazaar/nonce")]
    [InlineData(VmOs.Windows, @"C:\ProgramData\Bazaar\guest\nonce")]
    public async Task The_nonce_is_copied_to_the_guest_path_for_its_os(VmOs os, string expectedGuestPath)
    {
        var host = new FakeHyperVHost();
        var delivery = new HyperVGuestNonceDelivery(host, allowGuestService: true);

        await delivery.DeliverAsync(_vm, os, _nonce, Ct);

        var copy = Assert.Single(host.Copies);
        Assert.Equal(_vm, copy.VmName);
        Assert.Equal(expectedGuestPath, copy.GuestPath);
        Assert.Equal(_nonce, copy.Content);
    }

    [Fact]
    public void The_guest_paths_are_the_documented_constants()
    {
        Assert.Equal("/run/bazaar/nonce", HyperVGuestNoncePaths.LinuxGuestPath);
        Assert.Equal(@"C:\ProgramData\Bazaar\guest\nonce", HyperVGuestNoncePaths.WindowsGuestPath);
        Assert.Throws<ArgumentOutOfRangeException>(() => HyperVGuestNoncePaths.For((VmOs)99));
    }

    [Theory]
    [InlineData(VmOs.Linux)]
    [InlineData(VmOs.Windows)]
    public async Task The_host_temp_file_is_gone_after_a_successful_copy(VmOs os)
    {
        var host = new FakeHyperVHost();

        await new HyperVGuestNonceDelivery(host, allowGuestService: true).DeliverAsync(_vm, os, _nonce, Ct);

        var hostPath = Assert.Single(host.Copies).HostPath;
        Assert.False(File.Exists(hostPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(hostPath)));
    }

    [Fact]
    public async Task The_host_temp_file_is_gone_when_the_copy_fails()
    {
        var host = new FakeHyperVHost { FailCopy = new IOException("copy refused") };

        await Assert.ThrowsAsync<HyperVGuestNonceException>(() => new HyperVGuestNonceDelivery(host, allowGuestService: true).DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));

        var hostPath = Assert.Single(host.Copies).HostPath;
        Assert.False(File.Exists(hostPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(hostPath)));
    }

    [Fact]
    public async Task A_failed_copy_throws_an_exception_that_names_only_the_vm_and_the_step()
    {
        var host = new FakeHyperVHost { FailCopy = new HyperVCommandException($"Hyper-V could not copy (exit 1): {_nonce}") };

        var ex = await Assert.ThrowsAsync<HyperVGuestNonceException>(() => new HyperVGuestNonceDelivery(host, allowGuestService: true).DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));

        Assert.Contains(_vm, ex.Message, StringComparison.Ordinal);
        Assert.Contains("copy the nonce file into the guest", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_nonce, ex.Message, StringComparison.Ordinal);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain(_nonce, ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_nonce_appears_in_no_host_call_and_no_command_argument()
    {
        var runner = new RecordingRunner();
        var root = Path.Combine(Path.GetTempPath(), "bazaar-nonce-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var powershell = new PowerShellHyperVHost(runner, Path.Combine(root, "scripts"), Path.Combine(root, "vms"));
            await new HyperVGuestNonceDelivery(powershell, allowGuestService: true).DeliverAsync(_vm, VmOs.Windows, _nonce, Ct);

            Assert.Equal(3, runner.Calls.Count);
            Assert.All(runner.Calls, call => Assert.DoesNotContain(call, argument => argument.Contains(_nonce, StringComparison.Ordinal)));
            Assert.Contains("CopyFile", runner.Calls[1]);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_failure_in_the_powershell_copy_does_not_put_the_nonce_in_the_exception()
    {
        var runner = new RecordingRunner { Next = new HyperVCommandResult(1, "", "Copy-VMFile : " + _nonce) };
        var root = Path.Combine(Path.GetTempPath(), "bazaar-nonce-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var powershell = new PowerShellHyperVHost(runner, Path.Combine(root, "scripts"), Path.Combine(root, "vms"));

            var ex = await Assert.ThrowsAsync<HyperVGuestNonceException>(() => new HyperVGuestNonceDelivery(powershell, allowGuestService: true).DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));

            Assert.DoesNotContain(_nonce, ex.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(runner.Calls.SelectMany(c => c), argument => argument.Contains(_nonce, StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("web-server")]
    [InlineData("bazaar-ABCDEF")]
    [InlineData("bazaar-11111111222233334444555555555555; calc")]
    public async Task A_vm_name_this_provider_did_not_create_is_refused_before_any_file_is_written(string vmName)
    {
        var host = new FakeHyperVHost();

        await Assert.ThrowsAsync<ArgumentException>(() => new HyperVGuestNonceDelivery(host, allowGuestService: true).DeliverAsync(vmName, VmOs.Linux, _nonce, Ct));

        Assert.Empty(host.Copies);
        Assert.Empty(host.Calls);
    }

    [Fact]
    public async Task An_empty_nonce_is_refused()
    {
        var host = new FakeHyperVHost();

        await Assert.ThrowsAsync<ArgumentException>(() => new HyperVGuestNonceDelivery(host, allowGuestService: true).DeliverAsync(_vm, VmOs.Linux, string.Empty, Ct));

        Assert.Empty(host.Copies);
    }

    [Fact]
    public void Scrub_overwrites_the_bytes_before_removing_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "bazaar-scrub-test-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, _nonce);

        // Hold a handle that allows deletion, so the bytes can be read after the file is removed from its name.
        using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        HyperVGuestNonceFile.Scrub(path);

        Assert.False(File.Exists(path));
        var after = new byte[_nonce.Length];
        Assert.Equal(after.Length, reader.Read(after, 0, after.Length));
        Assert.All(after, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Scrub_of_a_missing_file_is_a_no_op()
    {
        HyperVGuestNonceFile.Scrub(Path.Combine(Path.GetTempPath(), "bazaar-missing-" + Guid.NewGuid().ToString("N")));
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

    [Fact]
    public async Task Delivery_refuses_and_touches_nothing_when_the_operator_has_not_allowed_the_guest_service()
    {
        var host = new FakeHyperVHost();
        await Assert.ThrowsAsync<HyperVGuestNonceException>(() => new HyperVGuestNonceDelivery(host).DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("copy:", StringComparison.Ordinal) || c.StartsWith("guestservice:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_guest_service_is_switched_off_again_even_when_the_copy_fails()
    {
        var host = new FakeHyperVHost { FailCopy = new InvalidOperationException("x") };
        await Assert.ThrowsAsync<HyperVGuestNonceException>(() => new HyperVGuestNonceDelivery(host, allowGuestService: true).DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));
        Assert.Equal([$"guestservice:{_vm}:on", $"copy:{_vm}", $"guestservice:{_vm}:off"], host.Calls.Where(c => !c.StartsWith("vmid", StringComparison.Ordinal)));
    }
}
