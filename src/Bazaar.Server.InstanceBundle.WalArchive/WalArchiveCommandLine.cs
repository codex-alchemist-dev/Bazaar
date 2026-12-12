namespace Bazaar.Server.InstanceBundle.WalArchive;

/// <summary>
/// Builds the value of PostgreSQL's <c>archive_command</c> that runs the host's <c>wal-archive</c> command (doc 33, "Offsite backends [PROPOSED]", Windows
/// archive command). PostgreSQL runs the string through <c>sh -c</c> on Unix and through <c>cmd.exe /c</c> on Windows, so the quoting differs.
/// </summary>
public static class WalArchiveCommandLine
{
    /// <summary>
    /// The command for a Unix host. <paramref name="program"/> is the launcher (for example <c>/opt/dotnet/dotnet</c>) and <paramref name="hostArguments"/>
    /// what comes before the subcommand (for example <c>/opt/app/Bazaar.Server.Host.dll</c>); <c>%p</c> and <c>%f</c> are PostgreSQL placeholders.
    /// </summary>
    public static string ForUnix(string program, string? hostArguments, string archiveFolder)
    {
        Require(program, archiveFolder);
        return string.Join(' ', Quote(program, '\''), hostArguments is { Length: > 0 } ? Quote(hostArguments, '\'') : null, "wal-archive --source \"%p\" --name \"%f\" --to", Quote(archiveFolder, '\''))
            .Replace("  ", " ", StringComparison.Ordinal);
    }

    /// <summary>
    /// The command for a Windows host. Every path is double-quoted for <c>cmd.exe</c>, and the whole line is wrapped in one more pair of quotes:
    /// <c>cmd /c</c> strips the first and last quote of a line that starts with a quote and holds more than two, which would otherwise break the program path.
    /// </summary>
    public static string ForWindows(string program, string? hostArguments, string archiveFolder)
    {
        Require(program, archiveFolder);
        foreach (var part in new[] { program, hostArguments ?? string.Empty, archiveFolder })
        {
            if (part.Contains('"', StringComparison.Ordinal) || part.Contains('%', StringComparison.Ordinal) || part.Contains('\n', StringComparison.Ordinal))
                throw new ArgumentException("A Windows archive command path cannot hold a quote, a percent sign or a line break.");
        }

        var host = hostArguments is { Length: > 0 } ? $" \"{hostArguments}\"" : string.Empty;
        return $"\"\"{program}\"{host} wal-archive --source \"%p\" --name \"%f\" --to \"{archiveFolder}\"\"";
    }

    private static void Require(string program, string archiveFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveFolder);
        if (program.Contains('\n', StringComparison.Ordinal) || archiveFolder.Contains('\n', StringComparison.Ordinal))
            throw new ArgumentException("An archive command is one line.");
        if (program.Contains('%', StringComparison.Ordinal) || archiveFolder.Contains('%', StringComparison.Ordinal))
            throw new ArgumentException("An archive command path cannot hold a percent sign (PostgreSQL reads it as a placeholder).");
    }

    private static string Quote(string value, char quote) =>
        value.Any(c => char.IsWhiteSpace(c) || c is '\'' or '"' or '$' or '`' or '\\' or '%')
            ? quote + value.Replace("'", "'\\''", StringComparison.Ordinal) + quote
            : value;
}
