using Bazaar.Admin.Composition;
using Bazaar.Client.Tui.Dashboard;
using Bazaar.Client.Tui.Host;
using Bazaar.Client.Tui.Tests;
using Bazaar.Server.OpsPorts;
using Bazaar.Server.Setup.Host;
using Cdax.Setup;

namespace Bazaar.Client.Tui.InstallerHost.Tests;

/// <summary>The installer program's command line over fake wiring: the real wizard runs on the plain path, and the owner check decides first.</summary>
public sealed class TuiInstallerHostCommandLineTests
{
    private static readonly IReadOnlyDictionary<string, string?> _noVariables = new Dictionary<string, string?>(StringComparer.Ordinal);

    // The answers of the plain wizard's default-heavy path (the same list the installer tests use); the last "" declines to apply.
    private static readonly string[] _wizardAnswers =
    [
        "Example Studio", "", "Owner", "", "dpapi", "dpapi:C:\\ProgramData\\Bazaar\\kek.bin", "", "",
        "https://anchor.example.invalid/bazaar-audit", "file:/mnt/backup/bazaar", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
    ];

    private static TerminalEnvironment KeyTerminal(params string[] arguments) => new(false, false, null, "xterm", arguments);

    private static TuiInstallerHostEnvironment Host(
        ITerminal terminal,
        FakeInstallerWiring wiring,
        TerminalEnvironment environment,
        StringWriter output,
        StringWriter error,
        string input = "") =>
        new(terminal, new StringReader(input), output, error, environment, _noVariables, wiring);

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public async Task Help_prints_the_usage_and_exits_zero_without_touching_the_database_or_the_wizard(string argument)
    {
        var wiring = new FakeInstallerWiring(ownerExists: false);
        var output = new StringWriter();

        var code = await TuiInstallerHostCommandLine.RunAsync([argument], Host(new ScriptedTerminal(), wiring, KeyTerminal(), output, new StringWriter()));

        Assert.Equal(TuiInstallerHostCommandLine.Ok, code);
        Assert.Contains("bazaar-tui-installer [--plain", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, wiring.OwnerChecks + wiring.InstallOpened);
    }

    [Theory]
    [InlineData("frobnicate")]
    [InlineData("--nope")]
    [InlineData("install")]
    [InlineData("ops")]
    public async Task An_unknown_argument_exits_two_with_the_usage_on_stderr(string argument)
    {
        var error = new StringWriter();
        var wiring = new FakeInstallerWiring(ownerExists: false);

        var code = await TuiInstallerHostCommandLine.RunAsync([argument], Host(new ScriptedTerminal(), wiring, KeyTerminal(), new StringWriter(), error));

        Assert.Equal(TuiInstallerHostCommandLine.UsageError, code);
        Assert.Contains($"Unknown argument '{argument}'", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("bazaar-tui-installer [--plain", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, wiring.InstallOpened);
    }

    [Fact]
    public async Task When_an_owner_already_exists_it_says_setup_is_complete_exits_four_and_runs_no_wizard()
    {
        var wiring = new FakeInstallerWiring(ownerExists: true);
        var error = new StringWriter();

        var code = await TuiInstallerHostCommandLine.RunAsync(["--plain"], Host(new ScriptedTerminal(), wiring, KeyTerminal("--plain"), new StringWriter(), error));

        Assert.Equal(TuiInstallerHostCommandLine.AlreadySetUp, code);
        Assert.Contains("Setup is complete", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("bazaar-tui", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, wiring.InstallOpened);
    }

    [Fact]
    public async Task The_real_wizard_runs_on_the_plain_path_when_no_owner_exists_and_closes_the_database()
    {
        var wiring = new FakeInstallerWiring(ownerExists: false);
        var terminal = new ScriptedTerminal();
        var answers = string.Join('\n', _wizardAnswers) + "\n";
        var output = new StringWriter();

        var code = await TuiInstallerHostCommandLine.RunAsync(["--plain"], Host(terminal, wiring, KeyTerminal("--plain"), output, new StringWriter(), answers));

        Assert.Equal(1, wiring.InstallOpened);
        Assert.True(wiring.InstallDisposed);
        Assert.True((output.ToString() + terminal.Output).Contains("Plan hash", StringComparison.Ordinal), output.ToString().Replace("\n", " ¶ "));
        Assert.Equal((int)SetupExitCode.Ok, code);
    }

    [Fact]
    public async Task When_the_database_cannot_be_reached_the_wizard_still_runs_and_its_gate_decides()
    {
        var wiring = new FakeInstallerWiring(ownerExists: null);
        var answers = string.Join('\n', _wizardAnswers) + "\n";

        var code = await TuiInstallerHostCommandLine.RunAsync(["--plain"], Host(new ScriptedTerminal(), wiring, KeyTerminal("--plain"), new StringWriter(), new StringWriter(), answers));

        Assert.Equal(1, wiring.InstallOpened);
        Assert.Equal((int)SetupExitCode.Ok, code);
    }

    [Fact]
    public async Task A_failing_owner_check_is_reported_by_type_only_and_the_wizard_still_runs()
    {
        var wiring = new FakeInstallerWiring(ownerExists: null, ownerFailure: new InvalidOperationException("Password=secret"));
        var error = new StringWriter();
        var answers = string.Join('\n', _wizardAnswers) + "\n";

        await TuiInstallerHostCommandLine.RunAsync(["--plain"], Host(new ScriptedTerminal(), wiring, KeyTerminal("--plain"), new StringWriter(), error, answers));

        Assert.Contains("(InvalidOperationException)", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, wiring.InstallOpened);
    }

    [Fact]
    public void The_manifest_names_the_program_and_the_setup_module_it_needs()
    {
        var manifest = TuiInstallerHostManifest.Definition;

        Assert.Equal("tui-installer-host", manifest.Id);
        Assert.Contains("feature:server-tui-installer", manifest.Provides);
        Assert.Contains("setup", manifest.DependsOn);
    }

    [Fact]
    public void The_program_has_no_direct_reference_to_bazaar_server_or_client_core()
    {
        var project = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Bazaar.Client.Tui.InstallerHost", "Bazaar.Client.Tui.InstallerHost.csproj");
        var text = File.ReadAllText(project);

        Assert.DoesNotContain("Bazaar.Server\\Bazaar.Server.csproj", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Bazaar.Client.Core", text, StringComparison.Ordinal);
    }

    /// <summary>The wiring a test hands the installer: the owner check's answer (null when the database cannot be reached) and whether the install was opened and disposed.</summary>
    private sealed class FakeInstallerWiring(bool? ownerExists, Exception? ownerFailure = null) : ITuiInstallerHostWiring
    {
        public int OwnerChecks { get; private set; }

        public int InstallOpened { get; private set; }

        public bool InstallDisposed { get; private set; }

        public Task<OpsWiring?> OpenOwnerCheckAsync(IReadOnlyDictionary<string, string?> variables, CancellationToken ct)
        {
            OwnerChecks++;
            if (ownerFailure is not null)
            {
                throw ownerFailure;
            }

            if (ownerExists is not { } exists)
            {
                return Task.FromResult<OpsWiring?>(null);
            }

            // Only the owner check is used here, so the sign-in and the ports are not needed.
            return Task.FromResult<OpsWiring?>(new OpsWiring(new OpsPorts(), null!, null!, _ => Task.FromResult(exists)));
        }

        public Task<InstallWiring> OpenInstallAsync(IReadOnlyDictionary<string, string?> variables, CancellationToken ct)
        {
            InstallOpened++;
            return Task.FromResult(new InstallWiring(PostgresApplyGate.Closed, new Disposed(() => InstallDisposed = true)));
        }

        private sealed class Disposed(Action action) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                action();
                return ValueTask.CompletedTask;
            }
        }
    }
}
