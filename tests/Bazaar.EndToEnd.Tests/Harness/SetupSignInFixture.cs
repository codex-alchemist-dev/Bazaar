using System.Text.Json;
using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// The sign-in fixture with the company made by the setup plan instead of by hand (GAPS.md gap 2): <c>--setup-plan</c> with
/// <c>--setup-only</c> applies a plan file before the host serves (doc 45 section 1.5), which creates the owner, the first group chat and
/// the default agent. The host is then started the way an operator starts it after setup, with the owner's id named as the bootstrap
/// principal so it prints the one-time code that enrols the owner's first passkey.
/// </summary>
public sealed class SetupSignInFixture : SignInEndToEndFixture
{
    public const string CompanyName = "E2E Setup Co";

    protected override bool SeedsLanes => false;

    /// <summary>The owner row setup created, known once the fixture has started.</summary>
    public Guid SetupOwnerId { get; private set; }

    /// <summary>The exit code and output of the <c>--setup-only</c> run.</summary>
    public (int ExitCode, string Output) SetupRun { get; private set; }

    protected override IEnumerable<string> ExtraKeys() =>
    [
        "--signin:enabled=true",
        $"--signin:rpId={RpId}",
        $"--signin:webauthn:origins={Origin}",
    ];

    protected override IEnumerable<string> LateKeys() => [$"--signin:webauthn:bootstrapPrincipalId={SetupOwnerId}"];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var owner = db.CreateCommand("SELECT id FROM human WHERE role = 'owner'");
        SetupOwnerId = (Guid)(await owner.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Setup created no owner:\n" + SetupRun.Output));
    }

    protected override async Task AfterMigrateAsync(NpgsqlDataSource db, IReadOnlyList<string> keys, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var plan = Path.Combine(DataRoot, "setup-plan.json");
        await File.WriteAllTextAsync(plan, PlanJson(DataRoot, Port), ct);
        // The environment form of the two options (doc 45 section 1.5): the command-line form takes the next token as its value.
        var setupEnv = new Dictionary<string, string>(env) { ["BAZAAR_SETUP_PLAN"] = plan, ["BAZAAR_SETUP_ONLY"] = "1" };
        SetupRun = await HostProcess.RunToExitAsync(keys, setupEnv, ct);
        if (SetupRun.ExitCode != 0) throw new InvalidOperationException($"The setup plan exited {SetupRun.ExitCode}:\n{SetupRun.Output}");
    }

    private static string PlanJson(string dataRoot, int port) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        install = new { companyName = CompanyName, companySlug = "e2e-setup-co", locale = "en", timezone = "UTC", releaseChannel = "beta", updatePolicy = new { security = "automatic", other = "manual" } },
        database = new { postgresMajor = 18, dataRoot },
        custody = new { kekProvider = "file", kekRef = "file:" + Path.Combine(dataRoot, "keys", "kek.bin"), identityKek = "file" },
        owner = new { displayName = "E2E Owner", requireSecondFactor = false, recovery = new { printedCodes = false, backupOwners = Array.Empty<string>() } },
        privacy = new { profile = "private" },
        backups = new { acknowledgeNoTarget = true },
        models = new { sources = Array.Empty<string>(), defaultPreset = "free-lane" },
        email = new { enabled = false },
        scamMailProtocol = new { enabled = false },
        company = new { source = "template:starter@1.0.0" },
        modules = Array.Empty<string>(),
        network = new { statusBind = "loopback", statusPort = port },
        settings = new { },
    });
}
