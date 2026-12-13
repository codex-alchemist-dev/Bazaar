using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Service;

namespace Bazaar.Server.Council.AgentTools;

/// <summary>
/// <c>council.open_vote</c>: the calling agent calls a Council vote in the GC its turn runs in (docs/design/10-council-and-voting.md, "Agent tool to open a vote"
/// [PROPOSED, 2026-12-13]; doc 10 Decisions: any agent can call a vote). The proposer is always the calling agent and the GC is the turn's GC, never taken
/// from the arguments. The motion is an ordinary one: approve/reject without options, or an option choice with two or more options. Eligibility, deadline
/// and the visible vote line are the Council's. The tool is offered to a turn only through its tool allowlist (a grant), so it is off unless granted.
/// </summary>
public sealed class CouncilOpenVoteTool(ICouncilService council, TimeProvider clock, ICouncilStore store, ICouncilOpenLimitSource? limit = null) : IContextualTool
{
    /// <summary>The votes one agent may open per day when no setting source is registered (doc 10, Abuse).</summary>
    public const int DefaultOpenVotesPerDay = 5;

    /// <summary>Default deadline, in hours.</summary>
    public const int DefaultDeadlineHours = 24;

    /// <summary>The largest deadline an agent may ask for, in hours (the Council's own cap still applies).</summary>
    public const int MaxDeadlineHours = 72;

    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        CouncilToolNames.OpenVote,
        "Calls a Council vote on a question for the team in the chat you are working in. Give the question as the subject. For a yes/no vote give no options; " +
        "for a choice give two or more options. The other agents in the chat are asked to vote, the chat shows a 'vote open' line that mentions them, " +
        "and ballots stay sealed until every ballot is in. You cannot vote on your own motion.",
        """
        {
          "type": "object",
          "properties": {
            "subject": { "type": "string", "maxLength": 300, "description": "The question or proposal, in one plain sentence." },
            "options": { "type": "array", "items": { "type": "string" }, "description": "Leave out for a yes/no vote; two or more for a choice." },
            "deadline_hours": { "type": "integer", "minimum": 1, "maximum": 72, "description": "Hours the team has to vote. Default 24." }
          },
          "required": ["subject"],
          "additionalProperties": false
        }
        """);

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (args.ValueKind != JsonValueKind.Object)
        {
            return Refusal("Arguments must be a JSON object.");
        }

        if (context.GcId is not { } gcId)
        {
            return Refusal("This turn is not in a chat, so there is no team to vote.");
        }

        var subject = args.TryGetProperty("subject", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()?.Trim() : null;
        if (string.IsNullOrEmpty(subject) || subject.Length > 300)
        {
            return Refusal("subject is required and at most 300 characters.");
        }

        var options = new List<string>();
        if (args.TryGetProperty("options", out var o))
        {
            if (o.ValueKind != JsonValueKind.Array || o.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
            {
                return Refusal("options must be a list of strings.");
            }

            options.AddRange(o.EnumerateArray().Select(e => e.GetString()!.Trim()));
        }

        var hours = DefaultDeadlineHours;
        if (args.TryGetProperty("deadline_hours", out var d))
        {
            if (d.ValueKind != JsonValueKind.Number || !d.TryGetInt32(out hours) || hours is < 1 or > MaxDeadlineHours)
            {
                return Refusal($"deadline_hours must be a whole number from 1 to {MaxDeadlineHours}.");
            }
        }

        var proposer = context.AgentId.ToString("D");
        var perDay = limit is null ? DefaultOpenVotesPerDay : await limit.GetOpenVotesPerAgentDayAsync(cancellationToken).ConfigureAwait(false);
        if (await store.CountVotesOpenedByAsync(proposer, clock.GetUtcNow().AddDays(-1), cancellationToken).ConfigureAwait(false) >= perDay)
        {
            return Refusal($"You have already opened {perDay} votes in the last day, which is the limit (council.open_votes_per_agent_day).");
        }

        var motion = new MotionDraft(
            SubjectRef: subject,
            Kind: options.Count == 0 ? VoteKind.ApproveReject : VoteKind.OptionChoice,
            MotionClass: MotionClass.Ordinary,
            Options: options,
            GcId: gcId,
            ProposerId: proposer,
            SubjectAuthorId: null,
            Deadline: clock.GetUtcNow().AddHours(hours));
        try
        {
            var voteId = await council.OpenAsync(proposer, motion, cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["opened"] = true, ["vote_id"] = voteId.ToString("D") }.ToJsonString();
        }
        catch (Exception ex) when (ex is CouncilRejectedException or ArgumentException)
        {
            return Refusal(ex.Message);
        }
    }

    private static string Refusal(string message) => new JsonObject { ["opened"] = false, ["error"] = message }.ToJsonString();
}
