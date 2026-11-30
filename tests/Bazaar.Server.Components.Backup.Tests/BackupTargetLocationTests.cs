using Bazaar.Server.Components.Backup.Offsite;
using Cdax.Backup;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Components.Backup.Tests;

/// <summary>Reads <c>backup.target</c> into the offsite composition (doc 33, settings table and "Offsite composition [PROPOSED]").</summary>
public sealed class BackupTargetLocationTests
{
    private const string _s3Repository = "s3:https://s3.example.invalid/bucket";

    [Fact]
    public async Task S3_target_resolves_to_restic_s3_and_fills_the_empty_repository()
    {
        var provider = new CapturingProvider(OffsiteTargetKind.ResticS3);
        var resolver = Build(new BackupOffsiteSettings(BackupTarget: _s3Repository), provider);

        await resolver.ResolveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(provider.Seen);
        Assert.Equal(OffsiteTargetKind.ResticS3, provider.Seen.Target);
        Assert.Equal(_s3Repository, provider.Seen.Repository);
    }

    [Fact]
    public async Task Explicit_offsite_repository_wins_over_the_backup_target_location()
    {
        var provider = new CapturingProvider(OffsiteTargetKind.ResticS3);
        var explicitRepository = "s3:https://other.example.invalid/explicit";
        var resolver = Build(new BackupOffsiteSettings(Repository: explicitRepository, BackupTarget: _s3Repository), provider);

        await resolver.ResolveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(provider.Seen);
        Assert.Equal(OffsiteTargetKind.ResticS3, provider.Seen.Target);
        Assert.Equal(explicitRepository, provider.Seen.Repository);
    }

    [Fact]
    public async Task Empty_backup_target_falls_back_to_backup_offsite_target()
    {
        // backup.offsite_target is kept as the fallback for one release when backup.target is empty.
        var provider = new CapturingProvider(OffsiteTargetKind.ResticB2);
        var resolver = Build(new BackupOffsiteSettings(OffsiteTargetKind.ResticB2, Repository: "b2:bucket:path"), provider);

        await resolver.ResolveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(provider.Seen);
        Assert.Equal(OffsiteTargetKind.ResticB2, provider.Seen.Target);
        Assert.Equal("b2:bucket:path", provider.Seen.Repository);
    }

    [Fact]
    public async Task File_target_maps_to_directory_and_fills_the_empty_directory()
    {
        var provider = new CapturingProvider(OffsiteTargetKind.Directory);
        var resolver = Build(new BackupOffsiteSettings(BackupTarget: "file:/srv/backups"), provider);

        await resolver.ResolveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(provider.Seen);
        Assert.Equal(OffsiteTargetKind.Directory, provider.Seen.Target);
        Assert.Equal("/srv/backups", provider.Seen.DirectoryRoot);
    }

    [Fact]
    public async Task Explicit_offsite_directory_wins_over_the_file_target_location()
    {
        var provider = new CapturingProvider(OffsiteTargetKind.Directory);
        var resolver = Build(new BackupOffsiteSettings(DirectoryRoot: "/mnt/explicit", BackupTarget: "file:/srv/backups"), provider);

        await resolver.ResolveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(provider.Seen);
        Assert.Equal("/mnt/explicit", provider.Seen.DirectoryRoot);
    }

    [Fact]
    public async Task Scheme_that_conflicts_with_an_explicit_offsite_target_fails_closed()
    {
        var provider = new CapturingProvider(OffsiteTargetKind.Directory);
        var resolver = Build(new BackupOffsiteSettings(OffsiteTargetKind.Directory, BackupTarget: _s3Repository), provider);

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(TestContext.Current.CancellationToken));
        Assert.Null(provider.Seen);
    }

    [Theory]
    [InlineData("s3")]
    [InlineData("gopher:example")]
    [InlineData("file:")]
    public async Task Malformed_or_unknown_backup_target_fails_closed(string target)
    {
        var provider = new CapturingProvider(OffsiteTargetKind.Directory);
        var resolver = Build(new BackupOffsiteSettings(BackupTarget: target), provider);

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(TestContext.Current.CancellationToken));
        Assert.Null(provider.Seen);
    }

    private static BackupTargetResolver Build(BackupOffsiteSettings settings, CapturingProvider provider) =>
        new(new FixedOptions(settings), new UnavailableOffsiteCredentialSource(), [provider], new ServiceCollection().BuildServiceProvider(), TimeProvider.System);

    private sealed class FixedOptions(BackupOffsiteSettings settings) : IBackupOffsiteOptions
    {
        public Task<BackupOffsiteSettings> GetAsync(CancellationToken ct) => Task.FromResult(settings);
    }

    /// <summary>Records the settings the resolver hands to the provider for the kind it serves.</summary>
    private sealed class CapturingProvider(OffsiteTargetKind kind) : IBackupTargetProvider
    {
        public OffsiteTargetKind Kind { get; } = kind;

        public BackupOffsiteSettings? Seen { get; private set; }

        public Task<IBackupTarget> CreateAsync(BackupOffsiteSettings settings, IOffsiteCredentialSource credentials, CancellationToken ct)
        {
            Seen = settings;
            return Task.FromResult<IBackupTarget>(new NoOpBackupTarget());
        }
    }
}
