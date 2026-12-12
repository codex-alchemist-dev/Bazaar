using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Security.Budgets;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.AgentSafety.Budgets;

/// <summary>
/// Posts one readable system notice in the agent's last GC when its token quota stops it (docs/design/06 "Token quota in the turn loop",
/// owner 2026-12-12: stops are shown in the agent's last GC, never silent). The GC is the one the agent was last woken in
/// (<see cref="IAgentLastGcSource"/>); an agent never woken by a GC line has nowhere to show it and nothing is posted.
/// </summary>
/// <remarks>
/// One notice per stop: the idempotency key is the agent, the window and the minute the window has room again, so a turn check and every wake
/// pass that find the same full window write the notice once. A later stop (the window filled again after it emptied) has a new end time and
/// a new notice. Best effort: a failure is logged and never changes the quota's answer.
/// </remarks>
public sealed partial class QuotaStopNotifier(
    IGcLogWriter writer,
    IAgentLastGcSource lastGc,
    ILogger<QuotaStopNotifier>? logger = null,
    TimeProvider? time = null)
{
    /// <summary>The system author id for these notices (distinct from the loop guard's author).</summary>
    public static readonly Guid SystemAuthorId = Guid.Parse("00000000-0000-7000-8000-00000000106e");

    /// <summary>The <c>action</c> in the notice payload.</summary>
    public const string NoticeAction = "agent_quota_reached";

    private const int _seenLimit = 4096;

    private readonly ConcurrentDictionary<string, byte> _seen = new(StringComparer.Ordinal);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Posts the notice for a denied decision. Does nothing for an allowed one or one that names no window (the spend could not be read).</summary>
    public async Task NotifyAsync(Guid agentId, TokenBudgetDecision decision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Allowed || decision.Window is not { } window)
            return;

        var key = NoticeKey(agentId, window, decision.RetryAfter, _time.GetUtcNow());
        if (_seen.ContainsKey(key))
            return;

        try
        {
            if (await lastGc.LastGcAsync(agentId, ct).ConfigureAwait(false) is not { } gc)
                return;
            var request = new AppendRequest(gc, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System, key)
            {
                PayloadJson = Payload(agentId, window, decision.RetryAfter),
            };
            await writer.AppendAsync(request, ct).ConfigureAwait(false);
            if (_seen.Count >= _seenLimit)
                _seen.Clear();
            _seen[key] = 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger is not null)
                LogNoticeFailed(logger, ex, agentId);
        }
    }

    /// <summary>The idempotency key of one stop: agent, window and the minute the window has room again.</summary>
    public static string NoticeKey(Guid agentId, TokenBudgetWindow window, TimeSpan retryAfter, DateTimeOffset now)
    {
        var until = retryAfter == TimeSpan.MaxValue || retryAfter <= TimeSpan.Zero
            ? "never"
            : ((now + retryAfter).ToUnixTimeSeconds() / 60).ToString(CultureInfo.InvariantCulture);
        return $"quota:{agentId:N}:{window.ToString().ToLowerInvariant()}:{until}";
    }

    private static string Payload(Guid agentId, TokenBudgetWindow window, TimeSpan retryAfter)
    {
        var name = window.ToString().ToLowerInvariant();
        var wait = retryAfter == TimeSpan.MaxValue || retryAfter <= TimeSpan.Zero
            ? ""
            : $" It has room again in about {(int)Math.Ceiling(retryAfter.TotalMinutes)} min.";
        var payload = new JsonObject
        {
            ["action"] = NoticeAction,
            ["agent"] = agentId.ToString("D"),
            ["window"] = name,
            ["text"] = $"This agent's {name} token quota is used up, so it is resting.{wait} Messages sent to it wait in its inbox until then.",
        };
        return payload.ToJsonString();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Posting the quota-stop notice of agent {AgentId} failed")]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception, Guid agentId);
}
