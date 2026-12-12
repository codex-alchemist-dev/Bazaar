using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Identity.Kek.Tests;

/// <summary>The start log says where the host KEK comes from, and warns when it is the Development data-root key (doc 63 section 8).</summary>
public sealed class KekHostOptionsLoggerTests
{
    private sealed class CapturingLogger : ILogger<KekHostOptionsLogger>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        bool ILogger.IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static async Task<CapturingLogger> StartAsync(string? bootRoot, string? kekReference)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [KekComponent.BootRootKey] = bootRoot })
            .Build();
        var options = Options.Create(new KekHostOptions { KekReference = kekReference });
        var log = new CapturingLogger();
        await new KekHostOptionsLogger(options, configuration, log).StartAsync(CancellationToken.None);
        return log;
    }

    [Fact]
    public async Task An_install_with_a_boot_root_logs_the_state_without_a_warning()
    {
        var log = await StartAsync(bootRoot: "/boot/bazaar", kekReference: "file:/boot/bazaar/keys/kek.bin");

        var line = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains("KekReferenceConfigured=True", line.Message, StringComparison.Ordinal);
        Assert.Contains("BootRootConfigured=True", line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("file:/boot", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_boot_root_the_log_says_the_kek_is_the_development_data_root_key_and_warns()
    {
        var log = await StartAsync(bootRoot: null, kekReference: null);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("KekReferenceConfigured=False", StringComparison.Ordinal));
        var warning = Assert.Single(log.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("Development opt-out", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Bazaar:Host:BootRoot", warning.Message, StringComparison.Ordinal);
    }
}
