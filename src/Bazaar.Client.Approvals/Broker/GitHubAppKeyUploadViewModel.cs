using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Bazaar.Client.Approvals.Broker;

/// <summary>
/// The manual GitHub App key upload card (doc 48 section 10, "GitHub App key: manual upload", PROPOSED). It lists the agents whose
/// rotation waits for a key and takes the PEM the owner pasted. The client checks only the PEM header and footer; the server
/// validates the key. The pasted text is cleared from this view model the moment Submit is pressed, before anything is sent, and is
/// never logged, persisted, kept in a notice or shown again. A failed upload needs the key pasted again.
/// </summary>
public sealed class GitHubAppKeyUploadViewModel : INotifyPropertyChanged
{
    /// <summary>Longest PEM the card sends, in characters (the server accepts 16 KiB of body).</summary>
    public const int MaxPemLength = 12 * 1024;

    private readonly IGitHubAppKeyUploadClient _client;
    private string _pem = "";
    private string? _selectedAgent;
    private string _notice = "";
    private bool _isBusy;

    public GitHubAppKeyUploadViewModel(IGitHubAppKeyUploadClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        SubmitCommand = new ApprovalCommand(() => _ = SubmitAsync(), () => CanSubmit);
        RefreshCommand = new ApprovalCommand(() => _ = RefreshAsync(), () => !_isBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Agents that wait for a key.</summary>
    public ObservableCollection<string> PendingAgents { get; } = [];

    public ApprovalCommand SubmitCommand { get; }

    public ApprovalCommand RefreshCommand { get; }

    /// <summary>The agent the key is for.</summary>
    public string? SelectedAgent
    {
        get => _selectedAgent;
        set
        {
            _selectedAgent = value;
            Raise(nameof(SelectedAgent));
        }
    }

    /// <summary>The pasted PEM (bound to the paste box). Empty after every submit.</summary>
    public string Pem
    {
        get => _pem;
        set
        {
            _pem = value ?? "";
            Raise(nameof(Pem));
        }
    }

    public string Notice
    {
        get => _notice;
        private set
        {
            _notice = value;
            Raise(nameof(Notice), nameof(HasNotice));
        }
    }

    public bool HasNotice => _notice.Length > 0;

    public bool IsBusy => _isBusy;

    public bool HasPending => PendingAgents.Count > 0;

    public bool CanSubmit => !_isBusy && _selectedAgent is not null && _pem.Length > 0;

    /// <summary>The cheap client-side check: a private-key PEM header first, the matching footer last, and a bounded size. Not validation.</summary>
    public static bool LooksLikePrivateKeyPem(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxPemLength)
        {
            return false;
        }

        var trimmed = text.Trim();
        foreach (var label in new[] { "RSA PRIVATE KEY", "PRIVATE KEY" })
        {
            if (trimmed.StartsWith($"-----BEGIN {label}-----", StringComparison.Ordinal) && trimmed.EndsWith($"-----END {label}-----", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Loads the agents that wait for a key.</summary>
    public async Task RefreshAsync()
    {
        SetBusy(true);
        try
        {
            var agents = await _client.ListPendingAsync(CancellationToken.None);
            PendingAgents.Clear();
            foreach (var agent in agents)
            {
                PendingAgents.Add(agent);
            }

            if (_selectedAgent is null || !PendingAgents.Contains(_selectedAgent))
            {
                SelectedAgent = PendingAgents.FirstOrDefault();
            }

            Notice = PendingAgents.Count == 0 ? "No GitHub App key upload is waiting." : "";
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            Notice = "Only the owner can upload App keys.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Notice = "Could not load the pending uploads.";
        }
        finally
        {
            SetBusy(false);
            Raise(nameof(HasPending));
        }
    }

    /// <summary>Sends the pasted key for the selected agent. The text is cleared before the request leaves.</summary>
    public async Task SubmitAsync()
    {
        if (!CanSubmit)
        {
            return;
        }

        var agent = _selectedAgent!;
        var pem = _pem;
        if (!LooksLikePrivateKeyPem(pem))
        {
            Pem = "";
            Notice = "That is not a private key PEM (it needs the BEGIN and END PRIVATE KEY lines). Nothing was sent. Paste the key again.";
            return;
        }

        // The value leaves the view model before anything is sent; only this local reaches the client.
        Pem = "";
        SetBusy(true);
        KeyUploadResult result;
        try
        {
            result = await _client.UploadAsync(agent, pem, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = KeyUploadResult.Failed;
        }
        finally
        {
            pem = "";
            SetBusy(false);
        }

        Notice = result switch
        {
            KeyUploadResult.Stored => $"The key for {agent} was stored. The rotation continues.",
            KeyUploadResult.InvalidKey => "The server did not accept that key. Paste the key again.",
            KeyUploadResult.KeyUnchanged => "That is the key already in use. Generate a new key on GitHub and paste it.",
            KeyUploadResult.NotPending => "No rotation waits for that agent any more.",
            KeyUploadResult.TooLarge => "That text is too large to be a key.",
            KeyUploadResult.Forbidden => "Only the owner can upload App keys. Nothing was stored.",
            KeyUploadResult.Unavailable => "The server cannot take a key right now. Try again later and paste the key again.",
            _ => "The upload failed. Paste the key again.",
        };
        if (result == KeyUploadResult.Stored || result == KeyUploadResult.NotPending)
        {
            await RefreshAsync();
            if (result == KeyUploadResult.Stored)
            {
                Notice = $"The key for {agent} was stored. The rotation continues.";
            }
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        Raise(nameof(IsBusy), nameof(CanSubmit));
    }

    private void Raise(params string[] names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        if (names.Contains(nameof(Pem)) || names.Contains(nameof(SelectedAgent)))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSubmit)));
        }

        SubmitCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
    }
}
