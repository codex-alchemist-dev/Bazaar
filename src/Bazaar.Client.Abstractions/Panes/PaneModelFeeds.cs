using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Abstractions.Panes;

/// <summary>
/// Where one pane kind gets its model from the company server (doc 27 and doc 28, panes are rendered from server data). A head
/// registers one feed per kind it can feed, and opens the pane with the model the feed returns, never with an empty one.
/// </summary>
public interface IPaneModelFeed
{
    /// <summary>The pane kind this feed fills.</summary>
    string Kind { get; }

    /// <summary>Reads the current model. Throws <see cref="HttpRequestException"/> or <see cref="PaneModelException"/> when the server has none to give.</summary>
    Task<JsonElement> LoadModelAsync(CancellationToken cancellationToken);
}

/// <summary>The feeds a head composed, looked up by pane kind.</summary>
public sealed class PaneModelFeeds
{
    private readonly Dictionary<string, IPaneModelFeed> _feeds = new(StringComparer.Ordinal);

    /// <summary>Registers a feed. A later feed for the same kind replaces the earlier one.</summary>
    public PaneModelFeeds Add(IPaneModelFeed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        _feeds[feed.Kind] = feed;
        return this;
    }

    /// <summary>True when a feed fills <paramref name="kind"/>.</summary>
    public bool Has(string kind) => _feeds.ContainsKey(kind);

    /// <summary>
    /// The descriptor to open <paramref name="kind"/> with: the feed's model when one exists. Without a feed the pane gets
    /// <paramref name="fallback"/> (the pane's own model, for panes that take no server data). A failing feed throws; the head reports it.
    /// </summary>
    public async Task<PaneDescriptor> ResolveAsync(string kind, string title, JsonElement fallback, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        if (!_feeds.TryGetValue(kind, out var feed)) return new PaneDescriptor(kind, title, string.Empty, fallback);
        var model = await feed.LoadModelAsync(cancellationToken).ConfigureAwait(false);
        return new PaneDescriptor(kind, title, string.Empty, model);
    }
}

/// <summary>The helpers a head opens panes with.</summary>
public static class PaneModelFeedsExtensions
{
    /// <summary>
    /// Like <see cref="PaneModelFeeds.ResolveAsync"/>, but a feed that fails (server down, 401, a body the pane cannot read) is reported
    /// through <paramref name="report"/> and the pane opens with <paramref name="fallback"/>, so the pane's own error view explains the empty state.
    /// </summary>
    public static async Task<PaneDescriptor> ResolveOrFallbackAsync(
        this PaneModelFeeds feeds,
        string kind,
        string title,
        JsonElement fallback,
        Action<string> report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(feeds);
        ArgumentNullException.ThrowIfNull(report);
        try
        {
            return await feeds.ResolveAsync(kind, title, fallback, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or PaneModelException or JsonException or InvalidOperationException
            or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            report($"The {kind} pane could not load its data: {exception.Message}");
            return new PaneDescriptor(kind, title, string.Empty, fallback);
        }
    }
}

/// <summary>
/// A feed over one JSON route of the company server. The request carries the signed-in bearer token (<see cref="ServerEndpoint.Credential"/>).
/// The body of the answer is the pane model, or the member named by <c>modelMember</c> when the route wraps it in a descriptor
/// (<c>{ kind, title, capability, model }</c>).
/// </summary>
public sealed class HttpPaneModelFeed : IPaneModelFeed
{
    private readonly HttpClient _http;
    private readonly Func<string?> _credential;
    private readonly HttpMethod _method;
    private readonly string _route;
    private readonly string? _body;
    private readonly string? _modelMember;

    /// <param name="kind">The pane kind this feed fills.</param>
    /// <param name="http">A client whose base address is the company server.</param>
    /// <param name="credential">The bearer token source, read per request.</param>
    /// <param name="method">GET or POST.</param>
    /// <param name="route">The route, relative to the server address.</param>
    /// <param name="body">The JSON body for POST, or null.</param>
    /// <param name="modelMember">The member of the answer that holds the model, or null when the answer is the model.</param>
    public HttpPaneModelFeed(string kind, HttpClient http, Func<string?> credential, HttpMethod method, string route, string? body = null, string? modelMember = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentException.ThrowIfNullOrEmpty(route);
        Kind = kind;
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _credential = credential ?? throw new ArgumentNullException(nameof(credential));
        _method = method ?? throw new ArgumentNullException(nameof(method));
        _route = route;
        _body = body;
        _modelMember = modelMember;
    }

    /// <summary>A feed over the route of <paramref name="endpoint"/>, reading the token from the endpoint at each request.</summary>
    public static HttpPaneModelFeed Create(string kind, ServerEndpoint endpoint, HttpMethod method, string route, string? body = null, string? modelMember = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpPaneModelFeed(kind, endpoint.CreateHttpClient(), () => endpoint.Credential, method, route, body, modelMember);
    }

    /// <inheritdoc />
    public string Kind { get; }

    /// <inheritdoc />
    public async Task<JsonElement> LoadModelAsync(CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(_method, _route);
        if (_body is not null) message.Content = new StringContent(_body, Encoding.UTF8, "application/json");
        var token = _credential();
        if (!string.IsNullOrEmpty(token)) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (_modelMember is null) return root.Clone();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(_modelMember, out var model))
            throw new PaneModelException($"the answer of {_route} has no {_modelMember}");
        return model.Clone();
    }
}
