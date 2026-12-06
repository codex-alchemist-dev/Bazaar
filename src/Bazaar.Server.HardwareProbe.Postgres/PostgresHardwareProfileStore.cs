using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.HardwareProbe.Postgres;

/// <summary>
/// The durable <see cref="IHardwareProfileStore"/> (doc 74 section 6.5) over <c>hardware_profile</c>, <c>hardware_drift_event</c> and
/// <c>hardware_tier_override</c>, created by migrations <c>0001_profile</c> and <c>0002_drift</c> of the <c>hardware_probe</c> namespace.
/// A profile is kept per version, so history survives a restart and the next probe diffs against what the previous run recorded. The
/// facts live in one jsonb document and disk serials never become columns. Drift events are append-only apart from the
/// acknowledgement time.
/// </summary>
public sealed class PostgresHardwareProfileStore(NpgsqlDataSource dataSource, TimeProvider? time = null) : IHardwareProfileStore
{
    private const string _latest =
        "SELECT version, detected_at, device_class, source, profile FROM hardware_profile WHERE device_id = $1 ORDER BY version DESC LIMIT 1";
    private const string _save =
        "INSERT INTO hardware_profile (device_id, version, detected_at, device_class, source, profile, provider_facts) VALUES ($1, $2, $3, $4, $5, $6, $7) " +
        "ON CONFLICT (device_id, version) DO UPDATE SET detected_at = EXCLUDED.detected_at, device_class = EXCLUDED.device_class, " +
        "source = EXCLUDED.source, profile = EXCLUDED.profile, provider_facts = EXCLUDED.provider_facts";
    private const string _providerFacts = "SELECT provider_facts FROM hardware_profile WHERE device_id = $1 ORDER BY version DESC LIMIT 1";
    private const string _addDrift =
        "INSERT INTO hardware_drift_event (event_id, device_id, kind, severity, subject, detail, fingerprint, detected_at) " +
        "VALUES ($1, $2, $3, $4, $5, $6, $7, $8) ON CONFLICT (event_id) DO NOTHING";
    private const string _openDrift =
        "SELECT event_id, device_id, kind, severity, subject, detail, fingerprint, detected_at FROM hardware_drift_event " +
        "WHERE acknowledged_at IS NULL ORDER BY detected_at, event_id";
    private const string _acknowledge = "UPDATE hardware_drift_event SET acknowledged_at = $2 WHERE event_id = $1 AND acknowledged_at IS NULL";
    private const string _overrides = "SELECT axis, tier FROM hardware_tier_override WHERE device_id = $1";
    private const string _setOverride =
        "INSERT INTO hardware_tier_override (device_id, axis, tier) VALUES ($1, $2, $3) ON CONFLICT (device_id, axis) DO UPDATE SET tier = EXCLUDED.tier";
    private const string _clearOverride = "DELETE FROM hardware_tier_override WHERE device_id = $1 AND axis = $2";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<HardwareProfile?> LatestAsync(string deviceId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        await using var cmd = dataSource.CreateCommand(_latest);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var (facts, notes) = ProfileJson.Read(reader.GetString(4));
        return new HardwareProfile(
            deviceId, reader.GetInt32(0), reader.GetFieldValue<DateTimeOffset>(1), Enum.Parse<DeviceClass>(reader.GetString(2), ignoreCase: true),
            reader.GetString(3), facts, notes);
    }

    /// <inheritdoc />
    public async Task SaveAsync(HardwareProfile profile, IReadOnlyDictionary<string, int> providerFacts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(providerFacts);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.DeviceId);
        ArgumentOutOfRangeException.ThrowIfLessThan(profile.Version, 1);
        await using var cmd = dataSource.CreateCommand(_save);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = profile.DeviceId });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = profile.Version });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Micros(profile.DetectedAt) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = Lower(profile.DeviceClass) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = profile.Source });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = ProfileJson.Write(profile) });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = ProfileJson.WriteCounts(providerFacts) });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, int>> ProviderFactsAsync(string deviceId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        await using var cmd = dataSource.CreateCommand(_providerFacts);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is string json ? ProfileJson.ReadCounts(json) : new Dictionary<string, int>();
    }

    /// <inheritdoc />
    public async Task AddDriftAsync(DriftEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        await using var cmd = dataSource.CreateCommand(_addDrift);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = e.EventId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = e.DeviceId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = KindName(e.Kind) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = Lower(e.Severity) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = e.Subject });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = e.Detail });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = e.Fingerprint });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Micros(e.At) });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DriftEvent>> OpenDriftAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_openDrift);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<DriftEvent>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new DriftEvent(
                reader.GetGuid(0), reader.GetString(1), KindOf(reader.GetString(2)), Enum.Parse<DriftSeverity>(reader.GetString(3), ignoreCase: true),
                reader.GetString(4), reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(7), reader.GetString(6)));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<bool> AcknowledgeAsync(Guid eventId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_acknowledge);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = eventId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Micros(_time.GetUtcNow()) });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<HardwareAxis, HardwareTier>> OverridesAsync(string deviceId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        await using var cmd = dataSource.CreateCommand(_overrides);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var map = new Dictionary<HardwareAxis, HardwareTier>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            map[Enum.Parse<HardwareAxis>(reader.GetString(0), ignoreCase: true)] = Enum.Parse<HardwareTier>(reader.GetString(1), ignoreCase: true);
        }

        return map;
    }

    /// <inheritdoc />
    public async Task SetOverrideAsync(string deviceId, HardwareAxis axis, HardwareTier? tier, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        await using var cmd = dataSource.CreateCommand(tier is null ? _clearOverride : _setOverride);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = Lower(axis) });
        if (tier is { } t)
        {
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = Lower(t) });
        }

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Lower<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();

    // The check constraint of hardware_drift_event.kind names kinds in snake case: DeviceAdded is device_added.
    private static string KindName(DriftKind k) => k switch
    {
        DriftKind.DeviceAdded => "device_added",
        DriftKind.DeviceRemoved => "device_removed",
        DriftKind.AttributeChanged => "attribute_changed",
        DriftKind.DriverChanged => "driver_changed",
        DriftKind.VirtualizationChanged => "virtualization_changed",
        DriftKind.SourceChanged => "source_changed",
        DriftKind.ProbeDegraded => "probe_degraded",
        _ => throw new ArgumentOutOfRangeException(nameof(k)),
    };

    private static DriftKind KindOf(string name) => name switch
    {
        "device_added" => DriftKind.DeviceAdded,
        "device_removed" => DriftKind.DeviceRemoved,
        "attribute_changed" => DriftKind.AttributeChanged,
        "driver_changed" => DriftKind.DriverChanged,
        "virtualization_changed" => DriftKind.VirtualizationChanged,
        "source_changed" => DriftKind.SourceChanged,
        "probe_degraded" => DriftKind.ProbeDegraded,
        _ => throw new InvalidOperationException("Unknown stored drift kind '" + name + "'."),
    };

    private static DateTimeOffset Micros(DateTimeOffset value) => new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}
