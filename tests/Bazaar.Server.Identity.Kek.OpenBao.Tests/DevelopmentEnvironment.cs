using System.Runtime.CompilerServices;

namespace Bazaar.Server.Identity.Kek.OpenBao.Tests;

/// <summary>
/// Tests that build the KEK from a data root alone use the development opt-out of doc 63 section 8, which is honoured only with
/// <c>DOTNET_ENVIRONMENT=Development</c>.
/// </summary>
internal static class DevelopmentEnvironment
{
    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
}
