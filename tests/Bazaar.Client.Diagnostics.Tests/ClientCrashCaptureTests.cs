using Cdax.Telemetry.Consent;

namespace Bazaar.Client.Diagnostics.Tests;

public class ClientCrashCaptureTests : IDisposable
{
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>A GitHub token shaped value. Generated for the test; it is not a credential.</summary>
    private const string _fakeToken = "ghp" + "_" + "A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8";

    private readonly TempDirectory _root = new();
    private readonly TestClock _clock = new(_start);

    public void Dispose()
    {
        _root.Dispose();
        GC.SuppressFinalize(this);
    }

    private ClientCrashCapture Start(Func<ConsentSettings>? consent = null, string kind = "linux") =>
        ClientCrashCapture.Start(new ClientCrashOptions(
            _root.Path,
            kind,
            new CrashDeviceProfile(kind, "16-32 GiB", 1.0, "desktop", "open", "en-GB"),
            Consent: consent,
            Time: _clock,
            AppVersion: "0.1.0+a1b2c3d"));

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
    public void Default_consent_is_ask_and_the_report_says_so()
    {
        using var capture = Start();

        capture.Hooks.OnUnhandledException(null, new UnhandledExceptionEventArgs(Thrown(new InvalidOperationException("boom")), isTerminating: true));
        capture.Hooks.FlushPending();

        var report = Assert.Single(capture.Queue.List()).Report;
        Assert.Equal("ask", report.Consent.Mode);
        Assert.Equal("off", report.Consent.Screenshot);
        Assert.Equal("linux", report.Client.Kind);
    }

    [Fact]
    public void Unhandled_exception_is_captured_into_the_queue()
    {
        using var capture = Start();

        capture.Hooks.OnUnhandledException(null, new UnhandledExceptionEventArgs(Thrown(new InvalidOperationException("render failed")), isTerminating: true));
        capture.Hooks.FlushPending();

        var report = Assert.Single(capture.Queue.List()).Report;
        Assert.Equal("System.InvalidOperationException", report.Error.Type);
        Assert.Equal("pass", report.Redaction.ResidualScan);
    }

    [Fact]
    public void Redaction_runs_before_the_report_is_queued()
    {
        using var capture = Start();

        capture.Hooks.Report(Thrown(new InvalidOperationException("token " + _fakeToken + " rejected")), "BZ-GC-0042");
        capture.Hooks.FlushPending();

        var files = Directory.GetFiles(_root.Sub("crash"), "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            Assert.DoesNotContain(_fakeToken, File.ReadAllText(file));
        }

        Assert.DoesNotContain(_fakeToken, Assert.Single(capture.Queue.List()).Report.Error.Message);
    }

    [Fact]
    public void Off_mode_captures_and_queues_nothing()
    {
        using var capture = Start(() => new ConsentSettings { Mode = ConsentMode.Off });

        capture.Hooks.OnUnhandledException(null, new UnhandledExceptionEventArgs(Thrown(new InvalidOperationException("boom")), isTerminating: true));
        capture.Hooks.FlushPending();

        Assert.Empty(capture.Queue.List());
    }

    [Fact]
    public void The_sentinel_is_written_at_start_and_cleared_on_dispose()
    {
        var sentinel = Path.Combine(_root.Path, "crash", CrashSentinel.FileName);

        var capture = Start();
        Assert.True(File.Exists(sentinel));

        capture.Dispose();
        Assert.False(File.Exists(sentinel));
    }

    [Fact]
    public void Disarm_and_arm_remove_and_restore_the_sentinel()
    {
        var sentinel = Path.Combine(_root.Path, "crash", CrashSentinel.FileName);
        using var capture = Start();

        capture.Disarm();
        Assert.False(File.Exists(sentinel));

        capture.Arm();
        Assert.True(File.Exists(sentinel));
    }

    [Fact]
    public void A_crash_on_the_last_run_queues_a_minimal_report_on_the_next_start()
    {
        var sentinel = Path.Combine(_root.Path, "crash", CrashSentinel.FileName);
        var crashed = Start();
        var saved = File.ReadAllText(sentinel);
        crashed.Dispose();
        // Put back what the dead process left behind.
        File.WriteAllText(sentinel, saved);

        using var next = Start();

        var report = Assert.Single(next.Queue.List()).Report;
        Assert.Equal(CrashSentinel.UncleanExitReason, report.Error.Message);
        Assert.Equal("ask", report.Consent.Mode);
    }

    [Fact]
    public void The_install_id_is_random_and_stable_across_starts()
    {
        Guid first;
        using (var capture = Start())
        {
            first = capture.Context.InstallId;
        }

        using var again = Start();

        Assert.NotEqual(Guid.Empty, first);
        Assert.Equal(first, again.Context.InstallId);
    }

    [Theory]
    [InlineData(1L, "<2 GiB")]
    [InlineData(3L, "2-4 GiB")]
    [InlineData(6L, "4-8 GiB")]
    [InlineData(12L, "8-16 GiB")]
    [InlineData(24L, "16-32 GiB")]
    [InlineData(64L, ">=32 GiB")]
    public void The_memory_is_bucketed(long gib, string expected) =>
        Assert.Equal(expected, ClientCrashCapture.RamBucket(gib * 1024 * 1024 * 1024));
}
