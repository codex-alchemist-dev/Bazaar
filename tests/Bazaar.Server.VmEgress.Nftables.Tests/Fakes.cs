using System.Net;
using Bazaar.Server.VmEgress.Enforcers;

namespace Bazaar.Server.VmEgress.Nftables.Tests;

internal static class Samples
{
    public static EgressRules Rules(int port = 3128) => EgressRules.DenyAll(IPAddress.Parse("10.20.0.1"), port);
}

internal sealed class FakeResolver(EgressTarget target) : IEgressTargetResolver
{
    public List<string> Asked { get; } = [];

    public Task<EgressTarget> ResolveAsync(string agentId, CancellationToken ct = default)
    {
        Asked.Add(agentId);
        return Task.FromResult(target);
    }
}

/// <summary>Records every command and answers through a handler.</summary>
internal sealed class FakeHostRunner : IHostCommandRunner
{
    private readonly object _gate = new();
    private int _running;

    public List<HostCommand> Commands { get; } = [];

    public int MaxConcurrent { get; private set; }

    public Func<HostCommand, HostCommandResult> Handler { get; set; } = _ => new HostCommandResult(0, string.Empty, string.Empty);

    public TimeSpan Delay { get; set; }

    public async Task<HostCommandResult> RunAsync(HostCommand command, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Commands.Add(command);
            _running++;
            MaxConcurrent = Math.Max(MaxConcurrent, _running);
        }

        try
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, ct);
            }

            ct.ThrowIfCancellationRequested();
            return Handler(command);
        }
        finally
        {
            lock (_gate)
            {
                _running--;
            }
        }
    }
}
