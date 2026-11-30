using Cdax.Setup;
using Bazaar.Setup.Naming;
namespace Bazaar.Server.Setup.Http.Tests.Support;

/// <summary>Setup plans for the route tests. The valid one has a backup target, so it has no hold. Every value is fake.</summary>
public static class PlanFixtures
{
    /// <summary>A fake secret value. The canary tests place it in a secret-typed key and prove no output carries it.</summary>
    public const string Canary = "canary-secret-0000";

    public const string Valid = """
        {
          "schemaVersion": 1,
          "install": {
            "companyName": "Example Studio",
            "companySlug": "example-studio",
            "locale": "en",
            "timezone": "Europe/London",
            "releaseChannel": "beta",
            "updatePolicy": { "security": "automatic", "other": "manual" }
          },
          "database": { "postgresMajor": 18, "dataRoot": "C:\\ProgramData\\Bazaar", "gcPartitionCount": 16 },
          "custody": {
            "kekProvider": "dpapi",
            "kekRef": "dpapi:C:\\ProgramData\\Bazaar\\kek.bin",
            "auditAnchorTarget": "https://anchor.example.invalid/bazaar-audit",
            "mergeCredential": { "kind": "owner_app", "appIdRef": "secret://bazaar/owner/app-id" }
          },
          "owner": {
            "displayName": "Owner",
            "requireSecondFactor": true,
            "recovery": { "printedCodes": false, "backupOwners": [] }
          },
          "privacy": { "profile": "private" },
          "backups": { "target": "file:/mnt/backup/bazaar", "drillIntervalDays": 30, "acknowledgeNoTarget": false },
          "models": {
            "sources": [
              { "id": "freellmapi", "keyRef": "secret://bazaar/providers/freellmapi/key" },
              { "id": "anthropic-owner", "keyRef": "secret://bazaar/providers/anthropic/key" }
            ],
            "defaultPreset": "free-lane"
          },
          "email": { "enabled": false },
          "scamMailProtocol": { "enabled": false },
          "company": { "source": "template:starter@1.0.0" },
          "modules": ["Bazaar.GC", "Bazaar.Constellation", "Bazaar.KODO"],
          "network": { "statusBind": "loopback", "statusPort": 8443 },
          "settings": { "host.shutdown_timeout_seconds": 20 }
        }
        """;

    /// <summary>Replaces one fragment of <see cref="Valid"/>. The fragment must occur exactly once, so a test edits what it means to.</summary>
    public static string With(string oldText, string newText)
    {
        var count = Valid.Split(oldText).Length - 1;
        if (count != 1)
        {
            throw new InvalidOperationException($"The fixture fragment must occur once; it occurs {count} times.");
        }

        return Valid.Replace(oldText, newText, StringComparison.Ordinal);
    }

    /// <summary>The plan hash of the valid plan, computed by the loader the routes use.</summary>
    public static string ValidHash => HashOf(Valid);

    /// <summary>The plan hash of <paramref name="plan"/> under the harness settings catalog.</summary>
    public static string HashOf(string plan) => Cdax.Setup.SetupPlanLoader.Load(plan, new FakeSettingCatalog(), BazaarSetupNaming.Options).PlanHash!;
}
