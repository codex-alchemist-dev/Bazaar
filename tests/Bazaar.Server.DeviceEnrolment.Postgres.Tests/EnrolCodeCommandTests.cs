namespace Bazaar.Server.DeviceEnrolment.Postgres.Tests;

/// <summary>The printing and exit codes of <c>enrol-code</c>, without a database.</summary>
public sealed class EnrolCodeCommandTests
{
    private sealed class Fixed(EnrolCodeResult result) : IEnrolCodeService
    {
        public Task<EnrolCodeResult> IssueFirstDeviceCodeAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult(result);
    }

    private static async Task<(int Exit, string Text)> RunAsync(EnrolCodeResult result)
    {
        var writer = new StringWriter();
        var exit = await EnrolCodeCommand.RunAsync(new Fixed(result), writer, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);
        return (exit, writer.ToString());
    }

    [Fact]
    public async Task Issued_prints_the_code_once_and_exits_zero()
    {
        var (exit, text) = await RunAsync(new EnrolCodeResult(EnrolCodeStatus.Issued, "ABCDEFGHJK", DateTimeOffset.UnixEpoch.AddMinutes(15)));

        Assert.Equal(0, exit);
        Assert.Contains("ABCDEFGHJK", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EnrolCodeStatus.NoOwner)]
    [InlineData(EnrolCodeStatus.AlreadyEnrolled)]
    public async Task Refusals_exit_one_and_print_no_code(EnrolCodeStatus status)
    {
        var (exit, text) = await RunAsync(new EnrolCodeResult(status));

        Assert.Equal(1, exit);
        Assert.StartsWith("Refused", text, StringComparison.Ordinal);
    }
}
