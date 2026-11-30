using System.Runtime.CompilerServices;

namespace Bazaar.Server.Identity.Kek.Tests;

/// <summary>
/// The data-root key tests exercise the development opt-out of doc 63 section 8, which is honoured only with
/// <c>DOTNET_ENVIRONMENT=Development</c>. The tests that need the refusal set the key off explicitly.
/// </summary>
internal static class DevelopmentEnvironment
{
    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
}
