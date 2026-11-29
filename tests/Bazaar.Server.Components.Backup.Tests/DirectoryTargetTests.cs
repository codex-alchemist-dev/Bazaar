using Bazaar.Server.Components.Backup.DirectoryTarget;
using Bazaar.Server.Components.Backup.Offsite;
using Cdax.Backup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Components.Backup.Tests;

/// <summary>The directory offsite provider (doc 33, "Provider modules [PROPOSED]"): snapshots, cookie rules, listing and dispatch.</summary>
public sealed class DirectoryTargetTests
{
    [Fact]
    public async Task Put_copies_the_set_as_one_snapshot_and_lists_it_back()
    {
        using var dir = new TempDir();
        var source = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(Path.Combine(source, "data"));
        File.WriteAllText(Path.Combine(source, "backup_label"), "label");
        File.WriteAllText(Path.Combine(source, "data", "base.bin"), "bytes");
        var root = Path.Combine(dir.Path, "offsite");
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 3, 0, 0, TimeSpan.Zero));
        var target = new DirectoryBackupTarget(root, includeCookieProfiles: false, time);

        var snapshot = await target.PutDirectoryAsync(source, ["bazaar", "base-backup"], TestContext.Current.CancellationToken);

        Assert.Equal("directory", target.Name);
        Assert.Equal(time.GetUtcNow(), snapshot.TakenAt);
        Assert.True(File.Exists(Path.Combine(root, snapshot.SnapshotId, "data", "base.bin")));
        var listed = Assert.Single(await target.ListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(snapshot.SnapshotId, listed.SnapshotId);
        Assert.Equal(["bazaar", "base-backup"], listed.Tags);
    }

    [Fact]
    public async Task Cookie_profiles_stay_out_of_the_snapshot_unless_included()
    {
        using var dir = new TempDir();
        var source = Path.Combine(dir.Path, "set");
        Directory.CreateDirectory(Path.Combine(source, "cookie-profiles"));
        File.WriteAllText(Path.Combine(source, "canary-1.session.json"), "{}");
        File.WriteAllText(Path.Combine(source, "cookie-profiles", "jar.db"), "x");
        File.WriteAllText(Path.Combine(source, "index.md"), "ok");
        var root = Path.Combine(dir.Path, "offsite");
        var time = TimeProvider.System;

        var excluded = await new DirectoryBackupTarget(root, false, time).PutDirectoryAsync(source, [], TestContext.Current.CancellationToken);
        var folder = Path.Combine(root, excluded.SnapshotId);
        Assert.True(File.Exists(Path.Combine(folder, "index.md")));
        Assert.False(File.Exists(Path.Combine(folder, "canary-1.session.json")));
        Assert.False(Directory.Exists(Path.Combine(folder, "cookie-profiles")));

        var included = await new DirectoryBackupTarget(root, true, time).PutDirectoryAsync(source, [], TestContext.Current.CancellationToken);
        Assert.True(File.Exists(Path.Combine(root, included.SnapshotId, "canary-1.session.json")));
    }

    [Fact]
    public async Task A_failed_copy_leaves_no_partial_snapshot()
    {
        using var dir = new TempDir();
        var missing = Path.Combine(dir.Path, "missing");
        var root = Path.Combine(dir.Path, "offsite");
        var target = new DirectoryBackupTarget(root, false, TimeProvider.System);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => target.PutDirectoryAsync(missing, [], TestContext.Current.CancellationToken));
        Assert.Empty(await target.ListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Provider_serves_the_directory_kind_and_refuses_an_empty_folder()
    {
        var provider = new DirectoryBackupTargetProvider(TimeProvider.System);
        Assert.Equal(OffsiteTargetKind.Directory, provider.Kind);

        var empty = new BackupOffsiteSettings(OffsiteTargetKind.Directory);
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.CreateAsync(empty, new UnavailableOffsiteCredentialSource(), TestContext.Current.CancellationToken));

        var ok = await provider.CreateAsync(new BackupOffsiteSettings(OffsiteTargetKind.Directory, DirectoryRoot: "/srv/offsite"), new UnavailableOffsiteCredentialSource(), TestContext.Current.CancellationToken);
        Assert.Equal("directory", ok.Name);
    }

    [Fact]
    public async Task Resolver_fails_closed_when_the_kind_has_no_installed_provider()
    {
        var options = new FixedOptions(new BackupOffsiteSettings(OffsiteTargetKind.Directory, DirectoryRoot: "/srv/offsite"));
        var resolver = new BackupTargetResolver(options, new UnavailableOffsiteCredentialSource(), [], new ServiceCollection().BuildServiceProvider(), TimeProvider.System);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Directory", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolver_dispatches_the_directory_kind_to_its_provider()
    {
        var options = new FixedOptions(new BackupOffsiteSettings(OffsiteTargetKind.Directory, DirectoryRoot: "/srv/offsite"));
        IBackupTargetProvider[] providers = [new DirectoryBackupTargetProvider(TimeProvider.System)];
        var resolver = new BackupTargetResolver(options, new UnavailableOffsiteCredentialSource(), providers, new ServiceCollection().BuildServiceProvider(), TimeProvider.System);

        var target = await resolver.ResolveAsync(TestContext.Current.CancellationToken);
        Assert.Equal("directory", target.Name);
    }

    [Fact]
    public void Component_registers_the_directory_provider()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        new DirectoryBackupComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        Assert.IsType<DirectoryBackupTargetProvider>(Assert.Single(provider.GetServices<IBackupTargetProvider>()));
    }

    private sealed class FixedOptions(BackupOffsiteSettings settings) : IBackupOffsiteOptions
    {
        public Task<BackupOffsiteSettings> GetAsync(CancellationToken ct) => Task.FromResult(settings);
    }
}
