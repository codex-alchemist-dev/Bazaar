using System.Text;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>
/// The reviewer run: one gateway call as the reviewer agent, with no tools at all (a subset of the read-only set of doc 17, so the allowlist cannot be
/// exceeded), the fenced context as the user message, and the verdict from the last line. The route is the chosen reviewer model when it names a
/// provider/model reference, else the reviewer agent's default route; the gateway applies that agent's own model policy and records the usage under it.
/// A tool call, a gateway failure, an over-long reply or an unreadable verdict is an exception or a non-approval, never an approval.
/// </summary>
internal sealed class GatewayReviewerSession(IModelGateway gateway, ReviewerAgentSource reviewer, ReviewerOptions options, IServiceProvider? services = null) : IReviewerSession
{
    public async Task<ReviewerSessionResult> RunAsync(ReviewerSessionRequest request, CancellationToken cancellationToken)
    {
        var agent = await reviewer.ResolveAsync(cancellationToken).ConfigureAwait(false);
        var route = request.ReviewerModelId.Contains('/', StringComparison.Ordinal) ? request.ReviewerModelId : "";
        var author = services is null ? null : await new ReviewAuthorSource(services).FindAsync(request.Context.PullRequest, cancellationToken).ConfigureAwait(false);
        var blind = BlindedText.Build(request.Context, services?.GetService(typeof(Bazaar.Server.Reputation.IReviewPacketBuilder)) as Bazaar.Server.Reputation.IReviewPacketBuilder, author?.Identity);
        var modelRequest = new ModelRequest(
            agent.ToString("D"),
            route,
            [new ModelMessage(ModelRole.System, ReviewPrompt.SystemText), new ModelMessage(ModelRole.User, ReviewPrompt.User(request.Context, blind))],
            Tools: [],
            TurnId: Guid.NewGuid().ToString("D"),
            MaxOutputTokens: options.MaxOutputTokens,
            Temperature: 0);

        var reply = new StringBuilder();
        var done = false;
        await foreach (var ev in gateway.CallAsync(modelRequest, cancellationToken).WithCancellation(cancellationToken))
        {
            switch (ev)
            {
                case ModelEvent.TextDelta text:
                    reply.Append(text.Text);
                    if (reply.Length > options.MaxReplyChars)
                    {
                        throw new InvalidOperationException("The reviewer reply exceeded the cap.");
                    }

                    break;
                case ModelEvent.ToolCallStart:
                    throw new InvalidOperationException("The reviewer tried to call a tool; a reviewer session has none.");
                case ModelEvent.Failure failure:
                    throw new InvalidOperationException($"The gateway failed: {failure.Code}.");
                case ModelEvent.Done:
                    done = true;
                    break;
            }
        }

        if (!done)
        {
            throw new InvalidOperationException("The reviewer stream ended without a done event.");
        }

        var text2 = reply.ToString().Trim();
        var verdict = ReviewPrompt.Verdict(text2);
        return new ReviewerSessionResult(verdict == true, verdict is null ? text2 + "\n\n(The reviewer gave no verdict line, so this is not an approval.)" : text2);
    }
}
