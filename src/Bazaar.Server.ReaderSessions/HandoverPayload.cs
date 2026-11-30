using System.Text;
using System.Text.Json;

namespace Bazaar.Server.ReaderSessions;

/// <summary>Writes the validated fields of an accepted hand-over as a JSON object, so a stored row can be validated again on delivery.</summary>
internal static class HandoverPayload
{
    public static string ToJson(AcceptedHandover handover)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in handover.Fields.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(name);
                switch (value)
                {
                    case TextValue text:
                        writer.WriteStringValue(text.Value);
                        break;
                    case IntegerValue number:
                        writer.WriteNumberValue(number.Value);
                        break;
                    case BoolValue flag:
                        writer.WriteBooleanValue(flag.Value);
                        break;
                    case TextListValue list:
                        writer.WriteStartArray();
                        foreach (var item in list.Items)
                        {
                            writer.WriteStringValue(item);
                        }

                        writer.WriteEndArray();
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(handover), value, "Unknown value kind.");
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
