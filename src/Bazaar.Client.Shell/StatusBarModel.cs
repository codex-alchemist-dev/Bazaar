using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Bazaar.Client.Shell;

/// <summary>The server connection as the status bar shows it (doc 100 section 2, doc 27).</summary>
public enum ConnectionState
{
    Live,
    Connecting,
    Offline,
    UpdateRequired,
}

/// <summary>One key hint on the status bar: the keys in mono, then what they do in plain words.</summary>
/// <param name="Keys">The key sequence as typed, e.g. <c>Space</c> or <c>:</c>.</param>
/// <param name="Label">What it does, in sentence case, e.g. "leader".</param>
public sealed record KeyHint(string Keys, string Label);

/// <summary>
/// What the status bar shows (doc 100 section 2): the mode chip, pending keys and count, the overlay expansion, the key
/// hints, the active region, a one-line notice and the connection chip. The key layer feeds it; the shell's status bar
/// view binds to it. Holds text only, no Avalonia types, so the key layer and tests can drive it without a window.
/// </summary>
public sealed class StatusBarModel : INotifyPropertyChanged
{
    /// <summary>The hints shown when nothing is pending (doc 100 section 2).</summary>
    public static readonly IReadOnlyList<KeyHint> DefaultHints =
    [
        new("Space", "leader"),
        new(":", "command"),
        new("?", "help"),
    ];

    private string _mode = "Normal";
    private string _pending = string.Empty;
    private string _overlay = string.Empty;
    private IReadOnlyList<KeyHint> _hints = DefaultHints;
    private string _region = string.Empty;
    private string _notice = string.Empty;
    private ConnectionState _connection = ConnectionState.Connecting;
    private TimeSpan? _cacheAge;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The input mode in sentence case: "Normal", "Insert", "Command" or "Palette". Never all caps (doc 101 section 1.1).</summary>
    public string Mode { get => _mode; set => Set(ref _mode, value ?? string.Empty); }

    /// <summary>Keys typed so far with their count, e.g. <c>3g</c>; empty when nothing is pending.</summary>
    public string Pending { get => _pending; set => Set(ref _pending, value ?? string.Empty); }

    /// <summary>What the pending keys expand to, e.g. "Move to: RyuseiFuda Workday"; empty when nothing matches.</summary>
    public string Overlay { get => _overlay; set => Set(ref _overlay, value ?? string.Empty); }

    /// <summary>The key hints; <see cref="DefaultHints"/> unless the key layer shows context hints.</summary>
    public IReadOnlyList<KeyHint> Hints { get => _hints; set => Set(ref _hints, value ?? DefaultHints); }

    /// <summary>The active region's name ("Rail", "Chat", "Panes"); empty before the first focus.</summary>
    public string Region { get => _region; set => Set(ref _region, value ?? string.Empty); }

    /// <summary>A one-line notice, e.g. a command with no handler (doc 100 section 3.5); empty when there is none.</summary>
    public string Notice { get => _notice; set => Set(ref _notice, value ?? string.Empty); }

    public ConnectionState Connection
    {
        get => _connection;
        set
        {
            if (Set(ref _connection, value))
            {
                OnPropertyChanged(nameof(ConnectionLabel));
            }
        }
    }

    /// <summary>How old the cached data is while offline; ignored in the other states.</summary>
    public TimeSpan? CacheAge
    {
        get => _cacheAge;
        set
        {
            if (Set(ref _cacheAge, value))
            {
                OnPropertyChanged(nameof(ConnectionLabel));
            }
        }
    }

    /// <summary>The connection chip's text: "Live", "Connecting", "Offline, cache 5 min old" or "Update required".</summary>
    public string ConnectionLabel => Connection switch
    {
        ConnectionState.Live => "Live",
        ConnectionState.Connecting => "Connecting",
        ConnectionState.Offline when CacheAge is { } age => "Offline, cache " + Age(age) + " old",
        ConnectionState.Offline => "Offline",
        ConnectionState.UpdateRequired => "Update required",
        _ => string.Empty,
    };

    /// <summary>Clears what belongs to one key sequence (pending keys, overlay, notice) and restores the default hints.</summary>
    public void ClearTransient()
    {
        Pending = string.Empty;
        Overlay = string.Empty;
        Notice = string.Empty;
        Hints = DefaultHints;
    }

    /// <summary>An age in words, as doc 101 section 1.1 asks: "under a minute", "5 min", "2 h", "3 days".</summary>
    public static string Age(TimeSpan age) => age switch
    {
        { TotalMinutes: < 1 } => "under a minute",
        { TotalHours: < 1 } => ((int)age.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min",
        { TotalDays: < 1 } => ((int)age.TotalHours).ToString(CultureInfo.InvariantCulture) + " h",
        { TotalDays: < 2 } => "1 day",
        _ => ((int)age.TotalDays).ToString(CultureInfo.InvariantCulture) + " days",
    };

    /// <summary>
    /// <paramref name="age"/> cut down to the unit <see cref="Age"/> shows it in (zero under a minute or below zero, whole minutes under an hour, whole
    /// hours under a day, whole days after), so two ages with the same text compare equal and a feed can skip a write that changes nothing.
    /// </summary>
    public static TimeSpan ShownAge(TimeSpan age) => age switch
    {
        { TotalMinutes: < 1 } => TimeSpan.Zero,
        { TotalHours: < 1 } => TimeSpan.FromMinutes((int)age.TotalMinutes),
        { TotalDays: < 1 } => TimeSpan.FromHours((int)age.TotalHours),
        _ => TimeSpan.FromDays((int)age.TotalDays),
    };

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
