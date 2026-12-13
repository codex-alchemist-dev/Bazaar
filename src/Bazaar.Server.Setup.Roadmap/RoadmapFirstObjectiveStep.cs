using System.Text;
using System.Text.Json;
using Bazaar.Server.Git;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.Vault;
using Bazaar.Server.Vault.Index;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Roadmap;

/// <summary>
/// Setup step <c>roadmap.first_objective</c> (doc 45 section 1.15c, PROPOSED; doc 38, "First objective on install"). From the operator's title it writes
/// one phase document and one active objective document into the install's Vault, commits them, and indexes them, so the planning round and the
/// intake find an objective on a fresh install. A file that exists is never overwritten (the owner may have edited it). Nothing is written when
/// the plan names no title.
/// </summary>
public sealed class RoadmapFirstObjectiveStep(
    Func<string, string?> config,
    IGitProvider? git,
    IVaultCatchUp? catchUp,
    IAuditLog? audit,
    TimeProvider? clock = null) : ISetupStep
{
    /// <summary>The step id.</summary>
    public const string StepId = RoadmapSetupContract.StepId;

    /// <summary>The audit kind.</summary>
    public const string AuditKind = "setup.roadmap.first_objective";

    /// <summary>After the team step (1540).</summary>
    public const int StepOrder = 1545;

    private const string _actor = "setup:roadmap";
    private const string _commitMessage = "Write the first roadmap objective\n\nBazaar-Setup: roadmap.first_objective\n";
    private const string _phaseTitle = "Launch";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var definition in RoadmapSetupSettings.All)
        {
            if (plan.Settings.TryGetValue(definition.Name, out var element) && definition.CheckValue(element) is { } invalid)
            {
                return new SetupStepResult(false, $"{definition.Name} {invalid}");
            }
        }

        var raw = plan.Settings.TryGetValue(RoadmapSetupContract.TitleName, out var t) ? t.GetString() ?? string.Empty : string.Empty;
        var title = RoadmapDocuments.SafeTitle(raw);
        if (title.Length == 0)
        {
            return new SetupStepResult(true, "No first objective in the plan; none is written.");
        }

        var summary = plan.Settings.TryGetValue(RoadmapSetupContract.SummaryName, out var s) ? s.GetString() : null;

        var repo = config(DefaultVaultHostConfig.RepoPathKey);
        var name = config(DefaultVaultHostConfig.WriterNameKey);
        var email = config(DefaultVaultHostConfig.WriterEmailKey);
        if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email) || !Guid.TryParse(config(DefaultVaultHostConfig.VaultIdKey), out var vaultId))
        {
            return new SetupStepResult(false, $"The Vault is not configured, so the first objective cannot be written. Set {DefaultVaultHostConfig.RepoPathKey}, {DefaultVaultHostConfig.VaultIdKey}, {DefaultVaultHostConfig.WriterNameKey} and {DefaultVaultHostConfig.WriterEmailKey}, or apply the default Vault step first.");
        }

        if (git is null || catchUp is null)
        {
            return new SetupStepResult(false, "The git and Vault modules are not installed, so the first objective cannot be written.");
        }

        try
        {
            repo = Path.GetFullPath(repo);
            Directory.CreateDirectory(repo);
            await git.EnsureRepositoryAsync(repo, cancellationToken).ConfigureAwait(false);

            var phasePath = RoadmapSetupContract.PhasesFolder + RoadmapSetupContract.PhaseSlug + ".md";
            var slug = RoadmapDocuments.Slug(title);
            var objectivePath = RoadmapSetupContract.ObjectivesFolder + slug + ".md";
            var written = false;

            // The same title again is the same objective; another title that makes the same slug gets a number.
            for (var n = 2; File.Exists(FullPath(repo, objectivePath)) && !await IsOursAsync(FullPath(repo, objectivePath), title, cancellationToken).ConfigureAwait(false) && n < 100; n++)
            {
                objectivePath = $"{RoadmapSetupContract.ObjectivesFolder}{slug}-{n}.md";
            }

            written |= await WriteIfMissingAsync(repo, phasePath, RoadmapDocuments.Phase(_phaseTitle), cancellationToken).ConfigureAwait(false);
            written |= await WriteIfMissingAsync(repo, objectivePath, RoadmapDocuments.Objective(title, summary), cancellationToken).ConfigureAwait(false);

            string head;
            if (written)
            {
                head = await git.CommitAsync(repo, _commitMessage, new GitIdentity(name, email), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                head = await git.ResolveCommitAsync(repo, "HEAD", cancellationToken).ConfigureAwait(false);
            }

            var indexed = await catchUp.CatchUpAsync(vaultId, repo, head, cancellationToken).ConfigureAwait(false);
            if (indexed.InvalidPaths.Contains(objectivePath, StringComparer.Ordinal) || indexed.InvalidPaths.Contains(phasePath, StringComparer.Ordinal))
            {
                return new SetupStepResult(false, "A roadmap document in the Vault has invalid front matter, so it is not indexed. Fix the file, then apply again.");
            }

            if (audit is not null)
            {
                await audit.AppendAsync(new AuditEntry(_clock.GetUtcNow(), _actor, AuditKind, AuditPayload(objectivePath, written, context.PlanHash), context.OperatorIdentity), cancellationToken).ConfigureAwait(false);
            }

            return new SetupStepResult(true, written ? $"Wrote the first objective {objectivePath} into the Vault." : $"The first objective {objectivePath} is already in the Vault.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or ArgumentException)
        {
            return new SetupStepResult(false, "The first objective could not be written into the Vault.");
        }
    }

    /// <summary>The Vault is append-only history, so there is nothing to undo.</summary>
    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    private static string FullPath(string repo, string relative) => Path.Combine(repo, relative.Replace('/', Path.DirectorySeparatorChar));

    private static async Task<bool> IsOursAsync(string file, string title, CancellationToken ct)
    {
        var text = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
        return text.Contains("\ntitle: \"" + title + "\"\n", StringComparison.Ordinal);
    }

    private static async Task<bool> WriteIfMissingAsync(string repo, string relative, string content, CancellationToken ct)
    {
        var file = FullPath(repo, relative);
        if (File.Exists(file))
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, content, new UTF8Encoding(false), ct).ConfigureAwait(false);
        return true;
    }

    private static string AuditPayload(string objectivePath, bool written, string planHash)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("step", StepId);
            w.WriteString("objective", objectivePath);
            w.WriteBoolean("written", written);
            w.WriteString("planHash", planHash);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
