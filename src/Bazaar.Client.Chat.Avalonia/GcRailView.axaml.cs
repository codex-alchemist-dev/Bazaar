using Avalonia.Controls;

namespace Bazaar.Client.Chat;

/// <summary>The Discord-style GC rail: a list of GCs with unread counts. Its DataContext is a <see cref="Abstractions.GcRailViewModel"/>.</summary>
public sealed partial class GcRailView : UserControl
{
    public GcRailView() => InitializeComponent();
}
