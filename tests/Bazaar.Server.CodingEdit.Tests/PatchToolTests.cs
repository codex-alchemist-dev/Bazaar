using Bazaar.Server.CodingEdit;

namespace Bazaar.Server.CodingEdit.Tests;

public sealed class PatchToolTests
{
    private readonly InMemoryWorktreeFiles _files = new();

    private Task<PatchResult> Apply(string patch) => PatchTool.ApplyAsync(patch, _files, CancellationToken.None);

    [Fact]
    public async Task Adds_updates_and_deletes_files_in_one_patch()
    {
        _files.SetText("a.txt", "one\ntwo\nthree\n");
        _files.SetText("old.txt", "bye\n");

        var result = await Apply("""
            *** Begin Patch
            *** Add File: new.txt
            +hello
            +world
            *** Update File: a.txt
            @@
             one
            -two
            +TWO
             three
            *** Delete File: old.txt
            *** End Patch
            """);

        Assert.True(result.Applied, result.Detail);
        Assert.Equal("hello\nworld\n", _files.GetText("new.txt"));
        Assert.Equal("one\nTWO\nthree\n", _files.GetText("a.txt"));
        Assert.False(await _files.ExistsAsync("old.txt", CancellationToken.None));
        Assert.Equal(["add", "update", "delete"], result.Files.Select(f => f.Action));
    }

    [Fact]
    public async Task A_patch_with_literal_backslash_n_instead_of_line_breaks_is_refused_with_that_reason()
    {
        _files.SetText("a.txt", "one\n");

        var result = await Apply("*** Begin Patch\\n*** Update File: a.txt\\n-one\\n+uno\\n*** End Patch");

        Assert.False(result.Applied);
        Assert.Equal(EditRejectReason.Malformed, result.Reason);
        Assert.Contains("backslash-n", result.Detail, StringComparison.Ordinal);
        Assert.Equal("one\n", _files.GetText("a.txt"));
    }

    [Fact]
    public async Task A_failing_hunk_changes_no_file()
    {
        _files.SetText("a.txt", "one\n");
        _files.SetText("b.txt", "x\n");

        var result = await Apply("""
            *** Begin Patch
            *** Update File: a.txt
            -one
            +uno
            *** Update File: b.txt
            -missing
            +y
            *** End Patch
            """);

        Assert.False(result.Applied);
        Assert.Equal(EditRejectReason.NoMatch, result.Reason);
        Assert.Contains("b.txt, hunk 1", result.Detail);
        Assert.Equal("one\n", _files.GetText("a.txt"));
    }

    [Fact]
    public async Task A_removed_line_never_matches_inside_a_longer_line()
    {
        _files.SetText("a.txt", "bold\nold\n");

        var result = await Apply("*** Begin Patch\n*** Update File: a.txt\n-old\n+new\n*** End Patch");

        Assert.True(result.Applied, result.Detail);
        Assert.Equal("bold\nnew\n", _files.GetText("a.txt"));
    }

    [Fact]
    public async Task A_hunk_that_matches_twice_is_refused_with_line_numbers()
    {
        _files.SetText("a.txt", "x\ny\nx\n");

        var result = await Apply("*** Begin Patch\n*** Update File: a.txt\n-x\n+z\n*** End Patch");

        Assert.False(result.Applied);
        Assert.Equal(EditRejectReason.AmbiguousMatch, result.Reason);
        Assert.Contains("lines 1, 3", result.Detail);
    }

    [Fact]
    public async Task Wrong_indentation_in_a_hunk_is_forgiven_and_reindented()
    {
        _files.SetText("a.cs", "class C\n{\n    int x = 1;\n}\n");

        var result = await Apply("*** Begin Patch\n*** Update File: a.cs\n-int x = 1;\n+int x = 2;\n*** End Patch");

        Assert.True(result.Applied, result.Detail);
        Assert.Equal("class C\n{\n    int x = 2;\n}\n", _files.GetText("a.cs"));
    }

    [Fact]
    public async Task A_pure_removal_deletes_the_line()
    {
        _files.SetText("a.txt", "a\nb\nc\n");

        var result = await Apply("*** Begin Patch\n*** Update File: a.txt\n-b\n*** End Patch");

        Assert.True(result.Applied, result.Detail);
        Assert.Equal("a\nc\n", _files.GetText("a.txt"));
    }

    [Theory]
    [InlineData("no envelope")]
    [InlineData("*** Begin Patch\n*** Add File: ../x\n+a\n*** End Patch")]
    [InlineData("*** Begin Patch\n*** Update File: a.txt\n*** End Patch")]
    [InlineData("*** Begin Patch\n*** Add File: a.txt\n+a\n*** End Patch")]
    [InlineData("*** Begin Patch\n*** Delete File: nope.txt\n*** End Patch")]
    public async Task Bad_patches_are_refused_and_write_nothing(string patch)
    {
        _files.SetText("a.txt", "keep\n");

        var result = await Apply(patch);

        Assert.False(result.Applied);
        Assert.Equal("keep\n", _files.GetText("a.txt"));
    }
}
