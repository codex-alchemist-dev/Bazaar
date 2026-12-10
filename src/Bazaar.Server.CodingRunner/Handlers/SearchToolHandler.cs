using Bazaar.Server.CodingPermissions;
using Bazaar.Server.RepoMap;

namespace Bazaar.Server.CodingRunner.Handlers;

/// <summary>
/// The <c>search</c> tool: a ripgrep search of the worktree (doc 17: Read). Arguments: <c>pattern</c> (required, 1 to 256
/// characters), <c>glob</c>, <c>max_results</c> (1 to 1000, default 100), <c>case_insensitive</c>. Matched text is repository
/// content and is returned as data only.
/// </summary>
public sealed class SearchToolHandler : ICodingToolHandler
{
    private readonly ISearchTool? _search;
    private readonly IRepoWorkspaceSource? _source;
    private readonly IRepoToolFactory? _factory;

    /// <summary>Creates the handler over one fixed search tool (a host with a single worktree).</summary>
    public SearchToolHandler(ISearchTool search) => _search = search ?? throw new ArgumentNullException(nameof(search));

    /// <summary>Creates the handler so each call searches the worktree of the calling agent (doc 17, worktree-keyed repo workspace).</summary>
    public SearchToolHandler(IRepoWorkspaceSource source, IRepoToolFactory factory)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    /// <summary>The tool name.</summary>
    public const string ToolName = "search";

    private const int _maxPattern = 256;
    private const int _maxGlob = 200;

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

        SearchRequest request;
        try
        {
            var args = new CodingToolArgs(toolCall.Args, "pattern", "glob", "max_results", "case_insensitive", "output_mode", "context", "offset", "literal");
            request = new SearchRequest(
                args.RequiredString("pattern", _maxPattern),
                args.OptionalString("glob", _maxGlob),
                args.OptionalInt("max_results", 1, 1000, 100),
                args.OptionalBool("case_insensitive", false),
                ParseMode(args.OptionalString("output_mode", 16) ?? "matches"),
                args.OptionalInt("context", 0, 5, 0),
                args.OptionalInt("offset", 0, 1_000_000, 0),
                args.OptionalBool("literal", false));
        }
        catch (CodingToolArgumentException ex)
        {
            return ex.ToOutput();
        }

        var search = _search;
        if (search is null)
        {
            var workspace = string.IsNullOrWhiteSpace(toolCall.WorktreeKey)
                ? null
                : await _source!.ForWorktreeAsync(toolCall.AgentId, toolCall.WorktreeKey, cancellationToken).ConfigureAwait(false);
            if (workspace is null)
            {
                return CodingToolResults.Failure("worktree_files_unavailable", "This session has no worktree to search.");
            }

            search = _factory!.CreateSearch(workspace);
        }

        SearchResult result;
        try
        {
            result = await search.SearchAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            // The search tool's own messages are fixed text; a derived exception (such as a range error) can echo the input, so only
            // a SearchRequestException message is passed on, to tell the model what to fix.
            var detail = ex is SearchRequestException ? ex.Message : "The search request is not valid.";
            return CodingToolResults.Failure(CodingToolResults.MalformedCode, detail, CodingToolResults.MalformedExitCode);
        }
        catch (RepoToolException)
        {
            // A partial search is never reported as complete.
            return CodingToolResults.Failure("search_failed", "The search did not finish, so no result is returned.");
        }

        return new CodingToolOutput(new ExecOutcome(0), CodingToolResults.Json(w =>
        {
            w.WriteBoolean("truncated", result.Truncated);
            if (request.Mode != SearchOutputMode.Matches)
            {
                w.WriteStartArray("files");
                foreach (var file in result.Files)
                {
                    w.WriteStartObject();
                    w.WriteString("path", file.Path);
                    w.WriteNumber("count", file.Count);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                return;
            }

            w.WriteStartArray("matches");
            foreach (var match in result.Matches)
            {
                w.WriteStartObject();
                w.WriteString("path", match.Path);
                w.WriteNumber("line", match.Line);
                w.WriteString("text", match.Text);
                if (match.IsContext)
                {
                    w.WriteBoolean("context", true);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
        }));
    }

    private static SearchOutputMode ParseMode(string mode) => mode switch
    {
        "matches" => SearchOutputMode.Matches,
        "files" => SearchOutputMode.Files,
        "count" => SearchOutputMode.Count,
        _ => throw new CodingToolArgumentException("output_mode", "must be 'matches', 'files' or 'count'"),
    };
}
