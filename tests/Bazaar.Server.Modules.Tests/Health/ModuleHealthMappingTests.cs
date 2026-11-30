using Bazaar.Server.Modules.Health;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Modules.Tests.Health;

public sealed class ModuleHealthMappingTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(HealthStatus.Pass, ModuleHealthStatus.Healthy)]
    [InlineData(HealthStatus.Warn, ModuleHealthStatus.Degraded)]
    [InlineData(HealthStatus.Fail, ModuleHealthStatus.Failing)]
    [InlineData(HealthStatus.Unknown, ModuleHealthStatus.Unknown)]
    public void Each_contract_status_maps_and_unknown_is_never_healthy(HealthStatus status, ModuleHealthStatus expected)
    {
        var check = ModuleHealthMapping.ToCheck(new HealthResult(status, "why"), _clock);

        Assert.Equal(expected, check.Status);
        Assert.Equal("why", check.Reason);
        Assert.Equal(_clock.GetUtcNow(), check.CheckedAt);
    }

    [Fact]
    public void A_missing_result_is_unknown()
    {
        Assert.Equal(ModuleHealthStatus.Unknown, ModuleHealthMapping.ToCheck((HealthResult?)null, _clock).Status);
        Assert.Equal(ModuleHealthStatus.Unknown, ModuleHealthMapping.ToCheck((SelfTestResult?)null, _clock).Status);
    }

    [Fact]
    public void A_self_test_that_left_residue_fails_even_when_it_passed()
    {
        var check = ModuleHealthMapping.ToCheck(new SelfTestResult(HealthStatus.Pass, TimeSpan.FromMilliseconds(3), LeftNoResidue: false), _clock);

        Assert.Equal(ModuleHealthStatus.Failing, check.Status);
        Assert.Equal("residue", check.Reason);
    }

    [Fact]
    public void A_module_with_no_self_test_is_unknown_not_healthy()
    {
        Assert.Equal(ModuleHealthStatus.Unknown, ModuleHealthMapping.ToCheck(SelfTestResult.NotImplemented(), _clock).Status);
    }
}
