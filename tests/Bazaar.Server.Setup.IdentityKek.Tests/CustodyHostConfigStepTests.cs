using System.Text.Json;
using Cdax.Setup;

namespace Bazaar.Server.Setup.IdentityKek.Tests;

public sealed class CustodyHostConfigStepTests : IDisposable
{
    private const string _ref = "systemd-creds:bazaar-kek";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-custody-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static SetupPlan Plan(string provider = "systemd-creds", string reference = _ref, string? anchor = null) =>
        new() { Custody = new SetupCustodySection { KekProvider = provider, KekRef = reference, AuditAnchorTarget = anchor } };

    private static SetupApplyContext Context(string hash = "h1") =>
        new(hash, SetupEntryPath.Cli, "operator-test", null, null, SetupStateSnapshot.Empty, []);

    private CustodyHostConfigStep Step() => new(() => _root);

    [Fact]
    public void The_step_covers_the_custody_section() => Assert.Contains("custody", Step().Covers);

    [Fact]
    public async Task Apply_writes_the_reference_under_the_host_key()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await Step().ApplyAsync(Plan(), Context(), ct);

        Assert.True(result.Succeeded);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(CustodyHostConfig.PathFor(_root), ct));
        Assert.Equal(_ref, document.RootElement.GetProperty("Bazaar").GetProperty("Host").GetProperty("KekReference").GetString());
        Assert.Equal("Bazaar:Host:KekReference", CustodyHostConfig.KekReferenceKey);
    }

    [Fact]
    public async Task An_audit_anchor_target_is_refused_because_it_has_no_store()
    {
        var result = await Step().ApplyAsync(Plan(anchor: "https://anchor.example/log"), Context(), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(CustodyHostConfig.PathFor(_root)));
    }

    [Fact]
    public async Task A_reference_of_another_provider_is_refused()
    {
        var result = await Step().ApplyAsync(Plan(provider: "file", reference: _ref), Context(), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(CustodyHostConfig.PathFor(_root)));
    }

    [Fact]
    public async Task Rollback_removes_the_file_the_run_created()
    {
        var ct = TestContext.Current.CancellationToken;
        var step = Step();
        await step.ApplyAsync(Plan(), Context(), ct);

        await step.RollbackAsync(Plan(), Context(), ct);

        Assert.False(File.Exists(CustodyHostConfig.PathFor(_root)));
    }
}
