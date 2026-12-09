using Bazaar.Server.Security.Audit;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Coding.Tests;

internal sealed class RecordingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal static class Plans
{
    public static SetupPlan With(params (string Key, string Json)[] settings)
    {
        var plan = new SetupPlan();
        foreach (var (key, json) in settings)
        {
            plan.Settings[key] = System.Text.Json.JsonElement.Parse(json);
        }

        return plan;
    }

    public static SetupApplyContext Context(string hash = "h1") =>
        new(hash, SetupEntryPath.Wizard, "operator", null, null, null!, []);
}
