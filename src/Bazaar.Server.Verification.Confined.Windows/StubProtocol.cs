using System.Text;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// The tiny key=value file the host hands the stub (and the stub hands the probe battery). One pair per line, UTF-8, no escaping: a value may
/// not hold a line break, which the writer enforces. This file is compiled into the host provider and into the stub.
/// </summary>
internal static class StubProtocol
{
    /// <summary>The stub's exit code when it could not start the command at all. The status file then says why.</summary>
    internal const int StubFailedExit = 0x5B5A0001;

    /// <summary>The first token of a status line the stub writes when the confined command ran to its end.</summary>
    internal const string ChildExit = "child-exit";

    /// <summary>The first token of a status line the stub writes when the confined command could not be started.</summary>
    internal const string StubFailed = "stub-failed";

    internal static void Write(string path, IReadOnlyDictionary<string, string> values)
    {
        var text = new StringBuilder();
        foreach (var (key, value) in values)
        {
            if (key.Contains('=', StringComparison.Ordinal) || key.Contains('\n', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal))
            {
                throw new ArgumentException($"The stub protocol value for '{key}' holds a line break or the key holds '='.", nameof(values));
            }

            text.Append(key).Append('=').Append(value).Append('\n');
        }

        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }

    internal static Dictionary<string, string> Read(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
        {
            var at = line.IndexOf('=', StringComparison.Ordinal);
            if (at > 0)
            {
                map[line[..at]] = line[(at + 1)..];
            }
        }

        return map;
    }
}
