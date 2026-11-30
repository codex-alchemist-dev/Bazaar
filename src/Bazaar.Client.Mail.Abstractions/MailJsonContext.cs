using System.Text.Json.Serialization;

namespace Bazaar.Client.Mail;

/// <summary>Source-generated JSON for the mail pane models: camelCase keys, string enums, AOT safe.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(QuarantineModel))]
[JsonSerializable(typeof(MailboxModel))]
[JsonSerializable(typeof(MailApprovalModel))]
[JsonSerializable(typeof(MailDnsModel))]
public sealed partial class MailJsonContext : JsonSerializerContext;
