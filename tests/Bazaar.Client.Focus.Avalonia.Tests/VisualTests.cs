using Avalonia;
using Avalonia.Headless.XUnit;

namespace Bazaar.Client.Focus.Avalonia.Tests;

/// <summary>
/// Frames for a person to judge: the mock three-column shell with nothing focused and with each region active, on Void tokens put
/// into the application resources. PNGs go to <c>BAZAAR_SCREENSHOT_DIR</c> when set; every frame must be non-blank.
/// </summary>
public sealed class VisualTests
{
    [AvaloniaFact]
    public void Shell_frames_for_each_active_region()
    {
        var resources = Application.Current!.Resources;
        MockShell.AddTokens(resources);
        try
        {
            var shell = new MockShell();
            shell.Window.Show();
            using var rail = new ListSelectable(shell.Rail);
            var map = new RegionMap();
            map.Register(FocusRegion.Rail, rail);
            using var ring = FocusRing.Attach(map, shell.Window);

            Screenshots.Save(shell.Window, "focus-none");
            map.Focus(FocusRegion.Rail);
            map.MoveSelection(2);
            Screenshots.Save(shell.Window, "focus-rail");
            map.MoveRegion(1);
            Screenshots.Save(shell.Window, "focus-chat");
            map.MoveRegion(1);
            Screenshots.Save(shell.Window, "focus-panes");
            shell.Window.Close();
        }
        finally
        {
            foreach (var key in new[]
                     {
                         "Bazaar.brush.color.accent.default", "Bazaar.brush.color.border.default", "Bazaar.brush.color.background.base",
                         "Bazaar.brush.color.background.surface", "Bazaar.radius.md", "Bazaar.focus.ring.width",
                     })
            {
                resources.Remove(key);
            }
        }
    }
}
