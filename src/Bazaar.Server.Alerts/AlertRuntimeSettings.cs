namespace Bazaar.Server.Alerts;

/// <summary>
/// The operator settings the running module reads on every use (docs/design/96 section 11), as one holder the settings bridge writes
/// and the lifecycle, service and sweep read. Each field starts at the key's shipped default, so without a settings store nothing
/// changes. Single values, so a reader never sees a torn update.
/// </summary>
public sealed class AlertRuntimeSettings
{
    private long _snoozeMaxTicks = TimeSpan.FromHours(AlertSettings.SnoozeMaxHours.Default).Ticks;
    private int _publishPerMinute = AlertSettings.PublishPerMinute.Default;
    private int _remindersPerHour = AlertSettings.RemindersPerHourPerRecipient.Default;
    private volatile AlertQuietWindow? _quiet;
    private volatile bool _redEmergencyInterrupt = AlertSettings.RedEmergencyInterrupt.Default;
    private int _retentionDays = AlertSettings.RetentionDays.Default;

    /// <summary>Longest snooze (<c>alerts.snooze_max_hours</c>).</summary>
    public TimeSpan SnoozeMax
    {
        get => new(Interlocked.Read(ref _snoozeMaxTicks));
        set => Interlocked.Exchange(ref _snoozeMaxTicks, value.Ticks);
    }

    /// <summary>Publications one producer may make per minute (<c>alerts.publish.per_minute</c>).</summary>
    public int PublishPerMinute
    {
        get => Volatile.Read(ref _publishPerMinute);
        set => Volatile.Write(ref _publishPerMinute, value);
    }

    /// <summary>Reminder lines one target gets per hour before they fold (<c>alerts.reminders_per_hour_per_recipient</c>).</summary>
    public int RemindersPerHourPerRecipient
    {
        get => Volatile.Read(ref _remindersPerHour);
        set => Volatile.Write(ref _remindersPerHour, value);
    }

    /// <summary>The daily quiet window (<c>alerts.quiet_window</c>), or null when off.</summary>
    public AlertQuietWindow? QuietWindow
    {
        get => _quiet;
        set => _quiet = value;
    }

    /// <summary>Whether a red alert asks the Interrupt System for an emergency push (<c>alerts.red.emergency_interrupt</c>). Read here; the interrupt push is not built.</summary>
    public bool RedEmergencyInterrupt
    {
        get => _redEmergencyInterrupt;
        set => _redEmergencyInterrupt = value;
    }

    /// <summary>Days a resolved alert is kept (<c>alerts.retention_days</c>). Read here; no store prunes by it yet.</summary>
    public int RetentionDays
    {
        get => Volatile.Read(ref _retentionDays);
        set => Volatile.Write(ref _retentionDays, value);
    }
}
