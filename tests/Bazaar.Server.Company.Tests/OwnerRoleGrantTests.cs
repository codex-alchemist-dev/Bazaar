namespace Bazaar.Server.Company.Tests;

/// <summary>The owner is the human holding the owner role, so the owner step must assign it and take it back on rollback.</summary>
public sealed class OwnerRoleGrantTests
{
    private sealed class RecordingGrant : IOwnerRoleGrant
    {
        public List<Guid> Granted { get; } = [];

        public List<Guid> Revoked { get; } = [];

        public Task GrantAsync(Guid ownerId, CancellationToken cancellationToken)
        {
            Granted.Add(ownerId);
            return Task.CompletedTask;
        }

        public Task RevokeAsync(Guid ownerId, CancellationToken cancellationToken)
        {
            Revoked.Add(ownerId);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Apply_grants_the_owner_role_to_the_new_owner()
    {
        var grant = new RecordingGrant();
        var step = new OwnerStep(new MemoryOwnerStore(), new MemoryAudit(), null, grant);

        var result = await step.ApplyAsync(Plans.Plan(), Plans.Context(), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Single(grant.Granted);
    }

    [Fact]
    public async Task A_second_run_grants_nothing_again()
    {
        var grant = new RecordingGrant();
        var step = new OwnerStep(new MemoryOwnerStore(), new MemoryAudit(), null, grant);
        var ct = TestContext.Current.CancellationToken;
        await step.ApplyAsync(Plans.Plan(), Plans.Context("a"), ct);

        await step.ApplyAsync(Plans.Plan(), Plans.Context("b"), ct);

        Assert.Single(grant.Granted);
    }

    [Fact]
    public async Task Rollback_takes_the_role_back()
    {
        var grant = new RecordingGrant();
        var step = new OwnerStep(new MemoryOwnerStore(), new MemoryAudit(), null, grant);
        var ct = TestContext.Current.CancellationToken;
        var plan = Plans.Plan();
        await step.ApplyAsync(plan, Plans.Context(), ct);

        await step.RollbackAsync(plan, Plans.Context(), ct);

        Assert.Equal(grant.Granted, grant.Revoked);
    }

    [Fact]
    public async Task Without_the_roles_seam_the_owner_is_still_created()
    {
        var step = new OwnerStep(new MemoryOwnerStore(), new MemoryAudit());

        var result = await step.ApplyAsync(Plans.Plan(), Plans.Context(), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
    }
}
