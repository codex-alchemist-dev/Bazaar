using System.Text.Json;
using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Agents.SelfContext.Tests;

public sealed class ContextEditingTests
{
    private static readonly ModelMessage _system = new(ModelRole.System, "soul");
    private static readonly ModelMessage _memory = new(ModelRole.User, "old memory " + new string('x', 400));
    private static readonly ModelMessage _inbox = new(ModelRole.User, "inbox: hello");
    private static readonly ModelMessage _call = new(ModelRole.Assistant, "", ToolCalls: [new ModelToolCall("c1", "search", "{\"q\":1}", "provider-token")]);
    private static readonly ModelMessage _result = new(ModelRole.Tool, "a long result " + new string('y', 500), ToolCallId: "c1");
    private static readonly ModelMessage _call2 = new(ModelRole.Assistant, "", ToolCalls: [new ModelToolCall("c2", "context.read", "{}")]);
    private static readonly ModelMessage _result2 = new(ModelRole.Tool, "read", ToolCallId: "c2");

    private static readonly ModelMessage[] _protected = [_system, _inbox];
    private static readonly ModelMessage[] _history = [_system, _memory, _inbox, _call, _result, _call2, _result2];

    private static JsonElement Args(string json) => JsonElement.Parse(json);

    [Fact]
    public void Dropping_a_call_with_its_result_and_old_memory_is_accepted()
    {
        var (messages, error) = ContextDocument.Build(Args("""{"drop":[1,3,4]}"""), _history);
        Assert.Null(error);
        Assert.Null(ContextValidator.Check(_history, _protected, messages!));
        Assert.Equal(4, messages!.Count);
    }

    [Fact]
    public void A_summary_set_over_a_long_result_is_accepted()
    {
        var (messages, _) = ContextDocument.Build(Args("""{"set":[{"index":4,"text":"found it"}]}"""), _history);
        Assert.Null(ContextValidator.Check(_history, _protected, messages!));
    }

    [Fact]
    public void Dropping_a_call_without_its_result_is_refused()
    {
        var (messages, _) = ContextDocument.Build(Args("""{"drop":[3]}"""), _history);
        Assert.Contains("answers a call that is not open", ContextValidator.Check(_history, _protected, messages!));
    }

    [Fact]
    public void Dropping_a_result_without_its_call_leaves_a_call_unanswered()
    {
        var (messages, _) = ContextDocument.Build(Args("""{"drop":[4]}"""), _history);
        Assert.NotNull(ContextValidator.Check(_history, _protected, messages!));
    }

    [Theory]
    [InlineData("""{"drop":[0]}""")]
    [InlineData("""{"drop":[2]}""")]
    [InlineData("""{"set":[{"index":0,"text":"new soul"}]}""")]
    public void Protected_messages_cannot_change(string args)
    {
        var (messages, _) = ContextDocument.Build(Args(args), _history);
        Assert.Contains("protected message", ContextValidator.Check(_history, _protected, messages!));
    }

    [Fact]
    public void The_newest_message_cannot_change_or_go()
    {
        var (changed, _) = ContextDocument.Build(Args("""{"set":[{"index":6,"text":"shorter"}]}"""), _history);
        Assert.Contains("newest message", ContextValidator.Check(_history, _protected, changed!));
    }

    [Fact]
    public void A_larger_history_is_refused()
    {
        var (messages, _) = ContextDocument.Build(Args("""{"set":[{"index":4,"text":"__BIG__"}]}""".Replace("__BIG__", new string('z', 5000))), _history);
        Assert.Contains("larger", ContextValidator.Check(_history, _protected, messages!));
    }

    [Fact]
    public void A_full_messages_list_keeps_the_provider_token_of_known_calls()
    {
        const string json = """
            {"messages":[
              {"role":"system","text":"soul"},
              {"role":"user","text":"inbox: hello"},
              {"role":"assistant","text":"","tool_calls":[{"id":"c1","name":"search","arguments":"{\"q\":1}"}]},
              {"role":"tool","text":"short","tool_call_id":"c1"},
              {"role":"assistant","text":"","tool_calls":[{"id":"c2","name":"context.read","arguments":"{}"}]},
              {"role":"tool","text":"read","tool_call_id":"c2"}]}
            """;
        var (messages, error) = ContextDocument.Build(Args(json), _history);
        Assert.Null(error);
        Assert.Equal("provider-token", messages![2].ToolCalls![0].ProviderData);
        Assert.Null(ContextValidator.Check(_history, _protected, messages));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"drop":[99]}""")]
    [InlineData("""{"messages":[{"role":"robot","text":"x"}]}""")]
    [InlineData("""{"messages":[],"drop":[1]}""")]
    public void Unreadable_requests_are_refused(string args)
    {
        var (messages, error) = ContextDocument.Build(Args(args), _history);
        Assert.True(messages is null ? error is not null : ContextValidator.Check(_history, _protected, messages) is not null);
    }

    [Fact]
    public void The_hash_follows_the_content()
    {
        Assert.Equal(ContextDocument.Hash(_history), ContextDocument.Hash(_history.ToArray()));
        Assert.NotEqual(ContextDocument.Hash(_history), ContextDocument.Hash(_history[..6]));
    }

    [Fact]
    public void Secret_shaped_text_is_withheld_from_the_working_note()
    {
        var token = "ghp_" + new string('a', 36);
        var body = WorkingNoteMirror.Render([new ModelMessage(ModelRole.Tool, $"line one\nkey {token}\nline three", ToolCallId: "c1")], 100_000);
        Assert.DoesNotContain(token, body, StringComparison.Ordinal);
        Assert.Contains("line one", body, StringComparison.Ordinal);
        Assert.Contains("withheld", body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_history_is_cut_from_the_middle()
    {
        var body = WorkingNoteMirror.Render([new ModelMessage(ModelRole.User, new string('q', 5000))], 2000);
        Assert.True(body.Length < 2300);
        Assert.Contains("cut to fit", body, StringComparison.Ordinal);
    }
}
