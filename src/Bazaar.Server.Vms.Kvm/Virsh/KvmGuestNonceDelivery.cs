using System.Globalization;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.Vms.Kvm.Virsh;

/// <summary>
/// Writes a VM's Hello nonce into a running Linux guest through the QEMU guest agent (doc 16, "Guest nonce"). The nonce is a secret, so it
/// never appears on a process command line: each call is <c>virsh --connect &lt;uri&gt;</c> with the guest-agent commands read from standard
/// input, and only the write call's standard input carries the nonce (base64 in <c>buf-b64</c>).
/// </summary>
/// <remarks>
/// Unverified assumptions, to be checked on a real KVM host: (1) <c>virsh</c> with no verb reads commands from a non-tty standard input one
/// line at a time, each line <c>qemu-agent-command &lt;domain&gt; '&lt;json&gt;'</c>; (2) its standard output carries the agent's JSON reply on
/// a line of its own, possibly after a prompt, so the reply is found by its first brace; (3) the guest agent runs as root and
/// <c>guest-file-open</c> with mode <c>w</c> creates the file under the agent's umask. The mode cannot be set through the agent:
/// <c>guest-file-open</c> takes no permission bits, so the file is private only because <c>/run/bazaar</c> is a root-owned, mode 0700
/// directory that the guest provisioning creates before the agent starts. The host does not enforce that precondition.
/// </remarks>
public sealed class KvmGuestNonceDelivery
{
    /// <summary>The file the guest agent reads the nonce from (doc 16: <c>--nonce-file</c>).</summary>
    public const string NoncePath = "/run/bazaar/nonce";

    private readonly IKvmCommandRunner _runner;
    private readonly string _connectionUri;

    public KvmGuestNonceDelivery(IKvmCommandRunner runner, string connectionUri)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(connectionUri);
        VirshKvmHost.ValidateConnectionUri(connectionUri);
        _runner = runner;
        _connectionUri = connectionUri;
    }

    /// <summary>
    /// Writes <paramref name="nonce"/> to <see cref="NoncePath"/> in the guest of <paramref name="domainName"/>. Two runner calls: open (the
    /// handle is read from its reply), then write and close.
    /// </summary>
    /// <exception cref="NotSupportedException">The guest is not Linux.</exception>
    /// <exception cref="ArgumentException">The domain name is not a Bazaar domain name, or the nonce is empty.</exception>
    /// <exception cref="KvmGuestNonceException">A guest-agent step failed. The message names the VM and the step only.</exception>
    public async Task DeliverAsync(string domainName, VmOs os, string nonce, CancellationToken ct)
    {
        if (os != VmOs.Linux)
        {
            throw new NotSupportedException("Guest nonce delivery is implemented only for Linux guests.");
        }

        if (!KvmNames.IsDomainName(domainName))
        {
            throw new ArgumentException("Not a Bazaar domain name.", nameof(domainName));
        }

        ArgumentException.ThrowIfNullOrEmpty(nonce);

        var handle = await OpenAsync(domainName, ct).ConfigureAwait(false);
        var handleText = handle.ToString(CultureInfo.InvariantCulture);
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(nonce));
        var write = $"{{\"execute\":\"guest-file-write\",\"arguments\":{{\"handle\":{handleText},\"buf-b64\":\"{base64}\"}}}}";
        var close = $"{{\"execute\":\"guest-file-close\",\"arguments\":{{\"handle\":{handleText}}}}}";

        // The nonce is in this standard input only. Failures are reported without the output: virsh may echo the command lines.
        await RunStepAsync(domainName, "guest-file-write and guest-file-close", Command(domainName, write) + "\n" + Command(domainName, close) + "\n", ct)
            .ConfigureAwait(false);
    }

    private async Task<long> OpenAsync(string domainName, CancellationToken ct)
    {
        var open = $"{{\"execute\":\"guest-file-open\",\"arguments\":{{\"path\":\"{NoncePath}\",\"mode\":\"w\"}}}}";
        var result = await RunStepAsync(domainName, "guest-file-open", Command(domainName, open) + "\n", ct).ConfigureAwait(false);
        foreach (var line in result.StdOut.Split('\n'))
        {
            var brace = line.IndexOf('{', StringComparison.Ordinal);
            if (brace < 0)
            {
                continue;
            }

            try
            {
                using var reply = JsonDocument.Parse(line[brace..]);
                if (reply.RootElement.TryGetProperty("return", out var value)
                    && value.ValueKind == JsonValueKind.Number
                    && value.TryGetInt64(out var handle)
                    && handle >= 0)
                {
                    return handle;
                }
            }
            catch (JsonException)
            {
                // Not the agent's reply (a prompt or a blank line): keep looking. Nothing from the line is kept.
            }
        }

        throw new KvmGuestNonceException(domainName, "guest-file-open (no handle in the reply)");
    }

    private async Task<KvmCommandResult> RunStepAsync(string domainName, string step, string standardInput, CancellationToken ct)
    {
        KvmCommandResult result;
        try
        {
            result = await _runner.RunAsync("virsh", ["--connect", _connectionUri], standardInput, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No inner exception: a runner failure message may quote its input.
            throw new KvmGuestNonceException(domainName, step);
        }

        if (result.ExitCode != 0)
        {
            throw new KvmGuestNonceException(domainName, step);
        }

        return result;
    }

    private static string Command(string domainName, string json) => $"qemu-agent-command {domainName} '{json}'";
}

/// <summary>A guest-agent step that delivered no nonce. The message names the VM and the step, never the nonce or any command output.</summary>
public sealed class KvmGuestNonceException : Exception
{
    public KvmGuestNonceException(string domainName, string step)
        : base($"Could not deliver the guest nonce to '{domainName}': {step} failed.")
    {
    }
}
