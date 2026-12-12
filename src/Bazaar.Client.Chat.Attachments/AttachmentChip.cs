using System.Globalization;
using System.Text.Json;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat.Attachments;

/// <summary>What a chip shows for one attachment (docs/design/27, GC message pipeline item 6). Pure data, built from the frozen snapshot.</summary>
/// <param name="Attachment">The attachment it describes.</param>
/// <param name="Glyph">A short glyph for the kind.</param>
/// <param name="Caption">The kind as a word, such as <c>Card</c>.</param>
/// <param name="Title">The main text: a card title, <c>owner/repo #7</c>, a doc title, a file type.</param>
/// <param name="Detail">Secondary text (a doc path, a file size), or null.</param>
public sealed record AttachmentChip(ChatAttachment Attachment, string Glyph, string Caption, string Title, string? Detail)
{
    /// <summary>The card's column for a <c>task</c> (<c>backlog</c>, <c>ready</c>, <c>in_progress</c>, <c>review</c>, <c>done</c>), or null.</summary>
    public string? State { get; init; }

    /// <summary>The https link a <c>pr</c> opens, or null.</summary>
    public Uri? Link { get; init; }

    /// <summary>True for a <c>blob</c> the client may show as a thumbnail (PNG, JPEG, GIF, WebP up to <see cref="ChatAttachmentDisplay.MaxThumbnailBytes"/>).</summary>
    public bool IsImage { get; init; }

    /// <summary>The Vault path a <c>vault_doc</c> previews, or null.</summary>
    public string? VaultPath { get; init; }

    /// <summary>The state as a label, such as <c>In progress</c>.</summary>
    public string? StateLabel => State switch
    {
        null or "" => null,
        "in_progress" => "In progress",
        _ => char.ToUpperInvariant(State[0]) + State[1..].Replace('_', ' '),
    };

    /// <summary>The board lane hue for the state, the same order the board uses (backlog 7, ready 4, in progress 3, review 2, done 1); -1 when unknown.</summary>
    public int StateHue => State switch
    {
        "backlog" => 7,
        "ready" => 4,
        "in_progress" => 3,
        "review" => 2,
        "done" => 1,
        _ => -1,
    };
}

/// <summary>Turns attachments into chips. No I/O.</summary>
public static class ChatAttachmentDisplay
{
    /// <summary>The largest image the strip fetches for a thumbnail.</summary>
    public const long MaxThumbnailBytes = 4L * 1024 * 1024;

    private static readonly string[] _imageTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];

    /// <summary>Describes one attachment from its kind, id and snapshot. An unknown kind gets a plain chip.</summary>
    public static AttachmentChip Describe(ChatAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        using JsonDocument? snapshot = TryParse(attachment.Snapshot);
        string? Field(string name) =>
            snapshot is not null && snapshot.RootElement.ValueKind == JsonValueKind.Object
            && snapshot.RootElement.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        long? Number(string name) =>
            snapshot is not null && snapshot.RootElement.ValueKind == JsonValueKind.Object
            && snapshot.RootElement.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;

        switch (attachment.Kind)
        {
            case "task":
                return new AttachmentChip(attachment, "▣", "Card", Field("title") ?? attachment.Label ?? ShortId(attachment.Id), null)
                {
                    State = Field("state")?.Trim().ToLowerInvariant(),
                };
            case "pr":
                {
                    Uri? link = Uri.TryCreate(attachment.Id, UriKind.Absolute, out Uri? u) && u.Scheme == Uri.UriSchemeHttps ? u : null;
                    return new AttachmentChip(attachment, "⇄", "PR", Field("title") ?? PrTitle(link) ?? attachment.Id, PrTitle(link) is null ? link?.Host : null) { Link = link };
                }
            case "vault_doc":
                {
                    string name = Field("title") ?? attachment.Label ?? FileName(attachment.Id);
                    return new AttachmentChip(attachment, "❏", "Doc", name, attachment.Id) { VaultPath = attachment.Id };
                }
            case "blob":
                {
                    string? media = Field("mediaType") ?? attachment.MediaType;
                    long? size = Number("size");
                    bool image = media is not null && _imageTypes.Contains(media, StringComparer.OrdinalIgnoreCase) && (size is null || size <= MaxThumbnailBytes);
                    string? fileName = Field("name") ?? attachment.Label;
                    string title = fileName ?? (image ? "Image" : TypeWord(media));
                    string? detail = size is { } bytes ? FormatSize(bytes) : null;
                    if (fileName is not null && media is not null) detail = detail is null ? TypeWord(media) : TypeWord(media) + " · " + detail;
                    return new AttachmentChip(attachment, image ? "▨" : "▤", image ? "Image" : "File", title, detail) { IsImage = image };
                }
            case "gc":
                return new AttachmentChip(attachment, "#", "Chat", Field("title") ?? ShortId(attachment.Id), null);
            case "decision":
                return new AttachmentChip(attachment, "⚖", "Decision", Field("title") ?? FileName(attachment.Id), attachment.Id);
            default:
                return new AttachmentChip(attachment, "•", attachment.Kind, attachment.Id, null);
        }
    }

    /// <summary><c>owner/repo #7</c> from a GitHub or GitLab style pull request URL, or null when the path has no number.</summary>
    public static string? PrTitle(Uri? link)
    {
        if (link is null) return null;
        string[] parts = link.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int at = Array.FindIndex(parts, p => p is "pull" or "pulls" or "merge_requests");
        if (at < 2 || at + 1 >= parts.Length || !int.TryParse(parts[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return null;
        // GitLab puts a "-" segment before merge_requests.
        int repo = parts[at - 1] == "-" ? at - 2 : at - 1;
        return repo < 1 ? null : $"{parts[repo - 1]}/{parts[repo]} #{number}";
    }

    /// <summary>A size such as <c>34 KB</c> or <c>1.2 MB</c>.</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.InvariantCulture) + " B",
        < 1024 * 1024 => (bytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / (1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    };

    private static string TypeWord(string? media) => media switch
    {
        null => "File",
        "application/pdf" => "PDF",
        "text/plain" => "Text",
        "application/octet-stream" => "File",
        _ when media.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => media[6..].ToUpperInvariant(),
        _ => media,
    };

    private static string FileName(string path)
    {
        string name = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? path;
        return name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
    }

    private static string ShortId(string id) => id.Length > 8 ? id[..8] : id;

    private static JsonDocument? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
