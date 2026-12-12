namespace Bazaar.Server.InstanceBundle.WalArchive.Tests;

/// <summary>Doc 33, "Offsite backends [PROPOSED]": the archive_command text for Unix and Windows.</summary>
public sealed class WalArchiveCommandLineTests
{
    [Fact]
    public void Windows_wraps_the_whole_line_in_one_more_pair_of_quotes_for_cmd()
    {
        var line = WalArchiveCommandLine.ForWindows(@"C:\Program Files\dotnet\dotnet.exe", @"V:\bazaar\app\Bazaar.Server.Host.dll", @"D:\wal archive");

        Assert.Equal(
            "\"\"C:\\Program Files\\dotnet\\dotnet.exe\" \"V:\\bazaar\\app\\Bazaar.Server.Host.dll\" wal-archive --source \"%p\" --name \"%f\" --to \"D:\\wal archive\"\"",
            line);
        Assert.StartsWith("\"\"", line, StringComparison.Ordinal);
        Assert.EndsWith("\"\"", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_works_for_a_self_contained_host_with_no_launcher_argument()
    {
        var line = WalArchiveCommandLine.ForWindows(@"V:\bazaar\Bazaar.Server.Host.exe", null, @"D:\wal");

        Assert.Equal("\"\"V:\\bazaar\\Bazaar.Server.Host.exe\" wal-archive --source \"%p\" --name \"%f\" --to \"D:\\wal\"\"", line);
    }

    [Theory]
    [InlineData("a\"b", @"D:\wal")]
    [InlineData(@"C:\x", @"D:\100%wal")]
    [InlineData(@"C:\x", "D:\\wal\nrm")]
    [InlineData("", @"D:\wal")]
    public void Windows_refuses_paths_that_could_break_the_line(string program, string folder) =>
        Assert.ThrowsAny<ArgumentException>(() => WalArchiveCommandLine.ForWindows(program, null, folder));

    [Fact]
    public void Unix_quotes_only_what_needs_it()
    {
        Assert.Equal(
            "/opt/dotnet/dotnet /opt/app/Bazaar.Server.Host.dll wal-archive --source \"%p\" --name \"%f\" --to /srv/wal",
            WalArchiveCommandLine.ForUnix("/opt/dotnet/dotnet", "/opt/app/Bazaar.Server.Host.dll", "/srv/wal"));
        Assert.Equal(
            "/opt/dotnet/dotnet wal-archive --source \"%p\" --name \"%f\" --to '/srv/my wal'",
            WalArchiveCommandLine.ForUnix("/opt/dotnet/dotnet", null, "/srv/my wal"));
        Assert.Contains("'/srv/it'\\''s'", WalArchiveCommandLine.ForUnix("/x", null, "/srv/it's"), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => WalArchiveCommandLine.ForUnix("/x", null, "/srv/100%"));
    }
}
