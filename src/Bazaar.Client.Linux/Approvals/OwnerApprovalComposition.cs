using Avalonia.Controls;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.DeviceApproval;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.SignIn;
using Bazaar.Client.TalentPool.Http;

namespace Bazaar.Client.Linux.Approvals;

/// <summary>
/// Registers the owner approvers for the signed-in person (doc 32 section 5a.2; doc 52, Merge identity): the merge button's approver, the
/// pull-requests pane's gate and the tool-grant gate, all over the TPM key and the confirm step. Any failure, no session, no TPM or no
/// enrolled key leaves them out or answers Unavailable, and the cards say this device cannot approve.
/// </summary>
internal static class OwnerApprovalComposition
{
    /// <summary>The longest the head waits on the server to learn who the saved session is, so a slow server never holds the window back.</summary>
    private static readonly TimeSpan _budget = TimeSpan.FromSeconds(3); // not motion: the signing call budget

    public static PaneModuleContext WithOwnerApproval(
        this PaneModuleContext context,
        ServerEndpoint endpoint,
        ISessionStore sessions,
        Func<Window?> owner,
        Action<string> log,
        IDeviceApprovalPlatform? platform = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        platform ??= LinuxDeviceApprovalPlatform.TryCreate(new ApprovalConfirmDialog(owner), Environment.GetEnvironmentVariable);
        if (platform is null)
        {
            return context;
        }

        try
        {
            using var budget = new CancellationTokenSource(_budget);
            return MergeSessionResolver
                .ComposeAsync(
                    context, sessions, new HttpWhoAmIClient(endpoint.CreateHttpClient()), platform,
                    cancellationToken: budget.Token, toolGrants: HttpToolGrantClient.Create(endpoint), skills: Bazaar.Client.Skills.HttpSkillsClient.Create(endpoint))
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or HttpRequestException)
        {
            log("Bazaar: merge approval is not available.");
            return context;
        }
    }
}
