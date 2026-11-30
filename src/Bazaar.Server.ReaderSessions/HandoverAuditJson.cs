using System.Text.Json.Serialization;

namespace Bazaar.Server.ReaderSessions;

[JsonSerializable(typeof(Dictionary<string, string?>))]
internal sealed partial class HandoverAuditJson : JsonSerializerContext;
