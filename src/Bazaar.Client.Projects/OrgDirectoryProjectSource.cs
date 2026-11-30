using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.Projects;

/// <summary>
/// Lists projects from the Org directory route, <c>POST company/org</c>, field <c>projects</c> (doc 24 section 5, read routes). This is an
/// INTERIM source (doc 93 section 8, PROPOSED): the route lists every Kanban board for every caller. A non-200 answer throws
/// <see cref="HttpRequestException"/>; an answer without a valid project list throws <see cref="InvalidDataException"/>.
/// </summary>
public sealed class OrgDirectoryProjectSource(HttpClient http, Func<string?> credential) : IProjectSource
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a source bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests; the source owns the client.</summary>
    public static OrgDirectoryProjectSource Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var http = handler is null ? endpoint.CreateHttpClient() : new HttpClient(handler) { BaseAddress = endpoint.BaseAddress };
        return new OrgDirectoryProjectSource(http, () => endpoint.Credential);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ClientProject>> ListAsync(CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "company/org")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        // The bearer is read per request, so a refreshed session token reaches this source too.
        var token = _credential();
        if (!string.IsNullOrEmpty(token)) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ReadProjects(document.RootElement);
    }

    /// <summary>Reads the <c>projects</c> array. Every entry needs a non-empty GUID <c>id</c> and a string <c>name</c>.</summary>
    internal static IReadOnlyList<ClientProject> ReadProjects(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("projects", out var projects) || projects.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("the Org directory answer has no projects array");
        }

        var result = new List<ClientProject>();
        foreach (var project in projects.EnumerateArray())
        {
            if (project.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("each project must be an object");
            }

            if (!project.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var guid) || guid == Guid.Empty)
            {
                throw new InvalidDataException("each project needs a GUID id");
            }

            if (!project.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("each project needs a name");
            }

            result.Add(new ClientProject(guid, name.GetString() ?? string.Empty));
        }

        return result;
    }
}
