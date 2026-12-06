namespace Bazaar.Server.Settings;

/// <summary>
/// A check the settings store makes before it evaluates a write. Any number may be registered; a write goes ahead only when every gate
/// allows it, so a module can hold configuration changes back (for example while an incident freezes risky changes) without the settings
/// module knowing why. A refused write stores nothing and is still audited as rejected, with the gate's reason. A gate that throws fails
/// the write (fail closed).
/// </summary>
public interface ISettingWriteGate
{
    /// <summary>Returns null when the write may go ahead, or a short reason code (never content) when it is refused.</summary>
    /// <param name="key">The setting key name.</param>
    /// <param name="actorId">The principal id that is making the change.</param>
    /// <param name="cancellationToken">A token that cancels the call.</param>
    ValueTask<string?> RefusalAsync(string key, string actorId, CancellationToken cancellationToken);
}
