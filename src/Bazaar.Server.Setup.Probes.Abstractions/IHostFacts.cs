namespace Bazaar.Server.Setup.Probes;

/// <summary>The read-only facts about this machine the preflight probes need (doc 45 section 1.12). Tests fake it.</summary>
public interface IHostFacts
{
    bool IsWindows { get; }

    bool IsLinux { get; }

    bool Is64Bit { get; }

    /// <summary>The platform default data root (doc 30: %ProgramData%\Bazaar on Windows, /var/lib/bazaar on Linux).</summary>
    string DefaultDataRoot { get; }

    bool DirectoryExists(string path);

    /// <summary>True when the directory carries the read-only attribute.</summary>
    bool IsMarkedReadOnly(string path);

    /// <summary>The TCP ports something on this machine already listens on.</summary>
    IReadOnlyCollection<int> ListeningTcpPorts();

    /// <summary>The volume that holds <paramref name="path"/> (its nearest existing folder), or null when it cannot be told.</summary>
    string? VolumeOf(string path);
}
