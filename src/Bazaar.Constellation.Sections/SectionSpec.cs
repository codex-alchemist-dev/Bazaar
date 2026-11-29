namespace Bazaar.Constellation.Sections;

/// <summary>
/// One section for a renderer: an id, a label, the member node ids, an optional parent id and an ARGB colour. The fields
/// mirror the renderer's section model one for one, so a client head converts a spec with no loss. This module keeps no
/// reference to the renderer, so the server side of Constellation never loads client rendering.
/// </summary>
public sealed record SectionSpec(string Id, string Label, IReadOnlyList<string> Members, string? ParentId = null, uint Color = 0xFFFFFFFFu);
