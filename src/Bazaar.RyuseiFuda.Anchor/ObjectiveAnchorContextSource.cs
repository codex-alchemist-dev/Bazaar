using System.Globalization;
using Bazaar.Contracts.Gc;
using Bazaar.RyuseiFuda.Intake;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Presence.Sources.Abstractions;

namespace Bazaar.RyuseiFuda.Anchor;

/// <summary>
/// Pins the project objective in every project-GC turn and nudges when the thread has strayed (docs/design/93, section 9 [PROPOSED];
/// docs/design/06, "Context assembly"). It is read-only: it adds one item to the task-state section, holds no table, and wakes nobody.
/// A turn with no trigger GC, or in a GC that is not a project GC, gets nothing. A failure of any read gives no item, never a failed turn.
/// </summary>
public sealed class ObjectiveAnchorContextSource(
    IIntakeObjectives objectives,
    IGcKindLookup kinds,
    AnchorOptions options,
    IGcAgentContextReader? reader = null,
    IGcReadAccess? access = null) : IContextSource
{
    /// <summary>The context item id.</summary>
    public const string ItemId = "anchor:objectives";

    /// <summary>The source order: ahead of the other task-state items, so the pin is kept first under the section budget.</summary>
    public const int SourceOrder = 150;

    /// <inheritdoc />
    public int Order => SourceOrder;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!options.Enabled || request.TriggerGcId is null || !Guid.TryParse(request.TriggerGcId, out var gcId))
        {
            return [];
        }

        try
        {
            if ((await kinds.LookupAsync(gcId, cancellationToken).ConfigureAwait(false)).Kind != TurnGcKind.Project)
            {
                return [];
            }

            var all = await objectives.ListAsync(cancellationToken).ConfigureAwait(false);
            var pinned = all.Where(o => o.Status == RoadmapStatus.Active).ToList();
            if (pinned.Count == 0)
            {
                pinned = all.Where(o => o.Status == RoadmapStatus.Planned).ToList();
            }

            pinned = pinned.Take(Math.Max(1, options.MaxObjectives)).ToList();
            if (pinned.Count == 0)
            {
                return [];
            }

            var drifted = options.DriftNudge && await HasDriftedAsync(request.AgentId, gcId, pinned, cancellationToken).ConfigureAwait(false);
            var freehand = request.Profile == HarnessProfile.Freehand;
            var text = (freehand ? "Project objective (this is a project GC):\n" : "Project objective (this GC is a project GC; stay on it):\n")
                + string.Join('\n', pinned.Select(o => $"- {o.Path}: {o.Title}"))
                + "\nAny card that sits under one of these is on topic."
                + (drifted
                    ? "\nThe recent messages here do not touch these objectives."
                        + (freehand ? string.Empty : " Bring the conversation back to them, or say once that it has moved off, before adding more.")
                    : string.Empty);
            var version = string.Join('|', pinned.Select(o => o.Path)) + (drifted ? "|drift" : string.Empty);
            return [new ContextSourceItem(ItemId, version, text, ContextSection.TaskState)];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    private async Task<bool> HasDriftedAsync(Guid agentId, Guid gcId, List<IntakeObjective> pinned, CancellationToken ct)
    {
        if (reader is null || access is null)
        {
            return false;
        }

        var viewer = new GcPrincipal(agentId, PrincipalKind.Agent, "agent");
        var grant = await access.GetGrantAsync(gcId, viewer, ct).ConfigureAwait(false);
        if (!grant.Allowed)
        {
            return false;
        }

        var window = Math.Max(1, options.DriftWindow);
        var tail = await reader.ReadTailAsync(gcId, window, ct).ConfigureAwait(false);
        var texts = tail
            .Where(m => grant.Covers(m.N) && !m.Withdrawn && !string.Equals(m.AuthorRole, "system", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Text)
            .ToList();
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var objective in pinned)
        {
            terms.UnionWith(DriftDetector.Words(objective.Title));
            terms.UnionWith(DriftDetector.Words(objective.Path));
        }

        return DriftDetector.HasDrifted(texts, terms, options.DriftMinMessages, options.DriftMinWords);
    }
}
