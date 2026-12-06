using Bazaar.Server.CodingEdit;

namespace Bazaar.Server.CodingEdit.Tests;

/// <summary>
/// Deterministic edit-tool bench (doc 17, "Edit formats and benchmark"): the slips real models make with search/replace edits
/// (CRLF files, wrong indentation, ambiguous or misspelt search text, rename-everywhere). It exercises the tool, not a model, so
/// it proves the tool's tolerance and the quality of its refusals, never a model's pass rate.
/// </summary>
public sealed class ModelMistakeBenchTests
{
    private readonly InMemoryWorktreeFiles _files = new();
    private readonly SearchReplaceEditTool _tool = new();

    private Task<EditResult> Edit(string search, string replace, bool replaceAll = false) =>
        _tool.ApplyAsync(new SearchReplaceEditRequest("A.cs", search, replace) { ReplaceAll = replaceAll }, _files, CancellationToken.None);

    [Fact]
    public async Task Crlf_file_accepts_an_lf_multi_line_search_and_keeps_crlf()
    {
        _files.SetText("A.cs", "int a = 1;\r\nint b = 2;\r\nint c = 3;\r\n");
        var result = await Edit("int a = 1;\nint b = 2;", "int a = 0;\nint b = 0;");
        Assert.True(result.Applied, result.Detail);
        Assert.Equal("int a = 0;\r\nint b = 0;\r\nint c = 3;\r\n", _files.GetText("A.cs"));
    }

    [Fact]
    public async Task Wrong_indentation_is_applied_when_the_match_is_unique_after_normalising_indentation()
    {
        _files.SetText("A.cs", "class C\n{\n    void M()\n    {\n        Run();\n    }\n}\n");
        var result = await Edit("void M()\n{\n    Run();\n}", "void M()\n{\n    Run2();\n}");
        Assert.True(result.Applied, result.Detail);
        Assert.Contains("        Run2();", _files.GetText("A.cs"));
    }

    [Fact]
    public async Task Trailing_whitespace_in_the_search_does_not_cause_a_miss()
    {
        _files.SetText("A.cs", "int a = 1;\nint b = 2;\n");
        var result = await Edit("int a = 1;   \nint b = 2;", "int a = 5;\nint b = 2;");
        Assert.True(result.Applied, result.Detail);
    }

    [Fact]
    public async Task Ambiguous_search_reports_the_count_and_line_numbers()
    {
        _files.SetText("A.cs", "x = 1;\ny = 2;\nx = 1;\n");
        var result = await Edit("x = 1;", "x = 9;");
        Assert.False(result.Applied);
        Assert.Equal(EditRejectReason.AmbiguousMatch, result.Reason);
        Assert.Contains("2", result.Detail);
        Assert.Contains("1", result.Detail);
        Assert.Contains("3", result.Detail);
    }

    [Fact]
    public async Task Replace_all_renames_every_occurrence()
    {
        _files.SetText("A.cs", "var Old = 1;\nUse(Old);\nUse(Old);\n");
        var result = await Edit("Old", "New", replaceAll: true);
        Assert.True(result.Applied, result.Detail);
        Assert.Equal("var New = 1;\nUse(New);\nUse(New);\n", _files.GetText("A.cs"));
    }

    [Fact]
    public async Task A_misspelt_search_names_the_closest_line()
    {
        _files.SetText("A.cs", "int total = Compute(a, b);\nreturn total;\n");
        var result = await Edit("int total = Compute(a,b);", "int total = 0;");
        Assert.False(result.Applied);
        Assert.Equal(EditRejectReason.NoMatch, result.Reason);
        Assert.Contains("line 1", result.Detail);
    }

    [Fact]
    public async Task Identical_search_and_replace_is_refused_as_a_no_op()
    {
        _files.SetText("A.cs", "int a = 1;\n");
        var result = await Edit("int a = 1;", "int a = 1;");
        Assert.False(result.Applied);
        Assert.Equal(EditRejectReason.Malformed, result.Reason);
    }

    [Fact]
    public async Task Exact_unique_edit_still_works()
    {
        _files.SetText("A.cs", "int a = 1;\nint b = 2;\n");
        var result = await Edit("int b = 2;", "int b = 3;");
        Assert.True(result.Applied);
        Assert.Equal("int a = 1;\nint b = 3;\n", _files.GetText("A.cs"));
    }
}
