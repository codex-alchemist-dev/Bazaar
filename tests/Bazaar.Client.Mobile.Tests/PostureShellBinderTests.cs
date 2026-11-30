using Avalonia.Headless.XUnit;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Mobile;
using Bazaar.Client.Panes.Abstractions;

namespace Bazaar.Client.Mobile.Tests;

public class PostureShellBinderTests
{
    private static readonly FoldSnapshot _flat = new(true, FoldState.Flat, false, false);
    private static readonly FoldSnapshot _halfOpen = new(true, FoldState.HalfOpened, true, false);

    [AvaloniaFact]
    public void Binding_applies_the_initial_posture_at_once()
    {
        using var source = new TestPostureSource(_flat);
        var shell = new PhoneShell(Registry("a", "b"));

        using var binder = new PostureShellBinder(source, shell, () => 900, HalfOpenLayoutPolicy.UnfoldedIfWide);

        Assert.Equal(LayoutVariant.Unfolded, binder.Layout);
        Assert.Equal(LayoutVariant.Unfolded, shell.Layout);
    }

    [AvaloniaFact]
    public void Each_posture_change_switches_the_shell_locally()
    {
        var width = 900.0;
        using var source = new TestPostureSource();
        var shell = new PhoneShell(Registry("a", "b"));
        using var binder = new PostureShellBinder(source, shell, () => width, HalfOpenLayoutPolicy.UnfoldedIfWide);

        source.Push(_flat);
        Assert.Equal(LayoutVariant.Unfolded, shell.Layout);

        // The cover screen has no hinge and is narrow, so it gets the folded layout. The head re-applies on a width change.
        width = 360;
        source.Push(new FoldSnapshot(true, FoldState.Flat, false, true));
        binder.Apply(source.Current);
        Assert.Equal(LayoutVariant.Folded, shell.Layout);
        Assert.Equal(LayoutVariant.Folded, binder.Layout);
    }

    [AvaloniaFact]
    public void A_phone_with_no_fold_follows_its_width()
    {
        var width = 400.0;
        using var source = new TestPostureSource();
        var shell = new PhoneShell(Registry("a", "b"));
        using var binder = new PostureShellBinder(source, shell, () => width, HalfOpenLayoutPolicy.UnfoldedIfWide);

        Assert.Equal(LayoutVariant.Folded, shell.Layout);

        width = 900;
        binder.Apply(source.Current);
        Assert.Equal(LayoutVariant.Unfolded, shell.Layout);
    }

    [AvaloniaFact]
    public void Half_open_follows_the_width_the_head_reports()
    {
        using var source = new TestPostureSource();
        var width = 400.0;
        var shell = new PhoneShell(Registry("a", "b"));
        using var binder = new PostureShellBinder(source, shell, () => width, HalfOpenLayoutPolicy.UnfoldedIfWide);

        source.Push(_halfOpen);
        Assert.Equal(LayoutVariant.Folded, shell.Layout);

        width = 700;
        binder.Apply(Postures.HalfOpen);
        Assert.Equal(LayoutVariant.Unfolded, shell.Layout);
    }

    [AvaloniaFact]
    public void Disposing_the_binder_stops_following_the_source()
    {
        var width = 360.0;
        using var source = new TestPostureSource();
        var shell = new PhoneShell(Registry("a", "b"));
        var binder = new PostureShellBinder(source, shell, () => width, HalfOpenLayoutPolicy.UnfoldedIfWide);
        binder.Dispose();

        width = 900;
        source.Push(_flat);

        Assert.Equal(LayoutVariant.Folded, shell.Layout);
    }

    private static PaneRegistry Registry(params string[] kinds)
    {
        var registry = new PaneRegistry();
        foreach (var kind in kinds)
        {
            registry.Register(kind, descriptor => new GenericPaneViewModel(descriptor));
        }

        return registry;
    }
}
