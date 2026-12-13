namespace Bazaar.Contracts.Wire;

/// <summary>Message types (<c>t</c>), the v1 sketch in docs/design/02-wire-protocol-and-sync.md.</summary>
public static class WireTypes
{
    /// <summary>Client opening message: versions, codecs, device, cursors.</summary>
    public const string Hello = "hello";

    /// <summary>Server answer to <see cref="Hello"/>.</summary>
    public const string Welcome = "welcome";

    /// <summary>Subscribe to streams with cursors.</summary>
    public const string Subscribe = "subscribe";

    /// <summary>Drop streams.</summary>
    public const string Unsubscribe = "unsubscribe";

    /// <summary>A GC message or message version, pushed by the server.</summary>
    public const string GcMessage = "gc.message";

    /// <summary>Client posts a message.</summary>
    public const string GcSend = "gc.send";

    /// <summary>Client edits its own message, adding a version. Answered with a <c>GcSendResult</c>: the edit event's seq and the new version.</summary>
    public const string GcEdit = "gc.edit";

    /// <summary>Client invites a principal into a GC. Answered with a <c>GcSendResult</c>: the membership event's seq.</summary>
    public const string GcMemberAdd = "gc.member.add";

    /// <summary>Client removes a principal, or leaves a GC itself. Answered with a <c>GcSendResult</c>: the membership event's seq.</summary>
    public const string GcMemberRemove = "gc.member.remove";

    /// <summary>[PROPOSED] Client archives a GC (owner only). Answered with a <c>GcArchiveResult</c>: the system event's seq.</summary>
    public const string GcArchive = "gc.archive";

    /// <summary>[PROPOSED] Client unarchives a GC under <c>gc.unarchive_policy</c>. Answered with a <c>GcArchiveResult</c>: the system event's seq.</summary>
    public const string GcUnarchive = "gc.unarchive";

    /// <summary>Client adds or removes an emoji reaction on a message (doc 02, "Reactions on the wire"). Answered with a <c>GcReactResult</c>.</summary>
    public const string GcReact = "gc.react";

    /// <summary>Client asks for the folded reaction state of a GC. Answered with a <c>GcReactionsReply</c>.</summary>
    public const string GcReactions = "gc.reactions";

    /// <summary>Server event: one reaction was added or removed (<c>WireGcReaction</c>). Live only.</summary>
    public const string GcReaction = "gc.reaction";

    /// <summary>Client starts, refreshes or stops typing (doc 02, "Typing signal"). Answered with a <c>GcTypingResult</c>.</summary>
    public const string GcTyping = "gc.typing";

    /// <summary>Owner erases one person: key destruction, a system tombstone and the participants (doc 01 C01, doc 32 section 9). Answered with an <c>ErasureEraseReply</c>.</summary>
    public const string ErasureErase = "erasure.erase";

    /// <summary>Server event on the <c>engine.relay</c> stream: a Studio call for the owner's desktop to run (doc 02, doc 20). Payload <c>EngineRelayRequestFrame</c>.</summary>
    public const string EngineRelayRequest = "engine.relay.request";

    /// <summary>Client request answering one relay event (doc 02, doc 20). Payload <c>EngineRelayResultFrame</c>.</summary>
    public const string EngineRelayResult = "engine.relay.result";

    /// <summary>Client asks whether a grant covers a Studio tool (doc 02, doc 20). Payload <c>EngineGrantVerifyRequest</c>, answered with <c>EngineGrantVerifyReply</c>.</summary>
    public const string EngineGrantVerify = "engine.grant.verify";

    /// <summary>Client asks for a project's Kanban board snapshot (doc 12, board view). Answered with a <c>KanbanBoardSnapshot</c>.</summary>
    public const string BoardSnapshot = "board.snapshot";

    /// <summary>Owner moves one Kanban card to another column, checked against the card's revision (doc 12). Answered with a <c>KanbanMoveReply</c>.</summary>
    public const string BoardMove = "board.move";

    /// <summary>Owner sets or clears one Kanban card's assignee, checked against the card's revision (doc 12). Answered with a <c>KanbanAssignReply</c>.</summary>
    public const string BoardAssign = "board.assign";

    /// <summary>Owner creates or renames one Kanban board (doc 12, Owner board commands). Answered with a <c>KanbanBoardCreateReply</c>.</summary>
    public const string BoardCreate = "board.create";

    /// <summary>Owner pins a GC message as a Backlog card (doc 12, Owner board commands). Answered with a <c>KanbanCardCreateReply</c>.</summary>
    public const string BoardCardCreate = "board.card.create";

    /// <summary>Owner adds or removes one blocker edge between two cards (doc 12, Owner board commands). Answered with a <c>KanbanEdgeReply</c>.</summary>
    public const string BoardEdge = "board.edge";

    /// <summary>Owner appends acceptance criteria to one Kanban card that has not started (doc 12, Acceptance contract). Answered with a <c>KanbanCriteriaAddReply</c>.</summary>
    public const string BoardCriteriaAdd = "board.criteria.add";

    /// <summary>Owner reads the acceptance criteria and passes of one Kanban board (doc 12, Acceptance contract). Answered with a <c>KanbanCriteriaListReply</c>.</summary>
    public const string BoardCriteriaList = "board.criteria.list";

    /// <summary>Owner pauses one RyuseiFuda trigger (doc 38, Layer 2). Answered with a <c>RyuseiTriggerChangeReply</c>.</summary>
    public const string RyuseiPause = "ryusei.trigger.pause";

    /// <summary>Owner resumes one paused RyuseiFuda trigger (doc 38, Layer 2). Answered with a <c>RyuseiTriggerChangeReply</c>.</summary>
    public const string RyuseiResume = "ryusei.trigger.resume";

    /// <summary>Owner starts a Lucky run (docs/design/26-fun-systems.md, section 6). Answered with a <c>LuckyStartReply</c>.</summary>
    public const string LuckyStart = "lucky.start";

    /// <summary>An agent records one idea in a Lucky run (docs/design/26-fun-systems.md, section 6). Answered with a <c>LuckyIdeaReply</c>.</summary>
    public const string LuckyIdea = "lucky.idea";

    /// <summary>Owner marks a kept idea for a Backlog card. Answered with a <c>LuckyMarkReply</c>.</summary>
    public const string LuckyMark = "lucky.mark";

    /// <summary>Owner sets an agent's Lucky opt-in. Answered with a <c>LuckyOptInReply</c>.</summary>
    public const string LuckyOptIn = "lucky.opt_in";

    /// <summary>Owner asks for a project's RyuseiFuda triggers as board chips (doc 38, Layer 2). Answered with a <c>RyuseiTriggerListReply</c>.</summary>
    public const string RyuseiList = "ryusei.trigger.list";

    /// <summary>Owner asks which device providers are enabled and which device guests run (doc 62 section 9.1, PROPOSED). Answered with a <c>DeviceListReply</c>.</summary>
    public const string DeviceList = "vms.devices.list";

    /// <summary>Editor opens a workspace file (doc 57 §6, PROPOSED). Answered with an <c>EditorOpenReply</c>.</summary>
    public const string EditorOpen = "editor.open";

    /// <summary>Editor saves a workspace file against the revision it opened (doc 57 §6, PROPOSED). Answered with an <c>EditorSaveReply</c>.</summary>
    public const string EditorSave = "editor.save";

    /// <summary>Editor creates a new workspace file in an existing folder (doc 57 §8, PROPOSED). Answered with an <c>EditorCreateReply</c>.</summary>
    public const string EditorCreate = "editor.create";

    /// <summary>Owner asks to grant one Hive (from project, to project, kind) pair (doc 25, "Hive grant wire request"). Answered with a <c>HiveGrantChangeReply</c>.</summary>
    public const string HiveGrantSet = "hive.grant.set";

    /// <summary>Owner asks to revoke one Hive (from project, to project, kind) pair (doc 25, "Hive grant wire request"). Answered with a <c>HiveGrantChangeReply</c>.</summary>
    public const string HiveGrantRevoke = "hive.grant.revoke";

    /// <summary>Owner lists PRs (doc 21, Client PR wire). Answered with a <c>PrListReply</c>.</summary>
    public const string PrList = "pr.list";

    /// <summary>Owner asks for one PR's summary. Answered with a <c>PrSummaryReply</c>.</summary>
    public const string PrSummary = "pr.summary";

    /// <summary>Owner asks for a file's hunks, keyed by head sha. Answered with a <c>PrHunksReply</c>.</summary>
    public const string PrHunks = "pr.hunks";

    /// <summary>Owner posts a comment or request-changes review; never approve. Answered with a <c>PrReviewReply</c>.</summary>
    public const string PrReview = "pr.review";

    /// <summary>
    /// [RETIRED] Owner-signed squash merge. No server handles it any more (doc 52): a merge is the neutral route
    /// <c>POST /git/{provider}/repos/{owner}/{repo}/prs/{n}/merge</c>. The constant and its records stay only because removing a
    /// published message type is a breaking wire change that needs a protocol major bump and a regenerated schema lock.
    /// </summary>
    public const string PrMerge = "pr.merge";

    /// <summary>
    /// Owner asks for packed memory context of one agent (docs/design/constellation-memory-graph.md, "Retrieval operation"). Payload
    /// <c>MemoryContextRequest</c>; answered with a <c>MemoryContextResult</c>, or an error with a <c>MemoryContextErrorCodes</c> code.
    /// </summary>
    public const string MemoryContext = "memory.context";

    /// <summary>Client pages older entries.</summary>
    public const string GcHistory = "gc.history";

    /// <summary>Client asks for a GC rendered at a seq (doc 02, replay and fork requests). Answered with a <c>ReplayFrameResult</c>.</summary>
    public const string ReplayFrame = "replay.frame";

    /// <summary>Client forks a project GC at a seq. Answered with a <c>ReplayForkResult</c>.</summary>
    public const string ReplayFork = "replay.fork";

    /// <summary>Client sends a local Co-Worker task to the server gateway (doc 31, Questions 7; doc 02, PROPOSED). Answered with a <c>CoworkerEscalateResult</c>.</summary>
    public const string CoworkerEscalate = "coworker.escalate";

    /// <summary>Client lists the points in time a GC can be replayed at. Answered with a <c>ReplayPointsResult</c>.</summary>
    public const string ReplayPoints = "replay.points";

    /// <summary>Client marks a GC read up to a sequence.</summary>
    public const string GcRead = "gc.read";

    /// <summary>Client lists the GCs it is a member of (doc 02, GC list). Answered with a <c>GcListReply</c>.</summary>
    public const string GcList = "gc.list";

    /// <summary>Client lists the active members of one GC (doc 02, GC members; wire 1.5). Answered with a <c>GcMembersReply</c>.</summary>
    public const string GcMembers = "gc.members";

    /// <summary>Replay gap too large; the client resyncs from the tail.</summary>
    public const string Resync = "resync";

    /// <summary>The server stopped live delivery on a slow stream.</summary>
    public const string Lagged = "lagged";

    /// <summary>Access to a stream was withdrawn.</summary>
    public const string StreamRevoked = "stream.revoked";

    /// <summary>Presence delta.</summary>
    public const string PresenceUpdate = "presence.update";

    /// <summary>Client asks for every agent's presence row. Answered with a <c>PresenceSnapshot</c> (docs/design/23).</summary>
    public const string PresenceSnapshot = "presence.snapshot";

    /// <summary>One <c>kodo</c> stream frame (snapshot, state change or heartbeat), as the UTF-8 JSON of a Kodo stream event (doc 46, section 15.2).</summary>
    public const string KodoEvent = "kodo.event";

    /// <summary>Level-of-detail feed for a graph stream (<c>graph:&lt;id&gt;</c>, doc 19).</summary>
    public const string GraphLod = "graph.lod";

    /// <summary>One terminal frame on a <c>pane:&lt;terminalId&gt;</c> stream, as JSON text (docs/design/55, section 6.1).</summary>
    public const string PaneFrame = "pane.frame";

    /// <summary>Client asks for its server-driven UI profile.</summary>
    public const string UiGet = "ui.get";

    /// <summary>The UI profile changed; carries a revision.</summary>
    public const string UiChanged = "ui.changed";

    /// <summary>Client sets a preference.</summary>
    public const string PrefsSet = "prefs.set";

    /// <summary>Client refreshes its credential.</summary>
    public const string AuthRefresh = "auth.refresh";

    /// <summary>Client registers a push token.</summary>
    public const string DeviceRegisterPush = "device.registerPush";

    /// <summary>Application-level keep-alive from a client.</summary>
    public const string Ping = "ping";

    /// <summary>Answer to <see cref="Ping"/>.</summary>
    public const string Pong = "pong";
}
