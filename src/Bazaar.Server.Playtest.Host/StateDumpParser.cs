using Bazaar.Server.Playtest.Abstractions;

namespace Bazaar.Server.Playtest.Host;

/// <summary>A headless run that cannot produce a valid state dump. The runner records it as <see cref="PlaytestStatus.HostFailed"/>.</summary>
public sealed class PlaytestHostException(string message) : InvalidOperationException(message);

/// <summary>
/// Parses the guest's stdout into a state dump (docs/design/26-fun-systems.md section 7, "Playtest Tier A host binding"). Only lines that start
/// with <c>BAZAAR_STATE </c> count; each is <c>key=value</c>. Anything else is ignored. Invalid keys, oversized values and repeated keys fail.
/// </summary>
public static class StateDumpParser
{
    public const string LinePrefix = "BAZAAR_STATE ";
    public const int MaxKeyLength = 128;
    public const int MaxValueLength = 4096;
    public const int MaxEntries = 10_000;

    public static StateDump Parse(string stdout)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in stdout.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith(LinePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var body = line.AsSpan(LinePrefix.Length);
            var eq = body.IndexOf('=');
            if (eq <= 0)
            {
                throw new PlaytestHostException("A state line has no key.");
            }

            var key = body[..eq].ToString();
            var value = body[(eq + 1)..].ToString();
            if (!IsValidKey(key))
            {
                throw new PlaytestHostException("A state key is empty, too long or uses characters outside letters, digits and _ . : / -.");
            }

            if (value.Length > MaxValueLength)
            {
                throw new PlaytestHostException($"The value of state key '{key}' is over {MaxValueLength} characters.");
            }

            if (values.Count >= MaxEntries)
            {
                throw new PlaytestHostException($"The state dump has more than {MaxEntries} entries.");
            }

            if (!values.TryAdd(key, value))
            {
                throw new PlaytestHostException($"State key '{key}' is written twice.");
            }
        }

        return new StateDump(values);
    }

    public static bool IsValidKey(string key)
    {
        if (key.Length is 0 or > MaxKeyLength)
        {
            return false;
        }

        foreach (var c in key)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '/' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}
