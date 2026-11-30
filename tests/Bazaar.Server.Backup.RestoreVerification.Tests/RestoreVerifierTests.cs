namespace Bazaar.Server.Backup.RestoreVerification.Tests;

/// <summary>The verification report (doc 76 section 10.1): separate lists, a clean flag, the restore order and fail-closed sources.</summary>
public sealed class RestoreVerifierTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly RestoreStep[] _ordered = [RestoreStep.Objects, RestoreStep.Database, RestoreStep.Verify];

    private static ObjectReference R(string logicalId, string? address) => new(logicalId, address);

    private static RestoreVerifier Verifier(FakeObjectStore objects, FakeReferences refs) => new(objects, refs, new FixedClock(_now));

    [Fact]
    public async Task A_restore_whose_references_and_objects_agree_is_clean()
    {
        var objects = new FakeObjectStore();
        objects.Add("aa");
        objects.Add("bb");
        var refs = new FakeReferences(R("blob-1", "aa"), R("blob-2", "bb"), R("blob-3", "aa"));

        var report = await Verifier(objects, refs).VerifyAsync(_ordered, 4, CancellationToken.None);

        Assert.True(report.Clean);
        Assert.Equal(0, report.FindingCount);
        Assert.Equal(2, report.ObjectsChecked);
        Assert.Equal(3, report.ReferencesChecked);
        Assert.Equal(_now, report.At);
        Assert.Null(report.NotCleanReason);
    }

    [Fact]
    public async Task Every_kind_of_finding_goes_to_its_own_list_and_the_report_is_not_clean()
    {
        var objects = new FakeObjectStore();
        objects.Add("aa");
        objects.Add("cc", stored: "ff", location: "blobs/cc");
        objects.Add("dd", location: "blobs/loose");
        objects.Items.Add(new StoredObject("ee", "blobs/gone"));
        var refs = new FakeReferences(
            R("blob-ok", "aa"),
            R("blob-nomap", null),
            R("blob-empty", string.Empty),
            R("blob-missing", "zz"),
            R("blob-flipped", "cc"),
            R("blob-gone", "ee"));

        var report = await Verifier(objects, refs).VerifyAsync(_ordered, 2, CancellationToken.None);

        Assert.False(report.Clean);
        Assert.Equal(["blob-empty", "blob-nomap"], report.OrphanedLogicalIds);
        Assert.Equal(["ee", "zz"], report.MissingObjects);
        Assert.Equal(["blobs/loose"], report.UnreferencedObjects);
        var mismatch = Assert.Single(report.HashMismatches);
        Assert.Equal(("cc", "ff"), (mismatch.Address, mismatch.ActualHash));
        Assert.Equal(6, report.FindingCount);
    }

    [Fact]
    public async Task The_hash_that_counts_is_the_hash_of_what_is_stored_now_compared_ignoring_case()
    {
        var objects = new FakeObjectStore();
        objects.Add("ab12", stored: "AB12");
        var refs = new FakeReferences(R("blob-1", "ab12"));

        var report = await Verifier(objects, refs).VerifyAsync(_ordered, 1, CancellationToken.None);

        Assert.True(report.Clean);
    }

    public static TheoryData<RestoreStep[], string> Violations => new()
    {
        { [RestoreStep.Database, RestoreStep.Objects, RestoreStep.Verify], RestoreOrder.ObjectsNotRestoredFirst },
        { [RestoreStep.Database, RestoreStep.Verify], RestoreOrder.ObjectsNotRestoredFirst },
        { [RestoreStep.Verify], RestoreOrder.ObjectsNotRestoredFirst },
        { [], RestoreOrder.ObjectsNotRestoredFirst },
        { [RestoreStep.Objects, RestoreStep.Verify], RestoreOrder.DatabaseNotRestored },
        { [RestoreStep.Objects, RestoreStep.Verify, RestoreStep.Database], RestoreOrder.VerifyNotLast },
        { [RestoreStep.Objects, RestoreStep.Database], RestoreOrder.VerifyNotLast },
    };

    [Theory]
    [MemberData(nameof(Violations))]
    public async Task A_verification_that_did_not_follow_objects_then_database_is_never_clean_and_reads_nothing(RestoreStep[] steps, string reason)
    {
        var objects = new FakeObjectStore();
        objects.Add("aa");
        var refs = new FakeReferences(R("blob-1", "aa"));

        var report = await Verifier(objects, refs).VerifyAsync(steps, 4, CancellationToken.None);

        Assert.False(report.Clean);
        Assert.Equal(reason, report.NotCleanReason);
        Assert.Equal(0, objects.ListCalls);
        Assert.Equal(0, refs.ListCalls);
        Assert.Equal(steps, report.StepsRun);
    }

    [Fact]
    public async Task A_source_that_cannot_be_read_is_never_reported_as_an_empty_clean_restore()
    {
        var objects = new FakeObjectStore { FailListing = true };

        var report = await Verifier(objects, new FakeReferences()).VerifyAsync(_ordered, 4, CancellationToken.None);

        Assert.False(report.Clean);
        Assert.Equal(RestoreVerifier.SourceUnavailable, report.NotCleanReason);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var objects = new FakeObjectStore();
        objects.Add("aa");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Verifier(objects, new FakeReferences(R("b", "aa"))).VerifyAsync(_ordered, 1, cts.Token));
    }

    [Fact]
    public async Task Hashing_runs_in_parallel_but_never_beyond_the_concurrency_limit()
    {
        var objects = new FakeObjectStore { HashDelay = TimeSpan.FromMilliseconds(30) };
        var refs = new List<ObjectReference>();
        for (var i = 0; i < 12; i++)
        {
            objects.Add("a" + i);
            refs.Add(new ObjectReference("b" + i, "a" + i));
        }

        var report = await Verifier(objects, new FakeReferences([.. refs])).VerifyAsync(_ordered, 3, CancellationToken.None);

        Assert.True(report.Clean);
        Assert.Equal(12, objects.HashCalls);
        Assert.InRange(objects.PeakConcurrency, 2, 3);
    }

    [Fact]
    public async Task A_concurrency_below_one_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await Verifier(new FakeObjectStore(), new FakeReferences()).VerifyAsync(_ordered, 0, CancellationToken.None));
    }

    [Fact]
    public async Task An_empty_restore_with_nothing_referenced_is_clean_only_when_both_sources_were_read()
    {
        var report = await Verifier(new FakeObjectStore(), new FakeReferences()).VerifyAsync(_ordered, 1, CancellationToken.None);

        Assert.True(report.Clean);
        Assert.Equal(0, report.ObjectsChecked);
    }

    [Fact]
    public void The_order_check_accepts_exactly_objects_then_database_then_verify_last()
    {
        Assert.Null(RestoreOrder.Violation(_ordered));
        Assert.Null(RestoreOrder.Violation([RestoreStep.Objects, RestoreStep.Objects, RestoreStep.Database, RestoreStep.Verify]));
        Assert.NotNull(RestoreOrder.Violation([RestoreStep.Objects, RestoreStep.Database, RestoreStep.Verify, RestoreStep.Database]));
    }
}
