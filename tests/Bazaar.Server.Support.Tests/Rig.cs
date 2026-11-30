using Bazaar.Server.Security.Audit;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Support.Tests;

internal sealed class FakeAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal sealed class FakeCaps : ISupportCapabilityChecker
{
    public HashSet<(string Actor, string Cap)> Grants { get; } = [];

    public void Grant(Principal who, params string[] caps)
    {
        foreach (var c in caps)
        {
            Grants.Add((who.ToString(), c));
        }
    }

    public ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct) =>
        ValueTask.FromResult(Grants.Contains((actor.ToString(), capability)));
}

internal sealed class MutableOptions(SupportOptions initial) : ISupportOptionsProvider
{
    public SupportOptions Current { get; set; } = initial;
}

internal sealed class RecordingSink : ISupportEventSink
{
    public List<SupportEvent> Events { get; } = [];

    public bool Throw { get; set; }

    public ValueTask OnEventAsync(SupportEvent e, CancellationToken ct)
    {
        if (Throw)
        {
            throw new InvalidOperationException("stream down");
        }

        Events.Add(e);
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeResolver(TicketLinkKind kind, Func<string, Principal, LinkResolution> answer) : ITicketLinkResolver
{
    public TicketLinkKind Kind => kind;

    public ValueTask<LinkResolution> ResolveAsync(string reference, Principal viewer, CancellationToken ct) =>
        ValueTask.FromResult(answer(reference, viewer));
}

/// <summary>The service wired by hand with fakes, so each test sets only what it needs.</summary>
internal sealed class Rig
{
    public static readonly Principal Owner = Principal.User("owner");
    public static readonly Principal Alice = Principal.User("alice");
    public static readonly Principal Bob = Principal.User("bob");
    public static readonly Principal Carol = Principal.User("carol");
    public static readonly Principal Dave = Principal.User("dave");
    public static readonly Principal Charles = Principal.Agent("charles");
    public static readonly Principal Dana = Principal.Agent("dana");

    public Rig(IEnumerable<ITicketLinkResolver>? resolvers = null)
    {
        Caps.Grant(Owner, SupportCapabilities.File, SupportCapabilities.Staff, SupportCapabilities.Reassign, SupportCapabilities.ViewAll);
        Caps.Grant(Alice, SupportCapabilities.File, SupportCapabilities.Staff);
        Caps.Grant(Bob, SupportCapabilities.File, SupportCapabilities.Staff);
        Caps.Grant(Carol, SupportCapabilities.File);
        Caps.Grant(Dave, SupportCapabilities.File);
        Options = new MutableOptions(new SupportOptions { AgentCooldownMinutes = 0 });
        Audit = new SupportAudit(Log, Clock);
        Service = new TicketService(Store, Audit, Caps, Options, Counters, Clock, resolvers ?? [], [Sink]);
        Sweep = new AutoCloseSweep(Store, Audit, Options, Counters, SweepState, Clock, Service);
        Reasons = new SupportReasonLinks(Store, Service, Caps, Audit, Counters);
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));

    public FakeAudit Log { get; } = new();

    public FakeCaps Caps { get; } = new();

    public MutableOptions Options { get; }

    public InMemoryTicketStore Store { get; } = new();

    public SupportCounters Counters { get; } = new();

    public SupportSweepState SweepState { get; } = new();

    public RecordingSink Sink { get; } = new();

    public SupportAudit Audit { get; }

    public TicketService Service { get; }

    public AutoCloseSweep Sweep { get; }

    public SupportReasonLinks Reasons { get; }

#pragma warning disable CA1822 // an instance member keeps the call sites short: rig.Ct
    public CancellationToken Ct => CancellationToken.None;
#pragma warning restore CA1822

    public async Task<Ticket> OpenAsync(Principal who, string subject = "Cannot sign in", TicketCategory category = TicketCategory.Problem)
    {
        var result = await Service.CreateAsync(new NewTicket(category, subject, "It does not work."), who, Ct);
        Assert.True(result.Succeeded, result.Error?.ToString());
        return result.Ticket!;
    }

    public async Task<Ticket> ResolveAsync(Ticket ticket)
    {
        var resolved = await Service.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved, Alice, Ct);
        Assert.True(resolved.Succeeded, resolved.Error?.ToString());
        return resolved.Ticket!;
    }
}
