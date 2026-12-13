using Bazaar.Client.OwnerId;
using Bazaar.Client.SignIn;
using Bazaar.DeviceApproval;

namespace Bazaar.Client.DeviceEnrolment;

/// <summary>
/// The enrolment client every head composes (doc 32 section 5b). On each run it reads the saved session, asks the server who the token
/// belongs to (<c>GET /auth/whoami</c>) and takes the human id and the device id from that answer, so they are the ids the server took
/// from the token and nothing the person typed. It then runs the ceremony and, only when the server accepted it, records the owner id
/// and the approval device id (<see cref="RecordingEnrolmentClient"/>). With no session, or when the server does not name the person,
/// it refuses with <c>unauthorized</c> and sends nothing. A non-owner is refused by the server (403).
/// </summary>
public sealed class SessionEnrolmentClient(
    Func<HttpClient> http,
    ISessionStore sessions,
    IWhoAmIClient whoAmI,
    string deviceClass,
    IApprovalKeyProvisioner keys,
    IPlatformCredentialCreator credentials,
    IEnrolmentStarterSource starter,
    string approvalKeyName,
    IApprovalDeviceStore store) : IDeviceEnrolmentClient
{
    private readonly Func<HttpClient> _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly ISessionStore _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    private readonly IWhoAmIClient _whoAmI = whoAmI ?? throw new ArgumentNullException(nameof(whoAmI));
    private readonly string _deviceClass = !string.IsNullOrWhiteSpace(deviceClass) ? deviceClass : throw new ArgumentException("A device class is required.", nameof(deviceClass));
    private readonly IApprovalKeyProvisioner _keys = keys ?? throw new ArgumentNullException(nameof(keys));
    private readonly IPlatformCredentialCreator _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
    private readonly IEnrolmentStarterSource _starter = starter ?? throw new ArgumentNullException(nameof(starter));
    private readonly string _keyName = approvalKeyName;
    private readonly IApprovalDeviceStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public async Task<EnrolmentClientResult> EnrolAsync(CancellationToken cancellationToken = default)
    {
        var session = await _sessions.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return new EnrolmentClientResult(EnrolmentClientOutcome.Refused, "unauthorized");
        }

        WhoAmIResult who;
        try
        {
            who = await _whoAmI.WhoAmIAsync(session, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new EnrolmentClientResult(EnrolmentClientOutcome.Unavailable, "unavailable");
        }

        if (who.Outcome == WhoAmIOutcome.Unavailable)
        {
            return new EnrolmentClientResult(EnrolmentClientOutcome.Unavailable, "unavailable");
        }

        if (who.Outcome != WhoAmIOutcome.Found || who.Person is not { } person)
        {
            return new EnrolmentClientResult(EnrolmentClientOutcome.Refused, who.Outcome == WhoAmIOutcome.Forbidden ? "forbidden" : "unauthorized");
        }

        // The same device already holds a key the server accepted: a second run would only replace it. A new device row (after a revoke
        // or a new sign-in) has a new id, so it enrols again (doc 32 section 5b, Lifecycle).
        if (string.Equals(_store.LoadDeviceId(), person.DeviceId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            return new EnrolmentClientResult(EnrolmentClientOutcome.Refused, "already_enrolled");
        }

        var enrolment = new Session(person.HumanId, person.DeviceId, _deviceClass, _sessions);
        var inner = new DeviceEnrolmentClient(_http(), enrolment, _keys, _credentials, _starter, _keyName);
        try
        {
            return await new RecordingEnrolmentClient(inner, enrolment, _store).EnrolAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The session ended while the ceremony ran (sign-out or a refused refresh). Nothing was sent after that point.
            return new EnrolmentClientResult(EnrolmentClientOutcome.Refused, "unauthorized");
        }
    }

    private sealed class Session(Guid humanId, Guid deviceId, string deviceClass, ISessionStore sessions) : IEnrolmentSession
    {
        public Guid HumanId => humanId;

        public Guid DeviceId => deviceId;

        public string DeviceClass => deviceClass;

        public async ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken)
        {
            var current = await sessions.LoadAsync(cancellationToken).ConfigureAwait(false);
            return current?.AccessToken ?? throw new InvalidOperationException("Signed out during enrolment.");
        }
    }
}
