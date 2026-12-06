using Bazaar.Server.Git;
using Bazaar.Server.Vault.Git;

namespace Bazaar.Server.Vault.Tests.Git;

public sealed class GitOperationErrorMappingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-gitmap-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task The_registered_provider_creates_a_repository_instead_of_answering_not_supported()
    {
        IGitProvider git = new GitOperationErrorMapping(new LibGit2GitProvider());
        Directory.CreateDirectory(_root);

        await git.EnsureRepositoryAsync(_root, TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(Path.Combine(_root, ".git")));
    }
}
