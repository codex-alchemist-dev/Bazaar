using System.Runtime.CompilerServices;

namespace Bazaar.Server.Vms.HyperV.RealHostTests;

/// <summary>The switches that decide whether these tests touch the real Hyper-V host (doc 16, "Integration (real Hyper-V, NUC only)").</summary>
internal static class RealHostGate
{
    /// <summary>Set to 1 to run the lifecycle tests against the real host. The process must be elevated or the user must be a Hyper-V Administrator.</summary>
    public const string EnableVariable = "BAZAAR_HYPERV_REALHOST";

    /// <summary>Optional scratch root. It must be under V:\git (the owner's rule: nothing runs outside it). Default: V:\git\Bazaar.Workspace\hyperv-realhost-scratch.</summary>
    public const string ScratchVariable = "BAZAAR_HYPERV_SCRATCH";

    /// <summary>Path of a golden image VHDX that has the guest agent baked in. Enables the boot and GuestChannel ping test.</summary>
    public const string GoldenImageVariable = "BAZAAR_HYPERV_GOLDEN_IMAGE";

    /// <summary>The golden image's guest OS, Windows or Linux. Default Linux.</summary>
    public const string GoldenOsVariable = "BAZAAR_HYPERV_GOLDEN_OS";

    public static bool Enabled => Environment.GetEnvironmentVariable(EnableVariable) == "1" && OperatingSystem.IsWindows();

    public static bool GoldenEnabled => Enabled && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(GoldenImageVariable));

    public static string ScratchRoot()
    {
        var root = Environment.GetEnvironmentVariable(ScratchVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = @"V:\git\Bazaar.Workspace\hyperv-realhost-scratch";
        }

        var full = Path.GetFullPath(root);
        if (!full.StartsWith(@"V:\git\", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The scratch root must be under V:\\git.");
        }

        return full;
    }
}

/// <summary>A fact that runs only when <c>BAZAAR_HYPERV_REALHOST=1</c> on Windows.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class RealHostFactAttribute : FactAttribute
{
    public RealHostFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = "Set BAZAAR_HYPERV_REALHOST=1 on a Windows host with Hyper-V, in an elevated process.";
        SkipUnless = nameof(Gate.Enabled);
        SkipType = typeof(Gate);
    }
}

/// <summary>A fact that also needs a golden image with the guest agent (<c>BAZAAR_HYPERV_GOLDEN_IMAGE</c>).</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class GoldenImageFactAttribute : FactAttribute
{
    public GoldenImageFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = "Set BAZAAR_HYPERV_REALHOST=1 and BAZAAR_HYPERV_GOLDEN_IMAGE=<path to a golden VHDX with the guest agent>.";
        SkipUnless = nameof(Gate.Golden);
        SkipType = typeof(Gate);
    }
}

internal static class Gate
{
    public static bool Enabled => RealHostGate.Enabled;

    public static bool Golden => RealHostGate.GoldenEnabled;
}
