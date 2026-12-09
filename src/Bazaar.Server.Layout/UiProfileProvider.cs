using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Wire;

namespace Bazaar.Server.Layout;

/// <summary>
/// Merges the default layouts with what every <see cref="IUiProfileContribution"/> adds (doc 02, server-driven layout). A
/// contribution that throws is skipped, so one broken module never takes the shell down. The revision is
/// <c>start time in milliseconds + changes</c>, so it rises across restarts and whenever the content changes.
/// </summary>
public sealed class UiProfileProvider : IUiProfileProvider
{
    private readonly IReadOnlyList<IUiProfileContribution> _contributions;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Fingerprint, long Revision)> _seen = [];
    private static readonly JsonSerializerOptions _options = new() { WriteIndented = false };
    private long _last;

    /// <param name="contributions">The registered contributions, merged in order.</param>
    /// <param name="clock">The clock behind the revision base. Null uses the system clock.</param>
    public UiProfileProvider(IEnumerable<IUiProfileContribution> contributions, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(contributions);
        _contributions = contributions.ToArray();
        _clock = clock ?? TimeProvider.System;
        _last = _clock.GetUtcNow().ToUnixTimeMilliseconds();
    }

    /// <inheritdoc />
    public async ValueTask<UiProfile> GetAsync(UiProfileContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var variants = DefaultUiLayouts.Variants().ToDictionary(v => v.Posture, StringComparer.Ordinal);
        var widgets = new List<UiWidget>();
        var nav = new List<UiNavItem>(DefaultUiLayouts.Navigation);
        var commands = new List<UiCommand>();
        var overrides = new List<UiSetting>();
        var prefs = new List<UiSetting>();

        foreach (var contribution in _contributions)
        {
            UiContribution part;
            try
            {
                part = await contribution.ContributeAsync(context, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var variant in part.Variants ?? [])
            {
                variants[variant.Posture] = variant;
            }

            AddById(widgets, part.StartScreen, w => w.Id);
            AddById(nav, part.Navigation, n => n.Id);
            AddById(commands, part.Commands, c => c.Id);
            AddByKey(overrides, part.Overrides);
            AddByKey(prefs, part.Preferences);
        }

        var theme = new UiThemeRef("default", 1);
        var ordered = variants.Values.OrderBy(v => v.Posture, StringComparer.Ordinal).ToArray();
        var fingerprint = Fingerprint(theme, ordered, widgets, nav, commands, overrides, prefs);
        var revision = RevisionFor($"{context.PrincipalId}|{context.DeviceClass}", fingerprint);
        return new UiProfile(revision, context.DeviceClass, theme, ordered, widgets, nav, commands, overrides, prefs);
    }

    private long RevisionFor(string key, string fingerprint)
    {
        lock (_gate)
        {
            if (_seen.TryGetValue(key, out var known) && known.Fingerprint == fingerprint)
            {
                return known.Revision;
            }

            _last = Math.Max(_last + 1, _clock.GetUtcNow().ToUnixTimeMilliseconds());
            _seen[key] = (fingerprint, _last);
            return _last;
        }
    }

    private static void AddById<T>(List<T> into, IReadOnlyList<T>? items, Func<T, string> id)
    {
        foreach (var item in items ?? [])
        {
            var index = into.FindIndex(existing => id(existing) == id(item));
            if (index >= 0)
            {
                into[index] = item;
            }
            else
            {
                into.Add(item);
            }
        }
    }

    private static void AddByKey(List<UiSetting> into, IReadOnlyList<UiSetting>? items)
    {
        foreach (var item in items ?? [])
        {
            var index = into.FindIndex(existing => existing.Key == item.Key);
            if (index >= 0)
            {
                into[index] = item;
            }
            else
            {
                into.Add(item);
            }
        }
    }

    private static string Fingerprint(params object[] parts)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(parts, _options);
        return Convert.ToHexString(SHA256.HashData(json));
    }
}

/// <summary>The layouts the server ships when no module contributes any (doc 02; doc 29 for the phone).</summary>
public static class DefaultUiLayouts
{
    /// <summary>The default navigation entries.</summary>
    public static IReadOnlyList<UiNavItem> Navigation { get; } =
    [
        new UiNavItem("gc", "Chats", "gc"),
    ];

    /// <summary>One variant per posture and per width class.</summary>
    public static IReadOnlyList<UiVariant> Variants() =>
    [
        Single("folded"),
        Single("compact"),
        Split("unfolded"),
        Split("half-open"),
        Split("regular"),
        Split("wide"),
    ];

    private static UiVariant Single(string posture) => new(posture,
    [
        new UiLayoutNode(0, null, "stack", null, null),
        new UiLayoutNode(1, 0, null, "gc", "gc.main"),
    ]);

    private static UiVariant Split(string posture) => new(posture,
    [
        new UiLayoutNode(0, null, "split", null, null),
        new UiLayoutNode(1, 0, null, "nav", "nav.main"),
        new UiLayoutNode(2, 0, null, "gc", "gc.main"),
    ]);
}
