using Bazaar.Contracts.Telemetry;

namespace Bazaar.Diagnostics.Ingestion;

/// <summary>A screenshot as the server has assembled it: its begin and end messages and the bytes of all chunks in order.</summary>
/// <param name="Begin">The <c>crash.attachment.begin</c> message.</param>
/// <param name="End">The <c>crash.attachment.end</c> message with the declared SHA-256.</param>
/// <param name="Data">The assembled bytes.</param>
public sealed record IngestionAttachment(CrashAttachmentBegin Begin, CrashAttachmentEnd End, ReadOnlyMemory<byte> Data);
