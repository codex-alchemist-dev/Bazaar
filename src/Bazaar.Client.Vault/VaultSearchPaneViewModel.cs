using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Vault;

/// <summary>
/// The Vault search pane (doc 18). The model names the Vault: <c>{ "vault": "&lt;guid&gt;" }</c>. Holds the query, the last
/// result set and the open document; it references no Avalonia control, so the head-neutral view builds from it.
/// </summary>
public sealed class VaultSearchPaneViewModel : IPaneViewModel
{
    private readonly VaultApi _api;
    private readonly Guid _vaultId;
    private int _searchGeneration;
    private int _openGeneration;

    public VaultSearchPaneViewModel(PaneDescriptor descriptor, VaultApi api)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        _api = api ?? throw new ArgumentNullException(nameof(api));

        Kind = descriptor.Kind;
        Title = descriptor.Title;
        _vaultId = ParseVault(descriptor.Model);
    }

    public string Kind { get; }

    public string Title { get; }

    /// <summary>The text in the search box.</summary>
    public string Query { get; set; } = string.Empty;

    /// <summary>The query the shown <see cref="Results"/> answer (trimmed); empty before the first search.</summary>
    public string SearchedText { get; private set; } = string.Empty;

    /// <summary>Cards from the last search, best first.</summary>
    public IReadOnlyList<VaultCardDto> Results { get; private set; } = [];

    /// <summary>True when the last answer used no embedding (the response says so).</summary>
    public bool LexicalOnly { get; private set; }

    /// <summary>What the user needs to read next: a count, a refusal, or an error. Null when there is nothing to say.</summary>
    public string? StatusMessage { get; private set; }

    /// <summary>The card whose body is shown, or null.</summary>
    public VaultCardDto? OpenedCard { get; private set; }

    /// <summary>The opened document's body. Null until a card is opened.</summary>
    public string? OpenedBody { get; private set; }

    /// <summary>True when the last open failed; <see cref="OpenedBody"/> then says why instead of holding the document.</summary>
    public bool OpenFailed { get; private set; }

    /// <summary>Raised after any change a view should redraw from.</summary>
    public event EventHandler? Changed;

    /// <summary>Runs a search for <see cref="Query"/>. A newer search supersedes an older one still in flight.</summary>
    public async Task SearchAsync(CancellationToken cancellationToken)
    {
        var text = Query.Trim();
        var generation = Interlocked.Increment(ref _searchGeneration);
        if (text.Length == 0)
        {
            SearchedText = string.Empty;
            Results = [];
            LexicalOnly = false;
            Interlocked.Increment(ref _openGeneration);
            OpenedCard = null;
            OpenedBody = null;
            OpenFailed = false;
            StatusMessage = "Type a question to search the Vault.";
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        try
        {
            var response = await _api.SearchAsync(_vaultId, text, null, null, 10, cancellationToken);
            if (generation != _searchGeneration) return;

            SearchedText = text;
            Results = response.Cards;
            LexicalOnly = response.LexicalOnly;
            StatusMessage = response.Cards.Length == 0
                ? "No matches you can read."
                : $"{response.Cards.Length} match{(response.Cards.Length == 1 ? string.Empty : "es")}"
                  + (response.LexicalOnly ? " (text match only; no embedding profile)." : ".");
        }
        catch (VaultApiException ex)
        {
            if (generation != _searchGeneration) return;
            SearchedText = text;
            Results = [];
            StatusMessage = ex.Status switch
            {
                System.Net.HttpStatusCode.Unauthorized => "Sign in again to search the Vault.",
                System.Net.HttpStatusCode.ServiceUnavailable => "Vault search is not available on this server.",
                _ => $"Search failed (HTTP {(int)ex.Status}).",
            };
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            if (generation != _searchGeneration) return;
            SearchedText = text;
            Results = [];
            StatusMessage = "Could not reach the server.";
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Loads one card's body into <see cref="OpenedBody"/>. A newer open supersedes an older one still in flight.</summary>
    public async Task OpenAsync(VaultCardDto card, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(card);
        var generation = Interlocked.Increment(ref _openGeneration);
        string body;
        var failed = true;
        try
        {
            body = await _api.FetchBodyAsync(_vaultId, card.DocId, card.Ordinal, cancellationToken);
            failed = false;
        }
        catch (VaultApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
        {
            body = "This document is not available to you.";
        }
        catch (VaultApiException ex)
        {
            body = $"Could not open the document (HTTP {(int)ex.Status}).";
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            body = "Could not reach the server.";
        }

        if (generation != _openGeneration) return;
        OpenedCard = card;
        OpenedBody = body;
        OpenFailed = failed;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The request did not complete: the network failed (a refused endpoint and the resilience layer both surface as
    /// <see cref="HttpRequestException"/>), or the client's own timeout fired. The caller's own cancellation is not one, and still propagates.
    /// </summary>
    private static bool IsTransportFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static Guid ParseVault(JsonElement model)
    {
        var raw = PaneValues.RequiredString(model, "vault");
        if (!Guid.TryParse(raw, out var id)) throw new PaneModelException("model field 'vault' must be a GUID");
        return id;
    }
}
