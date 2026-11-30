using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.CodingEdit;
using Bazaar.Server.CodingPermissions;

namespace Bazaar.Server.CodingRunner.Handlers;

/// <summary>
/// The <c>glob</c> tool: files whose worktree path matches a glob (doc 17, "Tool ergonomics for models"; Read). Arguments: <c>pattern</c>
/// (required; <c>*</c>, <c>**</c>, <c>?</c> and <c>{a,b}</c>; a pattern with no <c>/</c> matches the file name at any depth), <c>path</c>
/// (directory to search, default the root) and <c>limit</c> (1 to 1000, default 100). Paths under <c>.git</c> are never returned, and a
/// path that resolves outside the worktree is omitted. Names are repository content and are returned as data only.
/// </summary>
public sealed class GlobToolHandler(IWorktreeFilesSource source, ICodingToolHostContext host) : ICodingToolHandler
{
    /// <summary>The tool name.</summary>
    public const string ToolName = "glob";

    private const int _maxPattern = 200;
    private const int _maxLimit = 1000;
    private const int _defaultLimit = 100;

    /// <inheritdoc />
    public string Name => ToolName;

    /// <inheritdoc />
    public ToolCapabilityClass CapabilityClass => ToolCapabilityClass.Read;

    /// <inheritdoc />
    public bool WritesWorktree => false;

    /// <inheritdoc />
    public async Task<CodingToolOutput> ExecuteAsync(CodingToolCall toolCall, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(toolCall);

        string pattern;
        string? path;
        int limit;
        try
        {
            var args = new CodingToolArgs(toolCall.Args, "pattern", "path", "limit");
            pattern = args.RequiredString("pattern", _maxPattern);
            path = args.OptionalString("path", 1024, allowEmpty: true);
            limit = args.OptionalInt("limit", 1, _maxLimit, _defaultLimit);
        }
        catch (CodingToolArgumentException ex)
        {
            return ex.ToOutput();
        }

        Regex matcher;
        try
        {
            matcher = ToRegex(pattern);
        }
        catch (ArgumentException)
        {
            return CodingToolResults.Failure(CodingToolResults.MalformedCode, "Argument 'pattern' is not a valid glob.", CodingToolResults.MalformedExitCode);
        }

        var worktree = GitToolSupport.Resolve(toolCall, host, out var error);
        if (worktree is null)
        {
            return error!;
        }

        var files = source.FilesFor(worktree);
        if (files is null)
        {
            return CodingToolResults.Failure("worktree_files_unavailable", "No file store is available for this worktree.");
        }

        var directory = "";
        if (!string.IsNullOrEmpty(path) && path != ".")
        {
            var jail = await PathJail.AuthorizeAsync(files, path, cancellationToken).ConfigureAwait(false);
            if (!jail.Allowed)
            {
                return ReadToolHandler.Refused(jail);
            }

            directory = jail.Path;
        }

        IReadOnlyList<string> listed;
        try
        {
            listed = await files.ListAsync(directory, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return CodingToolResults.Failure("list_failed", "The directory could not be listed, so no result is returned.");
        }

        var prefix = directory.Length == 0 ? "" : directory + "/";
        var found = new List<string>();
        var truncated = false;
        foreach (var file in listed.OrderBy(f => f, StringComparer.Ordinal))
        {
            if (!file.StartsWith(prefix, StringComparison.Ordinal) || file.Length == prefix.Length)
            {
                continue;
            }

            var relative = file[prefix.Length..];
            if (relative.Split('/').Contains(".git") || !matcher.IsMatch(relative))
            {
                continue;
            }

            if (await files.ResolveRealPathAsync(file, cancellationToken).ConfigureAwait(false) is null)
            {
                continue;
            }

            if (found.Count == limit)
            {
                truncated = true;
                break;
            }

            found.Add(file);
        }

        return new CodingToolOutput(new ExecOutcome(0), CodingToolResults.Json(w =>
        {
            w.WriteStartArray("files");
            foreach (var file in found)
            {
                w.WriteStringValue(file);
            }

            w.WriteEndArray();
            w.WriteBoolean("truncated", truncated);
            w.WriteBoolean("content_is_untrusted", true);
        }));
    }

    /// <summary>Turns a glob into an anchored regular expression over a worktree-relative path. Throws <see cref="ArgumentException"/> for an unbalanced brace.</summary>
    internal static Regex ToRegex(string glob)
    {
        var pattern = glob.Replace('\\', '/');
        if (!pattern.Contains('/', StringComparison.Ordinal))
        {
            pattern = "**/" + pattern;
        }

        var sb = new StringBuilder("^");
        var braces = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            switch (c)
            {
                case '*' when i + 1 < pattern.Length && pattern[i + 1] == '*':
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                    {
                        i++;
                        sb.Append("(?:.*/)?");
                    }
                    else
                    {
                        sb.Append(".*");
                    }

                    break;
                case '*':
                    sb.Append("[^/]*");
                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                case '{':
                    braces++;
                    sb.Append("(?:");
                    break;
                case '}' when braces > 0:
                    braces--;
                    sb.Append(')');
                    break;
                case ',' when braces > 0:
                    sb.Append('|');
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        if (braces != 0)
        {
            throw new ArgumentException("Unbalanced brace in glob.");
        }

        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }
}
