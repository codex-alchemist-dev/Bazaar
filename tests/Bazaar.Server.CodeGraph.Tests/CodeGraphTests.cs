using System.Text.Json;
using Bazaar.CodeGraph;
using Bazaar.Server.CodeGraph;
using Bazaar.Server.Constellation.GraphRetrieval;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CodeGraph.Tests;

public sealed class CodeGraphTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("codegraph").FullName;
    private readonly CodeGraphSettings _settings = new() { Projects = new Dictionary<string, string>() };

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string rel, string text)
    {
        var path = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private CodeProjectGraph Build(CodeGraphSettings? settings = null) => new CodeGraphBuilder(settings ?? _settings, new Roots(_root)).Build("p", _root);

    private sealed class Roots(string root) : ICodeProjectRoots
    {
        public string? Resolve(string project) => project == "p" ? root : null;
    }

    private void Chain()
    {
        // A uses B, B uses C, C uses A (a cycle), D uses A, E is alone.
        Write("src/A.cs", "namespace N; class A { B b; }");
        Write("src/B.cs", "namespace N; class B { C c; }");
        Write("src/C.cs", "namespace N; class C { A a; }");
        Write("src/D.cs", "namespace N; class D { A a; }");
        Write("src/E.cs", "namespace N; class E { }");
    }

    [Fact]
    public void Builder_links_a_file_to_the_file_declaring_the_type_it_uses()
    {
        Chain();
        var g = Build();
        Assert.Contains(g.References, r => r is { From: "src/A.cs", To: "src/B.cs", Confidence: CodeReferenceConfidence.Extracted });
        Assert.DoesNotContain(g.References, r => r.From == "src/E.cs");
        Assert.Equal(5, g.Files.Count);
        Assert.All(g.Files, f => Assert.NotNull(f.Sha256));
    }

    [Fact]
    public void A_file_never_refers_to_itself_and_framework_types_are_dropped()
    {
        Write("a.cs", "class Foo { Foo f; List<string> l; }");
        var g = Build();
        Assert.Empty(g.References);
    }

    [Fact]
    public void Namespace_in_scope_narrows_a_shared_name()
    {
        Write("x/Widget.cs", "namespace X; public class Widget { }");
        Write("y/Widget.cs", "namespace Y; public class Widget { }");
        Write("use.cs", "using X; class U { Widget w; }");
        var refs = Build().References.Where(r => r.From == "use.cs").ToList();
        var only = Assert.Single(refs);
        Assert.Equal("x/Widget.cs", only.To);
    }

    [Fact]
    public void Two_or_three_candidates_out_of_scope_are_ambiguous_and_more_are_dropped()
    {
        for (var i = 0; i < 2; i++)
        {
            Write($"n{i}/Dup.cs", $"namespace N{i}; class Dup {{ }}");
        }

        Write("u.cs", "class U { Dup d; }");
        Assert.All(Build().References.Where(r => r.From == "u.cs"), r => Assert.Equal(CodeReferenceConfidence.Ambiguous, r.Confidence));
        Assert.Equal(2, Build().References.Count(r => r.From == "u.cs"));

        for (var i = 2; i < 5; i++)
        {
            Write($"n{i}/Dup.cs", $"namespace N{i}; class Dup {{ }}");
        }

        Assert.DoesNotContain(Build().References, r => r.From == "u.cs");
    }

    [Fact]
    public void Attribute_use_links_to_the_attribute_class()
    {
        Write("MarkAttribute.cs", "class MarkAttribute : System.Attribute { }");
        Write("u.cs", "[Mark] class U { }");
        Assert.Contains(Build().References, r => r is { From: "u.cs", To: "MarkAttribute.cs" });
    }

    [Fact]
    public void Builder_skips_excluded_and_hidden_directories_and_refuses_too_many_files()
    {
        Write("bin/X.cs", "class X { }");
        Write(".hidden/Y.cs", "class Y { }");
        Write("ok/Z.cs", "class Z { }");
        Assert.Equal(["ok/Z.cs"], Build().Files.Select(f => f.Path));
        Write("ok/Z2.cs", "class Z2 { }");
        Assert.Throws<CodeGraphTooLargeException>(() => Build(new CodeGraphSettings { MaxFiles = 1 }));
    }

    [Fact]
    public void Oversized_cs_file_is_a_node_without_edges()
    {
        Write("A.cs", "class A { B b; }");
        Write("B.cs", "class B { }");
        var g = Build(new CodeGraphSettings { MaxFileBytes = 5 });
        Assert.Empty(g.References);
        Assert.Equal(2, g.Files.Count);
    }

    private BlastRadiusService Service() => new(new CodeGraphBuilder(_settings, new Roots(_root)), new CpuGraphKernel(), _settings);

    [Fact]
    public async Task Dependents_follow_references_backwards_through_a_cycle()
    {
        Chain();
        var r = await Service().QueryAsync(new BlastRadiusRequest("p", ["src/A.cs"]), TestContext.Current.CancellationToken);
        Assert.NotNull(r);
        // C uses A (depth 1), B uses C (depth 2), D uses A (depth 1).
        Assert.Equal(["src/C.cs", "src/D.cs", "src/B.cs"], r.Affected.Select(a => a.Path));
        Assert.Equal([1, 1, 2], r.Affected.Select(a => a.Depth));
        Assert.Equal("src/C.cs", r.Affected.Single(a => a.Path == "src/B.cs").Via);
        Assert.Contains("src/A.cs", r.CycleFiles);
        Assert.False(r.Truncated);
        Assert.DoesNotContain(r.Affected, a => a.Path == "src/E.cs");
    }

    [Fact]
    public async Task Dependencies_follow_references_forwards()
    {
        Chain();
        var r = await Service().QueryAsync(new BlastRadiusRequest("p", ["src/D.cs"], BlastDirection.Dependencies), TestContext.Current.CancellationToken);
        Assert.Equal(["src/A.cs", "src/B.cs", "src/C.cs"], r!.Affected.Select(a => a.Path));
        Assert.All(r.Affected, a => Assert.Equal(BlastDirection.Dependencies, a.Direction));
    }

    [Fact]
    public async Task Depth_and_node_caps_set_truncated()
    {
        Chain();
        var byDepth = await Service().QueryAsync(new BlastRadiusRequest("p", ["src/A.cs"], MaxDepth: 1), TestContext.Current.CancellationToken);
        Assert.Equal(2, byDepth!.Affected.Count);
        Assert.True(byDepth.Truncated);
        var byNodes = await Service().QueryAsync(new BlastRadiusRequest("p", ["src/A.cs"], MaxNodes: 1), TestContext.Current.CancellationToken);
        Assert.Single(byNodes!.Affected);
        Assert.True(byNodes.Truncated);
    }

    [Fact]
    public async Task Without_a_kernel_the_query_degrades_and_the_tool_refuses()
    {
        Chain();
        var none = new BlastRadiusService(new CodeGraphBuilder(_settings, new Roots(_root)), null, _settings);
        await Assert.ThrowsAsync<CodeGraphUnavailableException>(() => none.QueryAsync(new BlastRadiusRequest("p", ["src/A.cs"]), TestContext.Current.CancellationToken));
        var reply = JsonElement.Parse(await new CodeBlastRadiusTool(none, _settings).ExecuteAsync(JsonElement.Parse("{\"project\":\"p\",\"files\":[\"src/A.cs\"]}"), TestContext.Current.CancellationToken));
        Assert.False(reply.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Unknown_file_is_reported_and_unknown_project_is_null()
    {
        Chain();
        var r = await Service().QueryAsync(new BlastRadiusRequest("p", ["src/Nope.cs"]), TestContext.Current.CancellationToken);
        Assert.Equal(["src/Nope.cs"], r!.UnknownFiles);
        Assert.Empty(r.Affected);
        Assert.Null(await Service().QueryAsync(new BlastRadiusRequest("other", ["a"]), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Path_confidence_is_the_weakest_on_the_way()
    {
        Write("a/Dup.cs", "namespace A; class Dup { }");
        Write("b/Dup.cs", "namespace B; class Dup { }");
        Write("U.cs", "class U { Dup d; }");
        Write("V.cs", "class V { U u; }");
        var r = await Service().QueryAsync(new BlastRadiusRequest("p", ["a/Dup.cs"]), TestContext.Current.CancellationToken);
        Assert.Equal(CodeReferenceConfidence.Ambiguous, r!.Affected.Single(x => x.Path == "V.cs").Confidence);
    }

    private async Task<JsonElement> Call(string json)
    {
        var tool = new CodeBlastRadiusTool(Service(), _settings);
        var args = JsonElement.Parse(json);
        return JsonElement.Parse(await tool.ExecuteAsync(args, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Tool_returns_paths_only_and_never_file_content()
    {
        Chain();
        Write("src/A.cs", "namespace N; class A { B b; } // SECRET-BODY");
        var r = await Call("""{"project":"p","files":["src/A.cs"]}""");
        Assert.True(r.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain("SECRET-BODY", r.GetRawText());
        Assert.Equal("dependent", r.GetProperty("affected")[0].GetProperty("relation").GetString());
        Assert.False(r.GetRawText().Contains(_root, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"project":"p","files":["../x.cs"]}""")]
    [InlineData("""{"project":"p","files":["/etc/passwd"]}""")]
    [InlineData("""{"project":"p","files":["C:\\x.cs"]}""")]
    [InlineData("""{"project":"p","files":["a/../../x"]}""")]
    [InlineData("""{"project":"p","files":[]}""")]
    [InlineData("""{"project":"p","files":["a.cs"],"direction":"sideways"}""")]
    [InlineData("""{"project":"p","files":["a.cs"],"maxDepth":99}""")]
    [InlineData("""{"files":["a.cs"]}""")]
    [InlineData("""{"project":"nope","files":["a.cs"]}""")]
    public async Task Tool_refuses_bad_calls(string json)
    {
        Chain();
        var r = await Call(json);
        Assert.False(r.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Settings_read_projects_and_reject_bad_values()
    {
        var good = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:CodeGraph:Projects:p:Root"] = _root,
            ["Bazaar:CodeGraph:MaxFiles"] = "10",
        }).Build();
        var s = CodeGraphSettings.From(good);
        Assert.Equal(10, s.MaxFiles);
        Assert.Equal(_root, new ConfiguredProjectRoots(s).Resolve("p"));
        Assert.Null(new ConfiguredProjectRoots(s).Resolve("q"));

        var bad = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:CodeGraph:MaxFiles"] = "0" }).Build();
        Assert.Throws<InvalidOperationException>(() => CodeGraphSettings.From(bad));
        var relative = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:CodeGraph:Projects:p:Root"] = "rel/path" }).Build();
        Assert.Throws<InvalidOperationException>(() => CodeGraphSettings.From(relative));
    }
}
