using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>Ends every process that runs as one user. The job's kill-on-close already ends a run's tree; this is the backstop for a stuck or orphaned process of the dedicated user.</summary>
internal static class UserProcesses
{
    private const uint _processQueryLimitedInformation = 0x1000;
    private const uint _processTerminate = 0x0001;
    private const uint _tokenQuery = 0x0008;

    /// <summary>Terminates every process owned by <paramref name="user"/>. Returns how many it ended.</summary>
    internal static int Kill(SecurityIdentifier user)
    {
        var ended = 0;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (OwnerOf(p.Id) is { } owner && owner.Equals(user))
                {
                    try
                    {
                        p.Kill(true);
                        ended++;
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                    }
                }
            }
        }

        return ended;
    }

    /// <summary>The ids of the processes owned by <paramref name="user"/>.</summary>
    internal static IReadOnlyList<int> Running(SecurityIdentifier user)
    {
        var ids = new List<int>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (OwnerOf(p.Id) is { } owner && owner.Equals(user))
                {
                    ids.Add(p.Id);
                }
            }
        }

        return ids;
    }

    private static SecurityIdentifier? OwnerOf(int pid)
    {
        var process = NativeMethods.OpenProcess(_processQueryLimitedInformation | _processTerminate, false, (uint)pid);
        if (process == 0)
        {
            return null;
        }

        try
        {
            if (!NativeMethods.OpenProcessToken(process, _tokenQuery, out var token))
            {
                return null;
            }

            try
            {
                _ = NativeMethods.GetTokenInformation(token, 1 /* TokenUser */, 0, 0, out var need);
                var memory = Marshal.AllocHGlobal(need);
                try
                {
                    return NativeMethods.GetTokenInformation(token, 1, memory, need, out _) ? new SecurityIdentifier(Marshal.ReadIntPtr(memory)) : null;
                }
                finally
                {
                    Marshal.FreeHGlobal(memory);
                }
            }
            finally
            {
                _ = NativeMethods.CloseHandle(token);
            }
        }
        finally
        {
            _ = NativeMethods.CloseHandle(process);
        }
    }
}
