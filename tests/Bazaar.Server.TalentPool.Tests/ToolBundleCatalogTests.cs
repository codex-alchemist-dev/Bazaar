using Bazaar.Server.TalentPool;

namespace Bazaar.Server.TalentPool.Tests;

public class ToolBundleCatalogTests
{
    [Fact]
    public void The_work_loop_bundle_holds_skills_load()
    {
        Assert.Contains("skills.load", ToolBundleCatalog.ToolsOf(ToolBundleCatalog.WorkLoop)!);
        Assert.True(ToolBundleCatalog.Covers(ToolBundleCatalog.WorkLoop, ["skills.load", "kanban.transition"]));
    }

    [Fact]
    public void The_work_loop_bundle_leaves_out_review_shell_and_subagents()
    {
        // doc 45 section 1.15a: review has its own Tier 1 grant (doc 17), and shell and subagent_spawn are not in the bundle.
        var tools = ToolBundleCatalog.ToolsOf(ToolBundleCatalog.WorkLoop)!;
        Assert.DoesNotContain("review", tools);
        Assert.DoesNotContain("shell", tools);
        Assert.DoesNotContain("subagent_spawn", tools);
        Assert.False(ToolBundleCatalog.Covers(ToolBundleCatalog.WorkLoop, ["review"]));
    }
}
