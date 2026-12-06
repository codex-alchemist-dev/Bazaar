# Bazaar.Constellation — Knowledge Graph, Vault & Git Visualization

Part of the Bazaar document family. Siblings: **Bazaar** · **Bazaar.Server** · **Bazaar.Windows** · **Bazaar.Android** · **Bazaar.Linux** · **Bazaar.Soul**

Status legend: **[DECIDED]** / **[PROPOSED]** / **[REJECTED/CHANGED]** / **[RESEARCHED]** / **[OPEN]** — see Bazaar.md for definitions.

---

## 1. The Constellation

- **[DECIDED — newly named]** **The Constellation** is the official name for what was informally called the "Mood Board" — the visual, dynamically-arranging graph layer showing docs/decisions/PRs/research as clusters of orbiting nodes. The Vault (below) remains the underlying document store that the Constellation renders; the Constellation is the whole knowledge workspace (owner, 2026-11-01), not a separate graph view on top of the Vault. (A standalone "Knowledge Graph" feature was explicitly considered and rejected as redundant — Vault + Constellation already are one.)
- **[DECIDED]** **Reverse Gravity Layout** ("anti-gravity") — the force-directed auto-layout technique The Constellation runs on. The focused document becomes the center; everything else orbits/rearranges dynamically like clustered solar systems branching from central items.
- **[DECIDED]** Vim-style navigation ties directly into this layout — navigating/zooming triggers *real* dynamic restructuring of the graph (a node becoming the new center of its own cluster), not just camera movement.
- **[DECIDED 2026-11-01 — owner direction supersedes the Skia-only decision]** Rendering implementation (owner, 2026-10-30, confirmed 2026-11-30: Vulkan first on every client; owner, 2026-12-06: "Delete skia entirely" from the Constellation renderer, so there is no Skia fallback): **Vulkan with GPU instancing** on Windows, Linux and Android for the graph view and the Git Solar System, **Vulkan only**, behind `IConstellationRenderer` (#173); where no device or window attaches the pane shows a clear error with the reason (no fallback). Avalonia.Skia stays as Avalonia's own chrome renderer. Avalonia stays for all other UI, including Kanban and the Vault canvas (doc 36). Superseded, kept for history (**native, via Skia**, no longer the primary path) — not D3-Force, not WebGPU (both web-only technologies with no place in a native app), and not Win2D either now that the client stack moved to Avalonia (see Bazaar.Windows) — Avalonia's entire rendering pipeline already *is* Skia, so The Constellation's custom force-directed rendering has first-class, direct access to it rather than needing a separate interop layer the way Win2D would have been under WinUI 3. The force-directed layout algorithm itself is small enough to implement directly. Choosing 2D now doesn't foreclose a literal 3D "solar system" visual later — the graph/physics data model is renderer-agnostic, so a 3D renderer could sit on top of the same data without a rewrite, purely for aesthetics if ever wanted.

---

## 2. Git Solar System

- **[DECIDED — naming]** Visual Git interface: branches orbit like planets, commits are celestial bodies, merges appear as comets. Extended beyond Git to cover Vault/document branching too, using the same visual language as The Constellation.

---

## 3. Document Vault

- **[DECIDED]** Every project gets its own Vault with, at minimum: an **Index**, a **Plan**, **Deep Dive** docs per system/API, plus **Research** docs.
- **[DECIDED]** Obsidian-style bi-directional `[[wiki-links]]` between documents.
- **[DECIDED 2026-10-24, owner]** Source of truth: **Markdown files in a git repo** (the private company repo), edited by agents like code. PostgreSQL indexes them for search and for the Constellation graph; it is not the source of truth. **[DECIDED 2026-10-25, owner — DECISIONS-LOG round 11, C38]** The Vault holds almost everything saved or written, including each agent's persistent memory, decisions, plans, research, summaries, the Constitution, Digital Twin pages and the Archive; Postgres keeps the append-only GC log, operational state and the indexes. Decision records are `decisions/NNNN-slug.md`, written only through the single VaultWriter (C24). One embedding profile per install, stored as `halfvec` (C39). OPEN: per-agent privacy inside one repo, VaultWriter batching, and erasure of personal data in Markdown and git history.
- **[DECIDED]** The Vault is accessible from all relevant GCs.
- **[DECIDED]** Search: hybrid lexical plus vector behind one interface, with a per-OS provider: Postgres full-text plus `pgvector` on Windows, ParadeDB's `pg_search` on Linux. The `pg_search` description that follows applies to the Linux provider (BM25 full-text search combined with `pgvector` for hybrid lexical+semantic search). Avoids adding a separate search service to sync; works automatically for all clients since it's server-side and every client queries the same API. Note: `pg_search` is AGPL-licensed itself, but used via SQL (not linked into Bazaar's own binary) — same relationship as using Postgres itself; a real legal check is still worth doing before shipping open source. **[Updated 2026-10-24]** Search sits behind an interface: `pg_search` on Linux, Postgres full-text search + pgvector on Windows (no documented Windows build of `pg_search`). AGPL obligations may attach if an installer bundles it — needs counsel. Full stack context in **Bazaar.Server**.

---

## Open Questions (Constellation)

None specific to this doc beyond what's tracked in Bazaar.Server (search stack) and Bazaar.Windows (rendering "feel" validation spike).

## Agent memory governance (GraphDRAG, 2026-11-13)

- **[DECIDED 2026-11-13]** Agent memory and GraphDRAG belong to the Constellation's server side (`Server.Constellation`), not to a separate module. The client renders; it does not hold the memory store.
- **[DECIDED 2026-11-13]** Memory is server-held and owner-visible. Each agent's memory is isolated, with role scoping for everyone else.
- **[DECIDED 2026-11-13]** Retention and crypto-erase apply (doc 48). Every memory item has provenance: its source and author are recorded in the audit log.
- **[DECIDED 2026-11-13]** An item can be corrected or rolled back. Memory is portable between servers through the memory export (doc 44, section 4.x).
- **[DECIDED 2026-11-13]** Memory is never published to the Soul Marketplace (doc 07).
- **[PLANNED]** All of the above is designed intent. Full detail is in doc 19, section "Agent memory governance (GraphDRAG, 2026-11-13)".
