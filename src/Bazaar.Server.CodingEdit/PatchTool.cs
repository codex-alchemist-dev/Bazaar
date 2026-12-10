namespace Bazaar.Server.CodingEdit;

/// <summary>What a patch did to one file.</summary>
/// <param name="Path">Worktree-relative path.</param>
/// <param name="Action">"add", "update" or "delete".</param>
/// <param name="ChangedLines">Lines added or removed; 0 for a delete.</param>
public sealed record PatchFileResult(string Path, string Action, int ChangedLines);

/// <summary>The outcome of one patch. All files change or none does.</summary>
public sealed record PatchResult(bool Applied, IReadOnlyList<PatchFileResult> Files, EditRejectReason? Reason, string? Detail)
{
    internal static PatchResult Refused(EditRejectReason reason, string detail) => new(false, [], reason, detail);
}

/// <summary>
/// Multi-file patch (doc 17, "Tool ergonomics for models"): the envelope OpenCode's and Codex's patch tools use.
/// <code>
/// *** Begin Patch
/// *** Add File: path          (every following line starts with '+')
/// *** Update File: path       (hunks separated by '@@'; lines start with ' ', '-' or '+')
/// *** Delete File: path
/// *** End Patch
/// </code>
/// Each hunk is matched by its context and removed lines with the same tolerant matcher as search/replace (whole lines, unique
/// match, re-indented). Every operation is validated against in-memory contents first and nothing is written until all pass; a write
/// failure restores the files already written.
/// </summary>
public static class PatchTool
{
    private const string _begin = "*** Begin Patch";
    private const string _end = "*** End Patch";
    private const string _add = "*** Add File:";
    private const string _update = "*** Update File:";
    private const string _delete = "*** Delete File:";

    private sealed record Hunk(List<string> Search, List<string> Replace);

    private sealed record Op(string Kind, string Path, List<string> AddLines, List<Hunk> Hunks);

    /// <summary>Applies the patch. A refusal names the file and hunk to fix and writes nothing.</summary>
    public static async Task<PatchResult> ApplyAsync(string patchText, IWorktreeFiles files, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (string.IsNullOrWhiteSpace(patchText))
        {
            return PatchResult.Refused(EditRejectReason.Malformed, "the patch is empty");
        }

        var parsed = Parse(patchText, out var ops, out var parseError);
        if (!parsed)
        {
            return PatchResult.Refused(EditRejectReason.Malformed, parseError!);
        }

        // Stage: path -> original file (null when new) and new text (null when deleted).
        var staged = new Dictionary<string, (WorktreeFile? Before, string? After)>(StringComparer.Ordinal);
        var order = new List<string>();
        var summary = new Dictionary<string, PatchFileResult>(StringComparer.Ordinal);

        foreach (var op in ops)
        {
            var jail = await PathJail.AuthorizeAsync(files, op.Path, ct);
            if (!jail.Allowed)
            {
                return PatchResult.Refused(jail.Reason!.Value, $"{op.Path}: {jail.Detail}");
            }

            var path = jail.Path;
            var known = staged.TryGetValue(path, out var current);
            WorktreeFile? original = known ? current.Before : await files.ReadAsync(path, ct);
            string? text;
            if (known)
            {
                text = current.After;
            }
            else if (original is null)
            {
                text = null;
            }
            else if (LineText.TryDecode(original.Content, out var decoded))
            {
                text = decoded;
            }
            else
            {
                return PatchResult.Refused(EditRejectReason.NotText, $"{path}: the file is not valid UTF-8");
            }

            string? after;
            var changed = 0;
            switch (op.Kind)
            {
                case "add":
                    if (text is not null)
                    {
                        return PatchResult.Refused(EditRejectReason.Malformed, $"{path}: Add File, but the file already exists; use Update File");
                    }

                    after = string.Join('\n', op.AddLines) + (op.AddLines.Count > 0 ? "\n" : string.Empty);
                    changed = op.AddLines.Count;
                    break;
                case "delete":
                    if (text is null)
                    {
                        return PatchResult.Refused(EditRejectReason.NotFound, $"{path}: Delete File, but the file does not exist");
                    }

                    after = null;
                    break;
                default:
                    if (text is null)
                    {
                        return PatchResult.Refused(EditRejectReason.NotFound, $"{path}: Update File, but the file does not exist; use Add File");
                    }

                    var working = text;
                    for (var i = 0; i < op.Hunks.Count; i++)
                    {
                        var hunk = op.Hunks[i];
                        if (hunk.Search.Count == 0)
                        {
                            // A hunk with no context or removed line only adds: append at the end of the file.
                            var body = working.EndsWith('\n') || working.Length == 0 ? working : working + "\n";
                            working = body + string.Join('\n', hunk.Replace) + "\n";
                            continue;
                        }

                        var outcome = TextReplacer.Replace(working, string.Join('\n', hunk.Search), string.Join('\n', hunk.Replace), false, wholeLines: true);
                        if (outcome.NewText is null)
                        {
                            return PatchResult.Refused(outcome.Reason!.Value, $"{path}, hunk {i + 1}: {outcome.Detail}");
                        }

                        working = outcome.NewText;
                    }

                    after = working;
                    changed = LineText.ChangedLines(text, working);
                    break;
            }

            if (!known)
            {
                order.Add(path);
            }

            staged[path] = (original, after);
            summary[path] = new PatchFileResult(path, op.Kind, changed);
        }

        // Commit. A failure restores what was already written, so the patch is all or nothing.
        var done = new List<string>();
        foreach (var path in order)
        {
            var (before, after) = staged[path];
            try
            {
                if (after is null)
                {
                    await files.DeleteAsync(path, ct);
                }
                else
                {
                    var result = await CommittedWrite.CommitAsync(files, path, before, after, ct);
                    if (!result.Applied)
                    {
                        await RollbackAsync(files, done, staged, ct);
                        return PatchResult.Refused(result.Reason ?? EditRejectReason.WriteFailed, $"{path}: {result.Detail}; no file was changed");
                    }
                }

                done.Add(path);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await RollbackAsync(files, done, staged, ct);
                return PatchResult.Refused(EditRejectReason.WriteFailed, $"{path}: the write failed; no file was changed");
            }
        }

        return new PatchResult(true, order.Select(p => summary[p]).ToList(), null, null);
    }

    private static async Task RollbackAsync(IWorktreeFiles files, List<string> done, Dictionary<string, (WorktreeFile? Before, string? After)> staged, CancellationToken ct)
    {
        foreach (var path in done)
        {
            var before = staged[path].Before;
            if (before is null)
            {
                await files.DeleteAsync(path, ct);
            }
            else
            {
                await files.WriteAsync(path, before.Content, before.Sha256, ct);
            }
        }
    }

    private static bool Parse(string patchText, out List<Op> ops, out string? error)
    {
        ops = [];
        error = null;
        var lines = patchText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (lines.Count == 0 || lines[0].Trim() != _begin)
        {
            // A model that double-escapes its JSON sends the two characters backslash and n where a line break belongs; name that, not just the missing first line.
            error = lines.Count == 1 && lines[0].Contains("\\n", StringComparison.Ordinal)
                ? $"the patch must start with '{_begin}' on its own line; patch_text holds literal backslash-n characters, send real line breaks instead"
                : $"the patch must start with '{_begin}'";
            return false;
        }

        var end = lines[^1].Trim() == _end ? lines.Count - 1 : lines.Count;
        var i = 1;
        while (i < end)
        {
            var line = lines[i];
            string kind;
            string path;
            if (line.StartsWith(_add, StringComparison.Ordinal))
            {
                kind = "add";
                path = line[_add.Length..].Trim();
            }
            else if (line.StartsWith(_update, StringComparison.Ordinal))
            {
                kind = "update";
                path = line[_update.Length..].Trim();
            }
            else if (line.StartsWith(_delete, StringComparison.Ordinal))
            {
                kind = "delete";
                path = line[_delete.Length..].Trim();
            }
            else
            {
                error = $"line {i + 1}: expected '*** Add File:', '*** Update File:' or '*** Delete File:'";
                return false;
            }

            if (path.Length == 0)
            {
                error = $"line {i + 1}: the file path is empty";
                return false;
            }

            i++;
            var op = new Op(kind, path, [], []);
            Hunk? hunk = null;
            while (i < end && !lines[i].StartsWith("*** ", StringComparison.Ordinal))
            {
                var body = lines[i];
                if (kind == "delete")
                {
                    error = $"line {i + 1}: a Delete File has no body";
                    return false;
                }

                if (kind == "add")
                {
                    if (!body.StartsWith('+'))
                    {
                        error = $"line {i + 1}: every line of an Add File must start with '+'";
                        return false;
                    }

                    op.AddLines.Add(body[1..]);
                }
                else if (body.StartsWith("@@", StringComparison.Ordinal))
                {
                    hunk = new Hunk([], []);
                    op.Hunks.Add(hunk);
                }
                else
                {
                    if (hunk is null)
                    {
                        hunk = new Hunk([], []);
                        op.Hunks.Add(hunk);
                    }

                    switch (body.Length == 0 ? ' ' : body[0])
                    {
                        case ' ':
                            var ctx = body.Length == 0 ? string.Empty : body[1..];
                            hunk.Search.Add(ctx);
                            hunk.Replace.Add(ctx);
                            break;
                        case '-':
                            hunk.Search.Add(body[1..]);
                            break;
                        case '+':
                            hunk.Replace.Add(body[1..]);
                            break;
                        default:
                            error = $"line {i + 1}: a hunk line must start with ' ', '-' or '+'";
                            return false;
                    }
                }

                i++;
            }

            if (kind == "update" && op.Hunks.Count == 0)
            {
                error = $"{path}: an Update File needs at least one hunk";
                return false;
            }

            ops.Add(op);
        }

        if (ops.Count == 0)
        {
            error = "the patch changes no file";
            return false;
        }

        return true;
    }
}
