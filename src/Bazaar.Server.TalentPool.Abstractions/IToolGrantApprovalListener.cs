namespace Bazaar.Server.TalentPool;

/// <summary>
/// Told after the owner's device-signed tool grant for a template version was verified and recorded (doc 25, doc 32 5a). A module that
/// parked a hire while it waited for the signature (the setup team step, doc 45 1.15a) completes it here. A listener failure never undoes
/// the approval; the approver ignores it, so a listener must be safe to call again for the same version.
/// </summary>
public interface IToolGrantApprovalListener
{
    /// <summary>The grant for <paramref name="templateId"/> version <paramref name="version"/> was recorded.</summary>
    /// <param name="templateId">The template id.</param>
    /// <param name="version">The template version.</param>
    /// <param name="approvedBy">The id of the owner whose device signed.</param>
    /// <param name="ct">Cancellation.</param>
    Task OnApprovedAsync(string templateId, int version, string approvedBy, CancellationToken ct);
}
