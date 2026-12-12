using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Client.Approvals;
using Bazaar.Client.Org;
using Bazaar.Client.TalentPool;

namespace Bazaar.Client.CompanyGrowth.Tests;

public sealed class CompanyGrowthViewModelTests : IDisposable
{
    private static readonly Guid _owner = Guid.Parse("0f0f0f0f-0000-4000-8000-000000000001");
    private readonly Port _port = new();
    private readonly Device _device = new();
    private readonly Sender _sender = new();
    private readonly Grants _grants = new();

    public void Dispose() => _device.Dispose();

    private CompanyGrowthViewModel Model(bool gate = true, bool org = false)
    {
        var toolGate = gate ? new ToolGrantGate(new Biometric(_device), _device, _sender, _owner) : null;
        return new CompanyGrowthViewModel(_port, gate ? _grants : null, toolGate, org ? new Org() : null)
        {
            Name = "Ada",
            Prompt = "Review code.",
        };
    }

    [Fact]
    public async Task A_hire_without_tools_shows_the_agent_and_sends_blank_lists_as_none()
    {
        var model = Model();
        _port.Hire.Enqueue(new AddAgentOutcome(AddAgentStatus.Hired, "ada", 1, "agent-1"));
        await model.HireAsync(TestContext.Current.CancellationToken);

        var sent = Assert.Single(_port.Hires);
        Assert.Equal(("Ada", null), (sent.Name, sent.Role));
        Assert.Empty(sent.Tools);
        Assert.Empty(sent.Models);
        Assert.Contains("Ada is hired", model.AddNotice);
        Assert.Equal("agent-1", model.LastHiredId);
        Assert.Equal(("", ""), (model.Name, model.Prompt));
        Assert.Contains(model.Choices, c => c.Id == "agent-1" && c.Name == "Ada");
    }

    [Fact]
    public async Task A_hire_that_needs_tools_shows_the_grant_card_and_a_signed_grant_repeats_the_hire()
    {
        var model = Model();
        model.ToolsText = "read, shell\nread";
        _port.Hire.Enqueue(new AddAgentOutcome(AddAgentStatus.AwaitingToolGrant, "ada", 1));
        _port.Hire.Enqueue(new AddAgentOutcome(AddAgentStatus.Hired, "ada", 1, "agent-1"));
        _grants.Cards.Add(new ToolGrantCard("ada", 1, "Ada", ["read", "shell"]));

        await model.HireAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["read", "shell"], Assert.Single(_port.Hires).Tools);
        var card = model.GrantCard;
        Assert.NotNull(card);
        Assert.Equal(["read", "shell"], card.Tools);
        Assert.Null(model.LastHiredId);
        Assert.Empty(_sender.Sent);

        await model.ApproveGrantAsync(TestContext.Current.CancellationToken);

        var grant = Assert.Single(_sender.Sent);
        Assert.Equal(("ada", 1, ToolGrantGate.Action), (grant.TemplateId, grant.Version, grant.Payload.Action));
        Assert.Equal(2, _port.Hires.Count);
        Assert.Equal((_port.Hires[0].Name, _port.Hires[0].Prompt), (_port.Hires[1].Name, _port.Hires[1].Prompt));
        Assert.Equal(_port.Hires[0].Tools, _port.Hires[1].Tools);
        Assert.Null(model.GrantCard);
        Assert.Equal("agent-1", model.LastHiredId);
    }

    [Fact]
    public async Task A_cancelled_biometric_signs_nothing_and_does_not_repeat_the_hire()
    {
        var model = Model();
        _device.Outcome = BiometricOutcome.Cancelled;
        _port.Hire.Enqueue(new AddAgentOutcome(AddAgentStatus.AwaitingToolGrant, "ada", 1));
        _grants.Cards.Add(new ToolGrantCard("ada", 1, "Ada", ["read"]));
        model.ToolsText = "read";
        await model.HireAsync(TestContext.Current.CancellationToken);
        await model.ApproveGrantAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_sender.Sent);
        Assert.Single(_port.Hires);
        Assert.NotNull(model.GrantCard);
        Assert.Contains("Cancelled", model.GrantNotice);
    }

    [Fact]
    public async Task Without_a_signing_gate_the_pane_says_so_and_offers_no_card()
    {
        var model = Model(gate: false);
        model.ToolsText = "read";
        _port.Hire.Enqueue(new AddAgentOutcome(AddAgentStatus.AwaitingToolGrant, "ada", 1));
        await model.HireAsync(TestContext.Current.CancellationToken);

        Assert.Null(model.GrantCard);
        Assert.False(model.CanSignGrant);
        Assert.Equal(CompanyGrowthViewModel.NoSigningDeviceText, model.AddNotice);
    }

    [Fact]
    public async Task A_server_without_the_grant_routes_is_named_in_the_notice()
    {
        var model = Model();
        model.ToolsText = "read";
        _grants.Fail = new HttpRequestException("gone", null, System.Net.HttpStatusCode.NotFound);
        _port.Hire.Enqueue(new AddAgentOutcome(AddAgentStatus.AwaitingToolGrant, "ada", 1));
        await model.HireAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CompanyGrowthViewModel.NoGrantRoutesText, model.AddNotice);
        Assert.Null(model.GrantCard);
    }

    [Theory]
    [InlineData(AddAgentStatus.Invalid, "refused that agent")]
    [InlineData(AddAgentStatus.NotOwner, "Only the owner")]
    [InlineData(AddAgentStatus.Refused, "refused the hire")]
    [InlineData(AddAgentStatus.Unavailable, "could not take")]
    public async Task A_refusal_shows_a_plain_reason_and_hires_nobody(AddAgentStatus status, string text)
    {
        var model = Model();
        _port.Hire.Enqueue(new AddAgentOutcome(status));
        await model.HireAsync(TestContext.Current.CancellationToken);

        Assert.Contains(text, model.AddNotice);
        Assert.Null(model.LastHiredId);
        Assert.Null(model.GrantCard);
    }

    [Fact]
    public async Task A_second_press_while_a_request_is_in_flight_does_nothing()
    {
        var model = Model();
        var gate = new TaskCompletionSource<AddAgentOutcome>();
        _port.Pending = gate;
        var first = model.HireAsync(TestContext.Current.CancellationToken);
        await model.HireAsync(TestContext.Current.CancellationToken);
        Assert.Single(_port.Hires);
        Assert.True(model.AddBusy);
        gate.SetResult(new AddAgentOutcome(AddAgentStatus.Hired, "ada", 1, "agent-1"));
        await first;
        Assert.False(model.AddBusy);
    }

    [Fact]
    public async Task A_blank_name_or_prompt_sends_nothing()
    {
        var model = Model();
        model.Prompt = " ";
        await model.HireAsync(TestContext.Current.CancellationToken);
        Assert.Empty(_port.Hires);
        Assert.Contains("name and a prompt", model.AddNotice);
    }

    [Fact]
    public async Task A_project_chat_needs_a_title_and_sends_the_picked_and_typed_agents_once_each()
    {
        var model = Model(org: true);
        await model.LoadAgentsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["Ada", "Bo"], model.Choices.Select(c => c.Name));

        await model.OpenChatAsync(TestContext.Current.CancellationToken);
        Assert.Empty(_port.Chats);
        Assert.Contains("title", model.ChatNotice);

        model.ChatTitle = "Launch";
        model.SetSelected("a-1", true);
        model.AgentIdsText = "a-1\na-2";
        _port.Chat.Enqueue(new OpenChatOutcome(OpenChatStatus.Opened, "gc-1", ["a-1", "a-2"]));
        await model.OpenChatAsync(TestContext.Current.CancellationToken);

        var sent = Assert.Single(_port.Chats);
        Assert.Equal(("Launch", false), (sent.Title, sent.Direct));
        Assert.Equal(["a-1", "a-2"], sent.AgentIds);
        Assert.Equal("gc-1", model.OpenedChatId);
        Assert.Equal(("", "", false), (model.ChatTitle, model.AgentIdsText, model.IsSelected("a-1")));
    }

    [Fact]
    public async Task A_direct_chat_needs_exactly_one_agent()
    {
        var model = Model();
        model.ChatDirect = true;
        await model.OpenChatAsync(TestContext.Current.CancellationToken);
        Assert.Empty(_port.Chats);
        Assert.Contains("exactly one agent", model.ChatNotice);

        model.AgentIdsText = "a-1";
        _port.Chat.Enqueue(new OpenChatOutcome(OpenChatStatus.Opened, "gc-2", ["a-1"]));
        await model.OpenChatAsync(TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(_port.Chats).Direct);
    }

    [Theory]
    [InlineData(OpenChatStatus.NotOwner, "Only the owner")]
    [InlineData(OpenChatStatus.AgentNotFound, "does not exist")]
    [InlineData(OpenChatStatus.Invalid, "refused that chat")]
    public async Task A_chat_refusal_shows_a_plain_reason(OpenChatStatus status, string text)
    {
        var model = Model();
        model.ChatTitle = "x";
        _port.Chat.Enqueue(new OpenChatOutcome(status));
        await model.OpenChatAsync(TestContext.Current.CancellationToken);
        Assert.Contains(text, model.ChatNotice);
        Assert.Null(model.OpenedChatId);
    }

    private sealed class Port : ICompanyGrowthPort
    {
        public Queue<AddAgentOutcome> Hire { get; } = new();
        public Queue<OpenChatOutcome> Chat { get; } = new();
        public List<AddAgentInput> Hires { get; } = [];
        public List<OpenChatInput> Chats { get; } = [];
        public TaskCompletionSource<AddAgentOutcome>? Pending { get; set; }

        public Task<AddAgentOutcome> AddAgentAsync(AddAgentInput input, CancellationToken cancellationToken)
        {
            Hires.Add(input);
            return Pending is { } p ? p.Task : Task.FromResult(Hire.Dequeue());
        }

        public Task<OpenChatOutcome> OpenChatAsync(OpenChatInput input, CancellationToken cancellationToken)
        {
            Chats.Add(input);
            return Task.FromResult(Chat.Dequeue());
        }
    }

    private sealed class Grants : IPendingToolGrantSource
    {
        public List<ToolGrantCard> Cards { get; } = [];
        public Exception? Fail { get; set; }
        public ValueTask<IReadOnlyList<ToolGrantCard>> ListPendingAsync(CancellationToken cancellationToken) =>
            Fail is { } fail ? throw fail : ValueTask.FromResult<IReadOnlyList<ToolGrantCard>>(Cards);
    }

    private sealed class Org : IOrgSnapshotSource
    {
        public Task<OrgSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new OrgSnapshot([], [new OrgAgentSummary("a-2", "Bo"), new OrgAgentSummary("a-1", "Ada")], []));
    }

    private sealed class Biometric(Device device) : IBiometricPrompt
    {
        public ValueTask<BiometricOutcome> AuthenticateAsync(BiometricRequest request, CancellationToken cancellationToken) => ValueTask.FromResult(device.Outcome);
    }

    private sealed class Sender : IToolGrantSender
    {
        public List<(string TemplateId, int Version, OwnerPayload Payload, byte[] Signature)> Sent { get; } = [];

        public ValueTask SendAsync(string templateId, int version, OwnerPayload payload, byte[] signature, CancellationToken cancellationToken)
        {
            Sent.Add((templateId, version, payload, signature));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Device : IDeviceApprovalSigner, IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public string DeviceId => "device-1";
        public BiometricOutcome Outcome { get; set; } = BiometricOutcome.Succeeded;
        public void Dispose() => _key.Dispose();
        public ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }
}
