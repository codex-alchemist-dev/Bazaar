using Cdax.Telemetry.Consent;

namespace Bazaar.Client.Windows.Tests;

public sealed class WindowsCrashCaptureTests : IDisposable
{
    /// <summary>A GitHub token shaped value. Generated for the test; it is not a credential.</summary>
    private const string _fakeToken = "ghp" + "_" + "A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-windows-crash-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }

    [Fact]
    public void The_head_composes_capture_with_ask_consent_and_queues_an_unhandled_exception()
    {
        using var capture = WindowsCrashCapture.Start(_dir);

        capture.Hooks.OnUnhandledException(null, new UnhandledExceptionEventArgs(Thrown(new InvalidOperationException("boom")), isTerminating: true));
        capture.Hooks.FlushPending();

        var report = Assert.Single(capture.Queue.List()).Report;
        Assert.Equal("windows", report.Client.Kind);
        Assert.Equal("ask", report.Consent.Mode);
        Assert.Equal("desktop", report.Device.DeviceClass);
        Assert.True(File.Exists(Path.Combine(_dir, "crash", "crash.sentinel")));
    }

    [Fact]
    public void Redaction_runs_before_the_report_is_queued()
    {
        using var capture = WindowsCrashCapture.Start(_dir);

        capture.Hooks.Report(Thrown(new InvalidOperationException("token " + _fakeToken)), "BZ-GC-0042");
        capture.Hooks.FlushPending();

        Assert.DoesNotContain(_fakeToken, Assert.Single(capture.Queue.List()).Report.Error.Message);
        foreach (var file in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(_fakeToken, File.ReadAllText(file));
        }
    }

    [Fact]
    public void Off_mode_queues_nothing()
    {
        using var capture = WindowsCrashCapture.Start(_dir, () => new ConsentSettings { Mode = ConsentMode.Off });

        capture.Hooks.OnUnhandledException(null, new UnhandledExceptionEventArgs(Thrown(new InvalidOperationException("boom")), isTerminating: true));
        capture.Hooks.FlushPending();

        Assert.Empty(capture.Queue.List());
    }

    [Fact]
    public void Disposing_is_a_clean_exit_and_removes_the_sentinel()
    {
        var capture = WindowsCrashCapture.Start(_dir);
        capture.Dispose();

        Assert.False(File.Exists(Path.Combine(_dir, "crash", "crash.sentinel")));
    }
}
