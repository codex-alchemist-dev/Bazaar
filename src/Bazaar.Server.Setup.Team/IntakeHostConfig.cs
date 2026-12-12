using System.Text;
using System.Text.Json;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// The host configuration file <c>config/intake.json</c> that carries <c>Bazaar:Intake:ProjectId</c> and <c>VaultId</c> (doc 12, agent task
/// creation) and <c>Bazaar:Dispatch</c> for the same project (doc 12, dispatch). Intake offers its tool and proposer only when these are set, so the team step projects them here. Ids only; no secret.
/// </summary>
public static class IntakeHostConfig
{
    /// <summary>The file, relative to the data root.</summary>
    public const string RelativePath = "config/intake.json";

    /// <summary>The absolute path of the file under <paramref name="dataRoot"/>.</summary>
    public static string PathFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        return Path.Combine(dataRoot, "config", "intake.json");
    }

    /// <summary>The component the owner's device needs to approve tool grants (doc 25, doc 45 section 1.15a "Tool grant routes"). Optional in general, so setup turns it on with the team.</summary>
    public const string GrantRoutesComponent = "talent-pool-http";

    /// <summary>The file body for a team step with neither <c>team.intake</c> nor <c>team.work_loop</c>: only the grant routes switch.</summary>
    public static byte[] RenderGrantRoutesOnly() => Render(null, null);

    /// <summary>The file body.</summary>
    public static byte[] Render(Guid? projectId, Guid? vaultId, bool ryusei = false, IReadOnlyList<string>? planningParticipants = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();

            // The grant list and grant routes are an optional component (off by default). A team with tools needs the owner to sign, so it is on with the team.
            writer.WriteStartObject("Cdax");
            writer.WriteStartObject("Modules");
            writer.WriteStartObject(GrantRoutesComponent);
            writer.WriteBoolean("Enabled", true);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();

            if (projectId is not { } company)
            {
                writer.WriteEndObject();
                writer.Flush();
                return [.. stream.ToArray(), .. Encoding.UTF8.GetBytes("\n")];
            }

            writer.WriteStartObject("Bazaar");
            if (vaultId is { } vault)
            {
                writer.WriteStartObject("Intake");
                writer.WriteString("ProjectId", company.ToString("D"));
                writer.WriteString("VaultId", vault.ToString("D"));
                writer.WriteEndObject();
            }

            if (vaultId is not null || ryusei)
            {
                // Dispatch of unassigned Ready cards (doc 12) for the company project only; an environment value above this file turns it off.
                // The work loop needs it too: a card the revive module hands back to Ready is offered to another agent by Dispatch.
                writer.WriteStartObject("Dispatch");
                writer.WriteBoolean("Enabled", true);
                writer.WriteStartArray("ProjectIds");
                writer.WriteStringValue(company.ToString("D"));
                writer.WriteEndArray();

                // With a planning round the planner plans and the others build (doc 38 "Planning round"): only the participant roles are offered cards.
                if (planningParticipants is not null && ryusei)
                {
                    writer.WriteStartArray("EligibleRoles");
                    foreach (var role in planningParticipants)
                    {
                        writer.WriteStringValue(role);
                    }

                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }

            if (ryusei)
            {
                // The ryusei.* tools are offered only when this key is set (doc 38, scheduling tools at hire).
                writer.WriteStartObject("Ryusei");
                writer.WriteString("ProjectId", company.ToString("D"));
                writer.WriteEndObject();

                // Re-wake stalled In progress cards, then hand them back to Ready (doc 12, "Resume of stalled In progress cards"; doc 45 section 1.15a).
                writer.WriteStartObject("Revive");
                writer.WriteBoolean("Enabled", true);
                writer.WriteStartArray("ProjectIds");
                writer.WriteStringValue(company.ToString("D"));
                writer.WriteEndArray();
                writer.WriteEndObject();

                // Peer review of cards in Review (doc 12): a Reviewer-role agent from the roster is asked in the card's GC, so the team does not wait for the owner.
                writer.WriteStartObject("PeerReview");
                writer.WriteBoolean("Enabled", true);
                writer.WriteStartArray("ProjectIds");
                writer.WriteStringValue(company.ToString("D"));
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            if (ryusei)
            {
                // Agents start chats, ping teammates and hand cards over as visible GC messages (doc 93 section 10): the work-loop bundle grants the three tools,
                // so the module is switched on with it. Mode stays the shipped default (a started chat names a roadmap objective).
                writer.WriteStartObject("TeamChat");
                writer.WriteBoolean("Enabled", true);
                writer.WriteEndObject();
            }

            if (planningParticipants is not null && ryusei && vaultId is not null)
            {
                // The standing planning round (doc 38 "Planning round"): needs the intake tool and the scheduling tools, so both switches.
                writer.WriteStartObject("Planning");
                writer.WriteBoolean("Enabled", true);
                writer.WriteStartArray("ParticipantRoles");
                foreach (var role in planningParticipants)
                {
                    writer.WriteStringValue(role);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return [.. stream.ToArray(), .. Encoding.UTF8.GetBytes("\n")];
    }

    /// <summary>Writes the file atomically. Returns the previous bytes (null when none) and whether anything changed.</summary>
    public static (byte[]? Previous, bool Changed) Write(string dataRoot, byte[] body)
    {
        var path = PathFor(dataRoot);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (previous is not null && previous.AsSpan().SequenceEqual(body))
        {
            return (previous, false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, body);
        File.Move(temp, path, overwrite: true);
        return (previous, true);
    }

    /// <summary>Puts the file back as it was: the old bytes, or no file when <paramref name="previous"/> is null.</summary>
    public static void Restore(string dataRoot, byte[]? previous)
    {
        var path = PathFor(dataRoot);
        if (previous is null)
        {
            File.Delete(path);
            return;
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, previous);
        File.Move(temp, path, overwrite: true);
    }
}
