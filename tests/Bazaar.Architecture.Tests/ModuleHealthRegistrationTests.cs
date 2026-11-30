using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Doc 46 section 10 (MANDATORY): every module implements the health contract, and a module without one does not load. Every component
/// (a class implementing <c>ICdaxModule</c>) in <c>src</c> must register one, either with <c>services.AddModuleHealth(Manifest)</c> (the honest
/// manifest-derived default) or by registering its own <c>IModuleHealth</c>. The baseline is empty and there is no list to add to: a new
/// component that registers no contract fails this test, and so would the load gate at run time. The only exemption is a wrapper that
/// delegates to an inner component.
/// </summary>
public sealed class ModuleHealthRegistrationTests
{
    private static readonly Regex _component = new(@"\bclass\s+\w+[^{;]*?\bICdaxModule\b", RegexOptions.CultureInvariant);
    private static readonly Regex _registers = new(@"\bAddModuleHealth\s*\(|\bIModuleHealth\b", RegexOptions.CultureInvariant);

    /// <summary>Repo-relative paths of source files that declare a component and register no health contract.</summary>
    internal static IEnumerable<string> ComponentsWithoutContract(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Where(s => _component.IsMatch(s.Text) && !_registers.IsMatch(s.Text) && !IsWrapper(s.Text))
            .Select(s => s.Path.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    // A wrapper holds the component it decorates (private sealed class X(ICdaxModule inner, ...) : ICdaxModule) and registers through it.
    private static bool IsWrapper(string text) => Regex.IsMatch(text, @"\bclass\s+\w+\s*\([^)]*\bICdaxModule\s+inner\b", RegexOptions.CultureInvariant);

    [Fact]
    public void Every_component_registers_a_health_contract()
    {
        var offenders = ComponentsWithoutContract(ArchitectureRules.SourceFiles([Path.Combine(RepoPaths.Root, "src")]))
                        .ToArray();

        Assert.True(
            offenders.Length == 0,
            "These components register no module health contract (doc 46 section 10). Add `services.AddModuleHealth(Manifest);` to AddServices, or register an IModuleHealth:\n"
            + string.Join('\n', offenders));
    }

    [Fact]
    public void The_predicate_flags_a_component_without_a_contract_and_passes_the_others()
    {
        Assert.Equal(["src/A/A.cs"], ComponentsWithoutContract(
        [
            ("src/A/A.cs", "public sealed class AComponent : ICdaxModule { public void AddServices(IServiceCollection services, IConfiguration c) { } }"),
            ("src/B/B.cs", "public sealed class BComponent : ICdaxModule { public void AddServices(IServiceCollection services, IConfiguration c) { services.AddModuleHealth(Manifest); } }"),
            ("src/C/C.cs", "public sealed class CComponent : ICdaxModule { void AddServices(IServiceCollection s, IConfiguration c) { s.AddSingleton<IModuleHealth, CHealth>(); } }"),
            ("src/D/D.cs", "private sealed class Wrapper(ICdaxModule inner, Func<bool> ok) : ICdaxModule { }"),
            ("src/E/E.cs", "public sealed class NotAComponent { }"),
        ]).ToArray());
    }
}
