namespace Bazaar.Guest.Agent.Tests.Adversarial;

/// <summary>
/// <c>--nonce-wait-seconds</c>: the agent may start before the host has written the nonce file. The clock is virtual, so a wait never really sleeps.
/// </summary>
public sealed class NonceWaitTests
{
    private static GuestAgentOptions Parse(StringWriter? log, EnvironmentStub env, params string[] extra)
    {
        string[] common = ["--vm-id", "vm-1", "--root", Path.GetTempPath()];
        return GuestAgentOptions.Parse([.. common, .. extra], env, log ?? new StringWriter());
    }

    [Fact]
    public async Task A_file_that_appears_late_is_read_and_deleted()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        var clock = new VirtualClock(n =>
        {
            if (n == 3)
            {
                File.WriteAllText(file, "late-secret\n");
            }
        });

        var options = await Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", "5")
            .ResolveNonceAsync(clock, new StringWriter(), TestContext.Current.CancellationToken);

        Assert.Equal("late-secret", options.Nonce);
        Assert.Equal(3, clock.Delays);
        Assert.False(File.Exists(file));
        Assert.Null(options.PendingNonceFile);
    }

    [Fact]
    public async Task An_empty_file_is_retried_until_the_host_writes_the_nonce()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        var stillThereWhileEmpty = false;
        var clock = new VirtualClock(n =>
        {
            switch (n)
            {
                case 1:
                    File.WriteAllText(file, string.Empty);
                    break;
                case 2:
                    File.WriteAllText(file, "\n");
                    break;
                case 3:
                    // Still empty after a trim: the agent must not have taken or deleted it.
                    stillThereWhileEmpty = File.Exists(file);
                    File.WriteAllText(file, "abc\n");
                    break;
            }
        });

        var options = await Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", "5")
            .ResolveNonceAsync(clock, new StringWriter(), TestContext.Current.CancellationToken);

        Assert.True(stillThereWhileEmpty);
        Assert.Equal("abc", options.Nonce);
        Assert.Equal(3, clock.Delays);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_file_that_never_appears_fails_at_the_deadline_with_no_content_in_the_message()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        var clock = new VirtualClock();
        var options = Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", "2");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => options.ResolveNonceAsync(clock, new StringWriter(), TestContext.Current.CancellationToken));

        Assert.Contains("did not get a nonce within 2 seconds", ex.Message, StringComparison.Ordinal);
        Assert.Contains(file, ex.Message, StringComparison.Ordinal);
        Assert.Equal(8, clock.Delays);
    }

    [Fact]
    public async Task A_file_that_stays_empty_is_refused_at_the_deadline_and_not_deleted()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        await File.WriteAllTextAsync(file, "\r\n", TestContext.Current.CancellationToken);
        var clock = new VirtualClock();
        var options = Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", "1");

        await Assert.ThrowsAsync<ArgumentException>(() => options.ResolveNonceAsync(clock, new StringWriter(), TestContext.Current.CancellationToken));

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Parsing_defers_the_file_and_reads_nothing_until_it_is_resolved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bazaar-guest-wait-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "nonce");
            File.WriteAllText(file, "kept\n");

            var options = Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", "5");

            Assert.Equal(string.Empty, options.Nonce);
            Assert.Equal(file, options.PendingNonceFile);
            Assert.Equal(TimeSpan.FromSeconds(5), options.NonceWait);
            Assert.True(File.Exists(file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task A_file_that_already_exists_is_accepted_without_waiting()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        await File.WriteAllTextAsync(file, "now\n", TestContext.Current.CancellationToken);
        var clock = new VirtualClock();

        var options = await Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", "5")
            .ResolveNonceAsync(clock, new StringWriter(), TestContext.Current.CancellationToken);

        Assert.Equal("now", options.Nonce);
        Assert.Equal(0, clock.Delays);
    }

    [Fact]
    public void A_wait_without_a_nonce_file_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Parse(null, new EnvironmentStub(), "--nonce", "x", "--nonce-wait-seconds", "5"));
    }

    [Fact]
    public void A_wait_with_the_environment_source_is_refused_and_the_variable_is_still_cleared()
    {
        var env = new EnvironmentStub { Value = "from-env" };

        Assert.Throws<ArgumentException>(() => Parse(null, env, "--nonce-wait-seconds", "5"));
        Assert.Null(env.Value);
    }

    [Fact]
    public async Task A_wait_plus_a_second_nonce_source_is_refused_and_the_file_is_not_consumed()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        await File.WriteAllTextAsync(file, "f\n", TestContext.Current.CancellationToken);
        var env = new EnvironmentStub { Value = "e" };

        Assert.Throws<ArgumentException>(() => Parse(null, env, "--nonce-file", file, "--nonce-wait-seconds", "5"));

        Assert.Null(env.Value);
        Assert.True(File.Exists(file));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("3601")]
    [InlineData("abc")]
    [InlineData("+5")]
    [InlineData("1.5")]
    [InlineData("")]
    public async Task An_out_of_range_or_malformed_wait_is_refused(string value)
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        await File.WriteAllTextAsync(file, "f\n", TestContext.Current.CancellationToken);

        Assert.Throws<ArgumentException>(() => Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", value));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("3600")]
    public async Task The_bounds_are_accepted(string value)
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        await File.WriteAllTextAsync(file, "f\n", TestContext.Current.CancellationToken);

        var options = Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", value);

        Assert.Equal(TimeSpan.FromSeconds(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)), options.NonceWait);
    }

    [Fact]
    public async Task Without_the_option_a_missing_file_still_fails_at_once()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "absent");

        Assert.Throws<ArgumentException>(() => Parse(null, new EnvironmentStub(), "--nonce-file", file));
    }

    [Fact]
    public async Task Without_the_option_the_nonce_file_is_read_at_once_as_before()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        await File.WriteAllTextAsync(file, "x\n", TestContext.Current.CancellationToken);

        var options = Parse(null, new EnvironmentStub(), "--nonce-file", file);

        Assert.Equal("x", options.Nonce);
        Assert.Equal(TimeSpan.Zero, options.NonceWait);
        Assert.Null(options.PendingNonceFile);
    }

    [Fact]
    public async Task A_guest_agent_refuses_options_whose_nonce_is_not_resolved()
    {
        await using var dir = new TempRoot();
        var file = Path.Combine(dir.Root, "nonce");
        var options = Parse(null, new EnvironmentStub(), "--nonce-file", file, "--nonce-wait-seconds", "5");

        Assert.Throws<ArgumentException>(() => new GuestAgent(options, new StreamGuestTransport(Stream.Null, Stream.Null)));
    }

    [Collection(ProcessEnvironmentGroup.Name)]
    public sealed class ProcessEnvironment
    {
        [Fact]
        public async Task The_public_sync_parse_refuses_a_wait_and_the_async_parse_resolves_it()
        {
            await using var dir = new TempRoot();
            var file = Path.Combine(dir.Root, "nonce");
            await File.WriteAllTextAsync(file, "async-value\n", TestContext.Current.CancellationToken);
            string[] args = ["--vm-id", "vm-1", "--root", Path.GetTempPath(), "--nonce-file", file, "--nonce-wait-seconds", "1"];

            Assert.Throws<ArgumentException>(() => GuestAgentOptions.Parse(args));

            var options = await GuestAgentOptions.ParseAsync(args, TestContext.Current.CancellationToken);

            Assert.Equal("async-value", options.Nonce);
            Assert.False(File.Exists(file));
        }
    }

    /// <summary>A clock whose delays take no time. Each delay moves the clock on, runs <c>onDelay</c> with the delay number, then completes.</summary>
    private sealed class VirtualClock : TimeProvider
    {
        private readonly Action<int>? _onDelay;
        private DateTimeOffset _now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

        public VirtualClock(Action<int>? onDelay = null)
        {
            _onDelay = onDelay;
        }

        public int Delays { get; private set; }

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _now += dueTime;
            Delays++;
            _onDelay?.Invoke(Delays);
            _ = Task.Run(() => callback(state));
            return new CompletedTimer();
        }

        private sealed class CompletedTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class EnvironmentStub : INonceEnvironment
    {
        public string? Value { get; set; }

        public string? Take(string name)
        {
            var value = Value;
            Value = null;
            return value;
        }
    }
}
