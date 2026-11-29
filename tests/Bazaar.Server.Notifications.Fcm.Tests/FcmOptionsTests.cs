namespace Bazaar.Server.Notifications.Fcm.Tests;

public sealed class FcmOptionsTests : IDisposable
{
    private readonly TestServiceAccount _account = new();

    public void Dispose() => _account.Dispose();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_project_id_names_the_setting(string? projectId)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => FcmOptions.Validate(new FcmOptions(projectId, _account.Path)));

        Assert.Contains("Bazaar:Push:Fcm:ProjectId", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_service_account_file_names_the_setting(string? file)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => FcmOptions.Validate(new FcmOptions("test-project", file)));

        Assert.Contains("Bazaar:Push:Fcm:ServiceAccountFile", ex.Message);
    }

    [Fact]
    public void Missing_service_account_file_names_the_path_and_the_setting()
    {
        var missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");

        var ex = Assert.Throws<InvalidOperationException>(() => FcmOptions.Validate(new FcmOptions("test-project", missing)));

        Assert.Contains(missing, ex.Message);
        Assert.Contains("Bazaar:Push:Fcm:ServiceAccountFile", ex.Message);
    }

    [Fact]
    public void Valid_options_pass()
    {
        FcmOptions.Validate(_account.Options());
    }

    [Fact]
    public void Null_options_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => FcmOptions.Validate(null!));
    }
}
