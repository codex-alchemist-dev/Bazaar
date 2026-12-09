using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Client.LocalInference.Escalation;

/// <summary>Whether the device can reach the server now. Escalation never queues: offline means refused (doc 31, Questions 7).</summary>
public interface IConnectivity
{
    bool IsOnline { get; }
}

/// <summary>The <c>coworker.escalate</c> wire message (doc 31, Questions 7; doc 02 envelope carries it).</summary>
public sealed record CoworkerEscalateMessage(string CorrelationId, string Kind, string Input, int MaxOutputTokens)
{
    public const string TypeName = "coworker.escalate";

    public string Type { get; init; } = TypeName;
}

/// <summary>The server's answer. <see cref="Tier"/> is <c>cloud</c> for a gateway call. A non-null <see cref="Error"/> means no text.</summary>
public sealed record CoworkerEscalateReply(string CorrelationId, string Text, string Tier, string? Error);

/// <summary>Sends one wire message and returns the server's reply (the doc 02 connection, bound by the head). No retries and no queue.</summary>
public interface IEscalationChannel
{
    Task<CoworkerEscalateReply> ExchangeAsync(CoworkerEscalateMessage message, CancellationToken ct);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CoworkerEscalateMessage))]
[JsonSerializable(typeof(CoworkerEscalateReply))]
public sealed partial class EscalationWireJsonContext : JsonSerializerContext
{
}

/// <summary>
/// <see cref="IEscalationTransport"/> over the wire: builds the <c>coworker.escalate</c> message, checks that the reply
/// echoes the correlation id and names the cloud tier, and maps it to an <see cref="EscalationReply"/>. A mismatched
/// reply is an error, so text for another request is never shown.
/// </summary>
public sealed class WireEscalationTransport : IEscalationTransport
{
    private readonly IEscalationChannel _channel;

    public WireEscalationTransport(IEscalationChannel channel)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public async Task<EscalationReply> SendAsync(EscalationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await _channel.ExchangeAsync(
            new CoworkerEscalateMessage(request.CorrelationId, request.Kind.ToString(), request.Input, request.MaxOutputTokens), ct);

        if (!string.Equals(reply.CorrelationId, request.CorrelationId, StringComparison.Ordinal))
        {
            return new EscalationReply(string.Empty, EscalationTier.Cloud, "Reply did not match the request.");
        }

        if (reply.Error is { } error)
        {
            return new EscalationReply(string.Empty, EscalationTier.Cloud, error);
        }

        return string.Equals(reply.Tier, "cloud", StringComparison.OrdinalIgnoreCase)
            ? new EscalationReply(reply.Text, EscalationTier.Cloud, null)
            : new EscalationReply(string.Empty, EscalationTier.Cloud, "Reply named an unknown tier.");
    }

    /// <summary>Encodes a message as JSON for the wire.</summary>
    public static string Encode(CoworkerEscalateMessage message) =>
        JsonSerializer.Serialize(message, EscalationWireJsonContext.Default.CoworkerEscalateMessage);

    /// <summary>Decodes a reply. Returns null when the JSON is not a reply.</summary>
    public static CoworkerEscalateReply? DecodeReply(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, EscalationWireJsonContext.Default.CoworkerEscalateReply);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Why a local result should go to the server instead (doc 31, Questions 7). The adapter still applies <see cref="EscalationMode"/>.</summary>
public enum EscalationTriggerReason
{
    ModelDegraded,
    GuardRejected,
}

/// <summary>Decides whether a finished local task should be offered for escalation.</summary>
public static class EscalationTrigger
{
    /// <summary>Null when the local result stands.</summary>
    public static EscalationTriggerReason? Evaluate(LocalTaskResult result, Guards.GuardedOutput? guarded)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Degraded)
        {
            return EscalationTriggerReason.ModelDegraded;
        }

        return guarded is { FellBack: true } ? EscalationTriggerReason.GuardRejected : null;
    }
}

/// <summary>Label text for results the server produced, so the UI never shows them as on-device output.</summary>
public static class EscalationLabels
{
    public const string ServerProduced = "Produced by the server";
}
