using System.Reflection;
using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.VmGuestNonce.Postgres;
using Bazaar.Server.Vms.Environments;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.VmGuestNonce.Postgres.Tests;

/// <summary>A cloned database with the <c>vms</c> migrations and this module's <c>vm_guest_nonce</c> migration applied.</summary>
public class GuestNonceDb : PgFixture, IAsyncLifetime
{
    public static readonly DateTimeOffset Epoch = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private int _version = 1;

    public EnvironmentRepository Repository => new(DataSource);

    public PostgresGuestNonceStore Store => new(DataSource);

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        // The vms tables first (environment_vm is theirs), then this module's table, which has a foreign key to it.
        await ApplyAsync(typeof(EnvironmentRepository).Assembly, ".components.vms.");
        await ApplyAsync(typeof(PostgresGuestNonceStore).Assembly, ".components.vm_guest_nonce.");
    }

    private async Task ApplyAsync(Assembly assembly, string marker)
    {
        var names = assembly.GetManifestResourceNames()
            .Where(n => n.EndsWith(".sql", StringComparison.Ordinal) && n.Contains(marker, StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(names);
        foreach (var name in names)
        {
            await using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            await using var conn = await DataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
            await using var cmd = new NpgsqlCommand(await reader.ReadToEndAsync(), conn);
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Inserts a golden image and a VM and returns the VM id (vm_guest_nonce.vm_id has a foreign key).</summary>
    public async Task<Guid> InsertVmAsync()
    {
        var image = new GoldenImageRecord(
            Guid.CreateVersion7(), VmOs.Linux, Interlocked.Increment(ref _version), new string('a', 64), "1.0.0", GoldenImageState.Ready, Epoch);
        await Repository.InsertGoldenImageAsync(image, TestContext.Current.CancellationToken);
        var vm = new EnvironmentVmRecord(
            Guid.CreateVersion7(), Guid.CreateVersion7(), VmOs.Linux, image.Id, null, VmState.Running, 2, 2048, 30, Epoch, Epoch);
        await Repository.InsertVmAsync(vm, TestContext.Current.CancellationToken);
        return vm.Id;
    }
}

public sealed class PostgresGuestNonceStoreTests : GuestNonceDb
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] HashOf(byte seed) => Enumerable.Repeat(seed, 32).ToArray();

    private static GuestNonceRecord Record(Guid vm, byte seed, DateTimeOffset? expires = null) =>
        new(vm, HashOf(seed), Epoch.AddMinutes(-1), expires ?? Epoch.AddMinutes(10), null);

    [Fact]
    public async Task Upsert_then_pending_is_true_until_consumed()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();

        await Store.UpsertAsync(Record(vm, 1), Ct);

        Assert.True(await Store.HasPendingAsync(vm, Epoch, Ct));
    }

    [Fact]
    public async Task Consume_succeeds_once_and_a_second_consume_fails()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1), Ct);

        Assert.True(await Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct));
        Assert.False(await Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct));
        Assert.False(await Store.HasPendingAsync(vm, Epoch, Ct));
    }

    [Fact]
    public async Task Consume_fails_after_expiry_and_leaves_the_nonce_unused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1, expires: Epoch.AddMinutes(1)), Ct);

        Assert.False(await Store.TryConsumeAsync(vm, HashOf(1), Epoch.AddMinutes(1), Ct));
        Assert.False(await Store.HasPendingAsync(vm, Epoch.AddMinutes(1), Ct));
        Assert.True(await Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct));
    }

    [Fact]
    public async Task Consume_with_the_wrong_hash_fails_and_changes_nothing()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1), Ct);

        Assert.False(await Store.TryConsumeAsync(vm, HashOf(2), Epoch, Ct));
        Assert.True(await Store.HasPendingAsync(vm, Epoch, Ct));
        Assert.True(await Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct));
    }

    [Fact]
    public async Task Consume_for_another_vm_fails()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        var other = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1), Ct);

        Assert.False(await Store.TryConsumeAsync(other, HashOf(1), Epoch, Ct));
        Assert.True(await Store.HasPendingAsync(vm, Epoch, Ct));
    }

    [Fact]
    public async Task Replacing_a_consumed_nonce_resets_consumed_and_kills_the_old_hash()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1), Ct);
        Assert.True(await Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct));

        await Store.UpsertAsync(Record(vm, 2), Ct);

        Assert.True(await Store.HasPendingAsync(vm, Epoch, Ct));
        Assert.False(await Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct));
        Assert.True(await Store.TryConsumeAsync(vm, HashOf(2), Epoch, Ct));
    }

    [Fact]
    public async Task Parallel_consumes_of_one_nonce_have_exactly_one_winner()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1), Ct);

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct).AsTask()));

        Assert.Equal(1, results.Count(r => r));
    }

    [Fact]
    public async Task Delete_removes_the_row_and_a_missing_row_is_not_an_error()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1), Ct);

        await Store.DeleteAsync(vm, Ct);
        await Store.DeleteAsync(vm, Ct);

        Assert.False(await Store.HasPendingAsync(vm, Epoch, Ct));
        Assert.False(await Store.TryConsumeAsync(vm, HashOf(1), Epoch, Ct));
    }

    [Fact]
    public async Task A_hash_that_is_not_32_bytes_is_rejected_by_the_database()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();

        await Assert.ThrowsAsync<PostgresException>(() =>
            Store.UpsertAsync(new GuestNonceRecord(vm, new byte[31], Epoch, Epoch.AddMinutes(10), null), Ct).AsTask());
    }

    [Fact]
    public async Task Deleting_the_vm_removes_its_nonce_row()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var vm = await InsertVmAsync();
        await Store.UpsertAsync(Record(vm, 1), Ct);

        await using var conn = await DataSource.OpenConnectionAsync(Ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM environment_vm WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", vm);
        await cmd.ExecuteNonQueryAsync(Ct);

        Assert.False(await Store.HasPendingAsync(vm, Epoch, Ct));
    }
}
