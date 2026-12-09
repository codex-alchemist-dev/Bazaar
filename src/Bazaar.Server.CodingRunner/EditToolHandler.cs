using System.Text;
using System.Text.Json;
using Bazaar.Server.CodingEdit;
using Bazaar.Server.CodingPermissions;

namespace Bazaar.Server.CodingRunner;

/// <summary>
/// The <c>edit</c> tool over <see cref="EditToolRouter"/> (doc 17: edit is Read in the worktree). The agent's edit format
/// comes from the <c>formatFor</c> function (its whitelist), never from the model's arguments. A refused edit exits 1.
/// </summary>
public sealed class EditToolHandler : ICodingToolHandler
{
    /// <summary>The tool name.</summary>
    public const string ToolName = "edit";

    private readonly EditToolRouter _router;
    private readonly Func<string, EditFormat> _formatFor;
    private readonly IGuestWorktreeSource _guests;
    private readonly ReadLedger? _ledger;
    private readonly bool _requireRead;

    /// <summary>
    /// Creates the handler. <paramref name="formatFor"/> maps an agent id to its edit format. <paramref name="guests"/> gives the
    /// worktree's guest wire, and every write goes through it (doc 17: edits go through the guest channel, doc 16).
    /// </summary>
    public EditToolHandler(EditToolRouter router, Func<string, EditFormat> formatFor, IGuestWorktreeSource guests, ReadLedger? ledger = null, bool requireReadBeforeOverwrite = true)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(formatFor);
        ArgumentNullException.ThrowIfNull(guests);
        _router = router;
        _formatFor = formatFor;
        _guests = guests;
        _ledger = ledger;
        _requireRead = requireReadBeforeOverwrite;
    }

    /// <inheritdoc />
    public string Name => ToolName;

    /// <inheritdoc />
    public ToolCapabilityClass CapabilityClass => ToolCapabilityClass.Read;

    /// <inheritdoc />
    public bool WritesWorktree => true;

    /// <inheritdoc />
    public async Task<CodingToolOutput> ExecuteAsync(CodingToolCall toolCall, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(toolCall);
        var format = _formatFor(toolCall.AgentId);
        var path = Str(toolCall.Args, "path") ?? string.Empty;
        EditRequest? request = format switch
        {
            EditFormat.WholeFile when Str(toolCall.Args, "content") is { } content => new WholeFileEditRequest(path, content),
            EditFormat.LineAnchored when Int(toolCall.Args, "start_line") is { } s
                && Int(toolCall.Args, "end_line") is { } e
                && Str(toolCall.Args, "replacement") is { } r
                && (Str(toolCall.Args, "expected_lines_sha256") is not null || Str(toolCall.Args, "expected_text") is not null)
                => new LineAnchoredEditRequest(path, s, e, Str(toolCall.Args, "expected_lines_sha256") ?? string.Empty, r) { ExpectedText = Str(toolCall.Args, "expected_text") },
            EditFormat.SearchReplace when Str(toolCall.Args, "search") is { } search
                && Str(toolCall.Args, "replace") is { } replace => new SearchReplaceEditRequest(path, search, replace, Bool(toolCall.Args, "replace_all")),
            _ => null,
        };

        if (request is null)
        {
            return new CodingToolOutput(new ExecOutcome(1), Serialise(EditResult.Refused(EditRejectReason.Malformed, path, "a required argument is missing or has the wrong type for this agent's edit format")));
        }

        // The worktree's store is the guest wire, chosen per call. No target, or a target with no file wire, fails closed.
        var target = await _guests.ResolveAsync(toolCall.AgentId, toolCall.WorktreeKey ?? string.Empty, cancellationToken).ConfigureAwait(false);
        if (target?.Files is null)
        {
            return new CodingToolOutput(new ExecOutcome(1), Serialise(EditResult.Refused(EditRejectReason.PathEscape, path, "the agent's worktree has no guest file channel, so the edit is refused")));
        }

        var files = new GuestChannelWorktreeFiles(new GuestChannelFileAdapter(target.Files, target.GuestRoot), target.GuestRoot);
        var worktreeKey = toolCall.WorktreeKey ?? string.Empty;
        if (_requireRead && format == EditFormat.WholeFile)
        {
            // Prior-read rule (doc 17): overwriting an existing file needs a read of its current bytes. A new file needs none.
            // No ledger bound means no read can ever be proven, so the rule then refuses every overwrite (fail closed).
            var jail = await PathJail.AuthorizeAsync(files, path, cancellationToken).ConfigureAwait(false);
            if (jail.Allowed)
            {
                var existing = await files.ReadAsync(jail.Path, cancellationToken).ConfigureAwait(false);
                if (existing is not null && _ledger?.HasSeen(toolCall.AgentId, worktreeKey, jail.Path, existing.Sha256) != true)
                {
                    return new CodingToolOutput(new ExecOutcome(1), Serialise(EditResult.Refused(EditRejectReason.NotRead, jail.Path, "read this file first: an existing file is overwritten only after you have read its current content")));
                }
            }
        }

        var result = await _router.ApplyAsync(format, request, files, cancellationToken).ConfigureAwait(false);
        if (result.Applied && result.AfterSha256 is not null)
        {
            // The agent wrote these bytes, so it knows them; a later overwrite needs no extra read.
            _ledger?.Record(toolCall.AgentId, worktreeKey, result.Path, result.AfterSha256);
        }

        return new CodingToolOutput(new ExecOutcome(result.Applied ? 0 : 1), Serialise(result));
    }

    private static string? Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int? Int(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static string Serialise(EditResult r)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteBoolean("applied", r.Applied);
            w.WriteString("reason", r.Reason?.ToString());
            w.WriteString("path", r.Path);
            w.WriteString("before_sha256", r.BeforeSha256);
            w.WriteString("after_sha256", r.AfterSha256);
            w.WriteNumber("changed_lines", r.ChangedLines);
            w.WriteString("detail", r.Detail);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
