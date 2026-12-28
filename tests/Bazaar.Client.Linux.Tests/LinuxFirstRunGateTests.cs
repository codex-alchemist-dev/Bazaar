using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Shell;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Linux.Tests;

/// <summary>
/// Doc 101 section 6 and doc 45 section 2.6 on the Linux head (doc 30): a <c>--first-run</c> start shows the first-run screen over the
/// shell, which is built but hidden; a pane opened meanwhile lands behind it and the key layer stands aside. When first run completes
/// the screen leaves, the shell shows and the dashboard opens. Frames go to <c>BAZAAR_SCREENSHOT_DIR</c> when it is set.
/// </summary>
public sealed class LinuxFirstRunGateTests : IDisposable
{
    private const string _directoryVariable = "BAZAAR_SCREENSHOT_DIR";
    private readonly string _state = Path.Combine(Path.GetTempPath(), "bazaar-linux-first-run-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private LinuxHead Create(string theme, params string[] args)
    {
        LinuxTheme.Apply(Application.Current, theme, _ => { });
        var paths = new LinuxPaths(_state);
        var updates = UpdateHost.Create(_ => null, _state, _ => { }, TimeProvider.System, action => action());
        return LinuxHead.Create(new LinuxHeadOptions(null, paths, args, updates, _state, "test", _ => { }));
    }

    private static async Task OpenAsync(LinuxHead head)
    {
        head.Window.Width = 1500;
        head.Window.Height = 950;
        head.Window.Show();
        for (var i = 0; i < 200 && head.Keys is null; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }

        head.Window.UpdateLayout();
    }

    private static ShellColumns Shell(LinuxHead head) => head.Window.GetLogicalDescendants().OfType<ShellColumns>().Single();

    private static bool Shows(Window window, Control control) =>
        window.GetVisualDescendants().Contains(control) && control.IsEffectivelyVisible;

    [AvaloniaFact]
    public async Task The_first_run_screen_covers_the_hidden_shell_until_first_run_completes()
    {
        await using var head = Create("void", FirstRunScreens.FirstRunSwitch);
        await OpenAsync(head);
        var firstRun = Assert.IsType<FirstRunScreen>(head.FirstRun);
        var shell = Shell(head);

        Assert.True(Shows(head.Window, firstRun.View), "The first-run screen was replaced when the shell installed.");
        Assert.False(shell.IsEffectivelyVisible);
        Assert.Contains(FirstRunGate.ModalClass, firstRun.View.Classes);

        // A pane opened meanwhile lands behind the gate; the screen keeps the window.
        await head.ShowAsync(PaneKinds.Kanban);
        Assert.True(Shows(head.Window, firstRun.View));
        Assert.False(shell.IsEffectivelyVisible);

        firstRun.Complete();
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(firstRun.View, head.Window.GetVisualDescendants());
        Assert.True(Shows(head.Window, shell));
        Assert.Equal(PaneKinds.Dashboard, head.ShownKind);
        head.Window.Close();
    }

    [AvaloniaFact]
    public async Task The_key_layer_stands_aside_until_first_run_completes()
    {
        await using var head = Create("void", FirstRunScreens.SignInSwitch);
        await OpenAsync(head);
        var keys = Assert.IsType<Bazaar.Ex.Head.MnemonicHeadHost>(head.Keys);
        Assert.True(keys.Shell.Suspended);

        head.Window.KeyPress(Key.L, RawInputModifiers.None, PhysicalKey.None, "l");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(head.Regions.Active);

        head.FirstRun!.Complete();
        Dispatcher.UIThread.RunJobs();
        Assert.False(keys.Shell.Suspended);

        head.Window.KeyPress(Key.L, RawInputModifiers.None, PhysicalKey.None, "l");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Bazaar.Client.Focus.FocusRegion.Chat, head.Regions.Active);
        head.Window.Close();
    }

    [AvaloniaFact]
    public async Task A_start_without_a_first_run_switch_has_no_gate_and_live_keys()
    {
        await using var head = Create("void");
        await OpenAsync(head);

        Assert.Null(head.FirstRun);
        Assert.True(Shows(head.Window, Shell(head)));
        Assert.False(Assert.IsType<Bazaar.Ex.Head.MnemonicHeadHost>(head.Keys).Shell.Suspended);
        head.Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task First_run_frames_render_the_screen_then_the_shell(string theme)
    {
        await using var head = Create(theme, FirstRunScreens.FirstRunSwitch);
        await OpenAsync(head);
        Save(head.Window, $"first-run-{theme}-1500-screen");

        head.FirstRun!.Complete();
        Dispatcher.UIThread.RunJobs();
        head.Window.UpdateLayout();
        Save(head.Window, $"first-run-{theme}-1500-shell");
        head.Window.Close();
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable(_directoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    // Counts distinct colours over a coarse grid: a screen with text, borders and fields gives many, a blank frame one or two.
    private static void AssertNotBlank(WriteableBitmap bitmap, string name)
    {
        var colours = new HashSet<int>();
        using var locked = bitmap.Lock();
        for (var y = 0; y < locked.Size.Height; y += 3)
        {
            for (var x = 0; x < locked.Size.Width; x += 3)
            {
                colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
            }
        }

        Assert.True(colours.Count > 8, $"The {name} frame rendered blank ({colours.Count} colours).");
    }
}
