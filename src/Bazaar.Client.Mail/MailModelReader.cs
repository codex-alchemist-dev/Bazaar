using System.Globalization;
using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;

namespace Bazaar.Client.Mail;

/// <summary>
/// Reads the mail pane models (doc 22, Client mail screens WP12). A missing or mistyped required field raises
/// <see cref="PaneModelException"/>, so the registry falls back to the generic view. Optional fields (<c>date</c>,
/// <c>topSenderDomains</c>, <c>links</c>, <c>approvalId</c>, <c>domain</c>, <c>fix</c>) may be absent or null. Text is returned
/// as sent; the view models clean it.
/// </summary>
public static class MailModelReader
{
    public static QuarantineModel ReadQuarantine(JsonElement model)
    {
        var root = Object(model, "quarantine");
        if (!root.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.Object)
        {
            throw new PaneModelException("model field 'digest' must be an object");
        }

        var top = digest.TryGetProperty("topSenderDomains", out var topElement) && topElement.ValueKind == JsonValueKind.Array
            ? topElement.EnumerateArray().Select(ReadDomainCount).ToArray()
            : [];
        var parsedDigest = new QuarantineDigest(
            Count(digest, "held"),
            Count(digest, "released"),
            Count(digest, "purged"),
            Count(digest, "reported"),
            top,
            OptionalString(digest, "date"));

        var items = PaneValues.Array(root, "items").EnumerateArray().Select(ReadItem).ToArray();
        return new QuarantineModel(parsedDigest, items);
    }

    public static MailboxModel ReadMailbox(JsonElement model)
    {
        var root = Object(model, "mailbox");
        return new MailboxModel(PaneValues.Array(root, "messages").EnumerateArray().Select(ReadMessage).ToArray());
    }

    public static MailApprovalModel ReadApproval(JsonElement model)
    {
        var root = Object(model, "approval");
        return new MailApprovalModel(
            PaneValues.RequiredString(root, "from"),
            Strings(root, "recipients"),
            PaneValues.RequiredString(root, "subject"),
            PaneValues.RequiredString(root, "body"),
            PaneValues.RequiredString(root, "footerPreview"),
            PaneValues.RequiredString(root, "reason"),
            OptionalString(root, "approvalId"));
    }

    public static MailDnsModel ReadDns(JsonElement model)
    {
        var root = Object(model, "dns");
        return new MailDnsModel(
            OptionalString(root, "domain"),
            PaneValues.Array(root, "rows").EnumerateArray().Select(ReadRow).ToArray());
    }

    private static SenderDomainCount ReadDomainCount(JsonElement item)
    {
        Object(item, "sender domain count");
        return new SenderDomainCount(PaneValues.RequiredString(item, "domain"), Count(item, "count"));
    }

    private static QuarantineItem ReadItem(JsonElement item)
    {
        Object(item, "quarantine item");
        return new QuarantineItem(
            PaneValues.RequiredString(item, "senderDomain"),
            Strings(item, "reasonCodes"),
            PaneValues.RequiredString(item, "authResult"),
            Timestamp(item, "receivedAt"),
            Enum<QuarantineState>(item, "state"));
    }

    private static MailboxMessage ReadMessage(JsonElement item)
    {
        Object(item, "mailbox message");
        var links = item.TryGetProperty("links", out var linksElement) && linksElement.ValueKind == JsonValueKind.Array
            ? Strings(item, "links")
            : [];
        return new MailboxMessage(
            PaneValues.RequiredString(item, "from"),
            PaneValues.RequiredString(item, "subject"),
            Timestamp(item, "receivedAt"),
            PaneValues.RequiredString(item, "text"),
            links);
    }

    private static MailDnsRow ReadRow(JsonElement item)
    {
        Object(item, "DNS row");
        return new MailDnsRow(
            Enum<MailDnsCheckKind>(item, "kind"),
            Enum<MailDnsCheckStatus>(item, "status"),
            PaneValues.RequiredString(item, "detail"),
            OptionalString(item, "fix"));
    }

    private static JsonElement Object(JsonElement element, string what)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new PaneModelException($"{what} model must be an object");
        }

        return element;
    }

    private static int Count(JsonElement parent, string name)
    {
        var value = PaneValues.RequiredInt(parent, name);
        if (value < 0)
        {
            throw new PaneModelException($"model field '{name}' must not be negative");
        }

        return value;
    }

    private static string? OptionalString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new PaneModelException($"model field '{name}' must be a string");
        }

        return value.GetString();
    }

    private static string[] Strings(JsonElement parent, string name)
    {
        var array = PaneValues.Array(parent, name);
        var result = new List<string>(array.GetArrayLength());
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
            {
                throw new PaneModelException($"every entry of '{name}' must be a string");
            }

            result.Add(element.GetString()!);
        }

        return [.. result];
    }

    private static DateTimeOffset Timestamp(JsonElement item, string name)
    {
        var text = PaneValues.RequiredString(item, name);
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value))
        {
            throw new PaneModelException($"model field '{name}' must be a timestamp");
        }

        return value;
    }

    /// <summary>Matches the enum by name, ignoring case. A number or any other text is rejected, so a number never selects a member.</summary>
    private static T Enum<T>(JsonElement item, string name)
        where T : struct, System.Enum
    {
        var text = PaneValues.RequiredString(item, name);
        foreach (var member in System.Enum.GetValues<T>())
        {
            if (string.Equals(member.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                return member;
            }
        }

        throw new PaneModelException($"model field '{name}' has an unknown value");
    }
}
