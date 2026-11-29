using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Server.Git;
using Bazaar.Server.Git.Forge;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.Security.Audit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Client.PullRequests.Tests;

/// <summary>
/// The phone's merge end to end against the real neutral route and the real gate in one process (doc 52): the real
/// <see cref="OwnerMergeGate"/> signs, <see cref="WirePullRequestClient"/> and <see cref="HttpPrMergeTransport"/> post over loopback
/// HTTP, and <see cref="OwnerSignedMergeGate"/> verifies with the real <see cref="OwnerSignatureVerifier"/>. Only the forge is a fake.
/// </summary>
public sealed class ClientToGateTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly ForgeDouble _forge = new();
    private readonly ExecutorDouble _executor = new();
    private readonly FakeSigner _signer = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async ValueTask InitializeAsync()
    {
        var keys = new KeyRegistry(new OwnerDeviceKey(Rig.Human.ToString("D"), _signer.DeviceId, _signer.PublicKey.ExportSubjectPublicKeyInfo()));
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IForgeProvider>(_forge);
        builder.Services.AddSingleton<IForgeMergeExecutor>(_executor);
        builder.Services.AddSingleton<IOwnerSignatureVerifier>(new OwnerSignatureVerifier(keys, new InMemoryOwnerNonceStore()));
        builder.Services.AddSingleton<IAuditLog>(new AuditDouble());
        builder.Services.AddBazaarGit();
        _app = builder.Build();
        _app.MapBazaarGitMerge(route => route);
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        _signer.Dispose();
    }

    private static PrIdentity Pr => new(9001, "acme", "widgets", 42);

    private WirePullRequestClient Client() => new(new FakeWireRequester(), new HttpPrMergeTransport(_http, () => "token"));

    private OwnerMergeGate Gate() => new(new FakeBiometric(), _signer, Rig.Human, Rig.Settings());

    private async Task<OwnerSignedAction> SignAsync(string head = Rig.HeadA, string title = "Add widget (#42)", string message = Rig.SignOff)
    {
        var result = await Gate().AuthorizeMergeAsync(new OwnerMergeIntent(OwnerActionSource.Button, Pr, head, title, message), TestContext.Current.CancellationToken);
        return result.Approval!;
    }

    [Fact]
    public async Task A_signed_merge_from_the_client_merges_once_through_the_real_gate()
    {
        var signed = await SignAsync();

        var result = await Client().MergeAsync(Pr, signed, "Add widget (#42)", Rig.SignOff, TestContext.Current.CancellationToken);

        Assert.True(result.Outcome == PrMergeOutcome.Merged, result.Message);
        Assert.Equal(1, _executor.Calls);
        Assert.Equal(("github", "acme/widgets", 42L), (_executor.Last!.Provider, _executor.Last.FullName, _executor.Last.Number));
    }

    [Fact]
    public async Task A_replayed_approval_is_refused_and_merges_only_once()
    {
        var signed = await SignAsync();
        var client = Client();

        var first = await client.MergeAsync(Pr, signed, "Add widget (#42)", Rig.SignOff, TestContext.Current.CancellationToken);
        var replay = await client.MergeAsync(Pr, signed, "Add widget (#42)", Rig.SignOff, TestContext.Current.CancellationToken);

        Assert.Equal(PrMergeOutcome.Merged, first.Outcome);
        Assert.Equal(PrMergeOutcome.NotApproved, replay.Outcome);
        Assert.Equal(1, _executor.Calls);
    }

    [Fact]
    public async Task A_tampered_title_is_refused_by_the_gate_and_nothing_merges()
    {
        var signed = await SignAsync();

        var result = await Client().MergeAsync(Pr, signed, "Add widget (#42) and more", Rig.SignOff, TestContext.Current.CancellationToken);

        Assert.Equal(PrMergeOutcome.NotApproved, result.Outcome);
        Assert.Equal(0, _executor.Calls);
    }

    [Fact]
    public async Task A_forged_signature_is_refused_and_nothing_merges()
    {
        var signed = await SignAsync();
        var forged = signed with { Signature = RandomNumberGenerator.GetBytes(signed.Signature.Length) };

        var result = await Client().MergeAsync(Pr, forged, "Add widget (#42)", Rig.SignOff, TestContext.Current.CancellationToken);

        Assert.Equal(PrMergeOutcome.NotApproved, result.Outcome);
        Assert.Equal(0, _executor.Calls);
    }

    [Fact]
    public async Task A_moved_head_answers_head_moved_with_the_current_sha_and_keeps_the_approval_unspent()
    {
        var signed = await SignAsync();
        _forge.Head = Rig.HeadB;

        var moved = await Client().MergeAsync(Pr, signed, "Add widget (#42)", Rig.SignOff, TestContext.Current.CancellationToken);

        Assert.Equal(PrMergeOutcome.HeadMoved, moved.Outcome);
        Assert.Equal(Rig.HeadB, moved.HeadSha);
        Assert.Equal(0, _executor.Calls);

        // Nonce order: the refusal happened before the spend, so the same approval still works once the head is back.
        _forge.Head = Rig.HeadA;
        var again = await Client().MergeAsync(Pr, signed, "Add widget (#42)", Rig.SignOff, TestContext.Current.CancellationToken);
        Assert.Equal(PrMergeOutcome.Merged, again.Outcome);
        Assert.Equal(1, _executor.Calls);
    }

    [Fact]
    public async Task An_unreachable_server_is_unavailable_not_an_exception()
    {
        var signed = await SignAsync();
        using var dead = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1") };
        var client = new WirePullRequestClient(new FakeWireRequester(), new HttpPrMergeTransport(dead, () => null));

        var result = await client.MergeAsync(Pr, signed, "Add widget (#42)", Rig.SignOff, TestContext.Current.CancellationToken);

        Assert.Equal(PrMergeOutcome.Unavailable, result.Outcome);
    }

    private sealed class KeyRegistry(OwnerDeviceKey key) : IOwnerKeyRegistry
    {
        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult(deviceId == key.DeviceId ? key : null);
    }

    private sealed class AuditDouble : IAuditLog
    {
        public Task AppendAsync(AuditEntry entry, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ExecutorDouble : IForgeMergeExecutor
    {
        private int _calls;

        public string ProviderId => "github";

        public int Calls => Volatile.Read(ref _calls);

        public PrRef? Last { get; private set; }

        public Task SquashMergeAsync(PrRef pr, MergeRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Last = pr;
            return Task.CompletedTask;
        }
    }

    private sealed class ForgeDouble : IForgeProvider
    {
        public string ProviderId => "github";

        public string Head { get; set; } = Rig.HeadA;

        public Task<string> GetHeadShaAsync(PrRef pr, CancellationToken cancellationToken) => Task.FromResult(Head);

        public Task<IReadOnlyList<CheckRun>> GetChecksAsync(PrRef pr, string headSha, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CheckRun>>([new CheckRun("ci", CheckState.Success, headSha, null)]);

        public Task<PrSummary> OpenDraftPrAsync(OpenPrRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PagedResult<PrSummary>> ListPrsAsync(RepoRef repo, ListPrsQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrDetail> GetPrAsync(PrRef pr, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrFile>> GetPrFilesAsync(PrRef pr, string headSha, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PostReviewAsync(PrRef pr, ReviewRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
