using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Blind peer review on a real host (docs/design/11, "Review packet"; docs/design/17, "Reviewer session and result sink"). The coding agent owns a card and calls the
/// <c>review</c> tool on its own commit. The reviewer agent runs through the real gateway against the stub model server: its recorded request must hold the diff and the
/// chat but no author name, the review is posted as a message in the card's chat (the GC stays visual), and the review reaches the reputation ledger as a blinded row.
/// </summary>
public sealed class BlindReviewTests(CodingEndToEndFixture env) : IClassFixture<CodingEndToEndFixture>
{
    private const int _prNumber = 4242;
    private const string _author = "Charles";

    [Fact]
    public async Task A_review_prompt_names_no_author_and_the_review_is_posted_in_the_chat_and_recorded()
    {
        env.RequireRunning();
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The process guest runs only on a Linux host (private mount namespace, doc 16).");
        Assert.True(env.Unavailable is null, env.Unavailable);
        var ct = TestContext.Current.CancellationToken;
        var lane = EndToEndFixture.LaneOf("coding");
        var reviewer = EndToEndFixture.LaneOf("blind-reviewer");
        var repo = env.Repo!;
        var cardId = Guid.NewGuid();
        var marker = "blind-" + cardId.ToString("N")[..10];

        await using (var rename = env.Db.CreateCommand("UPDATE agent SET name = $2 WHERE agent_id = $1"))
        {
            rename.Parameters.AddWithValue(lane.AgentId);
            rename.Parameters.AddWithValue(_author);
            await rename.ExecuteNonQueryAsync(ct);
        }

        // A real change: one commit on a side branch of the registered clone, made in its own worktree so the checked-out branch does not move.
        var baseCommit = (await SampleRepo.GitAsync(repo.MainPath, ["rev-parse", "main"], ct)).Trim();
        var side = Path.Combine(Path.GetDirectoryName(repo.MainPath)!, "blind-side");
        await SampleRepo.GitAsync(repo.MainPath, ["worktree", "add", "-q", "-b", "blind-fix", side, "main"], ct);
        await File.WriteAllTextAsync(Path.Combine(side, "src", "add.sh"), "#!/bin/sh\n# add two integers\necho $(($1 + $2))\n", ct);
        await SampleRepo.GitAsync(side, ["-c", "user.name=Charles", "-c", "user.email=charles@bazaar.invalid", "commit", "-q", "-am", "Fix add so it adds"], ct);
        var headCommit = (await SampleRepo.GitAsync(side, ["rev-parse", "HEAD"], ct)).Trim();

        await using (var insert = env.Db.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, owner_agent_id, origin_gc_id, version) VALUES ($1, $2, $3, 'review', $4, $5, 1)"))
        {
            insert.Parameters.AddWithValue(cardId);
            insert.Parameters.AddWithValue(Guid.NewGuid());
            insert.Parameters.AddWithValue("Fix add, by " + _author);
            insert.Parameters.AddWithValue(lane.AgentId);
            insert.Parameters.AddWithValue(lane.GcId);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await using (var link = env.Db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', $2)"))
        {
            link.Parameters.AddWithValue(cardId);
            link.Parameters.AddWithValue(headCommit);
            await link.ExecuteNonQueryAsync(ct);
        }

        // The agent asks for the review; the reviewer's model answers with an approval.
        env.Model.QueueToolCall(
            "review",
            $$"""{"repository":"owner/Sample","number":{{_prNumber}},"base_commit":"{{baseCommit}}","head_commit":"{{headCommit}}"}""",
            marker);
        env.Model.AddScript("owner/Sample#" + _prNumber, "The fix is small and the checks agree.\nVERDICT: APPROVE");

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-blind-review", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        try
        {
            await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
            await WaitForGuestAsync(ct);
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend, new GcSend(lane.GcId, $"{_author}, please get your fix reviewed. {marker}", [lane.AgentId], null), cts.Token);

            // The review is a message in the chat, by the reviewer.
            WireGcMessage? posted = null;
            while (posted is null)
            {
                var message = await client.Messages.ReadAsync(cts.Token);
                if (message.AuthorId == reviewer.AgentId && message.Text.StartsWith("Review: approved", StringComparison.Ordinal))
                {
                    posted = message;
                }
            }

            Assert.Contains("owner/Sample#" + _prNumber, posted.Text, StringComparison.Ordinal);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var log = env.Host.Log;
            Assert.Fail("No review was posted in the card's chat.\n" + string.Join('\n', log.Split('\n').Where(l => (l.Contains("Exception", StringComparison.Ordinal) || l.Contains("handler threw", StringComparison.Ordinal)) && !l.Contains("GitHub", StringComparison.Ordinal)).TakeLast(12)));
        }
        finally
        {
            await cts.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }

        // What the reviewer's model was sent: the diff and the chat, and no author name, badge or id anywhere.
        var request = env.Model.Requests.Single(r => r.LastUserMessage.Contains("owner/Sample#" + _prNumber, StringComparison.Ordinal));
        Assert.Contains("=== UNTRUSTED DIFF", request.LastUserMessage, StringComparison.Ordinal);
        Assert.Contains("Participant 1", request.LastUserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(_author, request.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(lane.AgentId.ToString("D"), request.Body, StringComparison.OrdinalIgnoreCase);

        // Reputation has the review: blinded, by the reviewer, on the author.
        await using var read = env.Db.CreateCommand("SELECT reviewer_agent_id, author_agent_id, blinded, overall FROM review WHERE pr_ref = $1");
        read.Parameters.AddWithValue("owner/Sample#" + _prNumber);
        await using var reader = await read.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct), "The review was not recorded for reputation.");
        Assert.Equal(reviewer.AgentId.ToString("D"), reader.GetString(0));
        Assert.Equal(lane.AgentId.ToString("D"), reader.GetString(1));
        Assert.True(reader.GetBoolean(2));
        Assert.Equal(4, reader.GetInt16(3));
    }

    private async Task WaitForGuestAsync(CancellationToken ct)
    {
        for (var i = 0; i < 90; i++)
        {
            if (env.Host.Log.Contains("Process guest: VM", StringComparison.Ordinal) && env.Host.Log.Contains("is open", StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(1000, ct);
        }

        Assert.Fail("The process guest never opened.\n" + env.Host.Log);
    }
}
