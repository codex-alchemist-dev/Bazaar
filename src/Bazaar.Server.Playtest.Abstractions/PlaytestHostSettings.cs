namespace Bazaar.Server.Playtest.Abstractions;

/// <summary>
/// Settings of the Tier A host binding (<c>playtest.host.*</c>, docs/design/26-fun-systems.md section 7, PROPOSED). Operator settings with
/// safe shipped defaults; config section <c>Bazaar:Playtest:Host</c>.
/// </summary>
public sealed record PlaytestHostSettings
{
    public const int MaxHashedFilesCeiling = 1_000_000;

    /// <summary><c>playtest.host.godot_binary</c>: the Godot executable inside the guest.</summary>
    public string GodotBinary { get; init; } = "godot";

    /// <summary><c>playtest.host.luau_binary</c>: the Luau interpreter inside the guest.</summary>
    public string LuauBinary { get; init; } = "luau";

    /// <summary><c>playtest.host.scenario_dir</c>: scenario scripts, relative to the project root.</summary>
    public string ScenarioDirectory { get; init; } = "playtest/scenarios";

    /// <summary><c>playtest.host.max_output_bytes</c>: stdout kept before the run fails as HostFailed.</summary>
    public int MaxOutputBytes { get; init; } = 1_048_576;

    /// <summary><c>playtest.host.hash_ignore</c>: <c>dir/</c> skips a directory by name, <c>*.ext</c> skips by suffix.</summary>
    public IReadOnlyList<string> HashIgnore { get; init; } = [".git/", ".godot/", ".import/", "*.tmp"];

    /// <summary><c>playtest.host.max_hashed_files</c>.</summary>
    public int MaxHashedFiles { get; init; } = 20_000;

    /// <summary><c>playtest.host.max_hashed_bytes</c>.</summary>
    public long MaxHashedBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary><c>playtest.host.note_prefix</c>: Vault path prefix of notes; must be under an allowed page prefix and end with '/'.</summary>
    public string NotePrefix { get; init; } = "company/memory/playtest/";

    /// <summary>Returns this instance, or throws <see cref="ArgumentOutOfRangeException"/> / <see cref="ArgumentException"/> for an invalid value.</summary>
    public PlaytestHostSettings Validated()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(GodotBinary);
        ArgumentException.ThrowIfNullOrWhiteSpace(LuauBinary);
        ArgumentException.ThrowIfNullOrWhiteSpace(ScenarioDirectory);
        if (ScenarioDirectory.StartsWith('/') || ScenarioDirectory.Contains("..", StringComparison.Ordinal) || ScenarioDirectory.Contains('\\'))
        {
            throw new ArgumentException("playtest.host.scenario_dir must be a relative path with '/' separators and no '..'.", nameof(ScenarioDirectory));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(MaxOutputBytes, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxHashedFiles, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxHashedFiles, MaxHashedFilesCeiling);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxHashedBytes, 1L);
        if (!NotePrefix.EndsWith('/') || NotePrefix.StartsWith('/') || NotePrefix.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("playtest.host.note_prefix must be a relative prefix ending in '/'.", nameof(NotePrefix));
        }

        return this;
    }
}
