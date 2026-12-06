using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.Linux.Tests;

public sealed class LinuxDevTokenTests
{
    [Fact]
    public void The_dev_token_becomes_the_credential_from_the_start()
    {
        var before = ClientCredential.Current;
        try
        {
            ClientCredential.Use(() => "saved-session");
            LinuxClientSessions.UseDevToken(name => name == "BAZAAR_TOKEN" ? "dev-token" : null);
            Assert.Equal("dev-token", ClientCredential.Current);
        }
        finally
        {
            ClientCredential.Use(() => before);
        }
    }

    [Fact]
    public void Without_a_dev_token_the_saved_session_stays()
    {
        var before = ClientCredential.Current;
        try
        {
            ClientCredential.Use(() => "saved-session");
            LinuxClientSessions.UseDevToken(_ => "  ");
            Assert.Equal("saved-session", ClientCredential.Current);
        }
        finally
        {
            ClientCredential.Use(() => before);
        }
    }
}
