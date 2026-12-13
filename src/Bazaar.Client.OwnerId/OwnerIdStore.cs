using System.Globalization;

namespace Bazaar.Client.OwnerId;

/// <summary>Where the phone keeps the owner's human id (doc 32). The Android head implements it over private preferences. It stores an id only: no key is created here.</summary>
public interface IOwnerIdStore
{
    /// <summary>The stored owner id in canonical form, or null when none is stored.</summary>
    string? Load();

    /// <summary>Stores an already validated canonical id. Returns false when it could not be stored.</summary>
    bool Save(string canonicalId);
}

/// <summary>Validation of owner id text typed or pasted by the person.</summary>
public static class OwnerIdText
{
    /// <summary>
    /// Accepts a GUID in any common form, with surrounding space, and returns the canonical lowercase <c>D</c> form. The empty
    /// GUID is refused. Returns false for anything else, so nothing malformed is kept.
    /// </summary>
    public static bool TryNormalize(string? text, out string canonical)
    {
        canonical = "";
        if (text is null || !Guid.TryParse(text.Trim(), out var id) || id == Guid.Empty)
        {
            return false;
        }

        canonical = id.ToString("D", CultureInfo.InvariantCulture);
        return true;
    }
}

/// <summary>
/// Where the phone keeps what enrolment produced (doc 32 section 5b): the id the server knows this device's approval key by, next to
/// the owner's human id. The Android head implements it over private preferences. Nothing is stored until the server has accepted the
/// enrolment, so an id on the phone always names a key the server holds.
/// </summary>
public interface IApprovalDeviceStore
{
    /// <summary>The stored approval device id in canonical form, or null when none is stored.</summary>
    string? LoadDeviceId();

    /// <summary>Stores the owner id and the approval device id together, or neither. Returns false when it could not store both.</summary>
    bool Save(string ownerHumanId, string approvalDeviceId);
}
