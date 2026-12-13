using Bazaar.Client.OwnerId;

namespace Bazaar.Client.DeviceEnrolment;

/// <summary>
/// Runs an enrolment and, only when the server accepted it, records the two ids the approval gates are built from: the owner's
/// human id and this device's approval device id (doc 32 section 5b; doc 29 Approvals). The ids come from the signed-in session,
/// the same ones the server took from the token, never from anything the person typed. A refused, cancelled or unavailable run
/// stores nothing, so the gates stay absent and the pane keeps saying it cannot decide. When the server accepted the key but the
/// phone could not store the ids, the result is refused with <see cref="NotRecordedReason"/> so the person is not told it worked.
/// </summary>
public sealed class RecordingEnrolmentClient(IDeviceEnrolmentClient inner, IEnrolmentSession session, IApprovalDeviceStore store) : IDeviceEnrolmentClient
{
    /// <summary>The reason when the enrolment succeeded on the server but the ids could not be stored on the device.</summary>
    public const string NotRecordedReason = "not_recorded";

    private readonly IDeviceEnrolmentClient _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly IEnrolmentSession _session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly IApprovalDeviceStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public async Task<EnrolmentClientResult> EnrolAsync(CancellationToken cancellationToken = default)
    {
        var result = await _inner.EnrolAsync(cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return result;
        }

        var saved = _store.Save(
            _session.HumanId.ToString("D", System.Globalization.CultureInfo.InvariantCulture),
            _session.DeviceId.ToString("D", System.Globalization.CultureInfo.InvariantCulture));
        return saved ? result : new EnrolmentClientResult(EnrolmentClientOutcome.Refused, NotRecordedReason, result.CredentialAttested);
    }
}

/// <summary>
/// The first-device starter: the one-time console code the person typed (doc 32 section 5b). Nothing is guessed or stored; a blank
/// code is no starter, so the client sends nothing. Further devices use an owner-signed approval from an enrolled device, and how that
/// hand-over travels is not designed yet (doc 32 section 5b), so this source never offers one.
/// </summary>
public sealed class TypedConsoleCodeStarter : IEnrolmentStarterSource
{
    private string _code = "";

    /// <summary>The code as typed. Set by the screen before it starts the run.</summary>
    public string Code
    {
        get => _code;
        set => _code = (value ?? "").Trim().ToUpperInvariant();
    }

    /// <inheritdoc />
    public ValueTask<EnrolmentStarter?> GetAsync(Guid newDeviceId, byte[] approvalPublicKeySpki, CancellationToken cancellationToken) =>
        ValueTask.FromResult<EnrolmentStarter?>(_code.Length == 0 ? null : EnrolmentStarter.FromConsoleCode(_code));
}
