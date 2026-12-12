using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Project GCs stay on the objective (docs/design/93, section 9 [PROPOSED]). On the real host, a turn in a project GC carries the pinned
/// objective, a turn in a general GC does not, and a project thread of unrelated talk gets the drift sentence.
/// </summary>
public sealed class AnchorTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private const string _pin = "Project objective (this GC is a project GC";
    private const string _drift = "do not touch these objectives";

    [Fact]
    public async Task A_project_gc_turn_carries_the_objective_and_a_drifting_thread_gets_the_nudge()
    {
        env.RequireRunning();
        var project = EndToEndFixture.LaneOf("anchor-project");
        var general = EndToEndFixture.LaneOf("anchor-general");
        var ct = TestContext.Current.CancellationToken;
        await using (var seed = env.Db.CreateCommand("""
            INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES
              ($1, 'roadmap/phases/p1.md', 'Phase one', 'plan', 'roadmap', '{"kind":"phase","status":"active"}'::jsonb),
              ($1, 'roadmap/objectives/ship-notes.md', 'Ship the release notes', 'plan', 'roadmap', '{"kind":"objective","phase":"p1","status":"active","depends_on":[]}'::jsonb)
            ON CONFLICT DO NOTHING
            """))
        {
            seed.Parameters.AddWithValue(EndToEndFixture.IntakeVaultId);
            await seed.ExecuteNonQueryAsync(ct);
        }

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-anchor", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        try
        {
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend, new GcSend(general.GcId, "General chat anchor-general-marker", [general.AgentId], null), cts.Token);
            var generalBody = await WaitForRequestAsync("anchor-general-marker", ct);
            Assert.DoesNotContain(_pin, generalBody);

            string[] chatter =
            [
                "anchor-one lunch options today, pizza versus noodles somewhere",
                "anchor-two weather outside looks lovely, maybe walk afterwards",
                "anchor-three weekend plans involve hiking mountains with friends",
            ];
            var last = "";
            foreach (var text in chatter)
            {
                await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(project.GcId, text, [project.AgentId], null), cts.Token);
                last = await WaitForRequestAsync(text[..10], ct);
                Assert.Contains(_pin, last);
                Assert.Contains("Ship the release notes", last);
            }

            Assert.Contains(_drift, last);
        }
        finally
        {
            await cts.CancelAsync();
            try
            {
                await run;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task<string> WaitForRequestAsync(string marker, CancellationToken ct)
    {
        for (var i = 0; i < 160; i++)
        {
            await Task.Delay(500, ct);
            var hit = env.Model.Requests.LastOrDefault(r => r.Body.Contains(marker, StringComparison.Ordinal));
            if (hit is not null)
            {
                return hit.Body;
            }
        }

        throw new Xunit.Sdk.XunitException("The model never saw a request holding " + marker);
    }
}
