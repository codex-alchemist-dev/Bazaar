using Bazaar.Server.BrowserPool.Abstractions;

using Cdax.Settings;

namespace Bazaar.Server.Settings;

/// <summary>
/// The <c>browser.placement.*</c> keys of docs/design/59-desktop-density-and-guest-display.md section 7 (DECIDED, owner 2026-11-19):
/// "Setting <c>browser.placement.anonymous</c> = <c>agent_vm</c> | <c>pool_vm</c> ... <c>browser.placement.account</c> is fixed to
/// <c>agent_vm</c>. Host placement (B) is not offered." There is no host value, so no write can select one.
/// </summary>
public static class BrowserSettings
{
    /// <summary>The setting name of <see cref="PlacementAnonymous"/>.</summary>
    public const string PlacementAnonymousName = "browser.placement.anonymous";

    /// <summary>The setting name of <see cref="PlacementAccount"/>.</summary>
    public const string PlacementAccountName = "browser.placement.account";

    /// <summary>Where credential-free browsers run. The default is the shared pool VM.</summary>
    public static readonly SettingKey<BrowserPlacement> PlacementAnonymous = new(
        PlacementAnonymousName, BrowserPlacement.PoolVm, SettingScope.Install, SettingRole.Operator,
        "Where anonymous browsers run: agent_vm (the agent's own VM; the shared pool opens nothing) or pool_vm (the shared browser VM). Host placement is not offered.",
        validate: value => Enum.IsDefined(value) ? null : "must be agent_vm or pool_vm. Host placement is not offered.");

    /// <summary>Where logged-in account browsers run. Fixed: the only accepted value is <c>agent_vm</c>.</summary>
    public static readonly SettingKey<string> PlacementAccount = new(
        PlacementAccountName, "agent_vm", SettingScope.Install, SettingRole.Operator,
        "Where account (logged-in) browsers run. Fixed to agent_vm so a pool escape never reaches a logged-in session.",
        validate: value => string.Equals(value, "agent_vm", StringComparison.Ordinal) ? null : "is fixed to agent_vm.");

    /// <summary>Every browser key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [PlacementAnonymous, PlacementAccount];
}

/// <summary>Reads <c>browser.placement.anonymous</c> from the setting store for the browser pool.</summary>
public sealed class SettingStoreBrowserPlacementSource(ISettingStore store) : IBrowserPlacementSource
{
    private readonly ISettingStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public async ValueTask<BrowserPlacement> GetAnonymousAsync(CancellationToken ct) =>
        await _store.GetAsync(BrowserSettings.PlacementAnonymous, cancellationToken: ct).ConfigureAwait(false);
}
