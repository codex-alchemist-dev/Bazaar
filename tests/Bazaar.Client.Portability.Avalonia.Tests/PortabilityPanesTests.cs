using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Commands;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Portability;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;
using Bazaar.Server.Portability;

namespace Bazaar.Client.Portability.Avalonia.Tests;

public class PortabilityPanesTests
{
    private static readonly IReadOnlySet<string> _noKeys = new HashSet<string>(StringComparer.Ordinal);

    private static PaneDescriptor Descriptor() => new(PortabilityImportPaneViewModel.PaneKind, "Import", string.Empty, JsonElement.Parse("{}"));

    private static PortabilityImportServices Services() =>
        new(new NoopCommitter(), new ImportWizard(new ImportPipeline([])), _noKeys, () => Task.FromResult<ImportSource?>(null));

    private sealed class NoopCommitter : IImportCommitter
    {
        public Task<ImportDryRunReport> DryRunAsync(ImportPipelineResult plan, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportDryRunReport(true, "hash", 0, 0));

        public Task<ImportCommitReport> CommitAsync(ImportPipelineResult plan, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportCommitReport(true, 0));
    }

    private sealed class RecordingNavigator : IPaneNavigator
    {
        public List<string> Shown { get; } = [];

        public bool Show(string paneKind)
        {
            Shown.Add(paneKind);
            return true;
        }
    }

    [Fact]
    public void The_pane_module_is_a_valid_client_module_that_declares_its_kind_and_palette_command()
    {
        var module = Assert.IsAssignableFrom<IClientModule>(new PortabilityImportPaneModule());

        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([PortabilityImportPaneViewModel.PaneKind], module.Manifest.PaneKinds);
        Assert.Equal([PortabilityImportPaneModule.ImportCommandId], module.Manifest.Commands);
    }

    [Fact]
    public void Without_import_services_the_pane_is_explicitly_unavailable_and_starts_no_import()
    {
        var reports = new List<string>();
        var registry = PaneRegistry.Compose([new PortabilityImportPaneModule()], new PaneModuleContext(Report: reports.Add));

        var pane = Assert.IsType<PortabilityImportPaneViewModel>(registry.Create(Descriptor()));

        Assert.Null(pane.Wizard);
        Assert.Equal(PortabilityImportPaneViewModel.UnavailableText, pane.UnavailableMessage);
        Assert.Empty(reports);
    }

    [Fact]
    public void With_import_services_the_pane_wraps_the_existing_wizard()
    {
        var registry = PaneRegistry.Compose(
            [new PortabilityImportPaneModule()],
            new PaneModuleContext().With(Services()));

        var pane = Assert.IsType<PortabilityImportPaneViewModel>(registry.Create(Descriptor()));

        Assert.NotNull(pane.Wizard);
        Assert.Null(pane.UnavailableMessage);
    }

    [Fact]
    public void The_palette_command_brings_the_import_pane_into_view()
    {
        var router = new CommandRouter();
        var navigator = new RecordingNavigator();
        PaneRegistry.Compose(
            [new PortabilityImportPaneModule()],
            new PaneModuleContext().With<ICommandRouter>(router).With<IPaneNavigator>(navigator));

        Assert.True(router.TryInvoke(PortabilityImportPaneModule.ImportCommandId));
        Assert.Equal([PortabilityImportPaneViewModel.PaneKind], navigator.Shown);
    }

    [AvaloniaFact]
    public void The_unavailable_pane_shows_its_explanation_as_text()
    {
        var registry = PaneRegistry.Compose([new PortabilityImportPaneModule()]);
        var pane = registry.Create(Descriptor());

        Assert.True(registry.TryBuildView(pane, out var built));

        Assert.Equal(PortabilityImportPaneViewModel.UnavailableText, Assert.IsType<TextBlock>(built).Text);
    }

    [AvaloniaFact]
    public void The_connected_pane_renders_the_import_wizard_view()
    {
        var registry = PaneRegistry.Compose(
            [new PortabilityImportPaneModule()],
            new PaneModuleContext().With(Services()));
        var pane = registry.Create(Descriptor());

        Assert.True(registry.TryBuildView(pane, out var built));

        Assert.IsType<ImportWizardView>(built);
    }
}
