using System.Text;
using System.Text.Json;
using Bazaar.Server.CodingEdit;
using Bazaar.Server.CodingPermissions;

namespace Bazaar.Server.CodingRunner.Handlers;

/// <summary>
/// The <c>patch</c> tool: several file changes in one atomic call (doc 17, "Tool ergonomics for models"; Read in the worktree, like
/// <c>edit</c>). Argument: <c>patch_text</c> in the <c>*** Begin Patch</c> envelope. Every write goes through the guest channel. A refused
/// patch changes no file and exits 1.
/// </summary>
public sealed class PatchToolHandler(IGuestWorktreeSource guests) : ICodingToolHandler
{
    /// <summary>The tool name.</summary>
    public const string ToolName = "patch";

    private const int _maxPatchCharacters = 400_000;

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
        string patch;
        try
        {
            patch = new CodingToolArgs(toolCall.Args, "patch_text").RequiredString("patch_text", _maxPatchCharacters);
        }
        catch (CodingToolArgumentException ex)
        {
            return ex.ToOutput();
        }

        var target = await guests.ResolveAsync(toolCall.AgentId, toolCall.WorktreeKey ?? string.Empty, cancellationToken).ConfigureAwait(false);
        if (target?.Files is null)
        {
            return new CodingToolOutput(new ExecOutcome(1), Serialise(PatchRefusal(EditRejectReason.PathEscape, "the agent's worktree has no guest file channel, so the patch is refused")));
        }

        var files = new GuestChannelWorktreeFiles(new GuestChannelFileAdapter(target.Files, target.GuestRoot), target.GuestRoot);
        var result = await PatchTool.ApplyAsync(patch, files, cancellationToken).ConfigureAwait(false);
        return new CodingToolOutput(new ExecOutcome(result.Applied ? 0 : 1), Serialise(result));
    }

    private static PatchResult PatchRefusal(EditRejectReason reason, string detail) => new(false, [], reason, detail);

    private static string Serialise(PatchResult r)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteBoolean("applied", r.Applied);
            w.WriteString("reason", r.Reason?.ToString());
            w.WriteString("detail", r.Detail);
            w.WriteStartArray("files");
            foreach (var file in r.Files)
            {
                w.WriteStartObject();
                w.WriteString("path", file.Path);
                w.WriteString("action", file.Action);
                w.WriteNumber("changed_lines", file.ChangedLines);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
