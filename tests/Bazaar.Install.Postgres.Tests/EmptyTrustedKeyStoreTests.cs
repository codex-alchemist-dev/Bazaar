using Bazaar.Install.Trust;

namespace Bazaar.Install.Postgres.Tests;

public sealed class EmptyTrustedKeyStoreTests
{
    [Fact]
    public void It_trusts_no_key()
    {
        var store = new EmptyTrustedKeyStore();

        Assert.Null(store.Find("key-1"));
        Assert.Null(store.Find(string.Empty));
        Assert.Throws<ArgumentNullException>(() => store.Find(null!));
    }
}
