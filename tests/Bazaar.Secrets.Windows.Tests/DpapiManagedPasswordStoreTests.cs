using Bazaar.Server.Providers.Windows.Postgres;

namespace Bazaar.Secrets.Windows.Tests;

public sealed class DpapiManagedPasswordStoreTests
{
    [Fact]
    public async Task Saving_into_a_folder_that_does_not_exist_yet_creates_it_and_round_trips()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("DPAPI needs Windows.");
        }

        var root = Path.Combine(Path.GetTempPath(), "bazaar-dpapi-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiManagedPasswordStore(Path.Combine(root, "secrets", "managed-postgres-superuser"));
            await store.SaveAsync("s3cret-value", TestContext.Current.CancellationToken);

            Assert.Equal("s3cret-value", await store.LoadAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
