using System.Text;
using System.Text.Json;

namespace Bazaar.Server.Setup.Coding;

/// <summary>
/// The host configuration file <c>config/coding.json</c> that carries <c>Coding:Harness:Enabled</c>, <c>Repo</c> and
/// <c>Git:AppNoreplyEmail</c> (docs 17 and 45 section 1.15a). The harness reads <c>IConfiguration</c>, so the setup step projects the audited
/// install settings into this one small file, which the host adds as an optional JSON source below the environment. No secret is ever in it.
/// </summary>
public static class CodingHostConfig
{
    /// <summary>The file, relative to the data root.</summary>
    public const string RelativePath = "config/coding.json";

    /// <summary>The absolute path of the file under <paramref name="dataRoot"/>.</summary>
    public static string PathFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        return Path.Combine(dataRoot, "config", "coding.json");
    }

    /// <summary>True for a plausible address: one at-sign with text on both sides, no spaces.</summary>
    public static bool IsPlausibleEmail(string value)
    {
        var at = value.IndexOf('@', StringComparison.Ordinal);
        return at > 0 && at < value.Length - 1 && value.IndexOf('@', at + 1) < 0 && !value.Any(char.IsWhiteSpace);
    }

    /// <summary>The file body: the nested form of <c>Coding:Harness</c>. Empty values are left out.</summary>
    public static byte[] Render(bool enabled, string repo, string noreplyEmail, string checks = CodingSetupContract.NoChecks)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("Coding");
            writer.WriteStartObject("Harness");
            writer.WriteBoolean("Enabled", enabled);
            if (repo.Length > 0)
            {
                writer.WriteString("Repo", repo);
            }

            if (noreplyEmail.Length > 0)
            {
                writer.WriteStartObject("Git");
                writer.WriteString("AppNoreplyEmail", noreplyEmail);
                writer.WriteEndObject();
            }

            if (checks == CodingSetupContract.DotnetChecks)
            {
                writer.WriteStartObject("Checks");
                writer.WriteStartObject("Commands");
                WriteCommand(writer, "0", "dotnet-build", "Build", ["dotnet", "build"], 1800);
                WriteCommand(writer, "1", "dotnet-test", "Test", ["dotnet", "test"], 3600);
                WriteCommand(writer, "2", "dotnet-format", "Other", ["dotnet", "format", "--verify-no-changes"], 600);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return [.. stream.ToArray(), .. Encoding.UTF8.GetBytes("\n")];
    }

    private static void WriteCommand(Utf8JsonWriter writer, string index, string tool, string kind, string[] argv, int timeoutSeconds)
    {
        writer.WriteStartObject(index);
        writer.WriteString("Tool", tool);
        writer.WriteString("Kind", kind);
        writer.WriteStartArray("Argv");
        foreach (var a in argv)
        {
            writer.WriteStringValue(a);
        }

        writer.WriteEndArray();
        writer.WriteNumber("TimeoutSeconds", timeoutSeconds);
        writer.WriteEndObject();
    }

    /// <summary>Writes the file atomically. Returns the previous bytes (null when none) and whether anything changed.</summary>
    public static (byte[]? Previous, bool Changed) Write(string dataRoot, byte[] body)
    {
        var path = PathFor(dataRoot);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (previous is not null && previous.AsSpan().SequenceEqual(body))
        {
            return (previous, false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, body);
        File.Move(temp, path, overwrite: true);
        return (previous, true);
    }

    /// <summary>Puts the file back as it was: the old bytes, or no file when <paramref name="previous"/> is null.</summary>
    public static void Restore(string dataRoot, byte[]? previous)
    {
        var path = PathFor(dataRoot);
        if (previous is null)
        {
            File.Delete(path);
            return;
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, previous);
        File.Move(temp, path, overwrite: true);
    }
}
