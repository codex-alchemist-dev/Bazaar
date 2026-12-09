namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// Settings of the Windows confined launcher (doc 48 section 2.1 "Command runner profile", PROPOSED). Bound by hand from
/// <c>Bazaar:Verification:Confined:Windows</c>. Creating the dedicated user and installing the filter need administrator rights and the
/// Secondary Logon service; without them the launcher reports itself untested and nothing runs (installer step, owner approval).
/// </summary>
public sealed class ConfinedWindowsOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Bazaar:Verification:Confined:Windows";

    /// <summary>
    /// Folder for the per-run control directories, the stub copy and the scratch directory. Its access list is reset to the server's own
    /// account, administrators and SYSTEM. Empty means <c>ProgramData\Bazaar\verification-confined</c>.
    /// </summary>
    public string ControlRoot { get; set; } = string.Empty;

    /// <summary>Folder holding the stub program (<c>Bazaar.Server.Verification.Confined.Windows.Stub.dll</c> and its runtime config). Empty means the folder of this assembly, where the build puts it.</summary>
    public string StubDirectory { get; set; } = string.Empty;

    /// <summary>Full path of <c>dotnet.exe</c>, the host that runs the stub. Empty means the running process when it is <c>dotnet.exe</c>, else <c>DOTNET_ROOT</c> or Program Files.</summary>
    public string DotnetHostPath { get; set; } = string.Empty;

    /// <summary>
    /// The one loopback TCP port of the host proxy that the confined user may connect to (doc 16 egress proxy), or 0 for no network at all. With a
    /// proxy configured the start rule requires every egress restriction to be Full, and DNS cannot be (spike S-CONFINED limit 7), so the shipped
    /// default is no network and a package restore uses a host-side cache.
    /// </summary>
    public int ProxyPort { get; set; }

    /// <summary>Folders searched, in order, for a bare executable name, and added to the confined PATH. The Windows directory and System32 are always included. Each folder is made readable for the dedicated user.</summary>
    public IList<string> ToolDirectories { get; } = [];

    /// <summary>Extra folders made readable (never writable) for the dedicated user, for example a host-side package cache.</summary>
    public IList<string> ReadableDirectories { get; } = [];

    /// <summary>Environment variables set for every command, after the launcher's own and before the caller's. Use it for <c>NUGET_PACKAGES</c> pointing at a read-only package cache.</summary>
    public IDictionary<string, string> Environment { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Most processes the job allows at once (a build starts many). Default 128.</summary>
    public int ActiveProcessLimit { get; set; } = 128;

    /// <summary>Per-process memory limit in megabytes. Default 4096.</summary>
    public int ProcessMemoryLimitMb { get; set; } = 4096;

    /// <summary>The most output bytes kept per command. The tail is kept. Default 8 MiB.</summary>
    public int MaxOutputBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Test hook: install no filter, so the self-probe must report untested (fail closed). Never set in production.</summary>
    internal bool SabotageNoFilter { get; set; }

    /// <summary>Test hook: start the command with a plain token, so the self-probe must report untested (fail closed). Never set in production.</summary>
    internal bool SabotageNoRestriction { get; set; }
}
