using Bazaar.Server.Recovery.Tests.Rig;

namespace Bazaar.Server.Recovery.Tests;

/// <summary>
/// Doc 03 "Background jobs": a job claimed by a host that dies is leased, not lost. Once the lease expires another poller takes it
/// over (so handlers are idempotent) and it ends <c>succeeded</c> once, with the attempt counted. The kill lands while the job is
/// running: a database trigger holds the job row's completion write open, the way a slow commit would, and the rig kills the host there.
/// </summary>
public sealed class KillMidJobTests
{
    private const string _kind = "retention.sweep"; // An idempotent job the host runs (doc 48 section 9); a rerun after an expired lease finds nothing new.

    [Fact]
    public async Task A_kill_while_a_job_is_running_leaves_it_leased_and_the_restarted_host_runs_it_to_success_once()
    {
        await using var rig = new RecoveryRig();
        await rig.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;

        await rig.ExecuteAsync("""
            CREATE FUNCTION rig_stall_completion() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.state = 'succeeded' AND NEW.payload ->> 'rig' = 'stall' THEN PERFORM pg_sleep(600); END IF;
                RETURN NEW;
            END $$
            """);
        await rig.ExecuteAsync("CREATE TRIGGER rig_stall_completion BEFORE UPDATE ON job FOR EACH ROW EXECUTE FUNCTION rig_stall_completion()");
        await rig.ExecuteAsync(
            "INSERT INTO job (kind, dedupe_key, run_at, state, payload) VALUES ($1, 'rig-mid-job', now(), 'queued', '{\"rig\":\"stall\"}'::jsonb)", _kind);

        // The poller claims it (state running, lease held) and its completion write stalls inside the trigger.
        await rig.UntilAsync(
            async () => await rig.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep' AND query LIKE 'UPDATE job%'") >= 1,
            "the job's completion write is stalled mid-job", TimeSpan.FromSeconds(60));
        Assert.Equal("running", await rig.ScalarAsync<string>("SELECT state FROM job WHERE dedupe_key = 'rig-mid-job'"));
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT attempts FROM job WHERE dedupe_key = 'rig-mid-job'"));

        await rig.Host.KillAsync();
        // The sleeping backend does not notice its client is gone; end it, as the server does when it drops the dead connection.
        await rig.ExecuteAsync("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep'");
        await rig.ExecuteAsync("DROP TRIGGER rig_stall_completion ON job");

        // The dead host's claim is still on the row: leased, not succeeded, not lost.
        Assert.Equal("running", await rig.ScalarAsync<string>("SELECT state FROM job WHERE dedupe_key = 'rig-mid-job'"));
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM job WHERE dedupe_key = 'rig-mid-job' AND lease_until > now()"));

        // The lease runs out on its own (Bazaar:Jobs:LeaseSeconds), then the restarted host takes the job over.
        await rig.UntilAsync(
            async () => await rig.ScalarAsync<long>("SELECT count(*) FROM job WHERE dedupe_key = 'rig-mid-job' AND lease_until <= now()") == 1,
            "the dead host's job lease runs out", TimeSpan.FromSeconds(60));
        await rig.StartHostAsync(ct);

        await rig.UntilAsync(
            async () => await rig.ScalarAsync<string>("SELECT state FROM job WHERE dedupe_key = 'rig-mid-job'") == "succeeded",
            "the restarted host takes the expired job over and finishes it", TimeSpan.FromSeconds(90));
        Assert.Equal(2, await rig.ScalarAsync<long>("SELECT attempts FROM job WHERE dedupe_key = 'rig-mid-job'"));
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM job WHERE dedupe_key = 'rig-mid-job'"));
        Assert.Null(await rig.ScalarAsync<string?>("SELECT lease_owner FROM job WHERE dedupe_key = 'rig-mid-job'"));
    }
}
