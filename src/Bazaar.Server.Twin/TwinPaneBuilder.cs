using System.Globalization;
using System.Text.Json;
using Bazaar.Contracts.Panes;
using Bazaar.Server.Twin.Prose;

namespace Bazaar.Server.Twin;

/// <summary>One project card of the Twin pane: the project, its facts and its generated pages.</summary>
public sealed record TwinProjectCard(string ProjectId, string Title, IReadOnlyList<TwinFactEntry> Facts, IReadOnlyList<TwinPageView> Pages);

/// <summary>
/// Builds the <c>bazaar.twin</c> pane descriptor (docs/design/25-company-systems-knowledge.md, "Pane models"). Field names are
/// camelCase and match <c>Bazaar.Client.Twin</c>:
/// <c>{ "projects": [ { "projectId", "title", "facts": [ { "factId", "kind", "subject", "value", "confidence", "status", "trust", "originKind",
/// "sourceRefs": [ { "kind", "ref", "commit" } ] } ], "pages": [ { "page", "sentences": [ { "text", "sourceRef" } ] } ] } ] }</c>.
/// <c>trust</c> is the doc 08 tier as <c>T0</c> to <c>T3</c>. A missing commit or source reference is JSON null, never omitted, so the
/// client shows "missing source" instead of a blank. Pure: the same cards give the same bytes.
/// </summary>
public static class TwinPaneBuilder
{
    /// <summary>The pane title.</summary>
    public const string Title = "Digital Twin";

    /// <summary>Builds the pane for the given cards, in the order given.</summary>
    public static PaneDescriptor Build(IReadOnlyList<TwinProjectCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("projects");
            foreach (var card in cards)
            {
                WriteCard(writer, card);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return new PaneDescriptor(PaneKinds.Twin, Title, string.Empty, document.RootElement.Clone());
    }

    /// <summary>The doc 08 tier label of a trust value: <c>T0</c> (quarantined) to <c>T3</c> (owner promoted).</summary>
    public static string TrustLabel(TwinTrust trust) => "T" + ((int)trust).ToString(CultureInfo.InvariantCulture);

    /// <summary>The pane's status text of a fact state.</summary>
    public static string StatusLabel(TwinFactState state) => state switch
    {
        TwinFactState.Active => "active",
        TwinFactState.Stale => "stale",
        TwinFactState.Superseded => "superseded",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    private static void WriteCard(Utf8JsonWriter writer, TwinProjectCard card)
    {
        writer.WriteStartObject();
        writer.WriteString("projectId", card.ProjectId);
        writer.WriteString("title", card.Title);
        writer.WriteStartArray("facts");
        foreach (var fact in card.Facts)
        {
            writer.WriteStartObject();
            writer.WriteString("factId", fact.FactId);
            writer.WriteString("kind", fact.Kind);
            writer.WriteString("subject", fact.Subject);
            writer.WriteString("value", fact.Value);
            writer.WriteNumber("confidence", Math.Round(fact.Confidence, 4));
            writer.WriteString("status", StatusLabel(fact.State));
            writer.WriteString("trust", TrustLabel(fact.Trust));
            writer.WriteString("originKind", fact.OriginKind);
            writer.WriteStartArray("sourceRefs");
            foreach (var reference in fact.SourceRefs)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", reference.Kind);
                writer.WriteString("ref", reference.Ref);
                if (reference.Commit is { } commit)
                {
                    writer.WriteString("commit", commit);
                }
                else
                {
                    writer.WriteNull("commit");
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("pages");
        foreach (var page in card.Pages)
        {
            writer.WriteStartObject();
            writer.WriteString("page", page.Page);
            writer.WriteStartArray("sentences");
            foreach (var sentence in page.Sentences)
            {
                writer.WriteStartObject();
                writer.WriteString("text", sentence.Text);
                if (sentence.SourceRef is { } source)
                {
                    writer.WriteString("sourceRef", source);
                }
                else
                {
                    writer.WriteNull("sourceRef");
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
