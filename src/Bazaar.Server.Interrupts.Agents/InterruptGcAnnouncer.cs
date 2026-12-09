using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Interrupts.Agents;

/// <summary>
/// Writes the GC lines for interrupt pushes, pops and refused pushes (doc 24 section 3: "When one changes, its owning service writes a GC
/// line"). A line is one append-only system event that carries identifiers only. The reason is a sealed personal field (C01), so it never
/// appears here; the interrupt pane shows it to those who may read it. Each line has a deterministic client id, so a repeat writes nothing.
/// </summary>
public sealed class InterruptGcAnnouncer(IGcLogWriter writer, TimeProvider? time = null) : IInterruptStackObserver
{
    /// <summary>The system author of interrupt lines.</summary>
    public static readonly Guid SystemAuthorId = Guid.Parse("00000000-0000-7000-8000-000000000024");

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public Task OnPushedAsync(InterruptFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return AppendAsync(frame.GcId, $"interrupt-push:{frame.Id:N}", "interrupt.pushed", frame.AgentId, frame.Id, frame.Source, frame.Emergency, cancellationToken);
    }

    /// <inheritdoc />
    public Task OnPushRefusedAsync(Guid agentId, InterruptSource source, Guid gcId, CancellationToken cancellationToken = default) =>
        // One line per agent and minute: a refused owner push that is retried does not flood the GC.
        AppendAsync(gcId, $"interrupt-refused:{agentId:N}:{_time.GetUtcNow().UtcTicks / TimeSpan.TicksPerMinute}", "interrupt.refused", agentId, null, source, false, cancellationToken);

    /// <inheritdoc />
    public Task OnPoppedAsync(InterruptFrame popped, InterruptFrame? resumed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(popped);
        return AppendAsync(popped.GcId, $"interrupt-pop:{popped.Id:N}", "interrupt.popped", popped.AgentId, popped.Id, popped.Source, popped.Emergency, cancellationToken, resumed?.Id);
    }

    private async Task AppendAsync(
        Guid gcId, string clientMsgId, string kind, Guid agentId, Guid? frameId, InterruptSource source, bool emergency, CancellationToken ct, Guid? resumedFrameId = null)
    {
        using var stream = new MemoryStream();
        await using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("kind", kind);
            json.WriteString("agent_id", agentId.ToString("D"));
            if (frameId is { } id)
                json.WriteString("frame_id", id.ToString("D"));
            json.WriteString("source", source switch
            {
                InterruptSource.Owner => "owner",
                InterruptSource.SystemBuild => "system_build",
                _ => "system_security",
            });
            json.WriteBoolean("emergency", emergency);
            if (resumedFrameId is { } resumed)
                json.WriteString("resumed_frame_id", resumed.ToString("D"));
            json.WriteEndObject();
        }

        var request = new AppendRequest(gcId, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System, clientMsgId)
        {
            PayloadJson = System.Text.Encoding.UTF8.GetString(stream.ToArray()),
        };
        await writer.AppendAsync(request, ct).ConfigureAwait(false);
    }
}
