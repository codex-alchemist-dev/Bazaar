using System.Security.Cryptography;
using System.Text;
using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Client.HardwareProbe;

/// <summary>What one probe run came to.</summary>
/// <param name="Profile">The profile built from this run. It describes hardware only and never carries content.</param>
/// <param name="Uploaded">True when the server stored it and answered with a tier report.</param>
/// <param name="Stamp">The app-and-driver stamp of this run.</param>
public sealed record ProbeRun(HardwareProfileDto Profile, bool Uploaded, string Stamp);

/// <summary>
/// The client probe (docs/design/74 section 5.6): runs the client's facet providers, merges the claims, reports the profile over the
/// authenticated connection and caches the tier the server returns. It never sends content. A profile is a device fingerprint, so it is
/// held in memory and sent to the server only; the cache file holds tiers, not facts. With no uploader nothing is sent and the floor
/// answer stays in force.
/// </summary>
public sealed class ClientHardwareProbe
{
    private readonly IReadOnlyList<IClientFacetProvider> _providers;
    private readonly IHardwareProfileUploader? _uploader;
    private readonly ClientTierSource _tiers;
    private readonly string _deviceId;
    private readonly string _deviceClass;
    private readonly string _appVersion;
    private readonly TimeProvider _time;

    public ClientHardwareProbe(
        IEnumerable<IClientFacetProvider> providers,
        IHardwareProfileUploader? uploader,
        ClientTierSource tiers,
        string deviceId,
        string deviceClass,
        string appVersion,
        TimeProvider? time = null)
    {
        _providers = [.. providers ?? throw new ArgumentNullException(nameof(providers))];
        _uploader = uploader;
        _tiers = tiers ?? throw new ArgumentNullException(nameof(tiers));
        _deviceId = deviceId;
        _deviceClass = deviceClass;
        _appVersion = appVersion ?? throw new ArgumentNullException(nameof(appVersion));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The tier source consumers read.</summary>
    public ClientTierSource Tiers => _tiers;

    /// <summary>The last profile built in this session, or null.</summary>
    public HardwareProfileDto? Last { get; private set; }

    /// <summary>The stamp of the last run, or null.</summary>
    public string? LastStamp { get; private set; }

    /// <summary>True when the stamp the app and drivers give now differs from the stamp of the last run, so a re-probe is due.</summary>
    public async Task<bool> IsDueAsync(CancellationToken cancellationToken = default)
    {
        var claims = await CollectAsync(cancellationToken).ConfigureAwait(false);
        return !string.Equals(StampOf(claims.SelectMany(r => r.Claims)), LastStamp ?? _tiers.Cached?.ProbeStamp, StringComparison.Ordinal);
    }

    /// <summary>Probes, builds the profile and reports it. Never throws for a provider or server problem: a failed provider is a note, a failed upload leaves the cache as it was.</summary>
    public async Task<ProbeRun> RunAsync(CancellationToken cancellationToken = default)
    {
        var results = await CollectAsync(cancellationToken).ConfigureAwait(false);
        var stamp = StampOf(results.SelectMany(r => r.Claims));
        var version = (_tiers.Cached?.Report.ProfileVersion ?? 0) + 1;
        var profile = ProfileMerger.Merge(results, _deviceId, _deviceClass, version, _time.GetUtcNow());
        Last = profile;
        LastStamp = stamp;

        var uploaded = false;
        if (_uploader is not null)
        {
            TierReport? report = null;
            try
            {
                report = await _uploader.UploadAsync(profile, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
            {
                // The connection is the server's side of the story; the cached tier stays in force.
            }

            if (report is not null)
            {
                _tiers.Update(new CachedTier(report, _time.GetUtcNow(), stamp));
                uploaded = true;
            }
        }

        return new ProbeRun(profile, uploaded, stamp);
    }

    private async Task<List<FacetResult>> CollectAsync(CancellationToken cancellationToken)
    {
        var results = new List<FacetResult>();
        foreach (var provider in _providers)
        {
            try
            {
                results.Add(await provider.ProbeAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A provider that fails is a note, not a failed probe (doc 74 section 5.2).
                results.Add(new FacetResult([], [new ProbeNote(provider.ProviderId + ".failed")]));
            }
        }

        return results;
    }

    private string StampOf(IEnumerable<FacetClaim> claims)
    {
        var drivers = claims
            .Where(c => string.Equals(c.Attribute, "driver_version", StringComparison.Ordinal))
            .Select(c => $"{c.DeviceKey}={c.Value}")
            .Order(StringComparer.Ordinal);
        var text = _appVersion + "|" + string.Join(';', drivers);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
