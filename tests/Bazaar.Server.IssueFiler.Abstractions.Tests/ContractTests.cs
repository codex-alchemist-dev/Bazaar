using System.Reflection;

namespace Bazaar.Server.IssueFiler.Abstractions.Tests;

public class ContractTests
{
    [Fact]
    public void Abstractions_have_no_dependency_beyond_the_framework_and_cdax_core()
    {
        var references = typeof(IIssueSink).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty);

        Assert.All(references, name => Assert.False(name.StartsWith("Bazaar", StringComparison.Ordinal) || (name.StartsWith("Cdax", StringComparison.Ordinal) && name != "Cdax.Core"), name));
    }

    [Fact]
    public void A_sink_failure_is_data_and_a_success_has_no_failure()
    {
        var fail = SinkResult.Fail(new SinkFailure("rate_limited", "slow down", true, TimeSpan.FromSeconds(30)));
        var ok = SinkResult.Success(new SinkRef("s", "d", "7", null));

        Assert.False(fail.Ok);
        Assert.True(fail.Failure!.Retryable);
        Assert.True(ok.Ok);
        Assert.Null(ok.Failure);
    }

    [Fact]
    public void Ledger_event_names_are_unique_and_lower_snake_case()
    {
        Assert.Equal(LedgerEvents.All.Count, LedgerEvents.All.Distinct().Count());
        Assert.All(LedgerEvents.All, e => Assert.Matches("^[a-z]+(_[a-z]+)*$", e));
        Assert.Equal(12, LedgerEvents.All.Count);
    }

    [Fact]
    public void Severity_is_ordered_for_policy_comparison()
    {
        Assert.True(Severity.Critical > Severity.Error);
        Assert.True(Severity.Error > Severity.Warning);
        Assert.True(Severity.Warning > Severity.Info);
    }

    [Fact]
    public void Sink_capabilities_combine_as_flags()
    {
        var caps = IssueSinkCapabilities.Create | IssueSinkCapabilities.FindByMarker;

        Assert.True(caps.HasFlag(IssueSinkCapabilities.Create));
        Assert.False(caps.HasFlag(IssueSinkCapabilities.Reopen));
    }
}
