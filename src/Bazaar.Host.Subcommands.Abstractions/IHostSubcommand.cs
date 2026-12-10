using System.Data.Common;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Host.Subcommands;

/// <summary>
/// An operator command a component contributes to the host (docs/design/BAZAAR-COMPONENTS.md section 3.3, PROPOSED). It runs before the
/// service provider exists. The host matches the first argument to <see cref="Name"/> and never starts the service for a subcommand.
/// </summary>
public interface IHostSubcommand
{
    /// <summary>The first command-line argument that selects this subcommand, matched case-insensitively.</summary>
    string Name { get; }

    /// <summary>One line for the help text.</summary>
    string Summary { get; }

    /// <summary>Runs the command with the arguments after <see cref="Name"/>. Returns the process exit code: 0 on success, 1 when refused or failed.</summary>
    Task<int> RunAsync(HostSubcommandContext context, string[] args, CancellationToken ct);
}

/// <summary>What a subcommand may use: the output, the host configuration and the database opener. No service provider.</summary>
public sealed class HostSubcommandContext(TextWriter output, IConfiguration configuration, IHostSubcommandDatabase database)
{
    /// <summary>Where the command writes. Never write secrets or connection strings here.</summary>
    public TextWriter Output { get; } = output ?? throw new ArgumentNullException(nameof(output));

    /// <summary>The same configuration sources the service reads.</summary>
    public IConfiguration Configuration { get; } = configuration ?? throw new ArgumentNullException(nameof(configuration));

    /// <summary>Opens the host database for a command that needs it.</summary>
    public IHostSubcommandDatabase Database { get; } = database ?? throw new ArgumentNullException(nameof(database));
}

/// <summary>The pre-module data source for a subcommand (BAZAAR-COMPONENTS section 3.4).</summary>
public interface IHostSubcommandDatabase
{
    /// <summary>
    /// Validates the host options, resolves the database secret and opens the data source after the schema is checked to match this build.
    /// </summary>
    /// <exception cref="HostSubcommandRefusedException">The options, the secret or the schema were refused; the message is one safe line.</exception>
    Task<DbDataSource> OpenCurrentAsync(CancellationToken ct);

    /// <summary>
    /// The connection string of the database <see cref="OpenCurrentAsync"/> opens, password included, for a command that must hand it to a tool
    /// with its own connection (<c>pg_basebackup</c>). A data source hides the password, so this is the only way to get it. The caller passes it
    /// on in the tool's environment, never in an argument, and never writes it to the output or a log. Opens the database first, with the same refusals.
    /// </summary>
    /// <exception cref="HostSubcommandRefusedException">The options, the secret or the schema were refused; the message is one safe line.</exception>
    Task<string> ResolveConnectionStringAsync(CancellationToken ct);
}

/// <summary>A refusal with one safe line for the operator: no connection string, no stack trace.</summary>
public sealed class HostSubcommandRefusedException : Exception
{
    /// <summary>Creates a refusal.</summary>
    public HostSubcommandRefusedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates a refusal that keeps its cause for diagnostics only.</summary>
    public HostSubcommandRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
