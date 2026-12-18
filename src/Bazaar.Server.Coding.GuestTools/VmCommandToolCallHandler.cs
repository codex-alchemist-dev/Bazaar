using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Contracts.Gateway;
using Bazaar.Contracts.Vms;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Coding.GuestTools;

/// <summary>
/// Host handler of the in-VM <c>bazaar</c> command (doc 17 "In-VM bazaar command"; mechanics PROPOSED). The caller is the agent that owns the
/// channel the frame arrived on, checked against the channel directory; the frame itself carries no identity. The call runs as a tool step of
/// that agent's running turn through the same <see cref="IToolDispatcher"/> a model call uses (policy, session taint, approvals, loop guard,
/// audit), so a <c>gc.*</c> or <c>kanban.hand_off</c> call posts through the agent post path and appears as a normal GC message.
/// </summary>
/// <remarks>
/// Refused, with nothing run: an unknown or replaced channel; no running turn that was offered <c>shell</c> (the only way a command runs in the
/// VM), or more than one; a stopped agent; a tool outside <see cref="GuestToolScope"/> or the turn's allowlist; a turn at its step cap.
/// The dispatch runs with the actor role, because a reader turn's dispatcher refuses <c>shell</c>, so no command of a reader turn reaches here.
/// </remarks>
public sealed class VmCommandToolCallHandler(
    IGuestChannelDirectory directory,
    IRunningTurnIndex turns,
    ITurnStepStore steps,
    IToolDispatcher dispatcher,
    TimeProvider time,
    IAgentWakeGate? killSwitch = null,
    IAuditLog? audit = null) : IGuestToolCallHandler
{
    /// <summary>The tool a turn must be offered for an in-VM command to run in its name.</summary>
    internal const string ShellTool = "shell";

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _agentLocks = new();

    /// <inheritdoc />
    public async Task<GuestToolCallReply> HandleAsync(Guid vmId, IGuestChannel channel, string tool, string argumentsJson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var guest = vmId == Guid.Empty ? null : await directory.TryGetGuestByVmAsync(vmId, ct).ConfigureAwait(false);
        if (guest is null || !ReferenceEquals(guest.Channel, channel) || !Guid.TryParse(guest.AgentId, out var agentId))
            return Refused("unknown_guest");

        var running = turns.ForAgent(agentId).Where(t => t.ToolAllowlist.Contains(ShellTool, StringComparer.Ordinal)).Take(2).ToList();
        if (running.Count != 1)
            return Refused(running.Count == 0 ? "no_running_turn" : "ambiguous_turn");
        var turn = running[0];

        if (killSwitch?.Check(agentId) is { Allowed: false })
            return Refused("agent_stopped");

        if (tool.Length == 0)
            return new GuestToolCallReply(ToolCallStatus.Ran, ListJson(turn.ToolAllowlist.Where(GuestToolScope.IsReachable)));
        if (!GuestToolScope.IsReachable(tool))
            return Refused("not_reachable_from_vm");
        if (!turn.ToolAllowlist.Contains(tool, StringComparer.Ordinal))
            return Refused("not_allowed");

        // One command at a time per agent: step numbers are taken as max + 1, so two concurrent begins could collide.
        var gate = _agentLocks.GetOrAdd(agentId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if ((await steps.ListAsync(turn.TurnId, ct).ConfigureAwait(false)).Count >= turn.StepCap)
                return Refused("step_cap");

            var call = new ModelToolCall("vm-" + Guid.NewGuid().ToString("N"), tool, argumentsJson);
            var n = await steps.BeginAsync(turn.TurnId, TurnStepKind.Tool, StepHash(call), idempotent: false, ct).ConfigureAwait(false);
            ToolDispatchResult result;
            try
            {
                result = await dispatcher.InvokeAsync(
                    new ToolDispatchRequest(agentId, turn.TurnId, turn.SessionId, TurnRole.Actor, call, Idempotent: false, GcId: turn.TriggerGcId), ct)
                    .ConfigureAwait(false);
            }
            catch
            {
                await steps.MarkUnfinishedAsync(turn.TurnId, n, TurnStepStatus.Unknown, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            await steps.CompleteAsync(
                turn.TurnId, n, JsonSerializer.Serialize(new VmToolStep(call.Id, result.Outcome, result.ResultJson, result.Reason), VmCommandJson.Default.VmToolStep), ct)
                .ConfigureAwait(false);
            if (audit is not null)
            {
                await audit.AppendAsync(
                    new AuditEntry(time.GetUtcNow(), agentId.ToString("D"), GuestToolScope.AuditKind, AuditPayload(turn.TurnId, vmId, tool, n, result.Outcome)), ct)
                    .ConfigureAwait(false);
            }

            return result.Outcome == ToolDispatchOutcome.Executed
                ? new GuestToolCallReply(ToolCallStatus.Ran, result.ResultJson ?? "{}")
                : new GuestToolCallReply(ToolCallStatus.Refused, OutcomeJson(result));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The step's request hash. The <c>vm_command</c> part keeps it apart from every model tool call's hash.</summary>
    internal static string StepHash(ModelToolCall call)
    {
        var text = new StringBuilder();
        foreach (var part in new[] { "vm_command", call.Id, call.Name, call.ArgumentsJson })
            text.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static GuestToolCallReply Refused(string error) => new(ToolCallStatus.Refused, Json(w => w.WriteString("error", error)));

    private static string ListJson(IEnumerable<string> tools) => Json(w =>
    {
        w.WriteStartArray("tools");
        foreach (var t in tools.Order(StringComparer.Ordinal))
            w.WriteStringValue(t);
        w.WriteEndArray();
    });

    private static string OutcomeJson(ToolDispatchResult result) => Json(w =>
    {
        w.WriteString("error", result.Outcome switch
        {
            ToolDispatchOutcome.PendingApproval => "pending_approval",
            ToolDispatchOutcome.Unknown => "unknown",
            _ => "denied",
        });
        if (result.Reason is not null)
            w.WriteString("reason", result.Reason);
    });

    private static string AuditPayload(Guid turnId, Guid vmId, string tool, int step, ToolDispatchOutcome outcome) => Json(w =>
    {
        w.WriteString("origin", "vm_command");
        w.WriteString("turn", turnId.ToString("D"));
        w.WriteString("vm", vmId.ToString("D"));
        w.WriteString("tool", tool);
        w.WriteNumber("step", step);
        w.WriteString("outcome", outcome.ToString());
    });

    private static string Json(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}

/// <summary>A command's tool step, stored in the same shape as the turn runner's own tool steps (camelCase, outcome as its number).</summary>
internal sealed record VmToolStep(string CallId, ToolDispatchOutcome Outcome, string? ResultJson, string? Reason);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(VmToolStep))]
internal sealed partial class VmCommandJson : JsonSerializerContext;
