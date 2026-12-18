using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>Finds the working context of a running turn by turn id, for the tools.</summary>
public sealed class SelfContextRegistry
{
    private readonly ConcurrentDictionary<Guid, SelfContextTurn> _turns = new();

    internal void Add(SelfContextTurn turn) => _turns[turn.TurnId] = turn;

    internal void Remove(Guid turnId) => _turns.TryRemove(turnId, out _);

    internal bool TryGet(Guid turnId, out SelfContextTurn? turn) => _turns.TryGetValue(turnId, out turn);
}

/// <summary>One turn's working context: the last recorded history, a pending accepted replacement, and the mirror to the working note.</summary>
internal sealed class SelfContextTurn(
    SelfContextStart start, SelfContextRegistry registry, WorkingNoteMirror mirror, SelfContextOptions options) : ISelfContextTurn
{
    private readonly object _gate = new();
    private ModelMessage[] _history = [];
    private ModelMessage[]? _readBase;
    private List<ModelMessage>? _pending;
    private int _steps;

    public Guid TurnId => start.TurnId;

    public async Task RecordAsync(IReadOnlyList<ModelMessage> messages, CancellationToken ct)
    {
        int steps;
        lock (_gate)
        {
            _history = messages.ToArray();
            steps = ++_steps;
        }

        if (steps % options.MirrorEverySteps == 0)
            await mirror.WriteAsync(start.AgentId, start.SessionId, start.TurnId, messages, ct).ConfigureAwait(false);
    }

    public IReadOnlyList<ModelMessage>? TakeReplacement()
    {
        lock (_gate)
        {
            var taken = _pending;
            _pending = null;
            return taken;
        }
    }

    public async Task EndAsync(CancellationToken ct)
    {
        registry.Remove(start.TurnId);
        ModelMessage[] last;
        lock (_gate)
            last = _history;
        if (last.Length > 0)
            await mirror.WriteAsync(start.AgentId, start.SessionId, start.TurnId, last, ct).ConfigureAwait(false);
    }

    /// <summary><c>context.read</c>: the history as it stands, remembered as the base of the next edit.</summary>
    public string Read()
    {
        lock (_gate)
        {
            if (_history.Length == 0)
                return Fail("There is no history recorded yet.");
            _readBase = _history;
            return ContextDocument.Read(_history, start.Protected);
        }
    }

    /// <summary>
    /// <c>context.replace</c>: applies the edit to the history the agent read (its indexes and hash), keeps everything that came after that read
    /// (the read call and its result, and anything since), checks the whole against the recorded history, and holds it for the runner to apply after this step.
    /// </summary>
    public string Replace(JsonElement args)
    {
        lock (_gate)
        {
            if (_readBase is not { } baseHistory)
                return Fail("Call context.read first; an edit applies to the history you read.");
            var before = ContextDocument.Hash(baseHistory);
            if (!args.TryGetProperty("base_hash", out var h) || h.ValueKind != JsonValueKind.String || h.GetString() != before)
                return Fail("base_hash is missing or old. Call context.read again and pass its hash.");
            if (_history.Length < baseHistory.Length || !baseHistory.Zip(_history, ContextDocument.Same).All(same => same))
                return Fail("The history changed since you read it. Call context.read again.");
            var (edited, error) = ContextDocument.Build(args, baseHistory);
            if (edited is null)
                return Fail(error!);
            var messages = edited.Concat(_history.Skip(baseHistory.Length)).ToList();
            if (ContextValidator.Check(_history, start.Protected, messages) is { } refusal)
                return Fail(refusal + " The history was not changed.");
            _pending = messages;
            _readBase = null;
            return new JsonObject
            {
                ["ok"] = true,
                ["before_hash"] = before,
                ["after_hash"] = ContextDocument.Hash(messages),
                ["size_before"] = ContextDocument.Size(_history),
                ["size_after"] = ContextDocument.Size(messages),
                ["note"] = "The edited history is used from the next step on.",
            }.ToJsonString();
        }
    }

    private static string Fail(string error) => new JsonObject { ["ok"] = false, ["error"] = error }.ToJsonString();
}

/// <summary>Starts a turn's working context when the feature is on and the turn is offered the context tools.</summary>
internal sealed class SelfContextHost(SelfContextRegistry registry, SelfContextOptions options, Func<WorkingNoteMirror> mirror) : ISelfContextHost
{
    public ISelfContextTurn? Begin(SelfContextStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (!options.Enabled || !start.Freehand || !start.ToolAllowlist.Any(t => t is SelfContextToolNames.Read or SelfContextToolNames.Replace))
            return null;
        var turn = new SelfContextTurn(start, registry, mirror(), options);
        registry.Add(turn);
        return turn;
    }
}
