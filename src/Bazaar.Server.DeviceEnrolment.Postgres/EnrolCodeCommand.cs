using Bazaar.Server.Security.Audit.Db;
using Npgsql;

namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>
/// The body of the host's <c>enrol-code</c> subcommand (doc 32 section 5b). The host resolves the connection string and calls this; the
/// Postgres wiring stays in the module. Prints the code once and returns 0, or prints the refusal and returns 1.
/// </summary>
public static class EnrolCodeCommand
{
    public static async Task<int> RunAsync(string connectionString, TextWriter output, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var audit = new PostgresAuditLog(dataSource);
        var service = new EnrolCodeService(
            new PostgresEnrolOwnerDirectory(dataSource),
            new PostgresEnrolmentStore(dataSource, audit),
            new PostgresEnrolCodeAudit(audit));
        return await RunAsync(service, output, now, ct).ConfigureAwait(false);
    }

    /// <summary>Runs the command against any service, so the printing and exit codes are testable without a database.</summary>
    public static async Task<int> RunAsync(IEnrolCodeService service, TextWriter output, DateTimeOffset now, CancellationToken ct = default)
    {
        var result = await service.IssueFirstDeviceCodeAsync(now, ct).ConfigureAwait(false);
        switch (result.Status)
        {
            case EnrolCodeStatus.Issued:
                await output.WriteLineAsync($"Enrolment code: {result.Code}", ct).ConfigureAwait(false);
                await output.WriteLineAsync($"Single use. Valid until {result.ExpiresAt:u}. Type it on the owner's signed-in device. It is not shown again.", ct).ConfigureAwait(false);
                return 0;
            case EnrolCodeStatus.NoOwner:
                await output.WriteLineAsync("Refused: no active owner. Run setup first.", ct).ConfigureAwait(false);
                return 1;
            default:
                await output.WriteLineAsync("Refused: an owner device is already enrolled. Enrol further devices from an enrolled device; recovery follows doc 48 section 7.", ct).ConfigureAwait(false);
                return 1;
        }
    }
}
