using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// A dedicated local user for the confined commands: created with <c>NetUserAdd</c> as a member of Users only, with a random password that never
/// leaves this object, and deleted by name. The name carries the creating process id (<c>bzrvf&lt;pid&gt;x&lt;random&gt;</c>) so a later start can tell a
/// user of a dead server from one a live server is using.
/// </summary>
internal sealed class LocalUser : IDisposable
{
    internal const string Prefix = "bzrvf";

    private LocalUser(string name, string password, SecurityIdentifier sid)
    {
        Name = name;
        Password = password;
        Sid = sid;
    }

    internal string Name { get; }

    internal string Password { get; }

    internal SecurityIdentifier Sid { get; }

    internal static LocalUser Create()
    {
        var name = $"{Prefix}{Environment.ProcessId:x}x{RandomNumberGenerator.GetHexString(4).ToLowerInvariant()}";
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)) + "aA1!";
        var info = new NativeMethods.UserInfo1
        {
            Name = name,
            Password = password,
            Privilege = 1, // USER_PRIV_USER
            Flags = 0x0001 | 0x10000, // UF_SCRIPT | UF_DONT_EXPIRE_PASSWD
        };
        var rc = NativeMethods.NetUserAdd(null, 1, ref info, out _);
        if (rc != 0)
        {
            throw new InvalidOperationException($"NetUserAdd failed with {rc}" + (rc == 5 ? " (access denied: the server needs administrator rights to create the dedicated user)" : string.Empty));
        }

        var sid = (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier));
        return new LocalUser(name, password, sid);
    }

    /// <summary>Deletes every dedicated user whose creating process is no longer running, and ends any process still running as it. Returns the names deleted.</summary>
    internal static IReadOnlyList<string> DeleteStale()
    {
        var deleted = new List<string>();
        foreach (var name in List())
        {
            var tail = name[Prefix.Length..];
            var end = tail.IndexOf('x', StringComparison.Ordinal);
            if (end <= 0 || !int.TryParse(tail[..end], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var pid) || IsAlive(pid))
            {
                continue;
            }

            try
            {
                var sid = (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier));
                UserProcesses.Kill(sid);
            }
            catch (IdentityNotMappedException)
            {
            }

            if (NativeMethods.NetUserDel(null, name) == 0)
            {
                deleted.Add(name);
            }
        }

        return deleted;
    }

    internal static IEnumerable<string> List()
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "net.exe"), "user") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("net.exe did not start");
        var text = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30000))
        {
            p.Kill(true);
        }

        return text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Where(x => x.StartsWith(Prefix, StringComparison.Ordinal) && x.Contains('x', StringComparison.Ordinal)).ToList();
    }

    internal static bool Exists(string name) => List().Contains(name, StringComparer.OrdinalIgnoreCase);

    private static bool IsAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        UserProcesses.Kill(Sid);
        _ = NativeMethods.NetUserDel(null, Name);
    }
}
