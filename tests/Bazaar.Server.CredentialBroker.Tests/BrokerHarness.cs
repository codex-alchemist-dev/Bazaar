using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.CredentialBroker.Tests;

internal sealed class BrokerHarness
{
    public const string Agent = "agent-a";
    public const string Other = "agent-b";

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    public CapturingAuditLog Audit { get; } = new();
    public FakeLeaseStore Leases { get; } = new();
    public FakeGrantSource Grants { get; } = new();
    public FakeTokenPort Tokens { get; } = new();
    public FakeKillSwitch Kill { get; } = new();
    public FakeRevocationStore Revocations { get; } = new();
    public FakeAgentState State { get; } = new();
    public InMemoryCredentialDirectory Directory { get; } = new();
    public CredentialId GitHubCredential { get; } = new(Guid.NewGuid());
    public ICredentialBroker Broker { get; }

    public BrokerHarness(CredentialBrokerOptions? options = null, IEnumerable<IBrokerLeaseKindHandler>? extraHandlers = null)
    {
        foreach (var agent in new[] { Agent, Other })
        {
            Grants.Grants[(agent, "github")] = new AgentGrant(CredentialKind.AppKey, 42, ["repo-one", "repo-two"], new Dictionary<string, string> { ["contents"] = "write", ["pull_requests"] = "read" });
            Grants.Grants[(agent, "site")] = new AgentGrant(CredentialKind.Cookie, 0, [], new Dictionary<string, string>());
            Directory.Add(agent, "github", agent == Agent ? GitHubCredential : new CredentialId(Guid.NewGuid()));
            Directory.Add(agent, "site", new CredentialId(Guid.NewGuid()));
        }

        Grants.Grants[(Agent, "owner-merge")] = new AgentGrant(CredentialKind.Owner, 1, ["repo-one"], new Dictionary<string, string> { ["contents"] = "write" });
        Directory.Add(Agent, "owner-merge", new CredentialId(Guid.NewGuid()));
        Grants.Grants[(Agent, "passport")] = new AgentGrant(CredentialKind.Owner, 1, ["repo-one"], new Dictionary<string, string> { ["contents"] = "write" });
        Directory.Add(Agent, "passport", new CredentialId(Guid.NewGuid()));

        Broker = new CredentialBroker(
            options ?? new CredentialBrokerOptions(),
            Leases,
            Directory,
            Grants,
            Tokens,
            Kill,
            Revocations,
            State,
            new BrokerAuditor(Audit, Time),
            Time,
            [],
            extraHandlers);
    }

    public static BrokerLeaseRequest GitHub(string agent = Agent, TimeSpan? ttl = null, string[]? repos = null, Dictionary<string, string>? permissions = null) =>
        new(agent, "github", "open a pull request", ttl, BrokerLeaseKind.GitHubRepositoryToken, repos ?? ["repo-one"], permissions ?? new Dictionary<string, string> { ["contents"] = "write" });

    public static BrokerLeaseRequest Cookie(string agent = Agent) =>
        new(agent, "site", "read a page", null, BrokerLeaseKind.InjectedCookie, [], new Dictionary<string, string>());

    public async Task<LeaseGranted> GrantAsync(BrokerLeaseRequest? request = null) =>
        Assert.IsType<LeaseGranted>(await Broker.LeaseAsync(request ?? GitHub()));
}
