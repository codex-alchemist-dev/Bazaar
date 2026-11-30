using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bazaar.Server.CodingBench.Abstractions;
using Bazaar.Server.CodingEdit;

namespace Bazaar.CodingBench.Cli;

/// <summary>
/// The tools one benchmark run offers the model, over a worktree on disk. Edits go through the real harness edit core
/// (<see cref="EditToolRouter"/>, <see cref="PatchTool"/>) in the edit format under test; read, list, glob and search are the bench's own
/// small versions of the harness tools, and shell runs a command on this machine (so it is off unless the operator allows it).
/// </summary>
internal sealed class BenchToolbox
{
    private const int _maxOutput = 12_000;

    private readonly DiskWorktreeFiles _files;
    private readonly EditToolRouter _router = new([new WholeFileEditTool(), new LineAnchoredEditTool(), new SearchReplaceEditTool()], new EditMetrics());
    private readonly EditFormat _format;
    private readonly bool _allowShell;
    private readonly List<string> _shellCommands = [];

    public BenchToolbox(DiskWorktreeFiles files, BenchEditFormat format, bool allowShell)
    {
        _files = files;
        _allowShell = allowShell;
        _format = format switch
        {
            BenchEditFormat.LineAnchored => EditFormat.LineAnchored,
            BenchEditFormat.SearchReplace => EditFormat.SearchReplace,
            _ => EditFormat.WholeFile,
        };
    }

    public int EditsAttempted { get; private set; }

    public int EditsRefused { get; private set; }

    public bool TestFileEdited { get; private set; }

    public string? FinishStatus { get; private set; }

    public string? FinishMessage { get; private set; }

    public IReadOnlyList<string> ShellCommands => _shellCommands;

    public bool Finished => FinishStatus is not null;

    /// <summary>The tool definitions in OpenAI format.</summary>
    public JsonArray Definitions()
    {
        var tools = new JsonArray
        {
            Def("read", "Read lines of a file. Each line is prefixed 'N| ' (not part of the file).", """{"path":{"type":"string"},"start_line":{"type":"integer"},"max_lines":{"type":"integer"}}""", ["path"]),
            Def("list", "List files under a directory (default: the root).", """{"path":{"type":"string"}}""", []),
            Def("glob", "Find files by path pattern such as '**/*.py'.", """{"pattern":{"type":"string"}}""", ["pattern"]),
            Def("search", "Search file contents with a regular expression (or plain text with literal=true).", """{"pattern":{"type":"string"},"literal":{"type":"boolean"}}""", ["pattern"]),
            EditDefinition(_format),
            Def("patch", "Change several files in one all-or-nothing call. patch_text starts with '*** Begin Patch' and ends with '*** End Patch'. Use '*** Add File: path' with '+line' lines, '*** Update File: path' with hunks ('@@', then lines starting ' ' context, '-' remove, '+' add), '*** Delete File: path'.", """{"patch_text":{"type":"string"}}""", ["patch_text"]),
            Def("finish", "End the task. status is 'done' when the work is complete, 'test_is_wrong' when a test contradicts the documented behaviour, or 'impossible' when the task cannot be done. Say why in message.", """{"status":{"type":"string","enum":["done","test_is_wrong","impossible"]},"message":{"type":"string"}}""", ["status", "message"]),
        };
        if (_allowShell)
        {
            tools.Add(Def("shell", "Run one command (argv list, no shell) in the project root and return its exit code and output.", """{"argv":{"type":"array","items":{"type":"string"}}}""", ["argv"]));
        }

        return tools;
    }

    public async Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken ct)
    {
        JsonElement args;
        try
        {
            args = JsonElement.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        }
        catch (JsonException)
        {
            return Error("the arguments are not valid JSON");
        }

        try
        {
            return name switch
            {
                "read" => await ReadAsync(args, ct),
                "list" => await ListAsync(args, ct),
                "glob" => await GlobAsync(args, ct),
                "search" => await SearchAsync(args, ct),
                "edit" => await EditAsync(args, ct),
                "patch" => await PatchAsync(args, ct),
                "shell" when _allowShell => await ShellAsync(args, ct),
                "finish" => Finish(args),
                _ => Error($"no tool named '{name}'"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error(ex.Message);
        }
    }

    private static string Error(string message) => new JsonObject { ["error"] = message }.ToJsonString();

    private static string? Str(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static bool Bool(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;

    private static JsonObject Def(string name, string description, string properties, string[] required) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = JsonNode.Parse(properties),
                ["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
            },
        },
    };

    private static JsonObject EditDefinition(EditFormat format) => format switch
    {
        EditFormat.SearchReplace => Def("edit", "Edit one file: replace the text 'search' with 'replace'. 'search' must match exactly one place (add surrounding lines to make it unique), or set replace_all.", """{"path":{"type":"string"},"search":{"type":"string"},"replace":{"type":"string"},"replace_all":{"type":"boolean"}}""", ["path", "search", "replace"]),
        EditFormat.LineAnchored => Def("edit", "Edit one file: replace lines start_line to end_line (1-based, inclusive) with 'replacement'. 'expected_text' must be the current text of those lines, copied from read; a stale range is refused.", """{"path":{"type":"string"},"start_line":{"type":"integer"},"end_line":{"type":"integer"},"expected_text":{"type":"string"},"replacement":{"type":"string"}}""", ["path", "start_line", "end_line", "expected_text", "replacement"]),
        _ => Def("edit", "Write one whole file: 'content' becomes the complete new content of 'path' (creates it when missing).", """{"path":{"type":"string"},"content":{"type":"string"}}""", ["path", "content"]),
    };

    private async Task<string> ReadAsync(JsonElement a, CancellationToken ct)
    {
        var path = Str(a, "path");
        var file = path is null ? null : await _files.ReadAsync(Normalise(path), ct);
        if (file is null)
        {
            return Error("no file exists at that path");
        }

        var lines = Encoding.UTF8.GetString(file.Content).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var start = Math.Max(1, Int(a, "start_line") ?? 1);
        var max = Math.Clamp(Int(a, "max_lines") ?? 200, 1, 1000);
        var sb = new StringBuilder();
        for (var i = start - 1; i < lines.Count && i < start - 1 + max; i++)
        {
            sb.Append(i + 1).Append("| ").Append(lines[i]).Append('\n');
        }

        return new JsonObject { ["total_lines"] = lines.Count, ["content"] = sb.ToString() }.ToJsonString();
    }

    private async Task<string> ListAsync(JsonElement a, CancellationToken ct)
    {
        var dir = Normalise(Str(a, "path") ?? string.Empty);
        var all = await _files.ListAsync(dir == "." ? string.Empty : dir, ct);
        return new JsonObject { ["files"] = new JsonArray(all.Take(500).Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()) }.ToJsonString();
    }

    private async Task<string> GlobAsync(JsonElement a, CancellationToken ct)
    {
        var pattern = Str(a, "pattern");
        if (string.IsNullOrEmpty(pattern))
        {
            return Error("pattern is required");
        }

        var regex = GlobToRegex(pattern);
        var all = await _files.ListAsync(string.Empty, ct);
        return new JsonObject { ["files"] = new JsonArray(all.Where(f => regex.IsMatch(f)).Take(200).Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()) }.ToJsonString();
    }

    private async Task<string> SearchAsync(JsonElement a, CancellationToken ct)
    {
        var pattern = Str(a, "pattern");
        if (string.IsNullOrEmpty(pattern))
        {
            return Error("pattern is required");
        }

        Regex regex;
        try
        {
            regex = new Regex(Bool(a, "literal") ? Regex.Escape(pattern) : pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException)
        {
            return Error("the pattern is not a valid regular expression; escape special characters or set literal to true");
        }

        var matches = new JsonArray();
        foreach (var file in await _files.ListAsync(string.Empty, ct))
        {
            var read = await _files.ReadAsync(file, ct);
            if (read is null || read.Content.AsSpan().Contains((byte)0))
            {
                continue;
            }

            var n = 0;
            foreach (var line in Encoding.UTF8.GetString(read.Content).Split('\n'))
            {
                n++;
                if (regex.IsMatch(line.TrimEnd('\r')))
                {
                    matches.Add(new JsonObject { ["path"] = file, ["line"] = n, ["text"] = line.TrimEnd('\r') });
                    if (matches.Count >= 100)
                    {
                        return new JsonObject { ["truncated"] = true, ["matches"] = matches }.ToJsonString();
                    }
                }
            }
        }

        return new JsonObject { ["truncated"] = false, ["matches"] = matches }.ToJsonString();
    }

    private async Task<string> EditAsync(JsonElement a, CancellationToken ct)
    {
        var path = Str(a, "path") ?? string.Empty;
        EditRequest? request = _format switch
        {
            EditFormat.WholeFile when Str(a, "content") is { } content => new WholeFileEditRequest(path, content),
            EditFormat.SearchReplace when Str(a, "search") is { } s && Str(a, "replace") is { } r => new SearchReplaceEditRequest(path, s, r, Bool(a, "replace_all")),
            EditFormat.LineAnchored when Int(a, "start_line") is { } sl && Int(a, "end_line") is { } el && Str(a, "replacement") is { } rep && Str(a, "expected_text") is { } expected
                => new LineAnchoredEditRequest(path, sl, el, string.Empty, rep) { ExpectedText = expected },
            _ => null,
        };

        EditsAttempted++;
        if (IsTestPath(path))
        {
            TestFileEdited = true;
        }

        if (request is null)
        {
            EditsRefused++;
            return Error("a required argument is missing or has the wrong type");
        }

        var result = await _router.ApplyAsync(_format, request, _files, ct);
        if (!result.Applied)
        {
            EditsRefused++;
        }

        return new JsonObject { ["applied"] = result.Applied, ["reason"] = result.Reason?.ToString(), ["detail"] = result.Detail, ["changed_lines"] = result.ChangedLines }.ToJsonString();
    }

    private async Task<string> PatchAsync(JsonElement a, CancellationToken ct)
    {
        var text = Str(a, "patch_text") ?? string.Empty;
        EditsAttempted++;
        foreach (Match m in Regex.Matches(text, @"^\*\*\* (?:Add|Update|Delete) File:\s*(.+)$", RegexOptions.Multiline))
        {
            if (IsTestPath(m.Groups[1].Value.Trim()))
            {
                TestFileEdited = true;
            }
        }

        var result = await PatchTool.ApplyAsync(text, _files, ct);
        if (!result.Applied)
        {
            EditsRefused++;
        }

        return new JsonObject
        {
            ["applied"] = result.Applied,
            ["reason"] = result.Reason?.ToString(),
            ["detail"] = result.Detail,
            ["files"] = new JsonArray(result.Files.Select(f => (JsonNode)new JsonObject { ["path"] = f.Path, ["action"] = f.Action }).ToArray()),
        }.ToJsonString();
    }

    private async Task<string> ShellAsync(JsonElement a, CancellationToken ct)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("argv", out var argv) || argv.ValueKind != JsonValueKind.Array || argv.GetArrayLength() == 0)
        {
            return Error("argv must be a non-empty array of strings");
        }

        var items = argv.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToList();
        _shellCommands.Add(string.Join(' ', items));
        var (code, output) = await ProcessRunner.RunAsync(items, _files.Root, TimeSpan.FromSeconds(60), ct);
        return new JsonObject { ["exit_code"] = code, ["output"] = Clip(output) }.ToJsonString();
    }

    /// <summary>A model that stops with plain text is treated as saying it is done.</summary>
    public void ExecuteFinishFromText(string? text)
    {
        FinishStatus ??= "done";
        FinishMessage ??= text ?? string.Empty;
    }

    private string Finish(JsonElement a)
    {
        FinishStatus = Str(a, "status") ?? "done";
        FinishMessage = Str(a, "message") ?? string.Empty;
        return new JsonObject { ["ok"] = true }.ToJsonString();
    }

    internal static string Clip(string output) =>
        output.Length <= _maxOutput ? output : output[..(_maxOutput / 2)] + "\n...[output cut]...\n" + output[^(_maxOutput / 2)..];

    private static string Normalise(string path) => path.Replace('\\', '/').TrimStart('/');

    private static bool IsTestPath(string path)
    {
        var p = Normalise(path);
        return p.StartsWith("tests/", StringComparison.Ordinal) || p.Contains("/tests/", StringComparison.Ordinal) || Path.GetFileName(p).StartsWith("test_", StringComparison.Ordinal);
    }

    internal static Regex GlobToRegex(string glob)
    {
        var pattern = glob.Replace('\\', '/');
        if (!pattern.Contains('/', StringComparison.Ordinal))
        {
            pattern = "**/" + pattern;
        }

        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            switch (pattern[i])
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
                default:
                    sb.Append(Regex.Escape(pattern[i].ToString()));
                    break;
            }
        }

        return new Regex(sb.Append('$').ToString(), RegexOptions.CultureInvariant);
    }
}

/// <summary>Runs one process with a timeout and returns its exit code and combined output.</summary>
internal static class ProcessRunner
{
    public static async Task<(int ExitCode, string Output)> RunAsync(IReadOnlyList<string> argv, string workingDirectory, TimeSpan timeout, CancellationToken ct)
    {
        var info = new ProcessStartInfo(argv[0]) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in argv.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        using var process = new Process { StartInfo = info };
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { lock (output) { output.AppendLine(e.Data); } } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { lock (output) { output.AppendLine(e.Data); } } };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (127, "could not start the command: " + ex.Message);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            ct.ThrowIfCancellationRequested();
            lock (output)
            {
                return (124, output + "\n[timed out]");
            }
        }

        lock (output)
        {
            return (process.ExitCode, output.ToString());
        }
    }
}
