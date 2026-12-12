namespace Bazaar.Client.Chat.Attachments;

/// <summary>A card the person can attach: its id, title and column.</summary>
public sealed record CardChoice(Guid Id, string Title, string State);

/// <summary>Where the card picker gets the cards of the chat's project (docs/design/27, item 7).</summary>
public interface IChatCardSource
{
    /// <summary>The project's cards in the board's order.</summary>
    Task<IReadOnlyList<CardChoice>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>Uploads and reads blobs over the authenticated HTTP surface (doc 02, <c>POST /blobs</c>, <c>GET /blobs/{hash}</c>).</summary>
public interface IChatBlobTransfer
{
    /// <summary>Uploads <paramref name="content"/> and returns the stored hash. Reports bytes sent.</summary>
    /// <exception cref="ChatAttachmentException">The server refused the upload or could not be reached.</exception>
    Task<string> UploadAsync(ReadOnlyMemory<byte> content, IProgress<long>? progress, CancellationToken cancellationToken);

    /// <summary>The blob's bytes, or null when it is larger than <paramref name="maxBytes"/>, missing or not readable by this person.</summary>
    Task<byte[]?> DownloadAsync(string hash, long maxBytes, CancellationToken cancellationToken);
}

/// <summary>A short preview of a Vault document, read under the viewer's own rights (docs/design/27, item 6).</summary>
public interface IVaultDocPreviewSource
{
    /// <summary>The preview text of the document at <paramref name="path"/>, or null when there is none the viewer may read.</summary>
    Task<string?> PreviewAsync(string path, string? title, CancellationToken cancellationToken);
}

/// <summary>An attachment step that failed; the message is safe to show.</summary>
public sealed class ChatAttachmentException(string message) : Exception(message);

/// <summary>
/// What the attachments module needs from the head. Every part is optional: without a card source there is no "Card" choice, without a blob
/// transfer no "File" choice and no thumbnails, without a preview source a doc chip does not expand.
/// </summary>
/// <param name="Cards">The chat's project cards.</param>
/// <param name="Blobs">Blob upload and download.</param>
/// <param name="VaultPreviews">Vault document previews.</param>
/// <param name="MaxUploadBytes">The largest file the picker uploads (<c>gc.blob_max_bytes</c> default, 25 MiB).</param>
public sealed record ChatAttachmentServices(
    IChatCardSource? Cards,
    IChatBlobTransfer? Blobs,
    IVaultDocPreviewSource? VaultPreviews,
    long MaxUploadBytes = ChatAttachmentServices.DefaultMaxUploadBytes)
{
    /// <summary>The default of <c>gc.blob_max_bytes</c> (doc 01): 25 MiB.</summary>
    public const long DefaultMaxUploadBytes = 26_214_400;
}

/// <summary>Filters the card list as the person types.</summary>
public static class CardChoices
{
    /// <summary>The cards whose title contains every word of <paramref name="filter"/>, ignoring case; all cards when it is blank. Done cards last.</summary>
    public static IReadOnlyList<CardChoice> Filter(IReadOnlyList<CardChoice> cards, string? filter)
    {
        ArgumentNullException.ThrowIfNull(cards);
        string[] words = (filter ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [.. cards
            .Where(c => words.All(w => c.Title.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(c => c.State == "done" ? 1 : 0)];
    }
}
