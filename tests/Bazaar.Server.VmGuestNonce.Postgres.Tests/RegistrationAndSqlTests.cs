using System.Reflection;
using System.Text.RegularExpressions;
using Bazaar.Server.VmGuestNonce.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.VmGuestNonce.Postgres.Tests;

/// <summary>An in-memory stand-in for the core module's default store. It must lose to the Postgres registration in both call orders.</summary>
internal sealed class FakeGuestNonceStore : IGuestNonceStore
{
    public ValueTask UpsertAsync(GuestNonceRecord record, CancellationToken ct) => ValueTask.CompletedTask;

    public ValueTask<bool> TryConsumeAsync(Guid vmId, byte[] hash, DateTimeOffset now, CancellationToken ct) => ValueTask.FromResult(false);

    public ValueTask<bool> HasPendingAsync(Guid vmId, DateTimeOffset now, CancellationToken ct) => ValueTask.FromResult(false);

    public ValueTask DeleteAsync(Guid vmId, CancellationToken ct) => ValueTask.CompletedTask;
}

/// <summary>Pure tests: no database. They need no Docker.</summary>
public class RegistrationAndSqlTests
{
    private static IGuestNonceStore Resolve(IServiceCollection services)
    {
        // The store needs a data source to be constructed. Create does not open a connection.
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused;Username=unused");
        services.AddSingleton(dataSource);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IGuestNonceStore>();
    }

    [Fact]
    public void Registration_wins_when_it_runs_after_a_pre_registered_in_memory_store()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGuestNonceStore, FakeGuestNonceStore>();

        services.AddBazaarVmGuestNoncePostgres();

        Assert.IsType<PostgresGuestNonceStore>(Resolve(services));
    }

    [Fact]
    public void Registration_wins_when_the_default_is_added_with_TryAdd_after_it()
    {
        var services = new ServiceCollection();
        services.AddBazaarVmGuestNoncePostgres();

        services.TryAddSingleton<IGuestNonceStore, FakeGuestNonceStore>();

        Assert.IsType<PostgresGuestNonceStore>(Resolve(services));
    }

    [Fact]
    public void Registration_leaves_exactly_one_store_registration_when_run_twice()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGuestNonceStore, FakeGuestNonceStore>();

        services.AddBazaarVmGuestNoncePostgres();
        services.AddBazaarVmGuestNoncePostgres();

        Assert.IsType<PostgresGuestNonceStore>(Resolve(services));
    }

    [Fact]
    public void Manifest_declares_the_provider_id()
    {
        Assert.Equal("vm-guest-nonce-postgres", VmGuestNoncePostgresManifest.ProviderId);
    }

    [Fact]
    public void Migration_has_no_plaintext_column_and_stores_only_a_hash()
    {
        var assembly = typeof(PostgresGuestNonceStore).Assembly;
        var name = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith("0001_vm_guest_nonce.sql", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        // Column definitions are the lines inside CREATE TABLE. None of them may hold the plaintext.
        var columns = Regex.Matches(sql, @"^\s+(\w+)\s+(uuid|bytea|timestamptz|text)\b", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .ToArray();
        Assert.Equal(["vm_id", "hash", "issued_at", "expires_at", "consumed_at"], columns);
        Assert.DoesNotContain(columns, c => c.Contains("plain", StringComparison.OrdinalIgnoreCase) || c == "value" || c == "nonce");
        Assert.Contains("octet_length(hash) = 32", sql, StringComparison.Ordinal);
        Assert.Contains("CHECK (expires_at > issued_at)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Store_statements_are_parameterised_and_carry_no_literal_values()
    {
        // The statements are private constants. Reading them by reflection keeps the test on the real SQL without widening the API.
        var statements = typeof(PostgresGuestNonceStore)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToArray();

        // Upsert, try-consume, has-pending and delete: one constant per store operation.
        Assert.Equal(4, statements.Length);
        foreach (var sql in statements)
        {
            Assert.DoesNotContain('\'', sql);
            Assert.DoesNotContain("--", sql);
            Assert.DoesNotContain("plain", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("@", sql, StringComparison.Ordinal);
        }
        var consume = Assert.Single(statements, s => s.Contains("consumed_at = @now", StringComparison.Ordinal));
        Assert.Contains("consumed_at IS NULL", consume, StringComparison.Ordinal);
        Assert.Contains("expires_at > @now", consume, StringComparison.Ordinal);
        Assert.Contains("hash = @hash", consume, StringComparison.Ordinal);
    }
}
