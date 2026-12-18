using System.Text;
using Bazaar.Contracts.Gateway;
using Bazaar.Contracts.Memory;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Vault.Access;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>
/// Writes the working context of a turn as one agent-private <c>working</c> note in Constellation memory (doc 08 section 1, kind
/// <c>memory-working</c>; doc 06 "Harness profiles" item 4). The first write creates the note, later ones update it. It goes through the
/// normal memory write path (secret scan, trust tier, batch commit at the end of the turn), so the Vault sweeper removes it at the working-note
/// TTL and nothing promotes it into long-term memory. A refused or failed write is logged and skipped; the in-process copy stays authoritative.
/// </summary>
internal sealed partial class WorkingNoteMirror(Func<MemoryToolService?> service, ISessionTaintReader? taint, SelfContextOptions options, ILogger logger)
{
    private string? _noteId;
    private long _version;
    private bool _gaveUp;

    public async Task WriteAsync(Guid agentId, Guid sessionId, Guid turnId, IReadOnlyList<ModelMessage> messages, CancellationToken ct)
    {
        if (_gaveUp || service() is not { } svc)
            return;
        try
        {
            var agent = agentId.ToString("D");
            var principal = VaultPrincipal.Agent(agent);
            var body = Render(messages, options.MirrorMaxChars);
            if (_noteId is null)
            {
                var state = taint is null ? TaintState.Clean : (await taint.LoadAsync(sessionId, ct).ConfigureAwait(false)).State;
                var stored = await svc.StoreAsync(
                    principal,
                    new MemoryStoreRequest(agent, "private", "working", $"Working context of turn {turnId:D}", body, "agent", turnId.ToString("D"), null),
                    state,
                    ct).ConfigureAwait(false);
                if (stored.Value is { } v)
                {
                    _noteId = v.NoteId;
                    _version = v.Version;
                }
                else
                {
                    _gaveUp = true;
                    LogRefused(turnId, stored.Error?.Message ?? "refused");
                }

                return;
            }

            var updated = await svc.UpdateAsync(principal, new MemoryUpdateRequest(agent, _noteId, _version, body, null), ct).ConfigureAwait(false);
            if (updated.Value is { Updated: true } u)
            {
                _version = u.Version;
            }
            else
            {
                _gaveUp = true;
                LogRefused(turnId, updated.Error?.Message ?? "the note changed");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A failed mirror must never fail the turn.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _gaveUp = true;
            LogFailed(ex, turnId);
        }
    }

    /// <summary>The note body: a readable transcript with anything secret-shaped withheld.</summary>
    internal static string Render(IReadOnlyList<ModelMessage> messages, int maxChars)
    {
        var sb = new StringBuilder("The working history of one turn, as the agent last saw it. A working note: it ends with the turn.\n");
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            sb.Append("\n### ").Append(i).Append(' ').Append(ContextDocument.RoleName(m.Role));
            if (m.ToolCallId is not null)
                sb.Append(" (result of ").Append(SecretRedactor.Redact(m.ToolCallId)).Append(')');
            sb.Append('\n').Append(SecretRedactor.Redact(m.Text)).Append('\n');
            foreach (var c in m.ToolCalls ?? [])
                sb.Append("- call ").Append(c.Name).Append(' ').Append(SecretRedactor.Redact(c.ArgumentsJson)).Append('\n');
        }

        var text = sb.ToString();
        if (text.Length <= maxChars)
            return text;
        var half = maxChars / 2;
        return string.Concat(text.AsSpan(0, half), "\n\n[... middle of the history cut to fit the note limit ...]\n\n", text.AsSpan(text.Length - half));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The working note of turn {TurnId} was not saved ({Reason}); the turn keeps its in-process copy.")]
    private partial void LogRefused(Guid turnId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mirroring the working note of turn {TurnId} failed; the turn keeps its in-process copy.")]
    private partial void LogFailed(Exception ex, Guid turnId);
}
