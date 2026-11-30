using System.Collections.ObjectModel;
using System.ComponentModel;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Gc.Tests;

/// <summary>A chat view model that holds nothing: the list tests only need an object to show.</summary>
internal sealed class FakeChatViewModel : IChatViewModel
{
    public ObservableCollection<ChatLine> Lines { get; } = [];

    public string Draft { get; set; } = string.Empty;

    public string Status => "connected";

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add { }
        remove { }
    }

    public Task SendDraftAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void Refresh()
    {
    }

    public void Dispose()
    {
    }
}
