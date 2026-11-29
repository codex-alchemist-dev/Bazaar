namespace Bazaar.Server.SealedGit.Tests;

/// <summary>With no <see cref="ISealedGitPlatform"/> registered the module fails closed and creates no folder.</summary>
public sealed class MissingPlatformTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-sealedgit-missing-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void The_default_platform_refuses_to_create_a_folder()
    {
        var target = Path.Combine(_dir, "folder");
        Directory.CreateDirectory(_dir);

        Assert.Throws<InvalidOperationException>(() => MissingSealedGitPlatform.Instance.CreateOwnerOnly(target));

        Assert.False(Directory.Exists(target));
        Assert.False(MissingSealedGitPlatform.Instance.IsOwnerOnly(_dir));
        Assert.Equal(int.MaxValue, MissingSealedGitPlatform.Instance.LinkCount(Path.Combine(_dir, "none")));
    }

    [Fact]
    public async Task A_factory_without_a_provider_throws_before_any_plaintext_folder_exists()
    {
        var temp = Path.Combine(_dir, "tmp");
        Directory.CreateDirectory(temp);
        var repo = new SealedGitRepoFactory(null!, null!, new SealedGitOptions { TempRoot = temp }).Open("acme");

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.WithWorkingTreeAsync(_ => Task.FromResult(0)));

        Assert.Empty(Directory.EnumerateFileSystemEntries(temp));
    }
}
