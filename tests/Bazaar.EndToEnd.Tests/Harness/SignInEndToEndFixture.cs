using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// The harness host with the dev token switched off: the only way in is a signed access token that a passkey sign-in and the handoff
/// route issue (doc 32 sections 4 and 5, GAPS.md gaps 3 and 4). The owner <c>human</c> row is the one thing written by hand (setup
/// creates it in a real install, see the setup plan fixture), and the operator names it as the bootstrap principal, which makes
/// the host print the one-time code that enrols the first passkey.
/// </summary>
public class SignInEndToEndFixture : EndToEndFixture
{
    /// <summary>The relying-party id and the origin the host trusts: the loopback pair doc 32 allows without an operator domain.</summary>
    public const string RpId = "localhost";

    protected override bool UseDevAuth => false;

    /// <summary>The page origin the passkey ceremony runs under.</summary>
    public string Origin => $"http://localhost:{Port}";

    protected override IEnumerable<string> ExtraKeys() =>
    [
        "--signin:enabled=true",
        $"--signin:rpId={RpId}",
        $"--signin:webauthn:origins={Origin}",
        $"--signin:webauthn:bootstrapPrincipalId={OwnerId}",
    ];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var command = db.CreateCommand("INSERT INTO human (id, display_name, role, status) VALUES ($1, 'E2E Owner', 'owner', 'active') ON CONFLICT DO NOTHING");
        command.Parameters.AddWithValue(OwnerId);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The one-time sign-in bootstrap code the host printed at start, or null when it printed none.</summary>
    public string? BootstrapCode()
    {
        var lines = Host.Log.Split('\n');
        for (var i = 0; i < lines.Length - 1; i++)
        {
            if (lines[i].StartsWith("Bazaar sign-in bootstrap:", StringComparison.Ordinal)) return lines[i + 1].Trim();
        }

        return null;
    }
}
