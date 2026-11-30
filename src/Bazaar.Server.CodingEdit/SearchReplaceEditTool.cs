

namespace Bazaar.Server.CodingEdit;

/// <summary>
/// Search/replace edit (doc 17): replaces the one occurrence of a search string. Zero occurrences and more than one are refused,
/// and a refusal tells the model what to fix (the line numbers of every match, or the closest line). A model's usual slips are
/// forgiven when the result is still unambiguous: line endings (a CRLF file edited with an LF search), trailing whitespace, and
/// indentation (the replacement is re-indented to the file). <c>ReplaceAll</c> replaces every exact occurrence for a rename.
/// </summary>
/// <remarks>
/// The matcher is a ladder: exact first, then line-ending-normalised, then line-trimmed. A fallback applies only when it finds
/// exactly one match, so an ambiguous search is never resolved by position. A repeated edit is refused as
/// <see cref="EditRejectReason.NoMatch"/> once the search text is gone, so it never applies twice.
/// </remarks>
public sealed class SearchReplaceEditTool : IEditTool
{

    /// <inheritdoc />
    public EditFormat Format => EditFormat.SearchReplace;

    /// <inheritdoc />
    public async Task<EditResult> ApplyAsync(EditRequest request, IWorktreeFiles files, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request is not SearchReplaceEditRequest edit)
        {
            return EditResult.Refused(EditRejectReason.Malformed, request.Path, "the edit does not match the agent's edit format");
        }

        var jail = await PathJail.AuthorizeAsync(files, edit.Path, ct);
        if (!jail.Allowed)
        {
            return EditResult.Refused(jail.Reason!.Value, edit.Path, jail.Detail);
        }

        if (string.IsNullOrEmpty(edit.Search) || edit.Replace is null || !LineText.TryEncode(edit.Replace, out _))
        {
            return EditResult.Refused(EditRejectReason.Malformed, jail.Path, "the search text is empty or the replacement is missing");
        }

        if (string.Equals(edit.Search, edit.Replace, StringComparison.Ordinal))
        {
            return EditResult.Refused(EditRejectReason.Malformed, jail.Path, "the search and replacement text are identical, so nothing would change");
        }

        var before = await files.ReadAsync(jail.Path, ct);
        if (before is null)
        {
            return EditResult.Refused(EditRejectReason.NotFound, jail.Path, "the file does not exist");
        }

        if (!LineText.TryDecode(before.Content, out var text))
        {
            return EditResult.Refused(EditRejectReason.NotText, jail.Path, "the file is not valid UTF-8");
        }

        var outcome = TextReplacer.Replace(text, edit.Search, edit.Replace, edit.ReplaceAll);
        return outcome.NewText is null
            ? EditResult.Refused(outcome.Reason!.Value, jail.Path, outcome.Detail)
            : await CommittedWrite.CommitAsync(files, jail.Path, before, outcome.NewText, ct);
    }
}
