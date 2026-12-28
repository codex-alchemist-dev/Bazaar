using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Materials;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Settings;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// The binder the Android head uses so reduce-transparency, battery saver and <c>client.materials</c> reach the phone chrome (doc 93
/// Materials; doc 101 section 6.1 Translucency): applied once at start, again after the setting changes, and again on resume.
/// </summary>
public class PhoneMaterialsBinderTests
{
    private static (Window Window, PhoneShell Shell) Show()
    {
        ThemedFrames.Apply("void");
        var registry = new PaneRegistry();
        registry.Register("bazaar.gc", d => new GenericPaneViewModel(d));
        var shell = new PhoneShell(registry);
        var window = new Window { Width = 412, Height = 915, Content = shell };
        window.Show();
        return (window, shell);
    }

    private static ClientSettingsStore Settings() =>
        new([new ClientSettingDefinition(MaterialSettings.Key, "auto", ["auto", "translucent", "opaque"])], null);

    private static bool StripOpaque(PhoneShell shell) => ((ISolidColorBrush)shell.Strip.Background!).Opacity >= 1;

    [AvaloniaFact]
    public void It_applies_the_policy_at_start()
    {
        var (window, shell) = Show();
        var policy = new SwitchablePolicy { Opaque = true };

        using var binder = new PhoneMaterialsBinder(shell, policy, post: run => run());

        Assert.True(StripOpaque(shell));
        Assert.True(PhoneMaterial.GetOpaque(shell.Gestures.Radial));
        window.Close();
    }

    [AvaloniaFact]
    public void A_change_of_client_materials_applies_the_policy_again()
    {
        var (window, shell) = Show();
        var settings = Settings();
        var policy = new SwitchablePolicy();
        using var binder = new PhoneMaterialsBinder(shell, policy, settings, post: run => run());
        Assert.False(StripOpaque(shell));

        // The settings binder has written the new level to the source by the time this binder's queued apply runs.
        policy.Opaque = true;
        settings.TrySetValue(MaterialSettings.Key, "opaque");

        Assert.True(StripOpaque(shell));
        Assert.True(PhoneMaterial.GetOpaque(shell.Gestures.Radial));
        window.Close();
    }

    [AvaloniaFact]
    public void Another_setting_does_not_apply_it()
    {
        var (window, shell) = Show();
        var settings = new ClientSettingsStore(
            [new ClientSettingDefinition(MaterialSettings.Key, "auto", ["auto", "translucent", "opaque"]), new ClientSettingDefinition("client.theme", "void")],
            null);
        var policy = new SwitchablePolicy();
        using var binder = new PhoneMaterialsBinder(shell, policy, settings, post: run => run());
        int before = policy.Calls;

        settings.TrySetValue("client.theme", "paper");

        Assert.Equal(before, policy.Calls);
        window.Close();
    }

    [AvaloniaFact]
    public void Resume_reads_the_environment_again_and_applies_it()
    {
        var (window, shell) = Show();
        var policy = new SwitchablePolicy();
        int refreshed = 0;
        using var binder = new PhoneMaterialsBinder(shell, policy, refreshEnvironment: () =>
        {
            refreshed++;
            // Battery saver came on while the app was in the background.
            policy.Opaque = true;
        }, post: run => run());
        Assert.False(StripOpaque(shell));

        binder.Refresh();

        Assert.Equal(1, refreshed);
        Assert.True(StripOpaque(shell));
        window.Close();
    }

    [AvaloniaFact]
    public void After_dispose_it_follows_nothing()
    {
        var (window, shell) = Show();
        var settings = Settings();
        var policy = new SwitchablePolicy();
        var binder = new PhoneMaterialsBinder(shell, policy, settings, post: run => run());
        binder.Dispose();
        policy.Opaque = true;

        settings.TrySetValue(MaterialSettings.Key, "opaque");
        binder.Refresh();

        Assert.False(StripOpaque(shell));
        window.Close();
    }

    [AvaloniaFact]
    public void It_posts_its_work_so_it_runs_after_the_settings_binder()
    {
        var (window, shell) = Show();
        var settings = Settings();
        var policy = new SwitchablePolicy();
        var queued = new List<Action>();
        using var binder = new PhoneMaterialsBinder(shell, policy, settings, post: queued.Add);
        int before = policy.Calls;

        settings.TrySetValue(MaterialSettings.Key, "opaque");

        Assert.Equal(before, policy.Calls);
        Assert.Single(queued);
        queued[0]();
        Assert.True(policy.Calls > before);
        window.Close();
    }

    private sealed class SwitchablePolicy : IMaterialPolicy
    {
        public bool Opaque { get; set; }

        public int Calls { get; private set; }

        public MaterialDecision Resolve(MaterialSurface surface)
        {
            Calls++;
            return Opaque
                ? new MaterialDecision(MaterialKind.Opaque, MaterialReason.ReduceTransparency)
                : new MaterialDecision(MaterialKind.Tinted, MaterialReason.Translucent);
        }
    }
}
