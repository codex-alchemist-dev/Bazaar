using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// The Windows confined command launcher (doc 48 section 2.1 "Command runner profile", PROPOSED; proved by spike S-CONFINED). A dedicated local
/// user, a write-restricted token, a kill-on-close job on a private desktop, and a Windows Filtering Platform filter keyed on the user's SID that
/// allows no network (or loopback to one host proxy port). <see cref="Tested"/> is true only after a start-up self-probe proved, with positive controls,
/// that a write outside the work directory fails and that every other destination is refused; with the filter or the restriction removed the same
/// probe reports untested and nothing starts. There is no unconfined fallback. The enforcement report states every limit the spike found.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsConfinedLauncher : IConfinedCommandLauncher, IDisposable
{
    /// <summary>The provider kind recorded in the enforcement report.</summary>
    public const string Kind = "windows_confined_user";

    private readonly ConfinedWindowsOptions _options;
    private readonly object _gate = new();
    private readonly HashSet<string> _grantedDirectories = new(StringComparer.OrdinalIgnoreCase);
    private bool _initialized;
    private bool _disposed;
    private bool _tested;
    private string? _untestedReason;
    private ConfinementVerdict? _verdict;
    private LocalUser? _user;
    private WfpSession? _wfp;
    private SecurityIdentifier? _workSid;
    private StubLaunch? _launch;
    private string _controlRoot = string.Empty;
    private string _dotnetHost = string.Empty;
    private string _stubDll = string.Empty;
    private string _scratch = string.Empty;

    /// <summary>Creates the launcher. Nothing is created on the OS until <see cref="Tested"/> or <see cref="RunAsync"/> is first used.</summary>
    public WindowsConfinedLauncher(ConfinedWindowsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <inheritdoc />
    public string ProviderKind => Kind;

    /// <inheritdoc />
    public bool NetworkEnabled => _options.ProxyPort > 0;

    /// <inheritdoc />
    public bool Tested
    {
        get
        {
            EnsureInitialized();
            return _tested;
        }
    }

    /// <inheritdoc />
    public string? UntestedReason
    {
        get
        {
            EnsureInitialized();
            return _untestedReason;
        }
    }

    /// <inheritdoc />
    public EnforcementReport GetEnforcementReport(string instanceKind)
    {
        EnsureInitialized();
        return _verdict is { } verdict && string.Equals(verdict.Report.InstanceKind, instanceKind, StringComparison.Ordinal)
            ? verdict.Report
            : ConfinementProbeRules.Evaluate(Kind, instanceKind, _lastProbes ?? EmptyProbes()).Report;
    }

    private ConfinementProbeSet? _lastProbes;

    /// <inheritdoc />
    public Task<ProcessResult> RunAsync(ConfinedCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Task.Run(() => RunCore(command, ct), ct);
    }

    /// <summary>Removes the filter, the dedicated user (ending anything still running as it), the access rules it granted and its scratch folders. Idempotent.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            TearDown();
        }
    }

    private static ConfinementProbeSet EmptyProbes() => new([], [], [], ProxyConfigured: false);

    private ProcessResult RunCore(ConfinedCommand command, CancellationToken ct)
    {
        if (!Tested || _launch is null || _user is null)
        {
            throw new InvalidOperationException($"Windows confined launcher is not tested on this host: {UntestedReason}");
        }

        var work = Path.GetFullPath(command.WorkingDirectory);
        if (!Directory.Exists(work))
        {
            throw new DirectoryNotFoundException($"The working directory '{work}' does not exist.");
        }

        EnsureWorkAccess(work);
        var exe = Resolve(command.Executable);
        var environment = BuildEnvironment(command.Environment);
        var line = CommandLineQuoter.Build(exe, command.Arguments);
        var result = _launch.Run(new StubRun(line, work, !_options.SabotageNoRestriction, command.Timeout, environment), ct);
        if (result.StubFailure is not null)
        {
            // A start that failed is an error, never a command result: the gate must not read it as a build exit code.
            throw new InvalidOperationException("The confined command could not be started: " + result.StubFailure);
        }

        return new ProcessResult(result.ExitCode ?? -1, result.TimedOut, result.Output);
    }

    private void EnsureWorkAccess(string work)
    {
        lock (_gate)
        {
            if (!_grantedDirectories.Add(work))
            {
                return;
            }

            // Modify for the user and the per-run restricting SID (both are checked for a write), and for the server so it can delete what the command made.
            using var me = WindowsIdentity.GetCurrent();
            AclHelper.GrantModify(work, _user!.Sid, _workSid!, me.User!);
        }
    }

    private string Resolve(string executable)
    {
        if (Path.IsPathRooted(executable))
        {
            return File.Exists(executable) ? executable : throw new FileNotFoundException($"The executable '{executable}' does not exist.");
        }

        var candidates = SearchDirectories();
        foreach (var dir in candidates)
        {
            foreach (var name in new[] { executable, executable + ".exe" })
            {
                var path = Path.Combine(dir, name);
                if (File.Exists(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    return path;
                }
            }
        }

        throw new FileNotFoundException($"The executable '{executable}' is not on the confined search path ({string.Join(';', candidates)}). Add its folder to {ConfinedWindowsOptions.SectionName}:ToolDirectories.");
    }

    private List<string> SearchDirectories()
    {
        var dirs = new List<string>(_options.ToolDirectories);
        dirs.Add(Path.GetDirectoryName(_dotnetHost)!);
        dirs.Add(Environment.SystemDirectory);
        dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        return dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private Dictionary<string, string> BuildEnvironment(IReadOnlyDictionary<string, string>? caller)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = system,
            ["windir"] = system,
            ["ComSpec"] = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ["PATH"] = string.Join(';', SearchDirectories()),
            ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
            ["TEMP"] = _scratch,
            ["TMP"] = _scratch,
            ["USERPROFILE"] = _scratch,
            ["APPDATA"] = _scratch,
            ["LOCALAPPDATA"] = _scratch,
            ["HOME"] = _scratch,
            ["ProgramData"] = _scratch,
            ["DOTNET_CLI_HOME"] = _scratch,
            ["DOTNET_ROOT"] = Path.GetDirectoryName(_dotnetHost)!,
            ["DOTNET_NOLOGO"] = "1",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1",
            ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0",
            ["DOTNET_EnableDiagnostics"] = "0",
            ["MSBUILDDISABLENODEREUSE"] = "1",
            ["UseSharedCompilation"] = "false",
            ["NUMBER_OF_PROCESSORS"] = Environment.ProcessorCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["PROCESSOR_ARCHITECTURE"] = RuntimeArchitecture(),
        };
        foreach (var (key, value) in _options.Environment)
        {
            env[key] = value;
        }

        if (caller is not null)
        {
            foreach (var (key, value) in caller)
            {
                env[key] = value;
            }
        }

        return env;
    }

    private static string RuntimeArchitecture() => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.Arm64 => "ARM64",
        System.Runtime.InteropServices.Architecture.X86 => "x86",
        _ => "AMD64",
    };

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        lock (_gate)
        {
            if (_initialized || _disposed)
            {
                return;
            }

            try
            {
                Initialize();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Fail closed: any surprise during start-up is an untested launcher, with the reason, never a half-built one.
                _tested = false;
                _untestedReason = $"start-up failed: {e.GetType().Name}: {e.Message}".ReplaceLineEndings(" ");
                TearDown();
            }
            finally
            {
                _initialized = true;
            }
        }
    }

    private void Initialize()
    {
        if (!OperatingSystem.IsWindows())
        {
            _untestedReason = "the Windows confined launcher runs on Windows only";
            return;
        }

        using (var me = WindowsIdentity.GetCurrent())
        {
            if (!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator))
            {
                _untestedReason = "the server is not elevated: creating the dedicated user and installing the filter needs administrator rights (installer step, owner approval)";
                return;
            }
        }

        _controlRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(_options.ControlRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Bazaar", "verification-confined")
            : _options.ControlRoot);
        _ = Directory.CreateDirectory(_controlRoot);
        _dotnetHost = ResolveDotnetHost();
        _ = LocalUser.DeleteStale();
        DeleteStaleDirectories();

        _user = LocalUser.Create();
        _workSid = new SecurityIdentifier($"S-1-5-117-{Random.Shared.Next(1000, 999999)}-{Random.Shared.Next(1000, 999999)}");
        using var identity = WindowsIdentity.GetCurrent();

        // The stub is copied to a folder the dedicated user can read, so the application folder's access list is never touched.
        var stubDirectory = Path.Combine(_controlRoot, "stub-" + _user.Name);
        CopyStub(stubDirectory);
        AclHelper.GrantRead(stubDirectory, _user.Sid);
        _stubDll = Path.Combine(stubDirectory, "Bazaar.Server.Verification.Confined.Windows.Stub.dll");

        _scratch = Path.Combine(_controlRoot, "scratch-" + _user.Name);
        _ = Directory.CreateDirectory(_scratch);
        AclHelper.GrantModify(_scratch, _user.Sid, _workSid, identity.User!);

        foreach (var dir in _options.ToolDirectories.Concat(_options.ReadableDirectories))
        {
            GrantReadIfNeeded(dir);
        }

        if (!_options.SabotageNoFilter)
        {
            _wfp = new WfpSession(_user.Sid);
            _wfp.InstallEgressPolicy(_options.ProxyPort);
        }

        _launch = new StubLaunch(_options, _user, _workSid, _controlRoot, _dotnetHost, _stubDll);
        var probes = new SelfProbe(this).Run();
        _lastProbes = probes;
        _verdict = ConfinementProbeRules.Evaluate(Kind, ConfinedRunnerInstanceKind, probes);
        _tested = _verdict.Tested;
        _untestedReason = _tested ? null : string.Join("; ", _verdict.Reasons);
        if (!_tested)
        {
            TearDown();
        }
    }

    internal const string ConfinedRunnerInstanceKind = "verification_build";

    private void TearDown()
    {
        _launch = null;
        try
        {
            _wfp?.Dispose();
        }
        finally
        {
            _wfp = null;
        }

        if (_user is not null)
        {
            foreach (var dir in _grantedDirectories)
            {
                try
                {
                    AclHelper.Revoke(dir, _user.Sid, _workSid!);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                }
            }

            _grantedDirectories.Clear();
            _user.Dispose();
            foreach (var dir in new[] { _scratch, Path.Combine(_controlRoot, "stub-" + _user.Name) })
            {
                TryDelete(dir);
            }

            _user = null;
        }
    }

    private static void TryDelete(string dir)
    {
        for (var attempt = 0; attempt < 10 && !string.IsNullOrEmpty(dir) && Directory.Exists(dir); attempt++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    private void DeleteStaleDirectories()
    {
        foreach (var dir in Directory.EnumerateDirectories(_controlRoot))
        {
            var name = Path.GetFileName(dir);
            var stale = (name.StartsWith("run-", StringComparison.Ordinal) || name.StartsWith("probe-", StringComparison.Ordinal))
                || ((name.StartsWith("stub-", StringComparison.Ordinal) || name.StartsWith("scratch-", StringComparison.Ordinal)) && !LocalUser.Exists(name[(name.IndexOf('-', StringComparison.Ordinal) + 1)..]));
            if (stale && Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddMinutes(-10))
            {
                TryDelete(dir);
            }
        }
    }

    private void CopyStub(string target)
    {
        var source = string.IsNullOrWhiteSpace(_options.StubDirectory) ? AppContext.BaseDirectory : _options.StubDirectory;
        if (!File.Exists(Path.Combine(source, "Bazaar.Server.Verification.Confined.Windows.Stub.dll")))
        {
            throw new FileNotFoundException($"The confined stub is missing from '{source}'. Build Bazaar.Server.Verification.Confined.Windows.Stub next to the server, or set {ConfinedWindowsOptions.SectionName}:StubDirectory.");
        }

        _ = Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "Bazaar.Server.Verification.Confined.Windows.Stub.*").Where(f => !f.EndsWith(".pdb", StringComparison.Ordinal) && !f.EndsWith(".exe", StringComparison.Ordinal)))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }
    }

    private string ResolveDotnetHost()
    {
        if (!string.IsNullOrWhiteSpace(_options.DotnetHostPath))
        {
            return Path.GetFullPath(_options.DotnetHostPath);
        }

        if (Environment.ProcessPath is { } self && string.Equals(Path.GetFileName(self), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return self;
        }

        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        var candidate = Path.Combine(string.IsNullOrWhiteSpace(root) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet") : root, "dotnet.exe");
        return File.Exists(candidate) ? candidate : throw new FileNotFoundException($"dotnet.exe was not found at '{candidate}'. Set {ConfinedWindowsOptions.SectionName}:DotnetHostPath.");
    }

    private void GrantReadIfNeeded(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        var full = Path.GetFullPath(directory);
        var systemOwned = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
        if (systemOwned.Any(root => full.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
        {
            return; // already readable by Users; the application never edits a system folder's access list
        }

        AclHelper.GrantRead(full, _user!.Sid);
    }

    /// <summary>The pieces the self-probe needs from the launcher, so the probe lives in its own file.</summary>
    internal (ConfinedWindowsOptions Options, LocalUser User, SecurityIdentifier WorkSid, StubLaunch Launch, string ControlRoot, string DotnetHost, string StubDll, Dictionary<string, string> Environment) Parts() =>
        (_options, _user!, _workSid!, _launch!, _controlRoot, _dotnetHost, _stubDll, BuildEnvironment(null));
}
