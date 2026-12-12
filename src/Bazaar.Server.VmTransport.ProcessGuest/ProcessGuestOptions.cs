using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>One guest the provider keeps running: the agent and the VM record (already in the VM store) the channel is registered for.</summary>
/// <param name="AgentId">The owning agent.</param>
/// <param name="VmId">The environment VM id; the guest's Hello must carry it.</param>
public sealed record ProcessGuestEntry(Guid AgentId, Guid VmId);

/// <summary>
/// Settings of the process guest (doc 16, "Process guest (dev and test)"). Off unless <see cref="Enabled"/> and <see cref="AcknowledgeNoIsolation"/> are both
/// true: the guest agent runs on the server host as the server's user, so the operator has to say so.
/// </summary>
public sealed record ProcessGuestOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Vms:ProcessGuest";

    /// <summary>True when the provider is switched on.</summary>
    public bool Enabled { get; init; }

    /// <summary>True when the operator accepted that the guest has no isolation from the server host.</summary>
    public bool AcknowledgeNoIsolation { get; init; }

    /// <summary>Absolute path of the guest agent program. A <c>.dll</c> is run with <c>dotnet</c>.</summary>
    public string AgentCommand { get; init; } = "";

    /// <summary>The guests to keep running.</summary>
    public IReadOnlyList<ProcessGuestEntry> Guests { get; init; } = [];

    /// <summary>
    /// True when a hired agent also gets a Linux VM row and a process guest (doc 16 "Rows for the process guest"), for a host with no VM backend.
    /// Off by default. The guests are then found from the VM store, so they survive a restart; the <see cref="Guests"/> list is still honoured.
    /// </summary>
    public bool ProvisionOnHire { get; init; }

    /// <summary>
    /// True when a sandbox VM request (What If, Playtest) on a host with no VM backend also gets a Linux row and a process guest (doc 16 "Sandbox rows for
    /// the process guest"). Off by default.
    /// </summary>
    public bool ProvisionSandboxes { get; init; }

    /// <summary>True when the provider should run: switched on, acknowledged and complete.</summary>
    public bool IsActive => Enabled && AcknowledgeNoIsolation && AgentCommand.Length > 0 && (Guests.Count > 0 || ProvisionOnHire || ProvisionSandboxes);

    /// <summary>Reads the settings. A malformed id or a relative agent path throws, naming the key.</summary>
    public static ProcessGuestOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        var enabled = bool.TryParse(section["Enabled"], out var e) && e;
        var ack = bool.TryParse(section["AcknowledgeNoIsolation"], out var a) && a;
        var provision = bool.TryParse(section["ProvisionOnHire"], out var p) && p;
        var sandboxes = bool.TryParse(section["ProvisionSandboxes"], out var sb) && sb;
        var command = section["AgentCommand"] ?? "";
        if (command.Length > 0 && !Path.IsPathRooted(command))
        {
            throw new InvalidOperationException($"{Section}:AgentCommand must be an absolute path.");
        }

        var guests = new List<ProcessGuestEntry>();
        foreach (var child in section.GetSection("Guests").GetChildren())
        {
            if (!Guid.TryParse(child["AgentId"], out var agent) || agent == Guid.Empty)
            {
                throw new InvalidOperationException($"{Section}:Guests:{child.Key}:AgentId must be a GUID.");
            }

            if (!Guid.TryParse(child["VmId"], out var vm) || vm == Guid.Empty)
            {
                throw new InvalidOperationException($"{Section}:Guests:{child.Key}:VmId must be a GUID.");
            }

            guests.Add(new ProcessGuestEntry(agent, vm));
        }

        return new ProcessGuestOptions { Enabled = enabled, AcknowledgeNoIsolation = ack, AgentCommand = command, Guests = guests, ProvisionOnHire = provision, ProvisionSandboxes = sandboxes };
    }
}
