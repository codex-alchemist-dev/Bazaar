using System.Globalization;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.HardwareProbe;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.HardwareProbe;

/// <summary>One fact as the pane shows it. Text from a driver is untrusted, so it is cleaned and length-limited before display.</summary>
public sealed record FactLine(string Kind, string Attribute, string Value, string Confidence);

/// <summary>One axis tier as the pane shows it, in words.</summary>
public sealed record TierLine(string Axis, string Tier, bool Overridden);

/// <summary>
/// The Hardware pane (docs/design/74 section 5.6): what this device reported about itself and the tier the server gave it. A profile is a
/// device fingerprint, so the pane says who sees it. A tier that was never benchmarked is labelled an estimate. With no report yet, the
/// pane shows the floor that the client is using. Call on the UI thread.
/// </summary>
public sealed class HardwarePaneViewModel : IPaneViewModel
{
    /// <summary>The longest fact value the pane shows; the rest is cut.</summary>
    public const int MaxValueLength = 120;

    private readonly ClientHardwareProbe? _probe;
    private readonly TimeProvider _time;

    public HardwarePaneViewModel(ClientHardwareProbe? probe, TimeProvider? time = null, string? title = null)
    {
        _probe = probe;
        _time = time ?? TimeProvider.System;
        Title = title ?? "Hardware";
    }

    public string Kind => PaneKinds.Hardware;

    public string Title { get; }

    public event EventHandler? Changed;

    public bool IsConnected => _probe is not null;

    /// <summary>True while a probe is running.</summary>
    public bool Probing { get; private set; }

    /// <summary>The result of the last run in words, or empty.</summary>
    public string Note { get; private set; } = string.Empty;

    /// <summary>Who may see the profile (doc 74 section 11).</summary>
    public static string PrivacyLine => "This is a description of your device. It goes to the server and is shown to the owner and to you, and it is left out of telemetry unless the owner turns hardware context on.";

    public string StatusText => _probe is null
        ? "Hardware probing is not connected to this client."
        : _probe.Last is null ? "This device has not been probed in this session." : $"Probed {_probe.Last.Facts.Count} facts about this device.";

    public IReadOnlyList<FactLine> Facts => _probe?.Last?.Facts
        .Select(f => new FactLine(f.Kind, f.Attribute, Clean(f.Value), f.Confidence))
        .ToList() ?? [];

    public IReadOnlyList<string> Notes => _probe?.Last?.Notes ?? [];

    public IReadOnlyList<TierLine> Tiers => _probe?.Tiers.Current.Axes.Select(a => new TierLine(a.Axis, a.Tier, a.Overridden)).ToList() ?? [];

    /// <summary>The line under the tiers: where they came from, and that an uncalibrated table gives estimates.</summary>
    public string TierSourceText
    {
        get
        {
            if (_probe is null)
            {
                return string.Empty;
            }

            var source = _probe.Tiers;
            if (source.Cached is not { } cached)
            {
                return "No tier has been reported yet. Graphics and accelerator use the floor, the smallest setting, until the server answers.";
            }

            var age = _time.GetUtcNow() - cached.ReceivedAt;
            var ageText = age.TotalMinutes < 1 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} d ago";
            var estimate = cached.Report.Calibrated ? string.Empty : " These tiers are an estimate: the table has not been benchmarked.";
            return string.Format(CultureInfo.InvariantCulture, "From the server's answer received {0} (table version {1}).{2}", ageText, cached.Report.TableVersion, estimate);
        }
    }

    /// <summary>Probes this device and reports it. The owner can press this when hardware changed.</summary>
    public async Task RedetectAsync(CancellationToken cancellationToken = default)
    {
        if (_probe is null)
        {
            return;
        }

        Probing = true;
        Raise();
        try
        {
            var run = await _probe.RunAsync(cancellationToken).ConfigureAwait(true);
            Note = run.Uploaded ? "Probed and reported. The tiers below are the server's answer." : "Probed, but the server could not be reached, so the earlier tiers stay in force.";
        }
        finally
        {
            Probing = false;
            Raise();
        }
    }

    /// <summary>Cuts text from a driver to a safe display form: control characters out, length limited.</summary>
    public static string Clean(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var chars = value.Where(c => !char.IsControl(c)).Take(MaxValueLength + 1).ToArray();
        return chars.Length > MaxValueLength ? new string(chars, 0, MaxValueLength) + "..." : new string(chars);
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
