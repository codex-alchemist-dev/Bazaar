namespace Bazaar.Server.DeviceEnrolment;

/// <summary>
/// Issues the one-time console enrolment code for the owner's first device (doc 32 section 5b). It fails closed: no active owner or an
/// owner who already holds an approval key gets no code. The code is single use, valid at most 15 minutes, stored only as a hash, and
/// the audit row never carries it. It needs only the store, so the console command runs without the ceremony's verifiers.
/// </summary>
public sealed class EnrolCodeService(
    IEnrolOwnerDirectory owners,
    IEnrolmentStore store,
    IEnrolCodeAudit audit,
    EnrolmentOptions? options = null) : IEnrolCodeService
{
    private readonly EnrolmentOptions _options = options ?? new EnrolmentOptions();

    /// <inheritdoc />
    public async Task<EnrolCodeResult> IssueFirstDeviceCodeAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var owner = await owners.FindActiveOwnerAsync(ct).ConfigureAwait(false);
        if (owner is null)
        {
            return new EnrolCodeResult(EnrolCodeStatus.NoOwner);
        }

        if (owner.HasLiveApprovalKey)
        {
            return new EnrolCodeResult(EnrolCodeStatus.AlreadyEnrolled);
        }

        var code = ConsoleEnrolmentCode.Generate();
        var expires = now + _options.Code;
        await store.SaveCodeAsync(ConsoleEnrolmentCode.Hash(code)!, owner.HumanId, expires, ct).ConfigureAwait(false);
        await audit.IssuedAsync(owner.HumanId, now, expires, ct).ConfigureAwait(false);
        return new EnrolCodeResult(EnrolCodeStatus.Issued, code, expires);
    }
}
