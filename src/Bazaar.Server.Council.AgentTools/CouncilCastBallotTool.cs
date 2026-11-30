using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Service;

namespace Bazaar.Server.Council.AgentTools;

/// <summary>
/// <c>council.cast_ballot</c>: the calling agent casts its own ballot on an open vote (docs/design/10-council-and-voting.md,
/// Steps 2 and 4; doc 06, inbox kind <c>vote_request</c>). The voter is always the calling agent, taken from the dispatcher's
/// <see cref="ToolCallContext"/> and never from the arguments. The phase follows the vote: independent while it is Collecting,
/// follow-up while it is in FollowUp. Eligibility, choice, reasoning and duplicate rules are the Council service's, so a
/// refusal here carries the service's reason and changes nothing.
/// </summary>
public sealed class CouncilCastBallotTool(ICouncilService council, ICouncilStore store) : IContextualTool
{
    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        CouncilToolNames.CastBallot,
        "Casts your ballot on an open Council vote you were asked to vote on. Give the vote id from your vote request, your choice " +
        "(yes, no or abstain for an approve/reject vote; one of the listed option ids for an option vote) and your reasoning in a few " +
        "plain sentences. Your first ballot is sealed until every ballot is in; you do not see anyone else's before then.",
        """
        {
          "type": "object",
          "properties": {
            "vote_id": { "type": "string", "description": "The vote id from your vote request." },
            "choice": { "type": "string", "description": "yes, no or abstain; or one of the vote's option ids." },
            "reasoning": { "type": "string", "maxLength": 4000, "description": "Why you chose it, in a few plain sentences." }
          },
          "required": ["vote_id", "choice", "reasoning"],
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

        if (!Guid.TryParse(Text(args, "vote_id"), out var voteId))
        {
            return Refusal("vote_id must be a vote id.");
        }

        var choice = Text(args, "choice")?.Trim();
        var reasoning = Text(args, "reasoning")?.Trim();
        if (string.IsNullOrEmpty(choice) || string.IsNullOrEmpty(reasoning))
        {
            return Refusal("choice and reasoning are required.");
        }

        var vote = await store.FindVoteAsync(voteId, cancellationToken).ConfigureAwait(false);
        if (vote is null)
        {
            return Refusal("That vote does not exist.");
        }

        var phase = vote.State switch
        {
            VoteState.Collecting => (BallotPhase?)BallotPhase.Independent,
            VoteState.FollowUp => BallotPhase.FollowUp,
            _ => null,
        };
        if (phase is null)
        {
            return Refusal("That vote is not accepting ballots.");
        }

        var voter = context.AgentId.ToString("D");
        try
        {
            await council.SubmitBallotAsync(voteId, voter, new Ballot(voter, choice, reasoning, phase.Value), cancellationToken).ConfigureAwait(false);
        }
        catch (CouncilRejectedException ex)
        {
            return Refusal(ex.Message);
        }

        return new JsonObject
        {
            ["cast"] = true,
            ["vote_id"] = voteId.ToString("D"),
            ["phase"] = phase == BallotPhase.Independent ? "independent" : "followup",
        }.ToJsonString();
    }

    private static string? Text(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Refusal(string message) => new JsonObject { ["cast"] = false, ["error"] = message }.ToJsonString();
}
