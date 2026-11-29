using Bazaar.Server.Notifications.Fcm;

namespace Bazaar.Server.Notifications.Fcm.Tests;

/// <summary>The service-account file holds a private key, so a group- or world-readable file must be refused at startup.</summary>
public sealed class FcmSecretFileTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fcm-sa-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    [Fact]
    public void A_file_readable_by_others_is_refused()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // POSIX permission bits only.
        }

        File.WriteAllText(_path, "{}");
        File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var ex = Assert.Throws<InvalidOperationException>(() => FcmOptions.Validate(new FcmOptions("proj", _path)));

        Assert.Contains("chmod 600", ex.Message);
        Assert.DoesNotContain("{}", ex.Message);
    }

    [Fact]
    public void An_owner_only_file_passes_validation()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // POSIX permission bits only.
        }

        File.WriteAllText(_path, "{}");
        File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        FcmOptions.Validate(new FcmOptions("proj", _path));
    }
}
