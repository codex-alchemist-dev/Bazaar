using Bazaar.Client.CompanySetup;
using Bazaar.Client.SignIn;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// A real <c>Bazaar.Server.Host</c> on a migrated, empty database: no company, no owner, no development token. The passkey sign-in is
/// on, so this is a first install the way an operator starts it (doc 45 section 1). The host prints the one-time setup code and, once
/// an owner exists, the one-time code that enrols the first passkey (doc 32 section 4).
/// </summary>
public class FreshCompanyFixture : RealServerFixture
{
    protected override bool FreshCompany => true;

    /// <summary>The owner's software passkey ceremony after <see cref="CreateCompanyAndSignInAsync"/>, so a test can sign in again as another device.</summary>
    public SignInCeremony? Ceremony { get; private set; }

    /// <summary>The one-time code the create-company screen needs before an owner exists, or null when the host has printed none.</summary>
    public string? SetupCode()
    {
        foreach (var line in HostOutput.Split('\n'))
        {
            const string marker = "Bazaar setup bootstrap code";
            if (line.StartsWith(marker, StringComparison.Ordinal) && line.LastIndexOf(": ", StringComparison.Ordinal) is var at and >= 0)
            {
                return line[(at + 2)..].Trim();
            }
        }

        return null;
    }

    /// <summary>The one-time code that enrols the owner's first passkey, or null when the host has printed none.</summary>
    public string? SignInCode()
    {
        var lines = HostOutput.Split('\n');
        for (var i = 0; i < lines.Length - 1; i++)
        {
            if (lines[i].StartsWith("Bazaar sign-in bootstrap:", StringComparison.Ordinal))
            {
                return lines[i + 1].Trim();
            }
        }

        return null;
    }

    /// <summary>
    /// What the screens do, without the screens: the shipped setup client checks and applies a plan with the printed code, the host is
    /// restarted, the owner enrols a software passkey with the printed sign-in code, and the shipped sign-in client trades the handoff for
    /// a session. Returns the open HTTP client, the sign-in service and the owner's access token.
    /// </summary>
    public async Task<(HttpClient Http, HttpSignInService Service, string Token)> CreateCompanyAndSignInAsync(string companyName, string ownerName, CancellationToken ct, string deviceClass = "linux")
    {
        var http = new HttpClient { BaseAddress = new Uri(Origin + "/"), Timeout = TimeSpan.FromSeconds(60) };
        var code = SetupCode() ?? throw new InvalidOperationException("The host printed no setup code:\n" + HostOutput);
        var setup = new HttpCompanySetupService(http);
        var request = new CompanySetupRequest(
            companyName, SetupPlanText.SlugFrom(companyName), ownerName, "en", "UTC", "file", "file:" + Path.Combine(DataRoot, "keys", "kek.bin"),
            AcknowledgeNoBackupTarget: true, AcceptConstitution: true);
        var access = new SetupAccess(code, null);
        var check = await setup.ValidateAsync(request, access, ct);
        if (check.Outcome != SetupCallOutcome.Ok || check.PlanHash is null) throw new InvalidOperationException($"Check: {check.Outcome} {check.Message}\n{HostOutput}");
        var applied = await setup.ApplyAsync(request, check.PlanHash, access, ct);
        if (applied.Outcome != SetupCallOutcome.Ok) throw new InvalidOperationException($"Apply: {applied.Outcome} {applied.Message}\n{HostOutput}");

        await RestartHostAsync();
        var signInCode = SignInCode() ?? throw new InvalidOperationException("The restarted host printed no sign-in code:\n" + HostOutput);
        var ceremony = Ceremony = new SignInCeremony(http, Origin, "localhost");
        var (begin, finish) = await ceremony.RegisterAsync(signInCode, null, ct);
        if (begin != System.Net.HttpStatusCode.OK || finish != System.Net.HttpStatusCode.OK) throw new InvalidOperationException($"Passkey registration: {begin} {finish}");
        var service = new HttpSignInService(http, new InMemorySessionStore(), deviceClass, "e2e");
        var result = await service.RedeemHandoffAsync((await ceremony.AssertAsync(ct))!, ct);
        if (!result.Succeeded) throw new InvalidOperationException("Sign-in: " + result.Message);
        return (http, service, (await service.CurrentSessionAsync(ct))!.AccessToken);
    }

    /// <summary>
    /// Named stand-in: the shipped default shift is Mon-Fri 09:00-17:00 with a curfew (doc 09), so a suite that runs at night or at the weekend
    /// would find the first agent resting. This writes the same two install settings the seeded host writes, so the agent is on shift.
    /// </summary>
    public async Task PutAgentsOnShiftAsync(CancellationToken ct)
    {
        await using var connection = await DataSource.OpenConnectionAsync(ct);
        foreach (var (key, json) in new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        })
        {
            await using var command = new Npgsql.NpgsqlCommand("INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-harness') ON CONFLICT (key, scope, scope_id) DO UPDATE SET value = EXCLUDED.value", connection);
            command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = key });
            command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = System.Text.Json.JsonSerializer.Serialize(json) });
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}
