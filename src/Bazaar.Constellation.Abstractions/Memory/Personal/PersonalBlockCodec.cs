using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Bazaar.Server.Constellation.Memory.Personal;

/// <summary>
/// Reads and writes the encrypted personal block of a memory note and the write-time tag that produces it
/// (docs/design/08-memory-system.md section 9, "Mechanics of the encrypted block"). Pure text work: no key material here.
/// </summary>
public static partial class PersonalBlockCodec
{
    /// <summary>What a read shows in place of a block.</summary>
    public const string Placeholder = "[encrypted personal data]";

    /// <summary>What a read shows in place of a block whose subject key was destroyed.</summary>
    public const string ErasedPlaceholder = "[erased personal data]";

    private const string _fence = "```bazaar-personal";

    [GeneratedRegex("<personal subject=\"(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\">(?<text>.*?)</personal>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    [GeneratedRegex("```bazaar-personal\\r?\\nv: 1\\r?\\nsubject: (?<subject>[0-9a-f-]{36})\\r?\\nkey: (?<key>[0-9a-f-]{36})\\r?\\nnonce: (?<nonce>[A-Za-z0-9_-]+)\\r?\\nct: (?<ct>[A-Za-z0-9_-]+)\\r?\\n```", RegexOptions.CultureInvariant)]
    private static partial Regex BlockPattern();

    /// <summary>Renders the stored block text.</summary>
    public static string Render(PersonalBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return string.Create(CultureInfo.InvariantCulture, $"{_fence}\nv: 1\nsubject: {block.Subject:D}\nkey: {block.KeyId:D}\nnonce: {Base64Url.EncodeToString(block.Nonce)}\nct: {Base64Url.EncodeToString(block.Ciphertext)}\n```");
    }

    /// <summary>True when the body holds at least one tag awaiting sealing.</summary>
    public static bool HasTags(string body) => body.Contains("<personal", StringComparison.Ordinal) || body.Contains("</personal>", StringComparison.Ordinal);

    /// <summary>
    /// Replaces every <c>&lt;personal subject="GUID"&gt;text&lt;/personal&gt;</c> tag with its sealed block. Returns the new body and the
    /// distinct subject ids. Throws <see cref="PersonalTagException"/> on a malformed, nested or unclosed tag.
    /// </summary>
    public static async Task<(string Body, IReadOnlyList<Guid> Subjects)> SealTagsAsync(
        string body,
        string noteId,
        IMemoryPersonalCipher cipher,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(cipher);

        var subjects = new List<Guid>();
        var result = new StringBuilder(body.Length);
        var last = 0;
        foreach (var match in TagPattern().Matches(body).Cast<Match>())
        {
            var text = match.Groups["text"].Value;
            if (HasTags(text))
                throw new PersonalTagException("Personal tags cannot be nested.");
            if (!Guid.TryParseExact(match.Groups["id"].Value, "D", out var subject) || subject == Guid.Empty)
                throw new PersonalTagException("A personal tag needs a person id as its subject.");
            if (text.Length == 0)
                throw new PersonalTagException("A personal tag cannot be empty.");

            result.Append(body, last, match.Index - last);
            var block = await cipher.SealAsync(subject, text, noteId, cancellationToken).ConfigureAwait(false);
            result.Append(Render(block));
            last = match.Index + match.Length;
            if (!subjects.Contains(subject))
                subjects.Add(subject);
        }

        result.Append(body, last, body.Length - last);
        var sealedBody = result.ToString();

        // Anything left over is a tag the pattern did not accept: refuse rather than store it in the clear.
        if (HasTags(TagPattern().Replace(body, string.Empty)))
            throw new PersonalTagException("A personal tag is malformed or not closed.");
        return (sealedBody, subjects);
    }

    /// <summary>Replaces every block with <see cref="Placeholder"/>. This is what reads and retrieval return.</summary>
    public static string Redact(string body) => BlockPattern().Replace(body, Placeholder);

    /// <summary>
    /// Replaces every block with its plaintext, or <see cref="ErasedPlaceholder"/> when the subject's key was destroyed. For the
    /// audited owner and DSAR path; not wired to any agent tool.
    /// </summary>
    public static async Task<string> RevealAsync(string body, string noteId, IMemoryPersonalCipher cipher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        var result = new StringBuilder(body.Length);
        var last = 0;
        foreach (var match in BlockPattern().Matches(body).Cast<Match>())
        {
            result.Append(body, last, match.Index - last);
            var block = Parse(match);
            var plain = block is null ? null : await cipher.OpenAsync(block, noteId, cancellationToken).ConfigureAwait(false);
            result.Append(plain ?? ErasedPlaceholder);
            last = match.Index + match.Length;
        }

        result.Append(body, last, body.Length - last);
        return result.ToString();
    }

    /// <summary>The blocks in a body, in order.</summary>
    public static IReadOnlyList<PersonalBlock> Find(string body) =>
        [.. BlockPattern().Matches(body).Cast<Match>().Select(Parse).OfType<PersonalBlock>()];

    private static PersonalBlock? Parse(Match match)
    {
        if (!Guid.TryParseExact(match.Groups["subject"].Value, "D", out var subject)
            || !Guid.TryParseExact(match.Groups["key"].Value, "D", out var key)
            || !Base64Url.IsValid(match.Groups["nonce"].Value)
            || !Base64Url.IsValid(match.Groups["ct"].Value))
        {
            return null;
        }

        return new PersonalBlock(subject, key, Base64Url.DecodeFromChars(match.Groups["nonce"].Value), Base64Url.DecodeFromChars(match.Groups["ct"].Value));
    }
}
