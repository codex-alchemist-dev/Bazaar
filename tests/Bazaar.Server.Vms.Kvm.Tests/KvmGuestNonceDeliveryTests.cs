using System.Text;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Kvm.Virsh;

namespace Bazaar.Server.Vms.Kvm.Tests;

/// <summary>
/// Tests the guest nonce writer against a recording runner. The nonce must reach a process only through standard input, and only the write
/// call's input may carry it (base64). No process starts.
/// </summary>
public sealed class KvmGuestNonceDeliveryTests
{
    private const string _nonce = "nonce-7f3a9c-do-not-leak";
    private static readonly string _vm = KvmNames.Domain(Guid.Parse("11111111-2222-3333-4444-555555555555"));
    private static readonly string _base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(_nonce));
    private static readonly string _open = $"qemu-agent-command {_vm} '{{\"execute\":\"guest-file-open\",\"arguments\":{{\"path\":\"/run/bazaar/nonce\",\"mode\":\"w\"}}}}'\n";
    private static readonly string _write = $"qemu-agent-command {_vm} '{{\"execute\":\"guest-file-write\",\"arguments\":{{\"handle\":1000,\"buf-b64\":\"{_base64}\"}}}}'\n";
    private static readonly string _close = $"qemu-agent-command {_vm} '{{\"execute\":\"guest-file-close\",\"arguments\":{{\"handle\":1000}}}}'\n";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_nonce_is_written_in_two_calls_with_the_commands_on_standard_input()
    {
        var runner = new RecordingRunner((index, _) => index == 0
            ? new KvmCommandResult(0, "{\"return\": 1000}\n", "")
            : new KvmCommandResult(0, "{\"return\": {}}\n{\"return\": {}}\n", ""));
        var delivery = new KvmGuestNonceDelivery(runner, "qemu:///system");

        await delivery.DeliverAsync(_vm, VmOs.Linux, _nonce, Ct);

        Assert.Equal(2, runner.Calls.Count);
        Assert.All(runner.Calls, call =>
        {
            Assert.Equal("virsh", call.Program);
            Assert.Equal<string>(["--connect", "qemu:///system"], call.Arguments);
        });
        Assert.Equal(_open, runner.Calls[0].StandardInput);
        Assert.Equal(_write + _close, runner.Calls[1].StandardInput);
    }

    [Fact]
    public async Task The_nonce_is_in_no_argument_and_only_base64_is_in_standard_input()
    {
        var runner = new RecordingRunner((index, _) => index == 0
            ? new KvmCommandResult(0, "{\"return\": 1000}\n", "")
            : new KvmCommandResult(0, "", ""));
        var delivery = new KvmGuestNonceDelivery(runner, "qemu:///system");

        await delivery.DeliverAsync(_vm, VmOs.Linux, _nonce, Ct);

        foreach (var call in runner.Calls)
        {
            Assert.DoesNotContain(_nonce, string.Join(' ', call.Arguments));
            Assert.DoesNotContain(_base64, string.Join(' ', call.Arguments));
            Assert.DoesNotContain(_nonce, call.StandardInput ?? "");
        }

        Assert.Equal(1, CountOccurrences(runner.Calls[1].StandardInput!, _base64));
        Assert.DoesNotContain(_base64, runner.Calls[0].StandardInput ?? "");
    }

    [Fact]
    public async Task The_reply_line_may_follow_a_virsh_prompt()
    {
        var runner = new RecordingRunner((index, _) => index == 0
            ? new KvmCommandResult(0, "virsh # {\"return\": 1000}\n", "")
            : new KvmCommandResult(0, "", ""));

        await new KvmGuestNonceDelivery(runner, "qemu:///system").DeliverAsync(_vm, VmOs.Linux, _nonce, Ct);

        Assert.Equal(_write + _close, runner.Calls[1].StandardInput);
    }

    [Fact]
    public async Task A_failed_open_throws_naming_only_the_vm_and_the_step()
    {
        var runner = new RecordingRunner((_, _) => new KvmCommandResult(1, "", $"error: guest said {_nonce}"));
        var delivery = new KvmGuestNonceDelivery(runner, "qemu:///system");

        var error = await Assert.ThrowsAsync<KvmGuestNonceException>(() => delivery.DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));

        Assert.Contains(_vm, error.Message);
        Assert.Contains("guest-file-open", error.Message);
        AssertNoSecret(error);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task An_open_reply_without_a_handle_throws_and_writes_nothing()
    {
        var runner = new RecordingRunner((_, _) => new KvmCommandResult(0, "{\"error\": {\"class\": \"GenericError\"}}\n", ""));
        var delivery = new KvmGuestNonceDelivery(runner, "qemu:///system");

        var error = await Assert.ThrowsAsync<KvmGuestNonceException>(() => delivery.DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));

        Assert.Contains("guest-file-open", error.Message);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task A_failed_write_throws_without_the_output_or_the_runner_message()
    {
        var runner = new RecordingRunner((index, input) => index == 0
            ? new KvmCommandResult(0, "{\"return\": 1000}\n", "")
            : throw new InvalidOperationException($"runner echoed {input}"));
        var delivery = new KvmGuestNonceDelivery(runner, "qemu:///system");

        var error = await Assert.ThrowsAsync<KvmGuestNonceException>(() => delivery.DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));

        Assert.Contains("guest-file-write", error.Message);
        Assert.Null(error.InnerException);
        AssertNoSecret(error);
    }

    [Fact]
    public async Task A_non_zero_write_exit_throws_without_its_stderr()
    {
        var runner = new RecordingRunner((index, _) => index == 0
            ? new KvmCommandResult(0, "{\"return\": 1000}\n", "")
            : new KvmCommandResult(1, "", _base64));
        var delivery = new KvmGuestNonceDelivery(runner, "qemu:///system");

        var error = await Assert.ThrowsAsync<KvmGuestNonceException>(() => delivery.DeliverAsync(_vm, VmOs.Linux, _nonce, Ct));

        Assert.DoesNotContain(_base64, error.Message);
        AssertNoSecret(error);
    }

    [Fact]
    public async Task Windows_guests_are_refused_before_any_process_starts()
    {
        var runner = new RecordingRunner((_, _) => new KvmCommandResult(0, "", ""));

        await Assert.ThrowsAsync<NotSupportedException>(() => new KvmGuestNonceDelivery(runner, "qemu:///system").DeliverAsync(_vm, VmOs.Windows, _nonce, Ct));

        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("bazaar-x")]
    [InlineData("bazaar-7f3a9c; rm -rf /")]
    [InlineData("bazaar-11111111222233334444555555555555-extra")]
    public async Task Invalid_domain_names_are_refused_before_any_process_starts(string name)
    {
        var runner = new RecordingRunner((_, _) => new KvmCommandResult(0, "", ""));

        await Assert.ThrowsAsync<ArgumentException>(() => new KvmGuestNonceDelivery(runner, "qemu:///system").DeliverAsync(name, VmOs.Linux, _nonce, Ct));

        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task An_empty_nonce_is_refused()
    {
        var runner = new RecordingRunner((_, _) => new KvmCommandResult(0, "", ""));

        await Assert.ThrowsAsync<ArgumentException>(() => new KvmGuestNonceDelivery(runner, "qemu:///system").DeliverAsync(_vm, VmOs.Linux, "", Ct));

        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void An_unusable_connection_uri_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new KvmGuestNonceDelivery(new RecordingRunner((_, _) => new KvmCommandResult(0, "", "")), "--help"));
    }

    private static void AssertNoSecret(Exception error)
    {
        Assert.DoesNotContain(_nonce, error.ToString());
        Assert.DoesNotContain(_base64, error.ToString());
    }

    private static int CountOccurrences(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>Records each call's program, arguments and standard input, and answers from a function of the call index.</summary>
    private sealed class RecordingRunner(Func<int, string?, KvmCommandResult> respond) : IKvmCommandRunner
    {
        public List<RecordedCall> Calls { get; } = [];

        public Task<KvmCommandResult> RunAsync(string program, IReadOnlyList<string> arguments, string? standardInput, CancellationToken ct)
        {
            Calls.Add(new RecordedCall(program, arguments.ToArray(), standardInput));
            return Task.FromResult(respond(Calls.Count - 1, standardInput));
        }
    }

    private sealed record RecordedCall(string Program, string[] Arguments, string? StandardInput);
}
