using Bazaar.Client.Backup;
using Bazaar.Client.Backup.Http;
using Bazaar.Contracts.Restore;
using Bazaar.Server.Components.Backup.Http.Tests;

namespace Bazaar.Client.Backup.Http.Tests;

/// <summary>The client source against the real restore routes, in-process.</summary>
public sealed class HttpRestoreWizardClientTests(InboxFixture inbox) : IClassFixture<InboxFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRestoreWizardClient ClientFor(RestoreRig rig, string token) =>
        new(new HttpClient(rig.Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") }, () => token);

    [Fact]
    public async Task Start_poll_and_confirm_walk_the_whole_restore()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();
        var client = ClientFor(rig, "owner");

        var started = await client.StartAsync(new RestoreStartDto(InboxFixture.BundleName, InboxFixture.Passphrase, FakePorts.CaseId, "restore-client1"), Ct);
        Assert.Equal("restore-client1", started.RestoreId);

        var state = await Poll(client, started.RestoreId, RestoreStateNames.AwaitingOwnerConfirmation);
        Assert.Equal(3, state.AuditRowsVerified);

        var done = await client.ConfirmWritesAsync(started.RestoreId, new RestoreConfirmWritesDto(started.RestoreId, Convert.ToBase64String([1, 2]), Convert.ToBase64String([3])), Ct);
        Assert.Equal(RestoreStateNames.WritesEnabled, done.State);
        Assert.True(rig.Ports.WritesEnabled);
    }

    [Fact]
    public async Task A_refusal_throws_with_the_servers_fixed_code_and_never_the_passphrase()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();
        var coworker = ClientFor(rig, "coworker");
        var request = new RestoreStartDto(InboxFixture.BundleName, InboxFixture.Passphrase, FakePorts.CaseId);

        var denied = await Assert.ThrowsAsync<RestoreSourceException>(() => coworker.StartAsync(request, Ct).AsTask());
        var traversal = await Assert.ThrowsAsync<RestoreSourceException>(() => ClientFor(rig, "owner").StartAsync(request with { BundleName = "../x" }, Ct).AsTask());
        var missing = await Assert.ThrowsAsync<RestoreSourceException>(() => ClientFor(rig, "owner").GetStateAsync("restore-nothere", Ct).AsTask());

        Assert.Equal((403, "forbidden"), (denied.StatusCode, denied.Code));
        Assert.Equal((400, "invalid_bundle_name"), (traversal.StatusCode, traversal.Code));
        Assert.Equal((404, "restore_not_found"), (missing.StatusCode, missing.Code));
        Assert.DoesNotContain(InboxFixture.Passphrase, denied.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(InboxFixture.Passphrase, request.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_start_reports_restore_in_progress()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await rig.StartAsync();
        var client = ClientFor(rig, "owner");
        var request = new RestoreStartDto(InboxFixture.BundleName, InboxFixture.Passphrase, FakePorts.CaseId);
        await client.StartAsync(request, Ct);

        var second = await Assert.ThrowsAsync<RestoreSourceException>(() => client.StartAsync(request, Ct).AsTask());

        Assert.Equal((409, "restore_in_progress"), (second.StatusCode, second.Code));
    }

    private static async Task<RestoreStatusDto> Poll(HttpRestoreWizardClient client, string id, string state)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var status = await client.GetStateAsync(id, Ct);
            if (status.State == state)
            {
                return status;
            }

            await Task.Delay(20, Ct);
        }

        throw new Xunit.Sdk.XunitException("State not reached.");
    }
}
