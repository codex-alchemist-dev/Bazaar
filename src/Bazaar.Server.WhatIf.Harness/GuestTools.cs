using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.WhatIf.Harness;

/// <summary>
/// The fixed tool set of a sandbox principal (docs/design/26 "What If production bindings"): <c>shell</c>, <c>read_file</c>, <c>write_file</c> and
/// <c>finish</c>. Every tool runs in the sandbox's guest through its channel and is confined under the repository path; there is no push, merge,
/// network or credential tool, and the model cannot name another one. A bad argument is an error result for the model, never an exception.
/// </summary>
internal sealed class GuestTools(IGuestChannel channel, WhatIfHarnessSettings settings)
{
    public const string Shell = "shell";
    public const string ReadFile = "read_file";
    public const string WriteFile = "write_file";
    public const string Finish = "finish";

    private const int _maxArgv = 64;
    private const int _maxArgLength = 4096;
    private const int _maxWriteBytes = 1024 * 1024;

    public static IReadOnlyList<ModelToolDefinition> Definitions { get; } =
    [
        new(Shell, "Run one program in the repository (no shell string: give the program and its arguments as a list). Returns the exit code and the output.",
            """{"type":"object","properties":{"argv":{"type":"array","items":{"type":"string"},"description":"Program first, then arguments."},"cwd":{"type":"string","description":"Optional directory relative to the repository root."}},"required":["argv"]}"""),
        new(ReadFile, "Read one text file. The path is relative to the repository root.",
            """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}"""),
        new(WriteFile, "Write one text file, replacing it. The path is relative to the repository root; missing directories are created.",
            """{"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string"}},"required":["path","content"]}"""),
        new(Finish, "Say the task is done. Give one short sentence.",
            """{"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"]}"""),
    ];

    /// <summary>Runs one tool call and returns the text the model sees. A <c>finish</c> call is handled by the loop, not here.</summary>
    public async Task<string> RunAsync(string name, string argumentsJson, CancellationToken ct)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        }
        catch (JsonException)
        {
            return Error("arguments_not_json");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Error("arguments_not_object");
            try
            {
                return name switch
                {
                    Shell => await ShellAsync(root, ct).ConfigureAwait(false),
                    ReadFile => await ReadAsync(root, ct).ConfigureAwait(false),
                    WriteFile => await WriteAsync(root, ct).ConfigureAwait(false),
                    _ => Error("unknown_tool"),
                };
            }
            catch (Exception ex) when (ex is GuestFileException or GuestExecRefusedException or GuestChannelException)
            {
                // The guest's own text can carry paths; the model gets the kind only.
                return Error(ex.GetType().Name switch { nameof(GuestFileException) => "file_refused", nameof(GuestExecRefusedException) => "exec_refused", _ => "channel_ended" });
            }
        }
    }

    private async Task<string> ShellAsync(JsonElement args, CancellationToken ct)
    {
        if (!args.TryGetProperty("argv", out var argvElement) || argvElement.ValueKind != JsonValueKind.Array)
            return Error("argv_missing");
        var argv = new List<string>();
        foreach (var item in argvElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } text || text.Length > _maxArgLength || text.Contains('\0', StringComparison.Ordinal))
                return Error("argv_invalid");
            argv.Add(text);
        }

        if (argv.Count is 0 or > _maxArgv || argv[0].Length == 0)
            return Error("argv_invalid");

        var cwd = settings.RepoPath;
        if (args.TryGetProperty("cwd", out var cwdElement) && cwdElement.ValueKind == JsonValueKind.String && cwdElement.GetString() is { Length: > 0 } sub)
        {
            if (Confined(sub) is not { } safe)
                return Error("cwd_outside_repository");
            cwd = safe.Length == 0 ? settings.RepoPath : settings.RepoPath + "/" + safe;
        }

        var output = new StringBuilder();
        var result = await channel.ExecAsync(
            new ExecRequest(argv, cwd, [], settings.ToolTimeout),
            chunk =>
            {
                if (output.Length < settings.MaxToolChars)
                    output.Append(chunk.Text, 0, Math.Min(chunk.Text.Length, settings.MaxToolChars - output.Length));
                return Task.CompletedTask;
            },
            ct).ConfigureAwait(false);

        return Json(w =>
        {
            w.WriteNumber("exit_code", result.ExitCode);
            w.WriteBoolean("timed_out", result.TimedOut);
            w.WriteBoolean("truncated", result.OutputTruncated || output.Length >= settings.MaxToolChars);
            w.WriteString("output", output.ToString());
        });
    }

    private async Task<string> ReadAsync(JsonElement args, CancellationToken ct)
    {
        if (Path(args) is not { } rel)
            return Error("path_invalid");
        await using var sink = new CappedSink(settings.MaxToolChars * 4L);
        try
        {
            await channel.GetFileAsync(settings.RepoPath + "/" + rel, sink, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return Error("file_too_large");
        }

        var text = Encoding.UTF8.GetString(sink.Bytes);
        var truncated = text.Length > settings.MaxToolChars;
        return Json(w =>
        {
            w.WriteString("content", truncated ? text[..settings.MaxToolChars] : text);
            w.WriteBoolean("truncated", truncated);
        });
    }

    private async Task<string> WriteAsync(JsonElement args, CancellationToken ct)
    {
        if (Path(args) is not { } rel)
            return Error("path_invalid");
        if (!args.TryGetProperty("content", out var contentElement) || contentElement.ValueKind != JsonValueKind.String)
            return Error("content_missing");
        var bytes = Encoding.UTF8.GetBytes(contentElement.GetString()!);
        if (bytes.Length > _maxWriteBytes)
            return Error("content_too_large");

        var slash = rel.LastIndexOf('/');
        if (slash > 0)
        {
            var dir = await channel.ExecAsync(
                new ExecRequest(["mkdir", "-p", "--", rel[..slash]], settings.RepoPath, [], settings.ToolTimeout),
                static _ => Task.CompletedTask,
                ct).ConfigureAwait(false);
            if (!dir.Succeeded)
                return Error("directory_failed");
        }

        await using var content = new MemoryStream(bytes);
        await channel.PutFileAsync(settings.RepoPath + "/" + rel, content, Convert.ToHexStringLower(SHA256.HashData(bytes)), ct).ConfigureAwait(false);
        return Json(w => w.WriteNumber("bytes_written", bytes.Length));
    }

    private static string? Path(JsonElement args) =>
        args.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } text ? Confined(text, forbidGit: true) : null;

    /// <summary>The path relative to the repository root, or null when it is absolute, climbs out, has a control character or (when asked) touches .git.</summary>
    internal static string? Confined(string path, bool forbidGit = false)
    {
        if (path.Length > 1024 || path.StartsWith('/') || path.Contains('\\', StringComparison.Ordinal) || path.Any(char.IsControl))
            return null;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
        if (parts.Any(p => p == ".." || (forbidGit && p.Equals(".git", StringComparison.OrdinalIgnoreCase))))
            return null;
        return string.Join('/', parts);
    }

    private static string Error(string code) => Json(w => w.WriteString("error", code));

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>A write-only stream that keeps what it is given and refuses more than a cap.</summary>
    private sealed class CappedSink(long cap) : Stream
    {
        private readonly MemoryStream _inner = new();

        public byte[] Bytes => _inner.ToArray();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _inner.Length;

        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_inner.Length + buffer.Length > cap)
                throw new IOException("The file is larger than the read cap.");
            _inner.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
