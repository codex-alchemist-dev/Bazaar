namespace Bazaar.Server.SealedStorage;

/// <summary>
/// The OS-specific zeroing step of the link-safe wipe (doc 61). The neutral wipe has already checked links and parents; the zeroer opens the
/// file without following a final link, re-checks its identity on that handle and overwrites it only when it is a regular file with one link.
/// Returns <see cref="WipeOutcome.Zeroed"/>, <see cref="WipeOutcome.DeletedShared"/> (several hard links) or <see cref="WipeOutcome.DeletedUnverified"/>
/// (identity could not be verified); it never deletes the file and does not throw for a file that cannot be checked.
/// </summary>
public interface ISecureFileZeroer
{
    /// <summary>Zeroes <paramref name="path"/> in place when it can be verified as a single-link regular file.</summary>
    WipeOutcome Zero(string path);
}

/// <summary>Fail-safe zeroer: verifies nothing, so zeroes nothing. Used when no OS provider is registered.</summary>
public sealed class UnverifiedFileZeroer : ISecureFileZeroer
{
    public static UnverifiedFileZeroer Instance { get; } = new();

    public WipeOutcome Zero(string path) => WipeOutcome.DeletedUnverified;
}

/// <summary>
/// Static registration point for the zeroer, so the static wipe helpers keep their call sites. An OS provider registers itself at start-up
/// (its <c>AddSecureFileZeroer</c> extension); until then <see cref="Current"/> is <see cref="UnverifiedFileZeroer"/>.
/// </summary>
public static class SecureFileZeroerRegistry
{
    private static ISecureFileZeroer _current = UnverifiedFileZeroer.Instance;

    public static ISecureFileZeroer Current => Volatile.Read(ref _current);

    public static void Register(ISecureFileZeroer zeroer)
    {
        ArgumentNullException.ThrowIfNull(zeroer);
        Volatile.Write(ref _current, zeroer);
    }

    /// <summary>Back to the fail-safe default (tests).</summary>
    public static void Reset() => Volatile.Write(ref _current, UnverifiedFileZeroer.Instance);
}

/// <summary>Shared zero-writing step for providers: overwrites <paramref name="length"/> bytes through an already verified stream.</summary>
public static class ZeroWriter
{
    public static void Write(FileStream fs, long length)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var zeros = new byte[(int)Math.Clamp(length, 1, 81920)];
        for (long done = 0; done < length; done += zeros.Length)
        {
            fs.Write(zeros, 0, (int)Math.Min(zeros.Length, length - done));
        }

        fs.Flush(true);
    }
}
