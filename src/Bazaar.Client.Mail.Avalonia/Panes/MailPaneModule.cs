using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;

namespace Bazaar.Client.Mail.Panes;

/// <summary>
/// Registers the four mail panes: quarantine, mailbox, approval card and DNS. The module works alone: without the server
/// mail module a pane gets an empty model and shows its empty text, and a model with a missing required field falls back to
/// the generic view. No pane registers a command (release is owner-only, through the approval path).
/// </summary>
public sealed class MailPaneModule : IPaneModule, IClientModule
{
    /// <summary>The module id.</summary>
    public const string ModuleId = "bazaar.mail";

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(MailPaneModule), ModuleId, MailPaneKinds.All, ["ui:pane"]);

    public string Id => ModuleId;

    /// <summary>Records the pane kinds this module registers, as its manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        registry.Register(MailPaneKinds.Quarantine, descriptor => new QuarantinePaneViewModel(descriptor));
        registry.Register(MailPaneKinds.Mailbox, descriptor => new MailboxPaneViewModel(descriptor));
        registry.Register(MailPaneKinds.Approval, descriptor => new MailApprovalPaneViewModel(descriptor));
        registry.Register(MailPaneKinds.Dns, descriptor => new MailDnsPaneViewModel(descriptor));
        registry.RegisterView<QuarantinePaneViewModel>(MailPaneViews.Quarantine);
        registry.RegisterView<MailboxPaneViewModel>(MailPaneViews.Mailbox);
        registry.RegisterView<MailApprovalPaneViewModel>(MailPaneViews.Approval);
        registry.RegisterView<MailDnsPaneViewModel>(MailPaneViews.Dns);
    }
}
