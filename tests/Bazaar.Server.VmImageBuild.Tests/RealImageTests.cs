using System.Diagnostics;
using System.Text;
using Bazaar.Contracts.Vms;

namespace Bazaar.Server.VmImageBuild.Tests;

/// <summary>
/// Runs against a real built image, so it is skipped unless <c>BAZAAR_IMAGE_AGENT_BINARY</c> names the guest agent copied out of one
/// (<c>virt-copy-out -a &lt;image&gt; /usr/local/lib/bazaar/bazaar-guest-agent &lt;dir&gt;</c>). It starts the agent as the image's launcher would,
/// except with the stdio transport (a vsock needs a KVM host), and does the Hello nonce handshake and an exec echo round trip.
/// </summary>
public sealed class RealImageTests
{
    private const string _binaryVariable = "BAZAAR_IMAGE_AGENT_BINARY";

    [Fact]
    public async Task The_agent_from_a_built_image_completes_the_nonce_handshake_and_an_exec_echo()
    {
        var binary = Environment.GetEnvironmentVariable(_binaryVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(binary), $"Set {_binaryVariable} to the guest agent copied out of a built image.");
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Linux guest agent.");

        var dir = Directory.CreateTempSubdirectory("vmimage-agent-").FullName;
        try
        {
            var nonceFile = Path.Combine(dir, "nonce");
            await File.WriteAllTextAsync(nonceFile, "n-0123456789", TestContext.Current.CancellationToken);
            var vmId = Guid.NewGuid().ToString();
            var info = new ProcessStartInfo(binary!)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in new[] { "--transport", "stdio", "--vm-id", vmId, "--nonce-file", nonceFile, "--nonce-wait-seconds", "5", "--root", dir })
            {
                info.ArgumentList.Add(argument);
            }

            using var process = Process.Start(info)!;
            try
            {
                var token = TestContext.Current.CancellationToken;
                var hello = Assert.IsType<Hello>(await GuestFrameCodec.ReadAsync(process.StandardOutput.BaseStream, token));
                Assert.Equal(vmId, hello.VmId);
                Assert.Equal("n-0123456789", hello.Nonce);
                Assert.False(File.Exists(nonceFile), "The agent deletes the nonce file after reading it.");

                await GuestFrameCodec.WriteAsync(process.StandardInput.BaseStream, new Exec("e1", ["/bin/echo", "round-trip"], dir, [], 30), token);
                await process.StandardInput.BaseStream.FlushAsync(token);
                var text = new StringBuilder();
                Exit? exit = null;
                while (exit is null)
                {
                    switch (await GuestFrameCodec.ReadAsync(process.StandardOutput.BaseStream, token))
                    {
                        case Output { Stream: OutputSource.Stdout } output:
                            text.Append(Encoding.UTF8.GetString(output.Bytes));
                            break;
                        case Exit done:
                            exit = done;
                            break;
                        case null:
                            Assert.Fail("The agent closed the channel before the exec finished.");
                            break;
                    }
                }

                Assert.Equal("round-trip\n", text.ToString());
                Assert.Equal(0, exit.Code);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
