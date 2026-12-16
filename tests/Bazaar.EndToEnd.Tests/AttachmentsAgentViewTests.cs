using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// What a person attaches in a GC reaches the agent that is woken (docs/design/01 "Agent wake context", doc 06 GC backread, PROPOSED), on the
/// real host and wire with only the model stubbed. The owner sends a message that mentions the agent with a pull request, a Vault document
/// and an uploaded file (with its name); the test reads the prompt the model was given, asserts the <c>attached:</c> line names each, and
/// reads the GC back to prove the message carries its references (with the file name) and that the agent answered in the same GC.
/// </summary>
public sealed class AttachmentsAgentViewTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    [Fact]
    public async Task The_woken_agent_sees_the_attachments_and_the_file_name_and_answers_in_the_GC()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        var lane = EndToEndFixture.LaneOf("attach-view");
        var marker = "attachview-" + Guid.NewGuid().ToString("N")[..8];
        env.Model.AddScript(marker, "Got it, I will look at the file.");

        // The file goes over the resumable upload first (doc 02 HTTP surface).
        var bytes = "col_a,col_b\n1,2\n"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var http = new HttpClient { BaseAddress = env.Host.HttpBase };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);
        using var create = new HttpRequestMessage(HttpMethod.Post, "/blobs");
        create.Headers.Add("Upload-Length", bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var created = await http.SendAsync(create, ct);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(ct) + "\nHost:\n" + env.Host.Log);
        var uploadId = JsonElement.Parse(await created.Content.ReadAsStringAsync(ct)).GetProperty("upload_id").GetString();
        using var patch = new HttpRequestMessage(HttpMethod.Patch, "/blobs/uploads/" + uploadId) { Content = new ByteArrayContent(bytes) };
        patch.Headers.Add("Upload-Offset", "0");
        var done = await http.SendAsync(patch, ct);
        Assert.True(done.IsSuccessStatusCode, await done.Content.ReadAsStringAsync(ct));
        var blobHash = JsonElement.Parse(await done.Content.ReadAsStringAsync(ct)).GetProperty("hash").GetString()!;
        Assert.Equal(hash, blobHash.ToLowerInvariant().Replace("sha256:", ""), ignoreCase: true);

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-attach-view", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(90));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);

        var pr = "https://github.com/acme/widgets/pull/42";
        var sent = await client.RequestAsync<GcSend, GcSendResult>(
            WireTypes.GcSend,
            new GcSend(lane.GcId, $"{marker} please review the pull request and the sheet", [lane.AgentId], null, null,
            [
                new WirePostRef("pr", pr),
                new WirePostRef("vault_doc", "projects/widgets/plan.md"),
                new WirePostRef("blob", blobHash, "text/csv", @"C:\Users\dom\Desktop\sales-q4.csv"),
            ]),
            cts.Token);
        Assert.True(sent.N >= 1);

        WireGcMessage? mine = null, reply = null;
        while (reply is null)
        {
            var message = await client.Messages.ReadAsync(cts.Token);
            if (message.AuthorId == lane.AgentId && message.Text.Contains("Got it", StringComparison.Ordinal)) reply = message;
            else if (message.N == sent.N) mine = message;
        }

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        // The GC message exists with its three references, and the file keeps its name (a path is cut off).
        Assert.NotNull(mine);
        Assert.Equal(3, mine!.Refs!.Count);
        var blob = Assert.Single(mine.Refs, r => r.Kind == "blob");
        Assert.Equal("sales-q4.csv", JsonElement.Parse(blob.Snapshot).GetProperty("name").GetString());

        // The agent's prompt shows them.
        var prompt = env.Model.Requests.Select(r => r.Body).First(b => b.Contains(marker, StringComparison.Ordinal));
        Assert.Contains("attached: ", prompt, StringComparison.Ordinal);
        Assert.Contains("pull request https://github.com/acme/widgets/pull/42", prompt, StringComparison.Ordinal);
        Assert.Contains("document projects/widgets/plan.md", prompt, StringComparison.Ordinal);
        var at = prompt.IndexOf("sales-q4.csv", StringComparison.Ordinal);
        Assert.True(at >= 0, "the file name is not in the prompt: " + prompt[Math.Max(0, prompt.IndexOf("attached: ", StringComparison.Ordinal))..]);
        Assert.Contains("(text/plain, 16 bytes)", prompt[at..], StringComparison.Ordinal);
    }
}
