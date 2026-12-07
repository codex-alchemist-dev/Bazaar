using Xunit;
using System.Diagnostics;

namespace Bazaar.Server.Modules.Abstractions.Tests;

/// <summary>Starts real /bin/sh children for the bounded-process tests.</summary>
internal static class ProcessTestSupport
{
    public static void RequireShell() => Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests drive /bin/sh.");

    public static Process Start(string script, bool redirectInput = false)
    {
        var info = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = redirectInput,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(script);
        return Process.Start(info)!;
    }
}
