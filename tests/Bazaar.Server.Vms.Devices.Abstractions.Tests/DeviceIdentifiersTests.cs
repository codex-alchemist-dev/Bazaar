using Bazaar.Server.Vms.Devices;

namespace Bazaar.Server.Vms.Devices.Abstractions.Tests;

public sealed class DeviceIdentifiersTests
{
    [Theory]
    [InlineData("com.example.app")]
    [InlineData("A.b_1")]
    public void AppId_accepts_dotted_ids(string value) => Assert.Equal(value, DeviceIdentifiers.AppId(value));

    [Theory]
    [InlineData("single")]
    [InlineData("com.1bad")]
    [InlineData("com.example;rm -rf")]
    [InlineData("com..x")]
    public void AppId_rejects_bad_ids(string value) => Assert.Throws<ArgumentException>(() => DeviceIdentifiers.AppId(value));

    [Theory]
    [InlineData("pixel_8")]
    public void Name_accepts_lowercase(string value) => Assert.Equal(value, DeviceIdentifiers.Name(value));

    [Theory]
    [InlineData("Pixel")]
    [InlineData("a b")]
    [InlineData("1abc")]
    public void Name_rejects_bad_names(string value) => Assert.Throws<ArgumentException>(() => DeviceIdentifiers.Name(value));

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("a/../b")]
    [InlineData("a//b")]
    [InlineData("a\\b")]
    [InlineData("a/./b")]
    [InlineData("")]
    public void WorkspaceRelativePath_rejects_escapes(string value) =>
        Assert.Throws<ArgumentException>(() => DeviceIdentifiers.WorkspaceRelativePath(value));

    [Fact]
    public void WorkspaceRelativePath_accepts_relative() =>
        Assert.Equal("build/app.apk", DeviceIdentifiers.WorkspaceRelativePath("build/app.apk"));

    [Fact]
    public void InputText_rejects_control_and_oversize()
    {
        Assert.Throws<ArgumentException>(() => DeviceIdentifiers.InputText("a\nb"));
        Assert.Throws<ArgumentException>(() => DeviceIdentifiers.InputText(new string('x', 513)));
        Assert.Throws<ArgumentException>(() => DeviceIdentifiers.InputText(""));
        Assert.Equal("hello", DeviceIdentifiers.InputText("hello"));
    }
}
