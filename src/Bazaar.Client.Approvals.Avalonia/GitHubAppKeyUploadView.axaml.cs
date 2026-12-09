using Avalonia.Controls;

namespace Bazaar.Client.Approvals.Avalonia;

/// <summary>The manual GitHub App key upload card: pending agents, a paste box that is cleared on send, and a notice that never shows the key.</summary>
public sealed partial class GitHubAppKeyUploadView : UserControl
{
    public GitHubAppKeyUploadView() => InitializeComponent();
}
