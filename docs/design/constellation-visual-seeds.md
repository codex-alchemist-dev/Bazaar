# Constellation visual seeds (PixelRAG evaluation)

Status: PROPOSED (2026-12-06; owner name pending). Nothing here is DECIDED or built. Recommendation: **DEFER**. Adopt the method later, only if the Phase 1 spike shows a real lift on Bazaar data. Full evaluation: project file `reports/pixelrag-for-constellation-2026-12-01.md`.

## Source and evidence

PixelRAG (StarTrail-org, Apache-2.0, arXiv 2606.28344) renders pages, PDFs and images to screenshot tiles, embeds them with Qwen3-VL-Embedding-2B (Apache-2.0, plus a LoRA, MIT) and retrieves visually. The paper reports up to 18.1% accuracy over text RAG and up to 3x token saving at lower resolution, measured on Wikipedia and web benchmarks. Not reproduced here. Bazaar's corpus (Vault Markdown, GC text, code) is text-native, so the lift is unproven for us.

## Why defer, not adopt

1. Conflict with C39 (DECIDED): one embedding profile per install. A visual lane needs that profile to be multimodal. Owner decision.
2. Doc 05 `EmbedAsync` takes strings only; image inputs need an amendment.
3. Doc 19 open item 7: no GC attachment store, so there is little to ingest.
4. Doc 64 keeps embedding inference out of the retrieval engine; inference must stay behind the gateway.
5. Untrusted screenshots can carry injected text (docs 14, 15, 73): hard taint, reader sessions only.

Not rejected: Apache-2.0 is AGPL-compatible, the model runs offline behind an OpenAI-compatible runtime, and no Python enters the tree.

## Fit with the Vulkan-only renderer

No change to the renderer. Seeds, tiles and vectors are server side. A node tile preview (Phase 4 only) must be a Vulkan texture or an Avalonia pane; nothing is drawn through Skia in Constellation (DECISIONS-LOG round 47).

## Fit with the code project graph

No fit for source files: the code graph (code-project-graph.md) is Roslyn-extracted, text and structural, with blast radius from the CPU kernel. Visual seeds do not touch `code:<project>` snapshots. At most, image, diagram and PDF files in a project could appear as leaf nodes with a `References` edge from the files that mention them, and be findable through the visual lane. That is optional and after Phase 3.

## Visual seeds [PROPOSED]

1. Module `Bazaar.Constellation.Visual` (+ `.Abstractions`), optional, own manifest; never in Server, Client.Core or Cdax.Core. Contributes `screenshot` nodes through `IConstellationGraphContributor`.
2. Setting `constellation.visual.enabled`, default false. With a text-only embedding profile the module reports `visual_unavailable`.
3. Retrieval: embed the query once, top-k over tiles the caller may read, collapse tiles to the asset node, RRF-fuse with existing seeds. Failure falls back to existing seeds with a reason code.
4. Enrichment: a reader session writes a text gist as a Vault `summary` note with `derived_from` to the screenshot; edges `depicts` and thresholded `similar_to`. Packs carry gist plus tile reference; pixels only to a reader session.
5. Gateway: `EmbeddingRequest` accepts image inputs by blob reference.

## Phases

0. This doc (and doc 05 and 19 follow-ups once the owner answers C39).
1. Spike on the owner PC: serve the model, confirm image embeddings, VRAM, throughput; compare text-only against visual seeds on about 200 real screenshots and PDF pages with the doc 64 section 13.5 harness. Go or no-go.
2. Module skeleton against fakes. 3. Retrieval lane, default off. 4. Gist notes, edges, preview.

## Owner questions

1. May the single install embedding profile be multimodal (recommended if this proceeds)?
2. Who defines the GC attachment and screenshot store (doc 19 item 7)?
3. Run the Phase 1 spike?
