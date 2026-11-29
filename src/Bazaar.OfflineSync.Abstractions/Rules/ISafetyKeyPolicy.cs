namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>Decides which preference keys are safety-relevant (for example notification rules).</summary>
public interface ISafetyKeyPolicy
{
    /// <summary>Whether a conflicting change to this key must be held for review instead of applied.</summary>
    /// <param name="key">The preference key.</param>
    bool IsSafetyRelevant(string key);
}
