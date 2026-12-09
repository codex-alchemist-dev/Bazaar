using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Bazaar.Server.Vms.Kvm.Virsh;

/// <summary>Settings of the virsh adapter.</summary>
/// <param name="VmDirectory">Absolute directory that holds one folder per domain (disk and domain XML).</param>
/// <param name="ConnectionUri">The libvirt connection, passed as <c>virsh --connect</c>.</param>
/// <param name="ShutdownTimeout">How long a graceful stop waits for the guest to power off before it throws. Default 120 s.</param>
/// <param name="ShutdownPollInterval">How often a graceful stop checks the domain state. Default 2 s.</param>
public sealed record VirshKvmOptions(
    string VmDirectory,
    string ConnectionUri = "qemu:///system",
    TimeSpan? ShutdownTimeout = null,
    TimeSpan? ShutdownPollInterval = null)
{
    public TimeSpan EffectiveShutdownTimeout => ShutdownTimeout ?? TimeSpan.FromSeconds(120);

    public TimeSpan EffectiveShutdownPollInterval => ShutdownPollInterval ?? TimeSpan.FromSeconds(2);
}

/// <summary>
/// <see cref="IKvmHost"/> over <c>virsh</c> and <c>qemu-img</c>. Every call is <c>virsh --connect &lt;uri&gt; &lt;verb&gt; ...</c> with an
/// argument list, so nothing is shell-parsed. Every name is validated against <see cref="KvmNames"/> and every path is checked before
/// any process starts.
/// </summary>
public sealed partial class VirshKvmHost : IKvmHost
{
    private const string _diskFileName = "disk.qcow2";
    private const string _domainFileName = "domain.xml";
    private const string _networksDirectoryName = "networks";

    private readonly IKvmCommandRunner _runner;
    private readonly VirshKvmOptions _options;
    private readonly IKvmFileSystem _files;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<KvmDomainDefinition, string> _buildXml;

    public VirshKvmHost(
        IKvmCommandRunner runner,
        VirshKvmOptions options,
        IKvmFileSystem? files = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<KvmDomainDefinition, string>? buildXml = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(options);
        ValidatePath(options.VmDirectory, nameof(options));
        ValidateConnectionUri(options.ConnectionUri);
        _runner = runner;
        _options = options;
        _files = files ?? new PhysicalKvmFileSystem();
        _delay = delay ?? Task.Delay;
        _buildXml = buildXml ?? KvmDomainXml.Build;
    }

    /// <inheritdoc />
    public async Task<string> CreateBackedDiskAsync(string domainName, string parentDiskPath, CancellationToken ct)
    {
        RequireDomain(domainName);
        ValidatePath(parentDiskPath, nameof(parentDiskPath));

        // A parent inside the VM directory would be another agent's child disk (or its domain file): children are only based on golden images.
        if (IsInside(_options.VmDirectory, parentDiskPath))
        {
            throw new ArgumentException("The parent disk must not be inside the VM directory.", nameof(parentDiskPath));
        }

        if (!_files.FileExists(parentDiskPath))
        {
            throw new FileNotFoundException($"The parent disk '{parentDiskPath}' does not exist.", parentDiskPath);
        }

        var directory = DomainDirectory(domainName);
        RequireNotLink(directory);
        var child = Path.Combine(directory, _diskFileName);
        _files.CreateDirectory(directory);
        var result = await _runner.RunAsync("qemu-img", ["create", "-f", "qcow2", "-b", parentDiskPath, "-F", "qcow2", "--", child], null, ct);
        Ensure(result, "qemu-img create");
        return child;
    }

    /// <inheritdoc />
    public async Task DefineAsync(KvmDomainDefinition domain, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(domain);
        RequireDomain(domain.Name);
        ValidatePath(domain.DiskPath, nameof(domain));

        // The domain may boot only from the disk this adapter created for it, so a caller cannot attach another VM's disk or any host file.
        var directory = DomainDirectory(domain.Name);
        var expected = Path.GetFullPath(Path.Combine(directory, _diskFileName));
        if (!string.Equals(Path.GetFullPath(domain.DiskPath), expected, StringComparison.Ordinal))
        {
            throw new ArgumentException("The disk must be the domain's own disk.qcow2 under the VM directory.", nameof(domain));
        }

        RequireNotLink(directory);
        var xml = _buildXml(domain);
        var file = Path.Combine(directory, _domainFileName);
        _files.CreateDirectory(directory);
        await _files.WriteAllTextAsync(file, xml, ct);
        await VirshAsync(["define", file], ct);
    }

    /// <inheritdoc />
    public async Task StartAsync(string domainName, CancellationToken ct)
    {
        RequireDomain(domainName);
        await VirshAsync(["start", domainName], ct);
    }

    /// <inheritdoc />
    public async Task StopAsync(string domainName, bool force, CancellationToken ct)
    {
        RequireDomain(domainName);
        if (force)
        {
            await VirshAsync(["destroy", domainName], ct);
            return;
        }

        await VirshAsync(["shutdown", domainName], ct);
        var interval = _options.EffectiveShutdownPollInterval;
        var timeout = _options.EffectiveShutdownTimeout;
        for (var waited = TimeSpan.Zero; ; waited += interval)
        {
            var state = await GetStateAsync(domainName, ct);
            if (state is KvmDomainState.Off or KvmDomainState.Saved or KvmDomainState.Missing)
            {
                return;
            }

            if (waited >= timeout)
            {
                throw new KvmCommandException($"Domain '{domainName}' did not shut down within {timeout}.");
            }

            await _delay(interval, ct);
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(string domainName, CancellationToken ct)
    {
        RequireDomain(domainName);
        await VirshAsync(["managedsave", domainName], ct);
    }

    /// <inheritdoc />
    public async Task CheckpointAsync(string domainName, string checkpointName, CancellationToken ct)
    {
        RequireDomain(domainName);
        RequireCheckpoint(checkpointName);
        await VirshAsync(["snapshot-create-as", domainName, checkpointName, "--atomic"], ct);
    }

    /// <inheritdoc />
    public async Task RestoreAsync(string domainName, string checkpointName, CancellationToken ct)
    {
        RequireDomain(domainName);
        RequireCheckpoint(checkpointName);

        // A managed save image holds memory from before the revert. Drop it first so the next start boots the reverted disk, never old memory on it.
        await VirshAsync(["managedsave-remove", domainName], ct);
        await VirshAsync(["snapshot-revert", domainName, checkpointName], ct);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string domainName, bool deleteDisk, CancellationToken ct)
    {
        RequireDomain(domainName);
        var state = await GetStateAsync(domainName, ct);
        if (state != KvmDomainState.Missing)
        {
            if (state is KvmDomainState.Running or KvmDomainState.Paused or KvmDomainState.Transitioning)
            {
                await VirshAsync(["destroy", domainName], ct);
            }

            await VirshAsync(["undefine", domainName, "--managed-save", "--snapshots-metadata", "--nvram"], ct);
        }

        if (deleteDisk)
        {
            var directory = DomainDirectory(domainName);
            if (_files.IsSymbolicLink(directory))
            {
                // Never follow a link out of the VM directory: remove the link and leave what it points to alone.
                _files.DeleteLink(directory);
                return;
            }

            _files.DeleteDirectory(directory);
        }
    }

    /// <inheritdoc />
    public Task DeleteParentDiskAsync(string parentDiskPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidatePath(parentDiskPath, nameof(parentDiskPath));
        if (!ParentFileName().IsMatch(Path.GetFileName(parentDiskPath)))
        {
            throw new ArgumentException("A parent disk file is named <32 hex digits>.qcow2.", nameof(parentDiskPath));
        }

        // Children and domain files live in the VM directory; a parent never does. Refusing here keeps a caller from deleting a live disk.
        if (IsInside(_options.VmDirectory, parentDiskPath))
        {
            throw new ArgumentException("The parent disk must not be inside the VM directory.", nameof(parentDiskPath));
        }

        if (_files.FileExists(parentDiskPath) && _files.IsFileLink(parentDiskPath))
        {
            throw new InvalidOperationException("The parent disk is a link; refusing to delete through it.");
        }

        _files.DeleteFile(parentDiskPath);
        return Task.CompletedTask;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[0-9a-f]{32}\\.qcow2$")]
    private static partial System.Text.RegularExpressions.Regex ParentFileName();

    /// <inheritdoc />
    public async Task<KvmDomainState> GetStateAsync(string domainName, CancellationToken ct)
    {
        RequireDomain(domainName);
        var result = await RunVirshAsync(["domstate", domainName], ct);
        if (result.ExitCode != 0)
        {
            if (IsMissing(result))
            {
                return KvmDomainState.Missing;
            }

            throw Failure("virsh domstate", result);
        }

        var text = result.StdOut.Trim().ToLowerInvariant();
        switch (text)
        {
            case "running":
            case "blocked":
                return KvmDomainState.Running;
            case "paused":
                return KvmDomainState.Paused;
            case "in shutdown":
            case "crashed":
            case "pmsuspended":
                return KvmDomainState.Transitioning;
            case "shut off":
                return await HasManagedSaveAsync(domainName, ct) ? KvmDomainState.Saved : KvmDomainState.Off;
            default:
                throw new KvmCommandException($"virsh domstate returned an unknown state '{text}' for '{domainName}'.");
        }
    }

    /// <inheritdoc />
    public async Task<uint?> GetVsockCidAsync(string domainName, CancellationToken ct)
    {
        RequireDomain(domainName);
        var result = await RunVirshAsync(["dumpxml", domainName], ct);
        if (result.ExitCode != 0)
        {
            if (IsMissing(result))
            {
                return null;
            }

            throw Failure("virsh dumpxml", result);
        }

        return ParseVsockCid(domainName, result.StdOut);
    }

    /// <summary>
    /// Reads <c>devices/vsock/cid/@address</c> from a domain XML with a non-DTD reader. The XML is never echoed in an exception: a malformed
    /// document or an unreadable address throws <see cref="KvmCommandException"/> with the domain name only.
    /// </summary>
    private static uint? ParseVsockCid(string domainName, string xml)
    {
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new KvmCommandException($"virsh dumpxml returned malformed XML for '{domainName}'.", ex);
        }

        var cid = document.Root?.Element("devices")?.Element("vsock")?.Element("cid");
        if (cid is null)
        {
            return null;
        }

        var address = cid.Attribute("address")?.Value;
        if (address is null)
        {
            return null;
        }

        if (!uint.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            throw new KvmCommandException($"virsh dumpxml returned an unreadable vsock CID for '{domainName}'.");
        }

        return value;
    }

    private static bool IsMissing(KvmCommandResult result) =>
        result.StdErr.Contains("failed to get domain", StringComparison.OrdinalIgnoreCase)
        || result.StdErr.Contains("Domain not found", StringComparison.OrdinalIgnoreCase);

    private static KvmCommandException Failure(string what, KvmCommandResult result) =>
        new($"{what} failed with exit code {result.ExitCode}: {result.StdErr.Trim()}");

    private static void Ensure(KvmCommandResult result, string what)
    {
        if (result.ExitCode != 0)
        {
            throw Failure(what, result);
        }
    }

    private static void RequireDomain(string name)
    {
        if (!KvmNames.IsDomainName(name))
        {
            throw new ArgumentException("Not a Bazaar domain name.", nameof(name));
        }
    }

    private static void RequireCheckpoint(string name)
    {
        if (!KvmNames.IsCheckpointName(name))
        {
            throw new ArgumentException("Not a Bazaar checkpoint name.", nameof(name));
        }
    }

    private static void ValidatePath(string path, string parameter)
    {
        if (string.IsNullOrEmpty(path)
            || path[0] == '-'
            || path.Any(char.IsControl)
            || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("The path must be absolute, without control characters and not start with '-'.", parameter);
        }
    }

    internal static void ValidateConnectionUri(string uri)
    {
        if (string.IsNullOrEmpty(uri) || uri[0] == '-' || uri.Any(char.IsControl) || uri.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Not a usable libvirt connection URI.", nameof(uri));
        }
    }

    private static bool IsInside(string directory, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.Ordinal);
    }

    private void RequireNotLink(string directory)
    {
        if (_files.IsSymbolicLink(directory))
        {
            throw new InvalidOperationException($"The domain directory '{directory}' is a symbolic link; refusing to use it.");
        }
    }

    /// <inheritdoc />
    public async Task EnsureBridgeAsync(string bridgeName, CancellationToken ct)
    {
        RequireBridge(bridgeName);
        var info = await RunVirshAsync(["net-info", bridgeName], ct);
        if (info.ExitCode == 0)
        {
            // Defined already. Start it if it is down (a host reboot leaves an inactive network).
            if (!NetworkActive(info.StdOut))
                await VirshAsync(["net-start", bridgeName], ct);
            return;
        }

        if (!IsNetworkMissing(info))
            throw Failure("virsh net-info", info);

        // An isolated libvirt network: a bridge with no forward element (no uplink) and no ip element (no DHCP).
        var directory = Path.Combine(_options.VmDirectory, _networksDirectoryName);
        if (_files.IsSymbolicLink(directory))
            throw new InvalidOperationException($"The network directory '{directory}' is a symbolic link; refusing to use it.");
        var file = Path.Combine(directory, bridgeName + ".xml");
        _files.CreateDirectory(directory);
        await _files.WriteAllTextAsync(file, NetworkXml(bridgeName), ct);
        await VirshAsync(["net-define", file], ct);
        await VirshAsync(["net-autostart", bridgeName], ct);
        await VirshAsync(["net-start", bridgeName], ct);
    }

    /// <inheritdoc />
    public async Task<string?> GetBridgeAsync(string domainName, CancellationToken ct)
    {
        RequireDomain(domainName);
        var result = await RunVirshAsync(["dumpxml", domainName], ct);
        if (result.ExitCode != 0)
        {
            if (IsMissing(result))
                return null;
            throw Failure("virsh dumpxml", result);
        }

        return ParseBridge(domainName, result.StdOut);
    }

    /// <inheritdoc />
    public async Task<bool> RemoveBridgeIfUnusedAsync(string bridgeName, CancellationToken ct)
    {
        RequireBridge(bridgeName);
        var info = await RunVirshAsync(["net-info", bridgeName], ct);
        if (info.ExitCode != 0)
        {
            if (IsNetworkMissing(info))
                return true;
            throw Failure("virsh net-info", info);
        }

        // Any defined Bazaar domain still on this bridge keeps it. A domain's bridge is read from its own XML, so no list is trusted.
        var list = await RunVirshAsync(["list", "--all", "--name"], ct);
        Ensure(list, "virsh list");
        foreach (var line in list.StdOut.Split('\n'))
        {
            var name = line.Trim();
            if (KvmNames.IsDomainName(name) && await GetBridgeAsync(name, ct) == bridgeName)
                return false;
        }

        if (NetworkActive(info.StdOut))
            await VirshAsync(["net-destroy", bridgeName], ct);
        await VirshAsync(["net-undefine", bridgeName], ct);
        var file = Path.Combine(_options.VmDirectory, _networksDirectoryName, bridgeName + ".xml");
        if (_files.FileExists(file) && !_files.IsFileLink(file))
            _files.DeleteFile(file);
        return true;
    }

    private static string NetworkXml(string bridgeName)
    {
        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", OmitXmlDeclaration = true, Encoding = new UTF8Encoding(false) };
        using var buffer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using (var xml = XmlWriter.Create(buffer, settings))
        {
            xml.WriteStartElement("network");
            xml.WriteElementString("name", bridgeName);
            xml.WriteStartElement("bridge");
            xml.WriteAttributeString("name", bridgeName);
            xml.WriteAttributeString("stp", "off");
            xml.WriteAttributeString("delay", "0");
            xml.WriteEndElement();
            xml.WriteEndElement();
        }

        return buffer.ToString();
    }

    private static bool NetworkActive(string infoText)
    {
        foreach (var line in infoText.Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0
                && line[..colon].Trim().Equals("Active", StringComparison.OrdinalIgnoreCase)
                && line[(colon + 1)..].Trim().Equals("yes", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool IsNetworkMissing(KvmCommandResult result) =>
        result.StdErr.Contains("Network not found", StringComparison.OrdinalIgnoreCase)
        || result.StdErr.Contains("failed to get network", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads <c>devices/interface[@type='bridge']/source/@bridge</c> from a domain XML. Never echoes the XML in an exception.</summary>
    private static string? ParseBridge(string domainName, string xml)
    {
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new KvmCommandException($"virsh dumpxml returned malformed XML for '{domainName}'.", ex);
        }

        var nic = document.Root?.Element("devices")?.Elements("interface").FirstOrDefault(e => (string?)e.Attribute("type") == "bridge");
        return (string?)nic?.Element("source")?.Attribute("bridge");
    }

    private static void RequireBridge(string name)
    {
        if (!KvmNames.IsBridgeName(name))
        {
            throw new ArgumentException("Not an agent bridge name.", nameof(name));
        }
    }

    private string DomainDirectory(string domainName) => Path.Combine(_options.VmDirectory, domainName);

    private Task<KvmCommandResult> RunVirshAsync(IEnumerable<string> verbAndArguments, CancellationToken ct) =>
        _runner.RunAsync("virsh", ["--connect", _options.ConnectionUri, .. verbAndArguments], null, ct);

    private async Task VirshAsync(IReadOnlyList<string> verbAndArguments, CancellationToken ct)
    {
        var result = await RunVirshAsync(verbAndArguments, ct);
        Ensure(result, $"virsh {verbAndArguments[0]}");
    }

    private async Task<bool> HasManagedSaveAsync(string domainName, CancellationToken ct)
    {
        var result = await RunVirshAsync(["dominfo", domainName], ct);
        Ensure(result, "virsh dominfo");
        foreach (var line in result.StdOut.Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0
                && line[..colon].Trim().Equals("Managed save", StringComparison.OrdinalIgnoreCase)
                && line[(colon + 1)..].Trim().Equals("yes", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
