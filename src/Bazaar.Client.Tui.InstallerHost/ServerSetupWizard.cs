using Bazaar.Client.Tui.Installer;
using Bazaar.Server.Setup;
using Cdax.Setup;

namespace Bazaar.Client.Tui.InstallerHost;

/// <summary>
/// The installer program's link to the server's setup wizard (doc 58 section 2a). The installer UI holds no server reference; this
/// composition root supplies the shared backend and the wizard engine with its steps.
/// </summary>
public static class ServerSetupWizard
{
    /// <summary>A backend factory over the shared <see cref="SetupWizardBackend"/> (same plan, hash and audit as <c>setup --dry-run</c> and apply).</summary>
    public static Func<ISetupReportRenderer, ISetupWizardBackend> SharedBackend(
        IReadOnlyDictionary<string, string?> environment,
        ICliApplyGate applyGate,
        ISetupSettingCatalog settings) =>
        renderer => new SetupWizardBackend(environment, applyGate, renderer, settings);

    /// <summary>The runner that drives <see cref="SetupWizardEngine"/> with <see cref="SetupWizardSteps.Create"/>.</summary>
    public static Task<SetupWizardResult> RunAsync(
        ISetupPrompter prompter,
        ISetupWizardBackend backend,
        ISetupSecretWriter? secretWriter,
        CancellationToken cancellationToken) =>
        new SetupWizardEngine(prompter, backend, secretWriter, SetupWizardSteps.Create()).RunAsync(cancellationToken);
}
