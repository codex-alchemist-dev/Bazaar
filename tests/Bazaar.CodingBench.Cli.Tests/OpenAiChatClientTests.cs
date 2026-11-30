using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Bazaar.CodingBench.Cli;

namespace Bazaar.CodingBench.Cli.Tests;

public sealed class OpenAiChatClientTests
{
    private sealed class Canned(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Parses_tool_calls_with_string_or_object_arguments_and_usage()
    {
        var body = """
            {"choices":[{"message":{"content":null,"tool_calls":[
              {"id":"a","type":"function","function":{"name":"read","arguments":"{\"path\":\"x.py\"}"}},
              {"id":"b","type":"function","function":{"name":"list","arguments":{"path":"."}}}]}}],
             "usage":{"prompt_tokens":11,"completion_tokens":7}}
            """;
        var handler = new Canned(body);
        var client = new OpenAiChatClient(new HttpClient(handler), "http://localhost:1/v1/", "key");

        var reply = await client.CompleteAsync("m", [new JsonObject { ["role"] = "user", ["content"] = "hi" }], [], 3, TestContext.Current.CancellationToken);

        Assert.Equal(["read", "list"], reply.ToolCalls.Select(c => c.Name));
        Assert.Equal("{\"path\":\"x.py\"}", reply.ToolCalls[0].ArgumentsJson);
        Assert.Contains("\"path\":\".\"", reply.ToolCalls[1].ArgumentsJson);
        Assert.Equal((11, 7), (reply.InputTokens, reply.OutputTokens));
        Assert.Contains("\"seed\":3", handler.RequestBody);
        Assert.Contains("\"model\":\"m\"", handler.RequestBody);
    }

    [Fact]
    public async Task A_failing_endpoint_throws_with_the_status()
    {
        var client = new OpenAiChatClient(new HttpClient(new Canned("nope", HttpStatusCode.InternalServerError)), "http://localhost:1/v1", null);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.CompleteAsync("m", [], [], 1, TestContext.Current.CancellationToken));

        Assert.Contains("500", ex.Message);
    }
}
