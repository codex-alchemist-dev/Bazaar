using Bazaar.Server.Processes;
using Xunit;

namespace Bazaar.Server.Modules.Abstractions.Tests;

/// <summary>The byte-stdin overload of the shared runner: a binary secret reaches the child unchanged and stdin is closed after it.</summary>
public sealed class BoundedProcessStdinBytesTests
{
    [Fact]
    public async Task Stdin_bytes_reach_the_child_and_its_input_is_closed()
    {
        ProcessTestSupport.RequireShell();
        using var process = ProcessTestSupport.Start("cat", redirectInput: true);
        var key = "volume-key"u8.ToArray();

        var result = await BoundedProcess.RunAsync(process, new BoundedProcessOptions(TimeSpan.FromSeconds(60), 1024), key, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("volume-key", result.StandardOutput);
    }
}
