using System.Text.Json.Serialization;

namespace Bazaar.Contracts.Vms;

/// <summary>
/// Source-generated JSON metadata for guest protocol bodies. Field names are camelCase; unknown fields are
/// skipped so a later minor version can add fields. A body that leaves out a required field, or sends null for a
/// field that is not nullable, is refused as a malformed frame (doc 16, "Guest protocol") instead of reaching the
/// guest agent as a null it would dereference.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Hello))]
[JsonSerializable(typeof(Exec))]
[JsonSerializable(typeof(Output))]
[JsonSerializable(typeof(Cancel))]
[JsonSerializable(typeof(Exit))]
[JsonSerializable(typeof(PutFile))]
[JsonSerializable(typeof(GetFile))]
[JsonSerializable(typeof(Heartbeat))]
[JsonSerializable(typeof(PtyOpen))]
[JsonSerializable(typeof(PtyData))]
[JsonSerializable(typeof(PtyResize))]
[JsonSerializable(typeof(PtyClose))]
[JsonSerializable(typeof(PutFileResult))]
[JsonSerializable(typeof(GetFileError))]
[JsonSerializable(typeof(PtyExit))]
[JsonSerializable(typeof(ExecError))]
[JsonSerializable(typeof(DeleteFile))]
[JsonSerializable(typeof(DeleteFileResult))]
[JsonSerializable(typeof(ListFiles))]
[JsonSerializable(typeof(ListFilesResult))]
[JsonSerializable(typeof(ResolveRealPath))]
[JsonSerializable(typeof(ResolveRealPathResult))]
[JsonSerializable(typeof(ListTree))]
[JsonSerializable(typeof(ListTreeResult))]
[JsonSerializable(typeof(DeleteTree))]
[JsonSerializable(typeof(DeleteTreeResult))]
[JsonSerializable(typeof(ToolCall))]
[JsonSerializable(typeof(ToolResult))]
public sealed partial class GuestJsonContext : JsonSerializerContext;
