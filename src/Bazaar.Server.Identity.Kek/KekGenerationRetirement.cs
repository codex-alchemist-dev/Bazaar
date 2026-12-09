using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// The operator setting of generation retention (doc 14, "Versioned KEK ids"): <c>Bazaar:Identity:Kek:RetiredGenerationRetentionDays</c>, default 30,
/// floor 1. A value below the floor, or one that is not a whole number, fails the start: settings may tighten the retention, never loosen it below the floor.
/// </summary>
public sealed record KekGenerationOptions(int RetiredGenerationRetentionDays)
{
    /// <summary>The setting key.</summary>
    public const string RetentionDaysKey = "Bazaar:Identity:Kek:RetiredGenerationRetentionDays";

    /// <summary>The shipped default.</summary>
    public const int DefaultRetentionDays = 30;

    /// <summary>The lowest value an operator may set.</summary>
    public const int FloorRetentionDays = 1;

    /// <summary>The shipped defaults.</summary>
    public static KekGenerationOptions Default { get; } = new(DefaultRetentionDays);

    /// <summary>Validates the retention against the floor.</summary>
    public int RetiredGenerationRetentionDays { get; } = RetiredGenerationRetentionDays >= FloorRetentionDays
        ? RetiredGenerationRetentionDays
        : throw new ArgumentOutOfRangeException(nameof(RetiredGenerationRetentionDays), $"The retention of a retired KEK generation cannot be below {FloorRetentionDays} day.");

    /// <summary>Reads the setting; a blank value is the default.</summary>
    public static KekGenerationOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration[RetentionDaysKey];
        if (string.IsNullOrWhiteSpace(text))
        {
            return Default;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days < FloorRetentionDays)
        {
            throw new InvalidOperationException($"{RetentionDaysKey} '{text}' must be a whole number of at least {FloorRetentionDays} (days).");
        }

        return new KekGenerationOptions(days);
    }
}

/// <summary>Why <see cref="KekGenerationRetirement.TryDeleteAsync"/> did or did not delete.</summary>
public enum KekGenerationDeleteOutcome
{
    /// <summary>The generation's key was destroyed and the deletion audited.</summary>
    Deleted,

    /// <summary>The generation is not a retained one this provider can delete (active, candidate, unknown, or generation 1).</summary>
    NotDeletable,

    /// <summary>The retention period has not passed since the generation was retired.</summary>
    RetentionNotPassed,

    /// <summary>At least one live wrap is still made under the generation.</summary>
    StillWrapped,
}

/// <summary>The outcome of one delete attempt. <see cref="Detail"/> is secret-free text for the operator and the audit log.</summary>
public sealed record KekGenerationDeleteResult(KekGenerationDeleteOutcome Outcome, string Detail)
{
    /// <summary>True when the key was destroyed.</summary>
    public bool Deleted => Outcome == KekGenerationDeleteOutcome.Deleted;
}

/// <summary>
/// The checked and audited end of a retained KEK generation (doc 14, "Versioned KEK ids"). A generation is deleted only when it is retained, the retention
/// period (<see cref="KekGenerationOptions"/>, floor 1 day) has passed since it was retired, and the re-wrap stores show no live wrap that names it. A Guid-keyed
/// row (<see cref="IKekRewrapStore"/>) carries no KEK id, so a row counts as naming the generation when it opens under it (AES-GCM authenticates, so this is
/// exact); a text-keyed row (<see cref="IKekKeyedRewrapStore"/>) names its KEK id. The deletion is audited before the key is destroyed, and a failed audit
/// leaves the key in place.
/// </summary>
public sealed class KekGenerationRetirement(
    IVersionedKekProvider provider,
    IReadOnlyList<IKekRewrapStore> stores,
    IReadOnlyList<IKekKeyedRewrapStore> keyedStores,
    IKekAuditSink audit,
    TimeProvider time,
    KekGenerationOptions options)
{
    /// <summary>Audit kind of a deletion.</summary>
    public const string DeletedAuditKind = "identity.kek.generation.deleted";

    private const int _batch = 200;

    /// <summary>Deletes <paramref name="generation"/> if every rule allows it; otherwise says which rule refused. Never throws for a refusal.</summary>
    public async Task<KekGenerationDeleteResult> TryDeleteAsync(int generation, CancellationToken ct)
    {
        var info = provider.Generations.FirstOrDefault(g => g.Generation == generation);
        if (info is null || info.State != KekGenerationState.Retained || generation == 1)
        {
            return new KekGenerationDeleteResult(KekGenerationDeleteOutcome.NotDeletable, $"KEK generation {generation} is not a retained generation this provider can delete.");
        }

        var due = info.RetiredAt?.AddDays(options.RetiredGenerationRetentionDays);
        if (due is null || time.GetUtcNow() < due)
        {
            return new KekGenerationDeleteResult(
                KekGenerationDeleteOutcome.RetentionNotPassed,
                due is null
                    ? $"KEK generation {generation} has no retirement time, so its retention cannot be shown to have passed."
                    : $"KEK generation {generation} is kept until {due:O} ({options.RetiredGenerationRetentionDays} day retention).");
        }

        if (await AnyWrapNamesAsync(info, ct).ConfigureAwait(false))
        {
            return new KekGenerationDeleteResult(KekGenerationDeleteOutcome.StillWrapped, $"A live wrap is still made under KEK generation {generation}; re-wrap it first.");
        }

        var node = new JsonObject
        {
            ["kek_id"] = info.KekId,
            ["generation"] = info.Generation,
            ["retired_at"] = info.RetiredAt!.Value.ToString("O", CultureInfo.InvariantCulture),
            ["retention_days"] = options.RetiredGenerationRetentionDays,
        };
        await audit.RecordAsync(DeletedAuditKind, node.ToJsonString(), ct).ConfigureAwait(false);
        await provider.DeleteRetiredAsync(generation, ct).ConfigureAwait(false);
        return new KekGenerationDeleteResult(KekGenerationDeleteOutcome.Deleted, $"KEK generation {generation} was deleted.");
    }

    private async Task<bool> AnyWrapNamesAsync(KekGenerationInfo info, CancellationToken ct)
    {
        var view = provider.GetGeneration(info.Generation);
        foreach (var store in stores)
        {
            Guid? after = null;
            while (true)
            {
                var batch = await store.ListLiveWrapsAsync(after, _batch, ct).ConfigureAwait(false);
                foreach (var row in batch)
                {
                    after = row.Id;
                    try
                    {
                        CryptographicOperations.ZeroMemory(await view.UnwrapAsync(info.KekId, row.Wrapped, row.AssociatedData, ct).ConfigureAwait(false));
                        return true;
                    }
                    catch (KekUnwrapException)
                    {
                        // Not under this generation.
                    }
                }

                if (batch.Count < _batch)
                {
                    break;
                }
            }
        }

        foreach (var store in keyedStores)
        {
            string? after = null;
            while (true)
            {
                var batch = await store.ListLiveWrapsAsync(after, _batch, ct).ConfigureAwait(false);
                foreach (var row in batch)
                {
                    after = row.Key;
                    if (string.Equals(row.KekId, info.KekId, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }

                if (batch.Count < _batch)
                {
                    break;
                }
            }
        }

        return false;
    }
}
