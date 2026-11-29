using Bazaar.Server.Providers;

namespace Bazaar.Server.Vms.WindowsSandbox.Tests;

public sealed class WindowsSandboxVmProvidersTests
{
    [Fact]
    public void Candidates_are_empty_off_windows_and_match_the_declared_count_on_windows()
    {
        var candidates = WindowsSandboxVmProviders.Candidates(Path.GetTempPath());

        if (OperatingSystem.IsWindows())
        {
            Assert.Single(candidates);
            Assert.Equal(1, WindowsSandboxVmProviders.CandidateCount);
            Assert.All(candidates, c => Assert.IsAssignableFrom<IVmProvider>(c));
        }
        else
        {
            Assert.Empty(candidates);
        }
    }
}
