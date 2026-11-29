using Bazaar.Approvals;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Git.Tests;

internal sealed class FakeForge(string id = "fake") : IForgeProvider
{
    public string ProviderId { get; } = id;

    public string Head { get; set; } = TestData.Sha;

    public List<CheckRun> Checks { get; set; } = [new CheckRun("ci", CheckState.Success, TestData.Sha, null)];

    public Func<ListPrsQuery, PagedResult<PrSummary>>? OnList { get; set; }

    public List<PrFile> Files { get; set; } = [];

    public int ListCalls { get; private set; }

    public Task<PrSummary> OpenDraftPrAsync(OpenPrRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<PagedResult<PrSummary>> ListPrsAsync(RepoRef repo, ListPrsQuery query, CancellationToken cancellationToken)
    {
        ListCalls++;
        LastQuery = query;
        LastRepo = repo;
        return Task.FromResult((OnList ?? (_ => new PagedResult<PrSummary>([TestData.Summary(1)], false)))(query));
    }

    public ListPrsQuery? LastQuery { get; private set; }

    /// <summary>The repo the last list call named, so a test can check the full nested path reached the forge.</summary>
    public RepoRef? LastRepo { get; private set; }

    /// <summary>The PR the last detail, head, files or checks call named.</summary>
    public PrRef? LastPr { get; private set; }

    public Task<PrDetail> GetPrAsync(PrRef pr, CancellationToken cancellationToken)
    {
        LastPr = pr;
        return Task.FromResult(new PrDetail(TestData.Summary(pr.Number), "body", 2, 3, 4, [new ReviewSummary("rev", ReviewEvent.RequestChanges, TestData.Sha, DateTimeOffset.FromUnixTimeSeconds(5))]));
    }

    public Task<IReadOnlyList<PrFile>> GetPrFilesAsync(PrRef pr, string headSha, CancellationToken cancellationToken)
    {
        LastPr = pr;
        return Task.FromResult<IReadOnlyList<PrFile>>(Files);
    }

    public Task<IReadOnlyList<CheckRun>> GetChecksAsync(PrRef pr, string headSha, CancellationToken cancellationToken)
    {
        LastPr = pr;
        return Task.FromResult<IReadOnlyList<CheckRun>>(Checks);
    }

    public Exception? HeadThrows { get; set; }

    public int HeadCalls { get; private set; }

    public Task<string> GetHeadShaAsync(PrRef pr, CancellationToken cancellationToken)
    {
        LastPr = pr;
        HeadCalls++;
        return HeadThrows is null ? Task.FromResult(Head) : throw HeadThrows;
    }

    public Task PostReviewAsync(PrRef pr, ReviewRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeExecutor(string id = "fake") : IForgeMergeExecutor
{
    public string ProviderId { get; } = id;

    public int Calls { get; private set; }

    public Exception? Throws { get; set; }

    public Task SquashMergeAsync(PrRef pr, MergeRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        if (Throws is not null)
            throw Throws;
        return Task.CompletedTask;
    }
}

internal sealed class FakeVerifier : IOwnerSignatureChecker
{
    private readonly HashSet<string> _spent = [];

    public OwnerSignatureVerdict Verdict { get; set; } = OwnerSignatureVerdict.Valid;

    /// <summary>Nonces spent so far, in order.</summary>
    public List<string> SpendOrder { get; } = [];

    public async Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var verdict = await CheckAsync(payload, signature, now, cancellationToken);
        if (verdict != OwnerSignatureVerdict.Valid)
            return verdict;
        return await TrySpendAsync(payload, cancellationToken) ? OwnerSignatureVerdict.Valid : OwnerSignatureVerdict.NonceReplayed;
    }

    public Task<OwnerSignatureVerdict> CheckAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(Verdict);

    public Task<bool> TrySpendAsync(OwnerPayload payload, CancellationToken cancellationToken)
    {
        lock (_spent)
        {
            var added = _spent.Add(Convert.ToHexStringLower(payload.Nonce));
            if (added)
                SpendOrder.Add("spent");
            return Task.FromResult(added);
        }
    }
}

internal sealed class FakeAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Throws { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Throws)
            throw new InvalidOperationException("audit sink down");
        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal static class TestData
{
    public const string Sha = "0123456789abcdef0123456789abcdef01234567";
    public const string OtherSha = "fedcba9876543210fedcba9876543210fedcba98";

    public static readonly PrRef Pr = new("fake", "acme/widgets", 7);

    public static PrSummary Summary(long n) =>
        new(new PrRef("fake", "acme/widgets", n), "title", "bob", PrState.Open, false, Sha, new BranchName("feat"), new BranchName("main"), DateTimeOffset.FromUnixTimeSeconds(10));

    public static MergeRequest Merge(string sha = Sha) => new(sha, "Title (#7)", "Signed-off-by: Owner <o@example.test>");

    public static OwnerMergeApproval Approval(
        MergeRequest? merge = null,
        string? headSha = Sha,
        string action = GitMergeArgs.Action,
        byte[]? argsHash = null)
    {
        merge ??= Merge();
        var payload = new OwnerPayload(
            action,
            Guid.NewGuid(),
            argsHash ?? GitMergeArgs.Hash(Pr, merge),
            headSha,
            Guid.NewGuid(),
            "device-1",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(5),
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(OwnerSignedPayload.NonceLength));
        return new OwnerMergeApproval(Pr, payload, [1, 2, 3]);
    }
}
