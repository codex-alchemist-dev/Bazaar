using System.Collections.Concurrent;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>What the push gate needs about a live sandbox session. Held only while the session lives; removed on teardown.</summary>
/// <param name="Channel">The guest channel.</param>
/// <param name="BaseCommit">The commit the guest's repository was at when the session started.</param>
internal sealed record SandboxSessionState(IGuestChannel Channel, string BaseCommit);

/// <summary>Live sandbox sessions by session id, so the push gate can reach the right guest without a credential or a path crossing the port.</summary>
internal sealed class SandboxSessionRegistry
{
    private readonly ConcurrentDictionary<string, SandboxSessionState> _sessions = new(StringComparer.Ordinal);

    public void Add(string sessionId, SandboxSessionState state) => _sessions[sessionId] = state;

    public bool Remove(string sessionId) => _sessions.TryRemove(sessionId, out _);

    public SandboxSessionState? Find(string sessionId) => _sessions.GetValueOrDefault(sessionId);
}
