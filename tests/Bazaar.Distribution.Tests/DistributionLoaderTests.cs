using Bazaar.Distribution;

namespace Bazaar.Distribution.Tests;

public interface IProbe
{
    string Name { get; }
}

public sealed class PlainProbe : IProbe
{
    public string Name => "plain";
}

public sealed class NeedsArguments(string name) : IProbe
{
    public string Name => name;
}

public sealed class OptionalArguments(string name = "optional") : IProbe
{
    public string Name => name;
}

public static class ProbeLists
{
    public static IProbe One { get; } = new NamedProbe("one");

    public static IReadOnlyList<IProbe> Many { get; } = [new NamedProbe("a"), new NamedProbe("b")];

    public static IEnumerable<IProbe> FromMethod() => [new NamedProbe("m1"), new NamedProbe("m2")];

    public static string NotAProbe { get; } = "text";
}

public sealed class NamedProbe(string name) : IProbe
{
    public string Name => name;
}

public sealed class DistributionLoaderTests
{
    private const string _assembly = "Bazaar.Distribution.Tests";

    private static DistributionManifest Manifest(params DistributionEntry[] entries) => new("test", entries);

    [Fact]
    public void Loads_a_type_by_its_parameterless_constructor()
    {
        var loaded = DistributionLoader.Load<IProbe>(Manifest(new DistributionEntry(typeof(PlainProbe).FullName!, _assembly)));

        Assert.Equal("plain", Assert.Single(loaded).Instance.Name);
    }

    [Fact]
    public void A_constructor_whose_parameters_all_have_defaults_is_used()
    {
        var loaded = DistributionLoader.Load<IProbe>(Manifest(new DistributionEntry(typeof(OptionalArguments).FullName!, _assembly)));

        Assert.Equal("optional", Assert.Single(loaded).Instance.Name);
    }

    [Fact]
    public void A_member_supplies_one_instance_or_a_sequence_in_order()
    {
        var loaded = DistributionLoader.Load<IProbe>(Manifest(
            new DistributionEntry(typeof(ProbeLists).FullName!, _assembly, "One"),
            new DistributionEntry(typeof(ProbeLists).FullName!, _assembly, "Many"),
            new DistributionEntry(typeof(ProbeLists).FullName!, _assembly, "FromMethod")));

        Assert.Equal(["one", "a", "b", "m1", "m2"], loaded.Select(l => l.Instance.Name));
    }

    [Fact]
    public void A_supplied_instance_replaces_construction_for_its_exact_type()
    {
        var mine = new PlainProbe();

        var loaded = DistributionLoader.Load<IProbe>(Manifest(new DistributionEntry(typeof(PlainProbe).FullName!, _assembly)), [mine]);

        Assert.Same(mine, Assert.Single(loaded).Instance);
    }

    [Fact]
    public void An_entry_limited_to_another_system_loads_but_does_not_apply()
    {
        var other = OperatingSystem.IsWindows() ? "linux" : "windows";
        var loaded = DistributionLoader.Load<IProbe>(Manifest(
            new DistributionEntry(typeof(PlainProbe).FullName!, _assembly, Os: [other]),
            new DistributionEntry(typeof(PlainProbe).FullName!, _assembly)));

        Assert.False(loaded[0].Applies);
        Assert.True(loaded[1].Applies);
    }

    [Theory]
    [InlineData("No.Such.Type", _assembly, null, "no such type")]
    [InlineData("Bazaar.Distribution.Tests.PlainProbe", "No.Such.Assembly", null, "cannot be loaded")]
    [InlineData("Bazaar.Distribution.Tests.NeedsArguments", _assembly, null, "no public constructor that needs no arguments")]
    [InlineData("Bazaar.Distribution.Tests.ProbeLists", _assembly, "Missing", "no public static")]
    [InlineData("Bazaar.Distribution.Tests.ProbeLists", _assembly, "NotAProbe", "not a IProbe")]
    public void A_bad_entry_fails_with_a_message_that_names_it(string type, string assembly, string? member, string expected)
    {
        var ex = Assert.Throws<DistributionException>(() => DistributionLoader.Load<IProbe>(Manifest(new DistributionEntry(type, assembly, member))));

        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.Contains("'test'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_round_trips_and_ignores_comments()
    {
        var manifest = Manifest(new DistributionEntry("A.B", "A", "Modules", ["windows", "linux"], "note"), new DistributionEntry("C.D", "C"));

        var again = DistributionManifest.Parse(manifest.ToJson());

        Assert.Equal("test", again.Program);
        Assert.Equal(["A.B", "C.D"], again.Entries.Select(e => e.Type));
        Assert.Equal(["windows", "linux"], again.Entries[0].Os);
        Assert.Contains("\"type\": \"A.B\"", manifest.ToJson(), StringComparison.Ordinal);

        var commented = DistributionManifest.Parse("""{ "program": "p", /* c */ "entries": [ { "type": "T", "assembly": "A", }, ] }""");
        Assert.Single(commented.Entries);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "entries": [] }""")]
    [InlineData("""{ "program": "p", "entries": [ { "type": "T" } ] }""")]
    public void A_malformed_manifest_is_refused(string json) =>
        Assert.Throws<DistributionException>(() => DistributionManifest.Parse(json));
}
