using Bazaar.Server.Mail.BuiltIn;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.MailPolicy;

/// <summary>
/// The built-in mail server's view of the operator's choice (doc 22): active exactly when <c>mail.enabled</c> is true and
/// <c>mail.backend</c> is <c>builtin_server</c>. No other switch exists. Without a setting store in the container the answer is
/// inactive, so the listeners stay closed. The setting store is resolved on use, so registration order does not matter.
/// </summary>
public sealed class SettingStoreBuiltInMailActivation(IServiceProvider services) : IBuiltInMailActivation
{
    /// <inheritdoc />
    public async Task<BuiltInMailActivation> GetAsync(CancellationToken ct)
    {
        var store = services.GetService<ISettingStore>();
        if (store is null)
        {
            return new BuiltInMailActivation(false, MailPolicySettings.MaxMessageBytes.Default);
        }

        var enabled = await store.GetAsync(MailPolicySettings.Enabled, cancellationToken: ct).ConfigureAwait(false);
        var backend = await store.GetAsync(MailPolicySettings.Backend, cancellationToken: ct).ConfigureAwait(false);
        var maxBytes = await store.GetAsync(MailPolicySettings.MaxMessageBytes, cancellationToken: ct).ConfigureAwait(false);
        return new BuiltInMailActivation(enabled && backend == MailBackendKind.BuiltinServer, maxBytes);
    }
}
