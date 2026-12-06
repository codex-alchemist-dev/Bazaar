using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Client.HardwareProbe;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(CachedTier))]
internal sealed partial class TierCacheJsonContext : JsonSerializerContext;

/// <summary>
/// Keeps the last tier report in one small JSON file under the app's data folder, so a cold start without a connection still has a tier
/// (docs/design/74 section 5.6). A missing, unreadable or malformed file reads as no cache: the client then fails small. The file holds
/// tiers and a stamp only, never the profile's facts.
/// </summary>
public sealed class FileTierCache(string path) : ITierCache
{
    private readonly string _path = path ?? throw new ArgumentNullException(nameof(path));

    public CachedTier? Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize(File.ReadAllText(_path), TierCacheJsonContext.Default.CachedTier) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(CachedTier cached)
    {
        ArgumentNullException.ThrowIfNull(cached);
        try
        {
            if (Path.GetDirectoryName(_path) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(cached, TierCacheJsonContext.Default.CachedTier));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A cache that cannot be written is not an error: the next start simply fails small.
        }
    }
}

/// <summary>
/// The tier a consumer (the renderer, the local-inference selector) reads. With no cached report it answers <c>floor</c> for the Graphics
/// and Accelerator axes, so the client fails small and the first frame never waits on the network (doc 74 section 5.6).
/// </summary>
public sealed class ClientTierSource
{
    public const string Floor = "floor";

    private readonly ITierCache _cache;
    private CachedTier? _cached;

    public ClientTierSource(ITierCache cache)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _cached = cache.Load();
    }

    /// <summary>True when no report was ever received and the floor answer is being used.</summary>
    public bool IsFallback => _cached is null;

    /// <summary>The cached entry, or null.</summary>
    public CachedTier? Cached => _cached;

    /// <summary>The report in force: the cached one, or the floor fallback for Graphics and Accelerator.</summary>
    public TierReport Current => _cached?.Report ?? FallbackReport;

    /// <summary>The tier on <paramref name="axis"/>, or null when the report says nothing about it.</summary>
    public string? TierOf(string axis) => Current.Axes.FirstOrDefault(a => string.Equals(a.Axis, axis, StringComparison.Ordinal))?.Tier;

    /// <summary>The tier on <paramref name="axis"/>, or <c>floor</c> when unknown. Use this when a wrong guess must be a safe one.</summary>
    public string TierOrFloor(string axis) => TierOf(axis) ?? Floor;

    /// <summary>Stores a new report from the server.</summary>
    public void Update(CachedTier cached)
    {
        ArgumentNullException.ThrowIfNull(cached);
        _cached = cached;
        _cache.Save(cached);
    }

    private static TierReport FallbackReport { get; } = new(
        "local", 0, 0, "none", false, "desktop", [new AxisTierDto("graphics", Floor, false), new AxisTierDto("accelerator", Floor, false)]);
}
