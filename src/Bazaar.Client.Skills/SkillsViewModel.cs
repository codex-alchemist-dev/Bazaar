using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Client.Approvals;
using Bazaar.Client.Org;
using Bazaar.Skills;

namespace Bazaar.Client.Skills;

/// <summary>An agent the grant list can show, with its name.</summary>
public sealed record SkillAgentChoice(string Id, string Name);

/// <summary>
/// The Skills pane (doc 99 section 3.8, PROPOSED). Lists versions by state and the Vault folders not yet registered, shows one version's files
/// only after checking on this device that they hash to the version's digest, and sends the owner's actions one at a time: register, review,
/// device-signed approve (<see cref="SkillApprovalGate"/>), revoke, and grants for an approved skill. Skill text is shown as inert text with its
/// taint label; nothing in it runs, links or reaches a model. Granting posts nothing to a GC and contacts no agent.
/// </summary>
public sealed class SkillsViewModel : INotifyPropertyChanged
{
    /// <summary>What the pane says for a refusal because the session is not the owner's.</summary>
    public const string NotOwnerText = "Only the owner can manage skills.";

    /// <summary>What the pane says when the server maps no Skills routes.</summary>
    public const string NotServedText = "The server does not serve the Skills routes. Ask the operator to turn on the skills-http module.";

    /// <summary>What the pane says when the device cannot sign an approval.</summary>
    public const string NoSigningDeviceText = "Approving needs your signature, and this device has no approval key enrolled for you. Approve it on a device that has one.";

    /// <summary>The source trusts the register form offers, in order. The route's default is external.</summary>
    public static IReadOnlyList<string> Sources { get; } = ["external", "owner", "agent"];

    private readonly ISkillsPort _port;
    private readonly SkillApprovalGate? _gate;
    private readonly IOrgSnapshotSource? _org;
    private readonly Dictionary<string, HashSet<string>> _grants = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<SkillVersionInfo> _versions = [];
    private IReadOnlyList<string> _unregistered = [];
    private IReadOnlyList<SkillAgentChoice> _agents = [];
    private SkillVersionInfo? _selected;
    private SkillFilesView? _files;
    private string _listNotice = "";
    private string _viewNotice = "";
    private string _actionNotice = "";
    private string _registerSource = "external";
    private bool _busy;

    /// <summary>Creates the view model. Without a <paramref name="gate"/> Approve is not offered; without <paramref name="org"/> no agents are listed for grants.</summary>
    public SkillsViewModel(ISkillsPort port, SkillApprovalGate? gate = null, IOrgSnapshotSource? org = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _gate = gate;
        _org = org;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Every version, newest first as the server lists them.</summary>
    public IReadOnlyList<SkillVersionInfo> Versions => _versions;

    /// <summary>Vault skill folders that have no version yet.</summary>
    public IReadOnlyList<string> UnregisteredFolders => _unregistered;

    /// <summary>What the list says about its last load.</summary>
    public string ListNotice => _listNotice;

    /// <summary>The version being viewed, or null.</summary>
    public SkillVersionInfo? Selected => _selected;

    /// <summary>The selected version's files, set only when they hash to its digest on this device.</summary>
    public SkillFilesView? SelectedFiles => _files;

    /// <summary>What the view says (for example that the text changed since registration).</summary>
    public string ViewNotice => _viewNotice;

    /// <summary>What the last action said.</summary>
    public string ActionNotice => _actionNotice;

    /// <summary>True while a request is in flight; every button is off.</summary>
    public bool Busy => _busy;

    /// <summary>True when this device can sign an approval.</summary>
    public bool CanSign => _gate is not null;

    /// <summary>The source trust the next register sends.</summary>
    public string RegisterSource
    {
        get => _registerSource;
        set
        {
            var next = Sources.Contains(value ?? "") ? value! : "external";
            if (next != _registerSource)
            {
                _registerSource = next;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RegisterSource)));
            }
        }
    }

    /// <summary>True when the selected version can be marked reviewed.</summary>
    public bool CanReview => !_busy && _selected?.State == SkillVersionState.Quarantined;

    /// <summary>True when the selected version can be approved: reviewed, its text checked on this device, and a signing gate present.</summary>
    public bool CanApprove => !_busy && _gate is not null && _selected?.State == SkillVersionState.Reviewed && _files is not null;

    /// <summary>True when the selected version can be revoked.</summary>
    public bool CanRevoke => !_busy && _selected is not null && _selected.State != SkillVersionState.Revoked;

    /// <summary>True when grants can be changed: the selected version is the approved one.</summary>
    public bool CanGrant => !_busy && _selected?.State == SkillVersionState.Approved;

    /// <summary>The agents the grant list shows (the org snapshot).</summary>
    public IReadOnlyList<SkillAgentChoice> Agents => _agents;

    /// <summary>The versions in one state, in list order.</summary>
    public IReadOnlyList<SkillVersionInfo> InState(SkillVersionState state) => [.. _versions.Where(v => v.State == state)];

    /// <summary>True when <paramref name="agentId"/> holds a grant for the selected skill.</summary>
    public bool IsGranted(string agentId) => _selected is { } s && _grants.TryGetValue(agentId, out var names) && names.Contains(s.Name);

    /// <summary>The taint label for a source trust, as doc 15 names it.</summary>
    public static string TaintLabel(string source) => source switch
    {
        "owner" => "owner-authored, untainted",
        "agent" => "agent-authored, soft taint",
        _ => "external, hard taint",
    };

    /// <summary>Loads the versions, the folders, the agents and their grants. Keeps the selection when its version still exists.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var list = await _port.ListAsync(cancellationToken).ConfigureAwait(false);
        if (!list.IsOk)
        {
            _listNotice = Describe(list.Status, "The server could not list the skills. Try again in a moment.");
            Raise();
            return;
        }

        _versions = list.Value!;
        var folders = await _port.ListFoldersAsync(cancellationToken).ConfigureAwait(false);
        var known = _versions.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        _unregistered = folders.IsOk ? [.. folders.Value!.Where(n => !known.Contains(n))] : [];
        _listNotice = _versions.Count == 0 && _unregistered.Count == 0
            ? "No skills yet. Put a folder with a SKILL.md under skills/ in the Vault, then register it here."
            : "";

        await LoadAgentsAsync(cancellationToken).ConfigureAwait(false);
        if (_selected is { } s)
        {
            _selected = _versions.FirstOrDefault(v => v.Name == s.Name && v.Digest == s.Digest);
            if (_selected is null)
            {
                _files = null;
                _viewNotice = "";
            }
        }

        Raise();
    }

    /// <summary>Selects a version and fetches its files. The text is kept only when it hashes to the version's digest here.</summary>
    public async Task SelectAsync(SkillVersionInfo version, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(version);
        _selected = version;
        _files = null;
        _viewNotice = "Loading the files.";
        _actionNotice = "";
        Raise();
        var files = await _port.GetFilesAsync(version.Name, version.Digest, cancellationToken).ConfigureAwait(false);
        if (!files.IsOk)
        {
            _viewNotice = files.Status switch
            {
                SkillsCallStatus.TextChanged => "The Vault files no longer match this version, so its text cannot be shown. A newer version may be registered, or the files were edited since.",
                SkillsCallStatus.TooLarge => "The Vault files break a size ceiling, so the text is not shown.",
                SkillsCallStatus.NotFound => "The skill folder is gone from the Vault.",
                _ => Describe(files.Status, "The server could not send the files. Try again in a moment."),
            };
            Raise();
            return;
        }

        if (!Matches(files.Value!, version.Digest))
        {
            _viewNotice = "The files the server sent do not hash to this version's digest. Nothing is shown, and Approve stays off.";
            Raise();
            return;
        }

        _files = files.Value;
        _viewNotice = "";
        Raise();
    }

    /// <summary>Registers a Vault folder with the chosen source trust.</summary>
    public async Task RegisterAsync(string name, CancellationToken cancellationToken = default)
    {
        if (_busy || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (!SkillDigest.IsValidName(name))
        {
            _actionNotice = "A skill name is lower-case letters, digits and dashes.";
            Raise();
            return;
        }

        await RunAsync(async ct =>
        {
            var result = await _port.RegisterAsync(name, _registerSource, ct).ConfigureAwait(false);
            _actionNotice = result.IsOk
                ? $"{name} is registered in quarantine. Read it, then mark it reviewed."
                : result.Status switch
                {
                    SkillsCallStatus.NotFound => $"The Vault has no skills/{name}/ folder with a SKILL.md.",
                    SkillsCallStatus.TooLarge => $"skills/{name}/ breaks a size ceiling or has a bad file name.",
                    _ => Describe(result.Status, "The server could not register it. Nothing was changed."),
                };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks the selected quarantined version reviewed. No signature: it has no effect.</summary>
    public Task ReviewAsync(CancellationToken cancellationToken = default) =>
        CanReview ? ActAsync(_selected!, p => _port.ReviewAsync(p.Name, p.Digest, cancellationToken), "marked reviewed. Approve it to let agents with a grant load it.", cancellationToken) : Task.CompletedTask;

    /// <summary>Revokes the selected version. Owner-only and unsigned: it only removes effect.</summary>
    public Task RevokeAsync(CancellationToken cancellationToken = default) =>
        CanRevoke ? ActAsync(_selected!, p => _port.RevokeAsync(p.Name, p.Digest, cancellationToken), "revoked. No agent can load it.", cancellationToken) : Task.CompletedTask;

    /// <summary>Approves the selected reviewed version through the gate (fresh biometric, device signature over the name and digest).</summary>
    public async Task ApproveAsync(CancellationToken cancellationToken = default)
    {
        if (_gate is null)
        {
            _actionNotice = NoSigningDeviceText;
            Raise();
            return;
        }

        if (!CanApprove)
        {
            return;
        }

        var version = _selected!;
        await RunAsync(async ct =>
        {
            var result = await _gate.ApproveAsync(version, ApprovalInputSource.CardButton, ct).ConfigureAwait(false);
            _actionNotice = result.Refusal switch
            {
                null => $"{version.Name} is approved at {version.ShortDigest}. Grant it to the agents who should load it.",
                SkillApprovalRefusal.BiometricCancelled => "Cancelled. Nothing was sent.",
                SkillApprovalRefusal.BiometricFailed => "Fingerprint or face check failed. Nothing was sent.",
                SkillApprovalRefusal.SigningFailed => "The approval key could not sign. Nothing was sent.",
                SkillApprovalRefusal.AlreadyDecided => "This version was already signed on this device. It is not signed twice.",
                SkillApprovalRefusal.ServerRefused => result.ServerStatus switch
                {
                    SkillsCallStatus.SignatureRefused => "The server refused the signature. It is not resent.",
                    SkillsCallStatus.WrongState => "The version is no longer reviewed. The list is reloaded.",
                    _ => Describe(result.ServerStatus ?? SkillsCallStatus.Unavailable, "The signed approval could not be sent. It is not resent."),
                },
                _ => "This version cannot be approved.",
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Grants or removes the selected approved skill for one agent.</summary>
    public async Task SetGrantAsync(string agentId, bool granted, CancellationToken cancellationToken = default)
    {
        if (!CanGrant || string.IsNullOrWhiteSpace(agentId))
        {
            return;
        }

        var name = _selected!.Name;
        var agent = _agents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.OrdinalIgnoreCase))?.Name ?? agentId;
        await RunAsync(async ct =>
        {
            var status = await _port.SetGrantAsync(name, agentId, granted, ct).ConfigureAwait(false);
            _actionNotice = status == SkillsCallStatus.Ok
                ? granted ? $"{agent} can now load {name}. Tell them in a chat if they should use it." : $"{agent} can no longer load {name}."
                : Describe(status, "The server could not change the grant. Nothing was changed.");
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// True when the served files hash to <paramref name="digest"/>: every shown text hashes to its file hash (with or without the byte-order mark the
    /// server strips), and the path and hash listing gives the digest by the doc 99 section 3.1 rule.
    /// </summary>
    internal static bool Matches(SkillFilesView files, string digest)
    {
        if (!string.Equals(files.Digest, digest, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var file in files.Files)
        {
            if (file.Text is { } text && !TextMatches(text, file.Sha256))
            {
                return false;
            }
        }

        try
        {
            return string.Equals(SkillDigest.FromFileHashes(files.Files.Select(f => new KeyValuePair<string, string>(f.Path, f.Sha256))), digest, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool TextMatches(string text, string sha256)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) == sha256)
        {
            return true;
        }

        byte[] withBom = [0xEF, 0xBB, 0xBF, .. bytes];
        return Convert.ToHexStringLower(SHA256.HashData(withBom)) == sha256;
    }

    private async Task ActAsync(SkillVersionInfo version, Func<SkillVersionInfo, Task<SkillsCallStatus>> call, string doneText, CancellationToken cancellationToken)
    {
        await RunAsync(async _ =>
        {
            var status = await call(version).ConfigureAwait(false);
            _actionNotice = status switch
            {
                SkillsCallStatus.Ok => $"{version.Name} {doneText}",
                SkillsCallStatus.WrongState => "The version changed state meanwhile. The list is reloaded.",
                SkillsCallStatus.AgentAuthoredNotAllowed => "This skill was written by an agent, and agent-authored skills are off on this server (skills.allow_agent_authored). It stays quarantined.",
                SkillsCallStatus.NotFound => "That version no longer exists.",
                _ => Describe(status, "The server could not take the request. Nothing was changed."),
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        Raise();
        try
        {
            await action(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _busy = false;
        }

        // The list, the selected state and the grants all reload after an action.
        await LoadAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task LoadAgentsAsync(CancellationToken cancellationToken)
    {
        if (_org is null)
        {
            return;
        }

        try
        {
            var snapshot = await _org.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            _agents = [.. snapshot.Agents.Select(a => new SkillAgentChoice(a.Id, a.Name)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
#pragma warning disable CA1031 // A failed read means no agent list; the skills still show.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            _agents = [];
        }

        _grants.Clear();
        foreach (var agent in _agents)
        {
            var grants = await _port.ListAgentGrantsAsync(agent.Id, cancellationToken).ConfigureAwait(false);
            if (grants.IsOk)
            {
                _grants[agent.Id] = grants.Value!.ToHashSet(StringComparer.Ordinal);
            }
        }
    }

    private static string Describe(SkillsCallStatus status, string otherwise) => status switch
    {
        SkillsCallStatus.NotOwner => NotOwnerText,
        SkillsCallStatus.NotServed => NotServedText,
        SkillsCallStatus.Unavailable => "The server has no skills store right now, or could not be reached. Nothing was changed.",
        SkillsCallStatus.BadRequest => "The server refused the request as malformed. Nothing was changed.",
        _ => otherwise,
    };

    private void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
