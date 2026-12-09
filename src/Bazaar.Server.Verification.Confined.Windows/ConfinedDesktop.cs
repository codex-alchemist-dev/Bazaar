using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// A private window station and desktop that only the dedicated user, the restricting SIDs, SYSTEM and the server can open, never WinSta0. A
/// confined process therefore never has a window on the owner's screen, and a failed start cannot raise a dialog there (spike S-CONFINED limits 6 and 7).
/// </summary>
internal sealed class ConfinedDesktop : IDisposable
{
    private nint _station;
    private nint _desktop;

    internal ConfinedDesktop(IEnumerable<SecurityIdentifier> allowed)
    {
        Name = "bzrvf_" + Guid.NewGuid().ToString("N")[..8];
        using var me = WindowsIdentity.GetCurrent();
        var sddl = "D:(A;;GA;;;SY)(A;;GA;;;" + me.User!.Value + ")" + string.Concat(allowed.Select(s => "(A;;GA;;;" + s.Value + ")"));
        var descriptor = new RawSecurityDescriptor(sddl);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        var memory = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, memory, bytes.Length);
            var attributes = new NativeMethods.SecurityAttributes { Length = Marshal.SizeOf<NativeMethods.SecurityAttributes>(), SecurityDescriptor = memory };
            _station = NativeMethods.CreateWindowStationW(Name, 0, 0x10000000, ref attributes);
            if (_station == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowStation");
            }

            var previous = NativeMethods.GetProcessWindowStation();
            _ = NativeMethods.SetProcessWindowStation(_station);
            try
            {
                _desktop = NativeMethods.CreateDesktopW("d", null, 0, 0, 0x10000000, ref attributes);
                if (_desktop == 0)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDesktop");
                }
            }
            finally
            {
                _ = NativeMethods.SetProcessWindowStation(previous);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    internal string Name { get; }

    /// <summary>The <c>lpDesktop</c> value for the process start.</summary>
    internal string DesktopSpec => Name + @"\d";

    public void Dispose()
    {
        if (_desktop != 0)
        {
            _ = NativeMethods.CloseDesktop(_desktop);
            _desktop = 0;
        }

        if (_station != 0)
        {
            _ = NativeMethods.CloseWindowStation(_station);
            _station = 0;
        }
    }
}
