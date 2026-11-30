using Bazaar.Server.ReaderSessions;

namespace Bazaar.Server.ReaderSessions.Tests;

public class InMemoryReaderScratchStoreTests
{
    private static readonly Guid _reader = Guid.Parse("0196a6f0-0000-7000-8000-000000000401");
    private static readonly Guid _other = Guid.Parse("0196a6f0-0000-7000-8000-000000000402");

    [Fact]
    public async Task Items_are_stored_and_read_back_per_session()
    {
        var store = new InMemoryReaderScratchStore();

        await store.PutAsync(_reader, "note", "first", HandoverTestData.Ct);
        await store.PutAsync(_other, "note", "other", HandoverTestData.Ct);

        Assert.Equal("first", await store.GetAsync(_reader, "note", HandoverTestData.Ct));
        Assert.Equal("other", await store.GetAsync(_other, "note", HandoverTestData.Ct));
        Assert.Null(await store.GetAsync(_reader, "missing", HandoverTestData.Ct));
    }

    [Fact]
    public async Task Purge_removes_every_item_of_the_session()
    {
        var store = new InMemoryReaderScratchStore();
        await store.PutAsync(_reader, "a", "1", HandoverTestData.Ct);
        await store.PutAsync(_reader, "b", "2", HandoverTestData.Ct);

        await store.PurgeAsync(_reader, HandoverTestData.Ct);

        Assert.Equal(0, store.CountItems(_reader));
        Assert.Null(await store.GetAsync(_reader, "a", HandoverTestData.Ct));
        Assert.Null(await store.GetAsync(_reader, "b", HandoverTestData.Ct));
    }

    [Fact]
    public async Task Purge_leaves_other_sessions_alone()
    {
        var store = new InMemoryReaderScratchStore();
        await store.PutAsync(_reader, "a", "1", HandoverTestData.Ct);
        await store.PutAsync(_other, "a", "kept", HandoverTestData.Ct);

        await store.PurgeAsync(_reader, HandoverTestData.Ct);

        Assert.Equal("kept", await store.GetAsync(_other, "a", HandoverTestData.Ct));
    }

    [Fact]
    public async Task A_purged_session_refuses_later_writes_and_stays_empty()
    {
        var store = new InMemoryReaderScratchStore();
        await store.PurgeAsync(_reader, HandoverTestData.Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PutAsync(_reader, "late", "x", HandoverTestData.Ct));
        Assert.Equal(0, store.CountItems(_reader));
    }

    [Fact]
    public async Task Purge_can_run_twice()
    {
        var store = new InMemoryReaderScratchStore();
        await store.PutAsync(_reader, "a", "1", HandoverTestData.Ct);

        await store.PurgeAsync(_reader, HandoverTestData.Ct);
        await store.PurgeAsync(_reader, HandoverTestData.Ct);

        Assert.Equal(0, store.CountItems(_reader));
    }
}
