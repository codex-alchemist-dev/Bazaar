using Bazaar.Contracts.Vms;

namespace Bazaar.Server.VmTransport.Tests;

/// <summary>Guest tool calls (the in-VM bazaar command, doc 17): the channel answers each one and never fails closed into silence.</summary>
public sealed class ChannelToolCallTests
{
    [Fact]
    public async Task Without_a_handler_a_tool_call_is_refused_and_the_channel_stays_open()
    {
        var (rig, channel) = await ManualRig.OpenAsync();
        await using var _ = rig;
        await using var __ = channel;

        await rig.SendAsync(new ToolCall("t1", "gc.ping", "{}"));

        var result = await rig.ReceiveAsync<ToolResult>().WithinAsync();
        Assert.Equal(("t1", ToolCallStatus.Refused), (result.Id, result.Status));
        Assert.Contains("tool_calls_unavailable", result.ResultJson, StringComparison.Ordinal);
        Assert.True(channel.IsOpen);
    }

    [Fact]
    public async Task The_handler_gets_the_vm_and_the_very_channel_the_frame_came_on()
    {
        var handler = new Recording();
        var rig = await ManualRig.ConnectAsync();
        await using var _ = rig;
        var vmId = Guid.NewGuid();
        await rig.SendAsync(new Hello("test", vmId.ToString("D"), AgentRig.Nonce, GuestFrameCodec.Version));
        await using var channel = await GuestChannel.OpenAsync(rig.Connection, new GuestHandshake(vmId.ToString("D"), AgentRig.Nonce), handler);

        await rig.SendAsync(new ToolCall("t9", "kanban.list_mine", """{"a":1}"""));

        var result = await rig.ReceiveAsync<ToolResult>().WithinAsync();
        Assert.Equal(("t9", ToolCallStatus.Ran, """{"ok":true}"""), (result.Id, result.Status, result.ResultJson));
        Assert.Equal((vmId, "kanban.list_mine", """{"a":1}"""), (handler.VmId, handler.Tool, handler.Args));
        Assert.Same(channel, handler.Channel);
    }

    [Fact]
    public async Task A_handler_that_throws_answers_a_fault()
    {
        var rig = await ManualRig.ConnectAsync();
        await using var _ = rig;
        await rig.SendAsync(new Hello("test", AgentRig.VmId, AgentRig.Nonce, GuestFrameCodec.Version));
        await using var channel = await GuestChannel.OpenAsync(rig.Connection, new GuestHandshake(AgentRig.VmId, AgentRig.Nonce), new Throwing());

        await rig.SendAsync(new ToolCall("t2", "gc.ping", "{}"));

        var result = await rig.ReceiveAsync<ToolResult>().WithinAsync();
        Assert.Equal(ToolCallStatus.Fault, result.Status);
        Assert.True(channel.IsOpen);
    }

    private sealed class Recording : IGuestToolCallHandler
    {
        public Guid VmId { get; private set; }

        public IGuestChannel? Channel { get; private set; }

        public string? Tool { get; private set; }

        public string? Args { get; private set; }

        public Task<GuestToolCallReply> HandleAsync(Guid vmId, IGuestChannel channel, string tool, string argumentsJson, CancellationToken ct)
        {
            (VmId, Channel, Tool, Args) = (vmId, channel, tool, argumentsJson);
            return Task.FromResult(new GuestToolCallReply(ToolCallStatus.Ran, """{"ok":true}"""));
        }
    }

    private sealed class Throwing : IGuestToolCallHandler
    {
        public Task<GuestToolCallReply> HandleAsync(Guid vmId, IGuestChannel channel, string tool, string argumentsJson, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }
}
