using System.ComponentModel;
using Bazaar.Client.Approvals;
using Bazaar.Client.DeviceEnrolment;

namespace Bazaar.Client.OwnerId.Avalonia;

/// <summary>
/// The phone's enrolment card (doc 32 section 5b, doc 29 Approvals): the person types the one-time code the server console shows and
/// taps Enrol. The ceremony itself (nonce, hardware key, credential, request) is <see cref="IDeviceEnrolmentClient"/>; this model only
/// feeds it the code and says in plain words how it ended. Nothing here creates a key or stores an id: the recording client does that,
/// and only after the server accepted the enrolment.
/// </summary>
public sealed class EnrolDeviceViewModel : INotifyPropertyChanged
{
    private readonly IDeviceEnrolmentClient _client;
    private readonly TypedConsoleCodeStarter _starter;
    private string _code = "";
    private string _notice = "";
    private bool _running;
    private bool _enrolled;
    private bool _justEnrolled;

    public EnrolDeviceViewModel(IDeviceEnrolmentClient client, TypedConsoleCodeStarter starter, bool alreadyEnrolled = false)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _starter = starter ?? throw new ArgumentNullException(nameof(starter));
        _enrolled = alreadyEnrolled;
        EnrolCommand = new ApprovalCommand(() => _ = EnrolAsync(), () => CanEnrol);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ApprovalCommand EnrolCommand { get; }

    /// <summary>True once this phone holds an enrolled approval key the server accepted.</summary>
    public bool IsEnrolled => _enrolled;

    public bool IsRunning => _running;

    public bool CanEnrol => !_running && !_enrolled && _code.Length >= 10;

    public string Status => _enrolled
        ? (_justEnrolled
            ? "This phone is enrolled. Reopen the app and approvals will work, each one asking for your fingerprint or face."
            : "This phone is enrolled. Approvals need your fingerprint or face each time.")
        : "This phone cannot approve yet. Enrol it with the code your server console shows.";

    public string Code
    {
        get => _code;
        set
        {
            var next = (value ?? "").Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
            if (_code == next)
            {
                return;
            }

            _code = next;
            Raise(nameof(Code));
            Raise(nameof(CanEnrol));
            EnrolCommand.RaiseCanExecuteChanged();
        }
    }

    public string Notice => _notice;

    public bool HasNotice => _notice.Length > 0;

    /// <summary>Runs the ceremony once and reports how it ended. A second call while one runs does nothing.</summary>
    public async Task EnrolAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEnrol)
        {
            return;
        }

        SetRunning(true);
        SetNotice("Enrolling. Confirm with your fingerprint or face when asked.");
        _starter.Code = _code;
        EnrolmentClientResult result;
        try
        {
            result = await _client.EnrolAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            SetRunning(false);
            SetNotice("Enrolment was cancelled. Nothing was changed.");
            return;
        }

        _starter.Code = "";
        if (result.Succeeded)
        {
            _enrolled = true;
            _justEnrolled = true;
            _code = "";
            SetNotice(result.CredentialAttested ? "" : "Your phone's sign-in credential could not be vouched for, so it will not count as a second factor.");
            SetRunning(false);
            Raise(string.Empty);
            return;
        }

        SetNotice(Describe(result));
        SetRunning(false);
    }

    /// <summary>Plain words for one refusal. The reason codes are the server's fixed names (doc 32 section 5b); none carries key material.</summary>
    public static string Describe(EnrolmentClientResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            EnrolmentClientOutcome.Unavailable => "The server could not be reached. Nothing was changed. Try again.",
            EnrolmentClientOutcome.Cancelled => "Enrolment was cancelled. Nothing was changed.",
            EnrolmentClientOutcome.NoHardwareKey => "This phone cannot make a hardware-backed key, so it cannot approve. Nothing was changed.",
            _ => result.Reason switch
            {
                RecordingEnrolmentClient.NotRecordedReason => "The server accepted this phone but the phone could not remember it. Ask the owner to revoke the device, then enrol again.",
                "starter_refused" => "That code was not accepted. It may be used, expired or mistyped. Ask the server console for a new one.",
                "already_enrolled" => "This phone is already enrolled.",
                "approval_key_not_hardware" => "The server did not accept this phone's key as hardware-backed.",
                "unauthorized" => "Sign in again, then enrol.",
                "forbidden" => "Only the owner can enrol a phone.",
                _ => "The server refused the enrolment (" + result.Reason + "). Nothing was changed.",
            },
        };
    }

    private void SetRunning(bool value)
    {
        _running = value;
        Raise(nameof(IsRunning));
        Raise(nameof(CanEnrol));
        EnrolCommand.RaiseCanExecuteChanged();
    }

    private void SetNotice(string text)
    {
        _notice = text;
        Raise(nameof(Notice));
        Raise(nameof(HasNotice));
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
