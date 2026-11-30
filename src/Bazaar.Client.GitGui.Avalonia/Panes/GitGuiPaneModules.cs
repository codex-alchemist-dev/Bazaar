using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.GitGui.ViewModels;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;

namespace Bazaar.Client.GitGui.Panes;

/// <summary>Registers pane <c>git.view</c>. Reads <see cref="IGitRepoSource"/> from the context; without one the pane says so.</summary>
public sealed class GitViewPaneModule : IPaneModule, IClientModule
{
    public string Id => GitGuiPaneKinds.View;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(GitViewPaneModule), GitGuiPaneKinds.View, [GitGuiPaneKinds.View], ["ui:pane"]);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        var source = context.Get<IGitRepoSource>();
        registry.Register(GitGuiPaneKinds.View, descriptor => new GitViewPaneViewModel(descriptor, source is null ? null : new GitViewViewModel(source)));
        registry.RegisterView<GitViewPaneViewModel>(GitGuiPaneViews.View);
    }
}

/// <summary>Registers pane <c>git.prs</c>.</summary>
public sealed class GitPrsPaneModule : IPaneModule, IClientModule
{
    public string Id => GitGuiPaneKinds.Prs;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(GitPrsPaneModule), GitGuiPaneKinds.Prs, [GitGuiPaneKinds.Prs], ["ui:pane"]);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        var services = GitGuiServices.From(context);
        registry.Register(GitGuiPaneKinds.Prs, descriptor => new GitPrsPaneViewModel(descriptor, services));
        registry.RegisterView<GitPrsPaneViewModel>(GitGuiPaneViews.Prs);
    }
}

/// <summary>Registers pane <c>git.pr</c>.</summary>
public sealed class GitPrPaneModule : IPaneModule, IClientModule
{
    public string Id => GitGuiPaneKinds.Pr;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(GitPrPaneModule), GitGuiPaneKinds.Pr, [GitGuiPaneKinds.Pr], ["ui:pane"]);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        var services = GitGuiServices.From(context);
        registry.Register(GitGuiPaneKinds.Pr, descriptor => new GitPrPaneViewModel(descriptor, services));
        registry.RegisterView<GitPrPaneViewModel>(GitGuiPaneViews.Pr);
    }
}

/// <summary>Registers pane <c>git.diff</c>.</summary>
public sealed class GitDiffPaneModule : IPaneModule, IClientModule
{
    public string Id => GitGuiPaneKinds.Diff;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(GitDiffPaneModule), GitGuiPaneKinds.Diff, [GitGuiPaneKinds.Diff], ["ui:pane"]);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        var services = GitGuiServices.From(context);
        registry.Register(GitGuiPaneKinds.Diff, descriptor => new GitDiffPaneViewModel(descriptor, services));
        registry.RegisterView<GitDiffPaneViewModel>(GitGuiPaneViews.DiffPane);
    }
}
