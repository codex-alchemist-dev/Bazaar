using System.Security.Cryptography;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Hosting;
using Bazaar.Server.Council.Postgres;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Council.Hosting.Tests;

/// <summary>The Council's host adapters for the GC log, GC membership and the sealed reasoning cipher (doc 10; doc 40).</summary>
public sealed class CouncilHostAdapterTests
{
    private sealed class RecordingWriter : IGcLogWriter
    {
        public List<AppendRequest> Requests { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Requests.Count, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task Gc_events_adapter_appends_a_system_event_keyed_by_the_idempotency_key()
    {
        var writer = new RecordingWriter();
        var gcId = Guid.NewGuid();

        await new CouncilGcEventsAdapter(writer).AppendAsync(gcId, "council.open", "{\"a\":1}", "council:v1:open", CancellationToken.None);

        var request = Assert.Single(writer.Requests);
        Assert.Equal(gcId, request.GcId);
        Assert.Equal("council.open", request.Kind);
        Assert.Equal(AuthorKind.System, request.AuthorKind);
        Assert.Equal(CouncilGcEventsAdapter.SystemAuthorId, request.AuthorId);
        Assert.Equal(SourceTrust.System, request.SourceTrust);
        Assert.Equal("council:v1:open", request.ClientMsgId);
        Assert.Equal("{\"a\":1}", request.PayloadJson);
    }

    [Fact]
    public async Task Gc_events_adapter_refuses_a_key_longer_than_a_client_message_id()
    {
        var adapter = new CouncilGcEventsAdapter(new RecordingWriter());
        var tooLong = new string('k', AppendRequest.MaxClientMsgIdLength + 1);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            adapter.AppendAsync(Guid.NewGuid(), "council.open", "{}", tooLong, CancellationToken.None));
    }

    [Theory]
    [InlineData("owner", GcMemberKind.Owner)]
    [InlineData("agent", GcMemberKind.Agent)]
    public void Membership_maps_owner_and_agent_kinds(string kind, GcMemberKind expected)
    {
        var id = Guid.NewGuid();

        var member = PgGcMembershipAdapter.Map(id, kind);

        Assert.Equal(new GcMember(id.ToString("D"), expected), member);
    }

    [Theory]
    [InlineData("human")]
    [InlineData(null)]
    public void Membership_skips_humans_and_principals_of_unknown_kind(string? kind) =>
        Assert.Null(PgGcMembershipAdapter.Map(Guid.NewGuid(), kind));

    [Fact]
    public void Membership_query_reads_current_members_who_have_not_left()
    {
        Assert.Contains("gc_member_current", PgGcMembershipAdapter.MembersSql);
        Assert.Contains("left_seq IS NULL", PgGcMembershipAdapter.MembersSql);
    }

    [Fact]
    public async Task Cipher_refuses_a_voter_id_that_is_not_a_person_guid()
    {
        // The id is checked before the key store is touched, so no database is needed.
        var cipher = new PersonKeyCouncilReasoningCipher(new PersonKeyStore(null!, null!));

        await Assert.ThrowsAsync<ArgumentException>(async () => await cipher.SealAsync("agent-7", "why", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await cipher.OpenAsync("agent-7", new ReasoningCiphertext(Guid.NewGuid(), new byte[16], new byte[12]), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(async () => await cipher.SealAsync(Guid.Empty.ToString("D"), "why", CancellationToken.None));
    }

    [Fact]
    public async Task Cipher_refuses_a_malformed_seal_before_it_reads_a_key()
    {
        var cipher = new PersonKeyCouncilReasoningCipher(new PersonKeyStore(null!, null!));
        var voter = Guid.NewGuid().ToString("D");

        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await cipher.OpenAsync(voter, new ReasoningCiphertext(Guid.NewGuid(), new byte[4], new byte[12]), CancellationToken.None));
        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await cipher.OpenAsync(voter, new ReasoningCiphertext(Guid.NewGuid(), new byte[32], new byte[3]), CancellationToken.None));
    }
}
