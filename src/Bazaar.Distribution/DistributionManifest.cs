using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Distribution;

/// <summary>
/// The data file that says which modules one program ships (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests"). A program reads
/// its own file, embedded as a resource, and hands the entries to <see cref="DistributionLoader"/>. Adding or dropping a module is an edit
/// to the file (and to the program's project references), never to C#.
/// </summary>
/// <param name="Program">The program this file describes, for example <c>bazaar-server</c> or <c>bazaar-client-windows</c>.</param>
/// <param name="Entries">The shipped modules in registration order.</param>
public sealed record DistributionManifest(string Program, IReadOnlyList<DistributionEntry> Entries)
{
    /// <summary>Reads a manifest from JSON text.</summary>
    /// <exception cref="DistributionException">The text is not a valid manifest.</exception>
    public static DistributionManifest Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        DistributionManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(json, DistributionJson.Default.DistributionManifest);
        }
        catch (JsonException ex)
        {
            throw new DistributionException("The distribution manifest is not valid JSON: " + ex.Message, ex);
        }

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Program))
        {
            throw new DistributionException("The distribution manifest needs a 'program'.");
        }

        foreach (var entry in manifest.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Type) || string.IsNullOrWhiteSpace(entry.Assembly))
            {
                throw new DistributionException($"A distribution entry in '{manifest.Program}' needs a 'type' and an 'assembly'.");
            }
        }

        return manifest;
    }

    /// <summary>Reads the manifest embedded in <paramref name="assembly"/> under <paramref name="resourceName"/>.</summary>
    /// <exception cref="DistributionException">The resource is missing or is not a valid manifest.</exception>
    public static DistributionManifest ReadEmbedded(Assembly assembly, string resourceName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrEmpty(resourceName);

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new DistributionException($"The distribution manifest resource '{resourceName}' is not embedded in {assembly.GetName().Name}.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Writes the manifest as indented JSON, the form the shipped files use.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, DistributionJsonIndented.Default.DistributionManifest);
}

/// <summary>Source-generated JSON settings for reading the distribution manifest.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(DistributionManifest))]
internal sealed partial class DistributionJson : JsonSerializerContext;

/// <summary>Source-generated JSON settings for writing the distribution manifest, indented.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true)]
[JsonSerializable(typeof(DistributionManifest))]
internal sealed partial class DistributionJsonIndented : JsonSerializerContext;

/// <summary>A distribution manifest is malformed, or an entry it lists cannot be loaded.</summary>
public sealed class DistributionException : Exception
{
    /// <summary>Creates the exception with a message.</summary>
    public DistributionException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public DistributionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
