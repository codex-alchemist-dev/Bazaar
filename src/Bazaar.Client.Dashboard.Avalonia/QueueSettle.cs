using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Dashboard;

/// <summary>
/// The dashboard's one orchestrated motion moment (doc 101 section 1.1, "Motion"): when the dashboard first shows a queue after the
/// client starts, the queue rows settle in once, quickly. Each row fades in and rises at most <see cref="Distance"/> px over the
/// subtle duration (<see cref="MotionTokens.SubtleDuration"/>, 160 ms), each starting a quarter of that after the one above, so five
/// rows take about a third of a second. Nothing else on the dashboard moves, it never plays again in the same run, and under reduced
/// motion it does not play at all: the rows show in their place at once. Frames are asked for only while it plays.
/// </summary>
public static class QueueSettle
{
    /// <summary>How far below its place a row starts, in device-independent pixels (desktop subtle level: at most 4 px).</summary>
    public const double Distance = 4;

    /// <summary>Rows after this many start together, so a long queue does not take long to settle.</summary>
    public const int MaxStaggeredRows = 5;

    private static int _played;

    /// <summary>The gap between two rows' starts: a quarter of <paramref name="duration"/>.</summary>
    public static TimeSpan Stagger(TimeSpan duration) => duration / 4;

    /// <summary>
    /// Opacity and offset of row <paramref name="index"/> <paramref name="elapsed"/> after the settle started: hidden and
    /// <see cref="Distance"/> below its place until its turn, then an ease-out (cubic) to fully shown and in place.
    /// </summary>
    public static (double Opacity, double OffsetY) At(int index, TimeSpan elapsed, TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var local = elapsed - (Stagger(duration) * Math.Min(index, MaxStaggeredRows));
        if (local <= TimeSpan.Zero) return (0, Distance);
        if (duration <= TimeSpan.Zero || local >= duration) return (1, 0);
        var t = local / duration;
        var inv = 1 - t;
        var eased = 1 - (inv * inv * inv);
        return (eased, Distance * (1 - eased));
    }

    /// <summary>How long a settle of <paramref name="rows"/> rows takes from the first row's start to the last row at rest.</summary>
    public static TimeSpan Total(int rows, TimeSpan duration) =>
        rows <= 0 ? TimeSpan.Zero : duration + (Stagger(duration) * Math.Min(rows - 1, MaxStaggeredRows));

    // Once per run: the first dashboard that shows a queue claims it.
    internal static bool Claim() => Interlocked.Exchange(ref _played, 1) == 0;

    // Tests start each case as a fresh run.
    internal static void Reset() => Interlocked.Exchange(ref _played, 0);

    /// <summary>
    /// Plays the settle on <paramref name="rows"/>, or does nothing under reduced motion. Returns null when it did not play, else an
    /// action that stops it and puts every row in its place (the view calls it when it leaves the window mid-settle).
    /// </summary>
    internal static Action? Play(IReadOnlyList<Control> rows, MotionSettings settings, IFrameDriver driver)
    {
        if (rows.Count == 0 || settings.Effective == MotionLevel.Reduced) return null;
        var duration = settings.Tokens.SubtleDuration;
        foreach (var row in rows) Show(row, 0, Distance);
        TimeSpan? start = null;
        var stopped = false;
        void Frame(TimeSpan now)
        {
            if (stopped) return;
            start ??= now;
            var elapsed = now - start.Value;
            var running = false;
            for (var i = 0; i < rows.Count; i++)
            {
                var (opacity, dy) = At(i, elapsed, duration);
                Show(rows[i], opacity, dy);
                running |= opacity < 1;
            }

            // A level change to reduced in mid-play puts every row in its place at once.
            if (settings.Effective == MotionLevel.Reduced)
            {
                foreach (var row in rows) Show(row, 1, 0);
                return;
            }

            if (running) driver.RequestFrame(Frame);
        }

        driver.RequestFrame(Frame);
        return () =>
        {
            if (stopped) return;
            stopped = true;
            foreach (var row in rows) Show(row, 1, 0);
        };
    }

    // At rest a row carries no transform at all.
    private static void Show(Control row, double opacity, double dy)
    {
        row.Opacity = opacity;
        row.RenderTransform = dy == 0 ? null : new TranslateTransform(0, dy);
    }
}
