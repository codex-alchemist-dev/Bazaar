namespace Bazaar.Server.Settings;

/// <summary>Actions that Tier 3 covers (doc 15 <c>security.tier3.actions</c>). Wire form is snake_case.</summary>
public enum Tier3Action
{
    Captcha,
    Sms,
    Id,
    Passkeys,
    RecoveryCodes,
    LegalTerms,
}
