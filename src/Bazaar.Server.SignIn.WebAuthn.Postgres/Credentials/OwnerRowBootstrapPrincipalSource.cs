using Bazaar.Server.SignIn.WebAuthn.Registration;
using Npgsql;

namespace Bazaar.Server.SignIn.WebAuthn.Credentials;

/// <summary>
/// The bootstrap principal (doc 32 section 4): the operator's <c>signin:webauthn:bootstrapPrincipalId</c> when set, otherwise the
/// install's one active <c>human</c> row with role <c>owner</c> (the row setup's <c>owner.create</c> makes). No owner row means null,
/// so no bootstrap code is issued. A database error is not caught here; the announcer and the endpoints fail closed on it.
/// </summary>
public sealed class OwnerRowBootstrapPrincipalSource(WebAuthnOptions options, NpgsqlDataSource dataSource) : IBootstrapPrincipalSource
{
    private const string _sql = "SELECT id FROM human WHERE role = 'owner' AND status = 'active' LIMIT 1";

    public async Task<Guid?> ResolveAsync(CancellationToken ct = default)
    {
        if (options.BootstrapPrincipalId is { } configured)
        {
            return configured;
        }

        await using var cmd = dataSource.CreateCommand(_sql);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid id ? id : null;
    }
}
