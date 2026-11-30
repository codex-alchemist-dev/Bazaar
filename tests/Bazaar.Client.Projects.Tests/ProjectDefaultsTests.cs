using Bazaar.Client.Projects;

namespace Bazaar.Client.Projects.Tests;

public class ProjectDefaultsTests
{
    private static readonly Guid _alpha = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _beta = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _gone = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Last_used_wins_when_it_is_still_listed()
    {
        var projects = new[] { new ClientProject(_alpha, "Alpha"), new ClientProject(_beta, "Beta") };

        Assert.Equal(_beta, ProjectDefaults.Choose(projects, _beta));
    }

    [Fact]
    public void With_no_last_used_and_one_project_that_project_is_chosen()
    {
        var projects = new[] { new ClientProject(_alpha, "Alpha") };

        Assert.Equal(_alpha, ProjectDefaults.Choose(projects, null));
    }

    [Fact]
    public void With_several_projects_and_no_last_used_nothing_is_chosen()
    {
        var projects = new[] { new ClientProject(_alpha, "Alpha"), new ClientProject(_beta, "Beta") };

        Assert.Null(ProjectDefaults.Choose(projects, null));
    }

    [Fact]
    public void With_no_projects_nothing_is_chosen_even_when_one_was_remembered()
    {
        Assert.Null(ProjectDefaults.Choose([], _alpha));
    }

    [Fact]
    public void A_last_used_project_no_longer_listed_falls_back_to_the_only_project()
    {
        var projects = new[] { new ClientProject(_alpha, "Alpha") };

        Assert.Equal(_alpha, ProjectDefaults.Choose(projects, _gone));
    }

    [Fact]
    public void A_last_used_project_no_longer_listed_with_several_projects_chooses_none()
    {
        var projects = new[] { new ClientProject(_alpha, "Alpha"), new ClientProject(_beta, "Beta") };

        Assert.Null(ProjectDefaults.Choose(projects, _gone));
    }
}
