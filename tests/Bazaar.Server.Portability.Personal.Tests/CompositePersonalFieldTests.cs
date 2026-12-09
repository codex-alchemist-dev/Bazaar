namespace Bazaar.Server.Portability.Personal.Tests;

public sealed class CompositePersonalFieldTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Contributor(string prefix, params ContributedEnvelope[] rows) : IPersonalFieldContributor
    {
        public List<Guid> ReadFor { get; } = [];

        public string Area => prefix.TrimEnd('.');

        public bool Owns(string field) => field.StartsWith(prefix, StringComparison.Ordinal);

        public Task<IReadOnlyList<ContributedEnvelope>> ReadEnvelopesAsync(Guid personId, CancellationToken ct)
        {
            ReadFor.Add(personId);
            return Task.FromResult<IReadOnlyList<ContributedEnvelope>>(rows);
        }

        public ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct) =>
            ValueTask.FromResult<string?>($"{prefix}:{personId:N}:{envelope.Field}");
    }

    private sealed class Inner : IPersonalFieldSource, IPersonalFieldDecryptor
    {
        public Task<IReadOnlyList<PersonalSubjectState>> ListSubjectsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PersonalSubjectState>>([new PersonalSubjectState(_person.ToString("N"), false)]);

        public Task<IReadOnlyList<PersonalEnvelope>> ReadEnvelopesAsync(string subjectId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PersonalEnvelope>>([new PersonalEnvelope("gc.message_body.a.b.1", Guid.Empty.ToString("D"), [1], [2])]);

        public Task<string?> DecryptAsync(string subjectId, PersonalEnvelope envelope, CancellationToken ct) => Task.FromResult<string?>("inner");
    }

    private static readonly Guid _person = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static ContributedEnvelope Env(string field) => new(field, Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), [3], [4]);

    [Fact]
    public async Task Envelopes_of_the_base_source_and_every_contributor_are_merged_with_string_key_ids()
    {
        var calendar = new Contributor("calendar.", Env("calendar.title.1"));
        var mirror = new Contributor("mirror.", Env("mirror.signal.2"));
        var inner = new Inner();
        var source = new CompositePersonalFieldSource(inner, [calendar, mirror]);

        var envelopes = await source.ReadEnvelopesAsync(_person.ToString("N"), Ct);
        var subjects = await source.ListSubjectsAsync(Ct);

        Assert.Equal(["gc.message_body.a.b.1", "calendar.title.1", "mirror.signal.2"], envelopes.Select(e => e.Field));
        Assert.Equal("aaaaaaaa-0000-0000-0000-000000000001", envelopes[1].KeyId);
        Assert.Equal(_person, Assert.Single(calendar.ReadFor));
        Assert.Single(subjects);
    }

    [Fact]
    public async Task A_field_read_twice_or_a_field_a_contributor_does_not_own_fails_closed()
    {
        var twice = new CompositePersonalFieldSource(new Inner(), [new Contributor("gc.", Env("gc.message_body.a.b.1"))]);
        var foreign = new CompositePersonalFieldSource(new Inner(), [new Contributor("calendar.", Env("mirror.signal.2"))]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => twice.ReadEnvelopesAsync(_person.ToString("N"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => foreign.ReadEnvelopesAsync(_person.ToString("N"), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => twice.ReadEnvelopesAsync("not-a-person", Ct));
    }

    [Fact]
    public async Task A_contributor_failure_fails_the_read()
    {
        var source = new CompositePersonalFieldSource(new Inner(), [new Throwing()]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadEnvelopesAsync(_person.ToString("N"), Ct));
    }

    private sealed class Throwing : IPersonalFieldContributor
    {
        public string Area => "x";

        public bool Owns(string field) => true;

        public Task<IReadOnlyList<ContributedEnvelope>> ReadEnvelopesAsync(Guid personId, CancellationToken ct) => throw new InvalidOperationException("down");

        public ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct) => throw new InvalidOperationException("down");
    }

    [Fact]
    public async Task Decrypt_routes_to_the_owning_contributor_and_everything_else_to_the_base()
    {
        var decryptor = new ContributorPersonalFieldDecryptor(new Inner(), [new Contributor("calendar.", Env("calendar.title.1")), new Contributor("mirror.")]);
        var keyId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001").ToString("D");

        var routed = await decryptor.DecryptAsync(_person.ToString("N"), new PersonalEnvelope("calendar.title.1", keyId, [3], [4]), Ct);
        var body = await decryptor.DecryptAsync(_person.ToString("N"), new PersonalEnvelope("gc.message_body.a.b.1", keyId, [3], [4]), Ct);
        var badKey = await decryptor.DecryptAsync(_person.ToString("N"), new PersonalEnvelope("calendar.title.1", "nope", [3], [4]), Ct);

        Assert.Equal($"calendar.:{_person:N}:calendar.title.1", routed);
        Assert.Equal("inner", body);
        Assert.Null(badKey);
    }

    [Fact]
    public async Task Two_owners_of_one_field_are_refused()
    {
        var decryptor = new ContributorPersonalFieldDecryptor(new Inner(), [new Contributor("calendar."), new Contributor("calendar.")]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            decryptor.DecryptAsync(_person.ToString("N"), new PersonalEnvelope("calendar.title.1", Guid.Empty.ToString("D"), [], [1]), Ct));
    }
}
