using System.Text.Json;
using Cdax.Kodo.Sentinel;

namespace Bazaar.ModuleRebuild.Kodo;

/// <summary>
/// <see cref="IServerSlotApply"/> over Kodo's slots when the sentinel runs as its own process (doc 46 sections 6.3 and 7.8). The host stages
/// the build into the inactive slot with <see cref="SlotStager"/> and signs it, then drops a <c>promote</c> command with the candidate pointer
/// into the sentinel's command folder. The sentinel verifies, swaps, runs probation and rolls back. This class then waits on the sentinel's
/// status file: promoted when the target slot is active and running, rolled back or failed otherwise, timed out after
/// <see cref="Timeout"/>. It never moves a pointer itself.
/// </summary>
public sealed class SentinelSlotApply(SlotStager stager, string dataRoot, TimeProvider clock) : IServerSlotApply
{
    /// <summary>The command folder inside the data root; matches the sentinel's watcher.</summary>
    public const string CommandFolderName = "kodo.sentinel.commands";

    /// <summary>The loopback status file the sentinel writes in the data root.</summary>
    public const string StatusFileName = "kodo.sentinel.status.json";

    /// <summary>How long to wait for the sentinel (probation window plus margin).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How often to read the status file.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);

    /// <inheritdoc />
    public async Task<ServerApplyResult> ApplyAsync(ServerBuildArtifact build, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(build);
        var files = build.Files.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        StagedSlot? staged;
        string? reason;
        try
        {
            var result = await stager.StageAsync(new SlotBuild(build.Version, build.BuildId, files), ct).ConfigureAwait(false);
            staged = result.Slot;
            reason = result.Reason;
        }
        catch (RuntimeSigningRefusedException)
        {
            // Nothing was staged or promoted; the signing key service said no.
            return new ServerApplyResult(false, "Rejected", "the signing key service refused");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            return new ServerApplyResult(false, "StageFailed", ex.GetType().Name);
        }

        if (staged is null)
        {
            return new ServerApplyResult(false, "Rejected", reason);
        }

        if (!TrySend(staged.CandidatePointer))
        {
            return new ServerApplyResult(false, "SentinelUnreachable", "the sentinel's command folder could not be written");
        }

        var deadline = clock.GetUtcNow() + Timeout;
        while (clock.GetUtcNow() < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var (phase, active, cause) = ReadStatus();
            if (active == staged.TargetSlot && phase == SentinelPhases.Running)
            {
                return new ServerApplyResult(true, "Promoted", null);
            }

            if (phase is SentinelPhases.Sealed or SentinelPhases.Failing)
            {
                return new ServerApplyResult(false, "Failed", cause ?? phase);
            }

            await Task.Delay(Poll, clock, ct).ConfigureAwait(false);
        }

        return new ServerApplyResult(false, "TimedOut", "the sentinel did not report the new slot running in time");
    }

    private bool TrySend(byte[] pointer)
    {
        try
        {
            var folder = Path.Combine(Path.GetFullPath(dataRoot), CommandFolderName);
            Directory.CreateDirectory(folder);
            var name = Guid.NewGuid().ToString("N");
            var temp = Path.Combine(folder, name + ".tmp");
            File.WriteAllText(temp, new System.Text.Json.Nodes.JsonObject { ["control"] = "promote", ["pointer"] = Convert.ToBase64String(pointer), ["at"] = clock.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture) }.ToJsonString());
            File.Move(temp, Path.Combine(folder, name + ".json"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private (string? Phase, string? Active, string? Cause) ReadStatus()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dataRoot, StatusFileName)));
            string? Text(string name) =>
                doc.RootElement.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
            return (Text("phase"), Text("activeSlot"), Text("cause"));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return (null, null, null);
        }
    }
}
