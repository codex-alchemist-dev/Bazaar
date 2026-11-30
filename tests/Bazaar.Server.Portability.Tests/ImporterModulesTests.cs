using Bazaar.Server.Portability.Sandbox;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Portability.Tests;

/// <summary>Doc 44 section 9 (decision D3): each importer is its own module, registered through its component.</summary>
public class ImporterModulesTests
{
    [Theory]
    [InlineData(typeof(PortabilityImporterDocxComponent), typeof(DocxImporter), "portability-importer-docx")]
    [InlineData(typeof(PortabilityImporterMilanoteComponent), typeof(MilanoteImporter), "portability-importer-milanote")]
    [InlineData(typeof(PortabilityImporterMiroComponent), typeof(MiroImporter), "portability-importer-miro")]
    [InlineData(typeof(PortabilityImporterObsidianComponent), typeof(ObsidianImporter), "portability-importer-obsidian")]
    [InlineData(typeof(PortabilityImporterTrelloComponent), typeof(TrelloImporter), "portability-importer-trello")]
    [InlineData(typeof(PortabilityImporterChatLogComponent), typeof(ChatLogImporter), "portability-importer-chatlog")]
    public void Importer_module_has_a_manifest_and_registers_its_own_assembly(Type componentType, Type importerType, string id)
    {
        var module = Assert.IsAssignableFrom<ICdaxModule>(Activator.CreateInstance(componentType));
        Assert.Equal(id, module.Manifest.Id);

        var services = new ServiceCollection();
        module.AddServices(services, new ConfigurationBuilder().Build());

        var registered = services
            .Where(d => d.ServiceType == typeof(ParserImporterAssembly))
            .Select(d => ((ParserImporterAssembly)d.ImplementationInstance!).Path)
            .ToList();
        Assert.Equal([importerType.Assembly.Location], registered);
    }

    [Fact]
    public void Core_assembly_no_longer_contains_the_importers()
    {
        var core = typeof(ImportKinds).Assembly;
        Assert.Null(core.GetType("Bazaar.Server.Portability.DocxImporter"));
        Assert.Null(core.GetType("Bazaar.Server.Portability.TrelloImporter"));
    }
}
