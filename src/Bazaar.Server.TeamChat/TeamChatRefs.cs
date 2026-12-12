using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.GcPing;

namespace Bazaar.Server.TeamChat;

/// <summary>Builds the attachments of a team chat message (doc 01, "Posting attachments and references").</summary>
internal static class TeamChatRefs
{
    public static AgentPostRef ForTask(TaskRecord card) =>
        new("task", card.Id.ToString("D"), new JsonObject { ["title"] = card.Title, ["state"] = card.State.ToString().ToLowerInvariant() }.ToJsonString());

    public static AgentPostRef ForObjective(string path, string? title) =>
        new("vault_doc", path, title is null ? "{}" : new JsonObject { ["title"] = title }.ToJsonString());

    /// <summary>A pull request attachment from an https URL. Null when the text is not one.</summary>
    public static AgentPostRef? ForPr(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 300 || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        return new AgentPostRef("pr", uri.AbsoluteUri, "{}");
    }

    public static string Json(AgentPingOutcome outcome) => outcome.Status switch
    {
        AgentPingStatus.NotAMember => TeamChatJson.Refused("not_a_member", "You are not a member of that GC."),
        AgentPingStatus.TargetNotAMember => TeamChatJson.Refused("not_a_member", "A named agent is not a member of that GC."),
        AgentPingStatus.NoHandle => TeamChatJson.Refused("no_handle", "A named agent has no mention handle, so it cannot be pinged."),
        AgentPingStatus.InvalidMessage => TeamChatJson.Refused("invalid_arguments", "message must be text and fit the size limit."),
        AgentPingStatus.Refused => TeamChatJson.Refused("post_refused", "The loop guard refused the post."),
        AgentPingStatus.Unavailable => TeamChatJson.Refused("unavailable", "Chat posting is not available on this host."),
        _ => TeamChatJson.Refused("failed", "The post failed."),
    };

    public static JsonObject Ok(string status, JsonElement _ = default) => new() { ["ok"] = true, ["status"] = status };
}
