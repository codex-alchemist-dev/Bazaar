namespace Bazaar.Components.ManagedPostgres;

/// <summary>Reads the cluster system identifier with <c>pg_controldata</c>. The identifier is fixed by <c>initdb</c> and is not a secret.</summary>
public static class PgControlData
{
    private const string _label = "Database system identifier:";

    /// <summary>Finds the identifier line in <c>pg_controldata</c> output (run with <c>LC_ALL=C</c>). Returns false when there is none or it is not all digits.</summary>
    public static bool TryParseSystemIdentifier(string? output, out string systemIdentifier)
    {
        systemIdentifier = string.Empty;
        if (string.IsNullOrEmpty(output))
        {
            return false;
        }

        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith(_label, StringComparison.Ordinal))
            {
                continue;
            }

            var value = trimmed[_label.Length..].Trim();
            if (value.Length == 0 || !value.All(char.IsAsciiDigit))
            {
                return false;
            }

            systemIdentifier = value;
            return true;
        }

        return false;
    }

    /// <summary>Runs <c>pg_controldata -D &lt;dataDirectory&gt;</c> from <paramref name="binDirectory"/> and returns the identifier.</summary>
    /// <exception cref="PostgresProcessException">The tool failed or its output holds no identifier.</exception>
    public static async Task<string> ReadSystemIdentifierAsync(IPostgresCommandRunner runner, string binDirectory, string dataDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var tool = Path.Combine(binDirectory, OperatingSystem.IsWindows() ? "pg_controldata.exe" : "pg_controldata");

        // The label is translated by the tool's locale, so the run pins the C locale.
        var result = await runner.RunAsync(
            tool,
            ["-D", dataDirectory],
            cancellationToken,
            new Dictionary<string, string> { ["LC_ALL"] = "C" });
        if (result.ExitCode != 0)
        {
            throw new PostgresProcessException($"pg_controldata failed with exit code {result.ExitCode} for {dataDirectory}.");
        }

        return TryParseSystemIdentifier(result.Output, out var identifier)
            ? identifier
            : throw new PostgresProcessException($"pg_controldata printed no system identifier for {dataDirectory}.");
    }
}
