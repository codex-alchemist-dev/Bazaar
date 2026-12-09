using System.ComponentModel;
using System.Globalization;
using Bazaar.Contracts.Approvals;

namespace Bazaar.Client.Approvals.Broker;

/// <summary>
/// The <c>grant-scope</c> approval card (doc 48 section 10 "Grant route", PROPOSED; doc 15). It shows agent, service, credential
/// kind, installation, repositories and permissions parsed from the canonical grant JSON, decides through the same
/// <see cref="ApprovalGate"/> as every other card (biometric, device-key signature, the existing decision route), and after an
/// approval that was sent calls the apply route. A payload that does not parse cannot be approved.
/// </summary>
public sealed class GrantScopeCardViewModel : INotifyPropertyChanged
{
    private readonly ApprovalGate _gate;
    private readonly IGrantApplySender _apply;
    private ApprovalCardDto _card;
    private string _notice = "";
    private bool _isBusy;
    private bool _isDecided;
    private bool _needsApply;

    public GrantScopeCardViewModel(ApprovalGate gate, IGrantApplySender apply, ApprovalCardDto card)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _card = card ?? throw new ArgumentNullException(nameof(card));
        Details = GrantScopeDetails.TryParse(card.PayloadText);
        ApproveCommand = new ApprovalCommand(() => _ = DecideAsync(ApprovalDecisionKind.ApproveOnce), () => CanApprove);
        DenyCommand = new ApprovalCommand(() => _ = DecideAsync(ApprovalDecisionKind.Deny), () => CanDeny);
        ApplyCommand = new ApprovalCommand(() => _ = ApplyAsync(), () => CanApply);
        if (Details is null)
        {
            _notice = "This grant request could not be read, so it cannot be approved. Nothing was sent.";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>True when the card is a grant approval (tool <c>credential.grant_scope</c>).</summary>
    public static bool IsGrantScope(ApprovalCardDto card) => card is not null && card.Tool == GrantScopeDetails.ToolName;

    public ApprovalCardDto Card => _card;

    /// <summary>The parsed grant, or null when the payload is not the canonical grant JSON.</summary>
    public GrantScopeDetails? Details { get; }

    public ApprovalCommand ApproveCommand { get; }

    public ApprovalCommand DenyCommand { get; }

    /// <summary>Retries the apply route after an approval was sent but the grant was not written.</summary>
    public ApprovalCommand ApplyCommand { get; }

    public string Agent => Details?.AgentId ?? _card.AgentId;

    public string Service => Details?.Service ?? "(unreadable)";

    public string CredentialKind => Details?.CredentialKind ?? "(unreadable)";

    public string Installation => Details is null ? "(unreadable)" : Details.InstallationId.ToString(CultureInfo.InvariantCulture);

    public string RepositoriesText => Details is null ? "(unreadable)" : Details.Repositories.Count == 0 ? "(none)" : string.Join('\n', Details.Repositories);

    public string PermissionsText => Details is null ? "(unreadable)" : Details.Permissions.Count == 0 ? "(none)" : string.Join('\n', Details.Permissions.Select(p => $"{p.Key}: {p.Value}"));

    public string PayloadHash => _card.PayloadHash;

    public string ExpiresText => $"Expires {_card.ExpiresAt.ToString("u", CultureInfo.InvariantCulture)}";

    public string Notice
    {
        get => _notice;
        private set
        {
            _notice = value;
            Raise();
        }
    }

    public bool HasNotice => _notice.Length > 0;

    public bool IsBusy => _isBusy;

    public bool CanApprove => CanDecide(ApprovalDecisionKind.ApproveOnce) && Details is not null && Details.AgentId == _card.AgentId;

    public bool CanDeny => CanDecide(ApprovalDecisionKind.Deny);

    public bool CanApply => _needsApply && !_isBusy;

    /// <summary>Approves or denies through the gate. After a sent approval, applies the grant.</summary>
    public async Task DecideAsync(ApprovalDecisionKind kind)
    {
        if (kind == ApprovalDecisionKind.ApproveOnce ? !CanApprove : !CanDeny)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var result = await _gate.DecideAsync(new ApprovalDecisionRequest(_card, kind, ApprovalInputSource.CardButton), CancellationToken.None);
            if (!result.IsSent)
            {
                Notice = Describe(result.Refusal);
                _isDecided = result.Refusal is GateRefusal.SendFailed or GateRefusal.AlreadyDecided;
                return;
            }

            _isDecided = true;
            if (kind == ApprovalDecisionKind.Deny)
            {
                Notice = "Denied. No grant was written.";
                return;
            }

            Notice = "Approved. Writing the grant.";
        }
        finally
        {
            SetBusy(false);
        }

        if (kind == ApprovalDecisionKind.ApproveOnce)
        {
            _needsApply = true;
            await ApplyAsync();
        }
    }

    /// <summary>Calls the apply route for the approved grant. Safe to repeat: a used approval answers "already used".</summary>
    public async Task ApplyAsync()
    {
        if (!_needsApply || _isBusy || Details is null)
        {
            return;
        }

        SetBusy(true);
        try
        {
            GrantApplyResult result;
            try
            {
                result = await _apply.ApplyAsync(_card.ApprovalId, Details, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = GrantApplyResult.Unavailable;
            }

            Notice = result switch
            {
                GrantApplyResult.Granted => "Approved. The grant was written.",
                GrantApplyResult.AlreadyUsed => "This approval was already used for a grant.",
                GrantApplyResult.Expired => "The approval expired before the grant was written. File a new request.",
                GrantApplyResult.NotFound => "The server does not know this approval. File a new request.",
                GrantApplyResult.Invalid => "The server refused this grant as invalid. File a new request.",
                GrantApplyResult.Refused => "The server refused to write the grant (owner, signature or arguments check). Nothing was written.",
                _ => "Approved, but the grant could not be written. Try Apply again.",
            };
            _needsApply = result == GrantApplyResult.Unavailable;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool CanDecide(ApprovalDecisionKind kind) =>
        !_isBusy && !_isDecided && _card.Status == ApprovalCardStatus.Pending && _card.AvailableDecisions.Contains(kind);

    private static string Describe(GateRefusal? refusal) => refusal switch
    {
        GateRefusal.BiometricCancelled => "Cancelled. Nothing was sent.",
        GateRefusal.BiometricFailed => "Fingerprint or face check failed. Nothing was sent.",
        GateRefusal.BiometricUnavailable => "No biometric is set up on this device. Nothing was sent.",
        GateRefusal.CardExpired => "This request has expired. Nothing was sent.",
        GateRefusal.AlreadyDecided => "This request was already decided on this device.",
        GateRefusal.AlreadyInProgress => "Another decision for this request is in progress.",
        GateRefusal.SigningFailed => "The approval key could not sign. Nothing was sent.",
        GateRefusal.SendFailed => "The decision was signed but could not be sent. It will not be resent; check the request.",
        _ => "This decision was refused. Nothing was sent.",
    };

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        Raise();
    }

    private void Raise()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        ApproveCommand.RaiseCanExecuteChanged();
        DenyCommand.RaiseCanExecuteChanged();
        ApplyCommand.RaiseCanExecuteChanged();
    }
}
