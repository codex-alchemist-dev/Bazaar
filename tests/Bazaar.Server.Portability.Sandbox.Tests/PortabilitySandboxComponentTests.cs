using Bazaar.Server.Portability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Portability.Sandbox.Tests;

// Doc 44 section 8.3: the Host composes the sandbox through its components, and the runner fails closed without an importer assembly.
public class PortabilitySandboxComponentTests
{
    private static readonly string _fixtures = typeof(HangImporter).Assembly.Location;
    private static readonly string _docx = typeof(DocxImporter).Assembly.Location;
    private static readonly string _hostPath = Path.Combine(Path.GetTempPath(), "Bazaar.Server.Portability.ParserHost.dll");

    private static IConfiguration EmptyConfiguration() => new ConfigurationBuilder().Build();

    private static ServiceProvider Compose(params ServiceDescriptor[] extra)
    {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton<IParserConfinement>(new TreeKillOnlyConfinement());
        foreach (var descriptor in extra) services.Add(descriptor);
        new PortabilitySandboxComponent().AddServices(services, EmptyConfiguration());
        return services.BuildServiceProvider();
    }

    private static ServiceDescriptor Importer(string path) => ServiceDescriptor.Singleton(new ParserImporterAssembly(path));

    [Fact]
    public void Runner_refuses_to_resolve_without_a_parser_importer_assembly()
    {
        using var provider = Compose(ServiceDescriptor.Singleton(new ParserHostAssembly(_hostPath)));

        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ParserSandboxRunner>());
        Assert.Contains("fail closed", error.Message);
    }

    [Fact]
    public void Runner_loads_each_contributed_importer_assembly_once_and_the_host_path()
    {
        using var provider = Compose(Importer(_fixtures), Importer(_docx), ServiceDescriptor.Singleton(new ParserHostAssembly(_hostPath)));

        var options = provider.GetRequiredService<ParserSandboxRunner>().Options;
        Assert.Equal([_fixtures, _docx], options.ImporterAssemblies);
        Assert.Equal(_hostPath, options.HostAssemblyPath);
    }

    [Fact]
    public void Duplicate_importer_paths_are_de_duplicated()
    {
        using var provider = Compose(Importer(_docx), Importer(_docx), Importer(_docx));

        Assert.Equal([_docx], provider.GetRequiredService<ParserSandboxRunner>().Options.ImporterAssemblies);
    }

    [Fact]
    public void Importer_component_contributes_exactly_one_assembly_for_the_portability_module()
    {
        var services = new ServiceCollection();
        new PortabilityImporterDocxComponent().AddServices(services, EmptyConfiguration());

        Assert.Single(services, d => d.ServiceType == typeof(ParserImporterAssembly));
        using var provider = services.BuildServiceProvider();
        Assert.Equal(_docx, provider.GetRequiredService<ParserImporterAssembly>().Path);
    }
}
