using System.Runtime.Versioning;

namespace Bazaar.Server.Verification.Confined.Windows.Tests;

[SupportedOSPlatform("windows")]
public sealed class QuoterAndProtocolTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("has space", "\"has space\"")]
    [InlineData("", "\"\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("dir with space\\", "\"dir with space\\\\\"")]
    [InlineData("x\\\"y", "\"x\\\\\\\"y\"")]
    public void Quotes_one_argument(string arg, string expected) =>
        Assert.Equal("exe " + expected, CommandLineQuoter.Build("exe", [arg]));

    [Fact]
    public void A_nul_is_refused() => Assert.Throws<ArgumentException>(() => CommandLineQuoter.Build("exe", ["a\0b"]));

    [Fact]
    public void Protocol_round_trips_and_refuses_line_breaks()
    {
        var path = Path.Combine(Path.GetTempPath(), "bzr-proto-" + Guid.NewGuid().ToString("N"));
        try
        {
            StubProtocol.Write(path, new Dictionary<string, string> { ["a"] = "b=c", ["d"] = "" });
            var read = StubProtocol.Read(path);
            Assert.Equal("b=c", read["a"]);
            Assert.Throws<ArgumentException>(() => StubProtocol.Write(path, new Dictionary<string, string> { ["a"] = "x\ny" }));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
