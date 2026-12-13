using Android.App;
using Bazaar.Client.OwnerId;

namespace Bazaar.Client.Android.Approvals;

/// <summary>
/// The private preferences that hold what enrolment produced: <c>approval_device_id</c> and <c>owner_human_id</c> (doc 32 section 5b,
/// doc 29 Approvals). <see cref="Bazaar.Client.Android.App"/> reads them when it builds the approval gates. Both are written in one
/// commit, and only after the server accepted the enrolment.
/// </summary>
public sealed class AndroidApprovalDeviceStore(Func<Activity?> activity) : IApprovalDeviceStore, IOwnerIdStore
{
    private const string Preferences = "bazaar";
    private const string DeviceKey = "approval_device_id";
    private const string OwnerKey = "owner_human_id";

    /// <inheritdoc />
    public string? LoadDeviceId() => Prefs()?.GetString(DeviceKey, null);

    /// <inheritdoc />
    public string? Load() => Prefs()?.GetString(OwnerKey, null);

    /// <inheritdoc />
    public bool Save(string canonicalId) => Prefs()?.Edit()?.PutString(OwnerKey, canonicalId)?.Commit() ?? false;

    /// <inheritdoc />
    public bool Save(string ownerHumanId, string approvalDeviceId) =>
        OwnerIdText.TryNormalize(ownerHumanId, out var owner) && OwnerIdText.TryNormalize(approvalDeviceId, out var device)
        && (Prefs()?.Edit()?.PutString(OwnerKey, owner)?.PutString(DeviceKey, device)?.Commit() ?? false);

    private global::Android.Content.ISharedPreferences? Prefs() => activity()?.GetSharedPreferences(Preferences, global::Android.Content.FileCreationMode.Private);
}
