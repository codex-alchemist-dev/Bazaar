# The Constellation and Git Solar System

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 4
Depends on: 01-gc-data-model.md, 02-wire-protocol-and-sync.md, 04-postgres-schema-and-migrations.md, 08-memory-system.md, 12-kanban-and-dependencies.md, 17-coding-agent-harness.md, 18-vault.md, 21-github-integration.md, 27-client-architecture.md, 35-spikes-plan.md · Used by: 28-windows-client.md, 29-android-client.md, 30-linux-client-and-packaging.md

## Purpose
The Constellation is the visual view of the knowledge graph that the Vault and GCs form. The Git Solar System applies the same renderer to commit history and Vault branches. Both show what connects to what, and what changed while away. The design source is the deep-dive `Bazaar.Constellation.md`; this doc turns it into buildable parts.

## Decided inputs
- **One surface.** The Constellation is the whole knowledge workspace, the Obsidian and Milanote replacement, covering the Vault, the canvas, agent memory and links (owner, 2026-11-01). It renders on Vulkan across clients, over one knowledge graph (Bazaar.Constellation.md §1; DECISIONS-LOG round 11, C38). The Vault holds almost every durable written artifact, including each agent's memory notes, so document nodes come from the Vault and need no second store (18).
- **Vault access applies to the graph.** Every read, search hit and link resolution is checked against the caller's principal (18, Access). The owner reads all. An agent reads its own private memory. Other agents do not read private memory. The projection uses the same filter (C38, 18).
- **Compute location.** Layout and clustering run on the server; clients render and run no simulation. This follows CLAUDE.md, whose listed exceptions (on-device inference, Studio relay, local terminal, branch sync) do not include the graph (DECISIONS-LOG round 4, C17).
- **Licence.** The public build is OSI-only, with no paid Avalonia controls (DECISIONS-LOG round 4, C23). Node previews use the renderer's own text path.
- **Renderer.** Reverse Gravity Layout; Vim-style navigation that restructures the graph; no D3-Force or WebGPU (Bazaar.Constellation.md §1).
- **Renderer (owner, 2026-10-30, supersedes the earlier Direct3D 12 choice).** The Constellation renders with **Vulkan** on every client: Windows, Linux and Android. Vulkan is the primary backend, and it follows the latest Vulkan API and its new versions (forward-facing rule). This overrides the Skia choice in Bazaar.Constellation.md §1 for all heads (owner confirmed 2026-11-30: Vulkan first). **Owner, 2026-12-06: "Delete skia entirely" from the Constellation renderer; this supersedes the 2026-11-01 Skia-fallback decision.** The Constellation and the Git Solar System draw with Vulkan only. Avalonia.Skia stays as Avalonia's own renderer for chrome and is outside this decision. Where no Vulkan device or native window exists the pane shows a plain error with the reason and nothing else draws (owner, 2026-12-06 follow-up). Software Vulkan is for headless CI and pixel tests only. Status: Windows head attaches Vulkan (#1856); Linux and Android native surface hosts must exist before the Skia canvas is deleted on those heads. The split and thresholds are in doc 36. Mesh shading and other advanced features come through extensions, each gated by a runtime capability check with a fallback path.
- **Renderer interface.** A thin `IConstellationRenderer` in Client.Core keeps the renderer behind one seam. Its Vulkan implementation is the primary one; there is no fallback backend (owner, 2026-12-06; this removes the Skia-through-Avalonia fallback of 2026-11-01). Any other backend (for example D3D12, or Metal later) is an optional future addition and is not planned now.
- **Binding (chosen, subject to WP7 spike).** Vortice.Vulkan, MIT licence, generated from the current Vulkan headers and kept current with new Vulkan releases, with thin bindings and no windowing forced on the caller. Fallback if it lags a needed Vulkan version: Silk.NET.Vulkan (also MIT). Either binding stays behind `IConstellationRenderer`. The choice is recorded here; WP7 confirms it.
- **Future goal: 3D space mode.** The owner may want a 3D space view later. Layout and projection outputs are dimension-agnostic where cheap: positions are packed floats with a dimension count (2 or 3), and 2D is the flattened default. No 3D renderer is in scope now.
- **Git.** Git access goes through one `IGitProvider`; LibGit2Sharp stays the default until spike S23 says otherwise (DECISIONS-LOG round 3, C12).
- **GCs.** Append-only. DMs are two-member GCs and the owner reads all of them (CLAUDE.md). Thinking GCs nest under working GCs and peers read them on request (DECISIONS-LOG round 3, C11). GC types come from the registry in 01 (round 6, C19).
- **Done.** For a card tied to a PR, Done means the PR is merged (round 8, C28).
- **Transport.** Realtime over the WebSocket; blobs and search over authenticated HTTP (02, round 6, C15). A stream is state unless 02's stream registry lists it as a log.
- **GitHub ingress.** The home host polls by default and accepts no inbound connections; webhooks are optional (round 8, C30).
- **Table ownership.** This doc owns no tables. It defines SQL views over tables that other docs own (round 6, C16).
- **Memory metadata.** Memory notes carry `source_trust` (provenance, 15) and `tier` (T0 to T3, 08) in front matter (round 7, C20).
- **Erasure.** Personal content is stored as per-person encrypted payloads; erasure destroys the key and leaves a tombstone (round 2, C01).
- **Owner direction, not yet in Bazaar.Constellation.md:** the Constellation also holds drafts and links internal docs and plan files (source undated in the draft).

## Design
- **Graph service (server, [PROPOSED]).** Builds a per-viewer projection from the Vault index (`vault_docs`, `vault_links`, 18), GC references (`gc`, `gc_mention`, 04), Kanban tasks (12), PR data (21) and the Git DAG index. Emits a versioned snapshot, then deltas on the `graph:<id>` stream (02 registry).
- **Layout engine (server library, [PROPOSED]).** ForceAtlas2-style forces with Barnes-Hut (quadtree in 2D, octree-ready for 3D). No Avalonia dependency. Runs in fixed-budget ticks per view.
- **Clustering (server, [PROPOSED]).** Louvain communities, recomputed when the graph version changes, not per frame.
- **Community layout (module `Bazaar.Constellation.Communities`, [PROPOSED]).** Louvain communities become the layout and the sections. Each community is one disc, packed largest first on a golden-angle spiral with a gap and no overlap; its nodes sit on a golden-angle spiral inside the disc with the best-connected node in the middle. No force simulation, so it is deterministic and linear after Louvain. Each community yields a labelled section (top node label and member count, golden-ratio hue) for the renderer's section backdrop (`constellation-node-detail-and-pacing.md`). Sections are capped at 64; the smallest communities merge into one "Other" section. The computation runs off the caller's thread and is cancellable. It adds no user graphics setting. The module carries its own copy of the Louvain code until the Algorithms extraction (#863) lands, then it references that.
- **Client renderer (`Bazaar.Client.Core`, [PROPOSED]).** A custom Avalonia control that hosts the renderer behind `IConstellationRenderer`; the renderer is Vulkan on all platforms with no Skia fallback (owner decisions, 2026-10-30 and 2026-12-06, see Decided inputs). Avalonia stays for chrome, Kanban and text-heavy editing panes; Monaco stays separate (doc 36). The control hosts the swap chain with `ICustomDrawOperation`-style interop (secondary source). It interpolates between received position frames, and owns camera, hit-testing and level of detail. It runs no simulation. Android shows a read-only drawer first (29).
- **Reverse gravity ([PROPOSED]).** On focus change, the server pins the focused node at the origin, gives each node a target ring radius by hop distance, and warm-starts from current positions so the change animates. The ring mechanism is an inference from the research, which names only attraction scaling. Ring count is `constellation.ring_depth`.
- **Commands ([PROPOSED]).** Navigation commands send a `FocusRequest` to the server over the socket. Keys are mnemonic, never Ctrl chords (27).

| Zoom tier | Draws |
|---|---|
| Far | Cluster glyphs and cluster-to-cluster edges |
| Mid | Node shape and type colour, labels for the focused neighbourhood |
| Near | All labels, edge kinds, hover preview (plain text) |

## Data and interfaces
| Node kind | Key | Source |
|---|---|---|
| Vault document (`type`: index, plan, deep-dive, research, constitution, decision, archive, memory, summary, twin, charter, draft; the list matches 18) | Vault document ID (ULID; survives renames) | `vault_docs` (18) |
| draft | Vault document with `type = draft` (18, [PROPOSED]) | Vault |
| objective | Vault document with front matter `kind: objective` [PROPOSED, doc 38] | Vault |
| phase | Vault document with front matter `kind: phase` [PROPOSED, doc 38] | Vault |
| pr | owner/repo#n | PR data from 21 (polled) |
| task | task ID | Kanban (12) |
| gc | GC ID | `gc` plus type registry (04, 01); DM nodes members and owner only |
| screenshot | asset ID | GC attachments by default (setting); bytes over HTTP (02) |
| commit, branch | sha, ref | Git DAG index (see Conflicts) |

Decisions are Vault documents of `type = decision` (18, C24), not a separate node kind. Memory notes are Vault documents of `type = memory`; the node shows their `tier`.

Objectives and phases are Vault documents of `type = plan` with front matter `kind` [PROPOSED, doc 38]: the `vault_docs` type CHECK (0009_vault.sql) has no `objective` or `phase` value.

Edge kinds: `links_to` (wiki-link, from `vault_links`), `backlink` (derived), `decides` (decision record to the node it decides; `decidedIn` GC message reference), `implements` (PR to task), `mentions` (see Screenshot and mention relations), `derived_from`, `supersedes`, `contradicts` (front-matter relations, 08), `parent` (GC nesting, including Thinking GCs), `merges` (git), `depends_on` (objective to objective, from front matter) [PROPOSED, doc 38].

**Screenshot and mention relations** [PROPOSED, owner chose this route 2026-12-06; owner acceptance pending]. Both come from `entry_ref` (doc 01), because `gc_mention` points at principals and the graph has no principal node kind.
- A `screenshot` node is a `blob` entry reference whose frozen snapshot carries `mediaType` starting with `image/`. The node id is the blob's content hash (`ref_id`), so one image posted in several GCs is one node. The edge is a `parent` edge from the screenshot to each GC it is attached to; no new edge kind is added.
- A `mentions` edge runs from a `gc` node to the `pr`, `task`, `vault_doc` or `gc` node that one of its messages references through `entry_ref`. The `decision` reference kind is excluded (decisions are Vault documents, see above). `gc_mention` rows (people and agents) produce no edge until a principal node kind is decided.
- Visibility follows the GC: a screenshot or mention edge is visible only to a viewer who can see the GC, and the merge drops an edge whose other end the viewer cannot see. The node label is the short hash prefix; no snapshot text beyond `mediaType` is read.

```csharp
public sealed record GraphSnapshot(long GraphVersion, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges);
public sealed record LayoutFrame(long GraphVersion, long LayoutSeq, string FocusId, ReadOnlyMemory<float> Xy); // Xy: packed x,y per node index
public sealed record FocusRequest(string ViewId, string NodeId);
```

Git DAG index (per commit on the writer path): sha, parents, author identity, timestamp, refs, touched paths, GC and task trailers, merge flag. Read through `IGitProvider`.

### Settings [PROPOSED, doc 03 registry; DECISIONS-LOG round 13]
Every row is a plain value or view choice, so it is a setting rather than a question. None loosens a visibility or access rule. Each change is written to `audit_log` (15). Surfaced in advanced settings (27, 32).

| Key | Type | Default | Scope (install/project/agent) | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `constellation.node_cap` | int (1,000 to 50,000) | 10000 | install | operator | No (audited) |
| `constellation.ring_depth` | int (1 to 6) | 3 | install | operator | No (audited) |
| `constellation.git_layout` | enum `deterministic` or `force` | `deterministic` | project | project owner or operator | No (audited) |
| `constellation.orbit_radius` | enum `age` or `equal` | `age` | project | project owner or operator | No (audited) |
| `constellation.screenshot_sources` | list of `gc_attachments`, `test_artifacts` | `gc_attachments` | install | operator | No (audited) |

**Decided 2026-11-11 (safe default, coordinator).** These rules fix how `constellation.orbit_radius` maps to body radii. They are the shipped safe default, not an owner decision.
1. `age`: a body's radius scales linearly between `MinOrbitRadius` and `MaxOrbitRadius` by its last-activity age. Older bodies sit on outer orbits. The ratio is clamped to 0 to 1.
2. `equal`: every body uses one uniform radius, which is `MinOrbitRadius`.
3. If all ages are equal, the radius is `MinOrbitRadius`.
4. Defaults: `MinOrbitRadius` 10 (equal to the current `OrbitSpacing` default) and `MaxOrbitRadius` 100. Both live on `LayoutOptions`. The operator may change them. `OrbitSpacing`'s default is unchanged.

`constellation.git_layout` (deterministic or force) is still a caller dispatch between `SolarOrbitLayout` and `ForceLayout`. It is not mapped onto `LayoutOptions`.

## Behaviour and edge cases
- **Ordering.** Frames carry `GraphVersion` and `LayoutSeq`. The client drops any frame older than the newest applied.
- **Node identity.** Nodes key on the Vault document ID, not the path, so a rename keeps the node's place. Unresolved links stay as dim ghost nodes.
- **Node additions.** New nodes start at a neighbour's position (warm start), so nothing jumps.
- **Reconnect.** The client requests a snapshot and re-seeds from its last frame. Snapshots and frames are entries on `graph:<id>` (02 registry).
- **Visibility.** The projection is filtered per viewer by the Vault access rule (18), the DM rule and the Thinking-GC rule. DM bodies never enter the graph. DM titles appear to members and the owner. Thinking GCs are not nodes [PROPOSED, default]. Private memory notes appear only to the owner and their agent.
- **Erasure.** When erasure (C01) or a Vault removal takes effect, the node and its edges leave the projection on the next graph version. The Vault's own erasure answer is OPEN (18).
- **Limits.** Above `constellation.node_cap`, the view shows clusters only.
- **Hit-testing.** A uniform spatial grid rebuilt per frame. No linear scan.
- **Stale data.** When disconnected, the last snapshot is shown and marked stale.
- **Concurrency.** One layout engine per view. Concurrent layouts are capped.

## Built status: tile endpoint visibility (2026-11-29)
`POST /constellation/tiles` serves a per-viewer projection. The viewer is the authenticated principal (owner, agent, or any other member), mapped to the same reader as Vault search (doc 18 "Access"). `VaultGraphSource` picks the viewer's documents with the Vault's own SQL access clause and keeps an edge only when both ends are readable, so the snapshot, its version and its counts never include a hidden note. The layout runs over the visible subgraph only; positions therefore differ between viewers, and one viewer's layout is cached under that viewer's scope and never served to another. A viewer with no readable notes gets an empty tile (200), not an error. A graph or tile source that does not implement the per-viewer overload fails closed: the owner gets the graph and everyone else nothing.

Not covered yet: the `graph:<id>` level-of-detail feed (`ConstellationGraphLodSource`) still reads the whole snapshot behind an unregistered access policy. It must take the same viewer before it is registered, so that its graph version agrees with the tile's.

## Graph read route [PROPOSED, 2026-11-30; owner name pending]
The pane needs the graph version and its first nodes before it can ask for tiles, and the `graph:<id>` stream that would carry them is not served yet. `POST /constellation/graph` (no body) returns the same per-viewer projection the tile route lays out, in the pane's model shape: `{ "graphVersion", "clustersOnly", "nodeCount", "nodes": [ { "id", "label", "kind" } ], "edges": [ { "from", "to", "kind" } ] }`. The version is the one tiles for that viewer carry, because both routes read `IConstellationGraphSource.GetSnapshotAsync(viewer)`. Above `constellation.node_cap` the answer is `clustersOnly: true` with the count and no nodes or edges (see Limits). The viewer rule is the tile route's: owner, an agent by the Vault grants, anyone else an empty graph. The client's server pane feed for the Constellation pane calls this route, and the pane reads `graphVersion` from its model so tile requests start without a stream. The `graph:<id>` stream stays the live-update path and is unchanged. Node `label` is the node's title: `GraphNode.Label` is set by each source (the GC title, the task title, the Vault document title, the short commit sha or the branch name) and the first non-empty one wins in the merge; a node with none shows its id. The label is part of the graph version, so a rename refreshes the view. The pane draws the label beside each star (trimmed to fit), frames the nodes in the pane when it opens (until the person pans or zooms), and draws stars at a fixed pixel size.

Docs section this implements: this section.

## Scale and level of detail (owner, 2026-10-30; [PROPOSED] numbers)
Full design, budgets and benchmark plan: `constellation-scale-and-lod.md`.
- **Target scale.** Millions of nodes company-wide, with billions as the design ceiling. Only the visible, aggregated set reaches the GPU per frame.
- **Far zoom.** Louvain communities drawn as glyphs; aggregation runs server-side (layout and clustering stay on the server, C17).
- **Streaming.** Node positions and attributes are sent as viewport chunks or tiles, with a per-viewer cap. Chunks outside the view are evicted.
- **GPU path.** Instanced draws for nodes and edges, GPU-side frustum and LOD culling, compute-shader layout in later work. Mesh shading only behind a capability check.
- **Tiers.** PC and phone have separate per-frame draw and memory budgets. Phone uses fewer visible instances and no hover previews above the mid zoom tier.

## Performance budgets (all [PROPOSED] until spiked)
| Target | Budget |
|---|---|
| Client render, 5k nodes, Windows | 60 fps, ≤ 10 ms draw |
| Client render, 10k nodes | 60 fps (stretch; Q1) |
| Client render, 1M aggregated instances, PC | 60 fps, ≤ 12 ms draw (PROPOSED; measured on PC) |
| Client render, phone (Android Vulkan) | 60 fps at the phone tier, ≤ 14 ms draw (PROPOSED; measured on device) |
| CPU interpolation, 1M nodes | ≤ 2 ms per frame (benchmark: `Constellation.Renderer` repo, `bench/Cdax.Constellation.Renderer.TileBench`) |
| Server layout tick, 10k nodes | ≤ 8 ms per tick on the owner's PC (absolute budget; S14 measures it on the owner's PC) |
| Focus change to settled layout, 5k nodes | ≤ 1 s |
| Android | not gated until the spike |

No measured frame times exist for the Vulkan renderer at these sizes (research gap). Spike S14 in 35 measures these.

## Git Solar System
- Branches are orbits around the default branch. Commits are bodies on their branch's orbit, ordered by time. Orbit radius follows `constellation.orbit_radius`.
- Merge commits draw as comets from the merged branch to its target.
- Vault branches (`agent/<task>`) are planets. Writer-queue merges (18) are comets.
- The layout is deterministic by default (`constellation.git_layout = deterministic`), so history does not jitter as it grows. `force` is available as a setting.

**DECIDED 2026-11-11 (coordinator).** These defaults let WP11 build on the solar system without waiting on the owner:
1. Comet direction runs from the merged branch tip to the merge commit.
2. Every parent edge is kept, not only merge comets, so plain parent edges are drawn too.
3. The git DAG indexer (`src/Bazaar.Server/Constellation/GitDag/`) is the source of these edges.

## Git Solar System client module [PROPOSED] (2026-11-18)

Implements work package 11's client half. Where docs 19, 41 and 52 leave a gap this is the orchestrating Claude's most robust choice; the owner can change it by asking. Doc 52 owns the Git view and diff panes (`Bazaar.Client.GitGui`); this module owns only the solar-system view.

- **Modules.** `Bazaar.Client.GitSolarSystem.Abstractions` (contracts for other modules: `IGitSolarSource`, the command ids, `GitSolarOpenCommit`) and `Bazaar.Client.GitSolarSystem` (scene building, pane view model, pane module, Avalonia view). The module references `Bazaar.Client.Core`, `Bazaar.Contracts`, `Bazaar.Constellation.Rendering` and its own Abstractions. It never references `Bazaar.Client.GitGui`; the two meet through commands only (doc 52, Constellation link).
- **Wire.** `Bazaar.Contracts/Graph/GitSolarRecords.cs`: `GitSolarSnapshot` (graph version, default branch, branches, commits in the server's index order, edges with the comet flag) and the existing `LayoutFrame` for positions, whose node order is the snapshot's commit order. The server builds it from `GitDagIndex` and `SolarOrbitLayout`; no layout runs on the client (C17). The server route is a later server-side PR; the client codes against `IGitSolarSource` with a fake.
- **Scene mapping.** One scene node per commit. Cluster id per node is the index of the branch whose orbit the commit sits on, so the renderer colours each orbit alike. Plain parent edges and comet edges are both kept (DECIDED 2026-11-11); a comet edge runs from the merged branch tip to the merge commit.
- **Ordering and staleness.** Frames pass through `FrameSequencer`; a lower `GraphVersion` is dropped. On disconnect the pane keeps the last snapshot and shows it as stale. A frame whose node count differs from the snapshot is refused.
- **Commands (keyboard-first, no Ctrl chords).** The pane exposes `git.open-commit` (sha) for the selected commit and handles `git.focus-commit` (sha) and `git.focus-branch` (name) sent by the Git view. Selection moves with arrow keys through a time-ordered accessible list mirror (required for v1, question 3's default), which is also the Android read-only presentation.
- **Settings.** Reuses `constellation.git_layout` and `constellation.orbit_radius`; the client adds none. The server applies them.
- **Testing.** Scene builder and view model: plain xUnit, fixtures only. The pane view: `Avalonia.Headless`.

## Overlay primitives on the Vulkan renderer [PROPOSED, 2026-12-06; owner name pending]

The Git Solar System lost its Skia-era visuals when the Skia drawing was deleted (owner 2026-12-06: Vulkan only, no Skia). This section brings back the orbit rings, the edges and comets, the selection ring and the stale tint on Vulkan. The renderer side is in `external/Constellation.Renderer/docs/design/constellation-render-core.md` (proposed companion section; its submodule change is a separate PR and is not bumped here).

- **Primitives.** Line, dashed line, ring, arrowhead and tint. Widths and dash lengths are screen pixels, converted to world units from the live view. Geometry is built on the CPU as triangles (`OverlayCanvas`, `Bazaar.Client.Constellation.Rendering`), so planning and packing are unit-testable without a GPU.
- **Vertex.** 32 bytes: x, y, a space flag (0 world, 1 clip), padding, then RGBA. A tint is in clip space, so it covers the whole surface.
- **Contract.** `OverlayBuilder(positions, dimensions, canvas)` and `IConstellationOverlayTarget.SetOverlay(builder)`; `VulkanConstellationRenderer` implements the target, and `ConstellationRenderLoop.SetOverlay` forwards to it. The builder runs in each draw on the eased positions, so the overlay tracks the animation. Passing null removes the overlay.
- **Pass.** `OverlayPass` draws after the sections and before the nodes, with no depth test or write, so nodes always land on top. Its upload follows the section rule: bytes are stored and uploaded after the frame fence.
- **Git Solar mapping (`GitSolarOverlayPlanner`).** One orbit ring per branch with commits, about the default-branch core (`GitSolarGeometry.CoreCentre` and `RingRadius`); parent edges 1 px; comet edges 2.5 px with 4/3 px dashes and a 10 px arrowhead at the merge commit, stopped at the node radius; a 2 px white selection ring at the node radius plus 3 px; a grey tint over everything while stale.
- **Not included.** Cluster colouring of nodes on the GPU (the existing node style path is unchanged), node labels and icons.
- **Verified.** On an Intel Arc B580 with the offscreen renderer: the overlay appears, the comet arrowhead lands on the merge commit, rings are concentric about the core, and the stale tint dims the surface. Screenshots are in the PR.
- **Open for the owner.** Name for this section; whether the overlay becomes a general renderer feature for other views, or stays Git Solar only.

## Links, node size and labels on the Vulkan renderer [PROPOSED, 2026-12-06; owner name pending]

The Constellation pane on the Vulkan path drew only a few tiny, faint dots: no link lines, no node labels, and nodes sized in world units that fall to a few pixels at the fitted scale. This section fixes the first two parts; labels follow in their own change.

- **Link lines.** Scene edges are drawn as thin lines through the overlay pass from the previous section (`OverlayCanvas`, `IConstellationOverlayTarget`). The edge planner (`ConstellationEdgeOverlay`) reads the scene's edge pairs and the eased positions, and uses a low-alpha colour from the night-sky theme so links sit under the nodes without competing with them.
- **Node size in pixels.** The node radius is given in screen pixels (default 5 px) and converted to world units each draw from the live view, so nodes keep a readable size whatever the layout's extent. The style table is rebuilt only when the converted radius changes.
- **Node colour.** The default node colour is brightened against the black ground. Per-cluster hues (golden-angle spacing over cluster ids) need cluster ids on the render path, which the core `SetScene(RenderScene)` does not carry; that is a separate change, not part of this section.
- **Not included.** Glow around cores (needs a blur or additive pass), node labels (their own section and change: a glyph atlas or SDF pass, ellipsis truncation, collision via the existing label placement), and icons.
- **Owner decisions.** Name for this section; whether cluster ids are added to the render scene so clusters can be coloured on Vulkan.

## Camera and pointer input on the Vulkan renderer [PROPOSED, 2026-12-06; owner name pending]

On the Vulkan path, pan, wheel zoom and click change the pane's camera, but the renderer draws with its own fit (`FitView`) and never reads that camera. Input therefore has no visible effect. The pane's hit-testing and tile fit also work in canvas pixels (`_display`), while the GPU draws the server layout positions. This section fixes the coordinate space first.

- **One space for the GPU path.** The Vulkan path draws and hit-tests in layout units, the same positions the renderer samples. The tile display (`_display`, canvas pixels) stays on the software path only.
- **Camera.** The pane owns one `Camera2D` for the GPU path. The renderer draws with it through an optional camera target (`SetCamera`); without a camera it keeps `FitView`. Clip is `(p - centre) * 2 * zoom / size`, in device pixels.
- **Fit.** The camera is framed once per graph and per surface size, centred on the bounding box of the layout positions, until the person pans or zooms (the same rule as the tile fit).
- **Input.** Drag pans, wheel zooms about the pointer, a click without drag focuses the nearest node. DIP pointer positions are multiplied by the render scale before they reach the camera, which is in device pixels. Each change calls `CameraChanged`, which wakes the pacer.
- **Not included.** The Git Solar canvas (its own change with the same rule), labels, and the centring of tile fit on the software path.
- **Decided (owner, 2026-12-06).** The Vulkan path drops the tile display and works only in layout units. The pane owns one camera in layout units and passes it to the renderer (`IConstellationCameraTarget`); clicks are hit-tested against the layout positions through that same camera.
- **Scale.** Positions reach the GPU multiplied by a fit factor (`GpuViewMath.FitScale`), so the camera's zoom limits frame small layouts at a readable size; a click divides by the same factor (`GpuViewMath.ToLayout`).

## Node labels on the Vulkan path [PROPOSED, 2026-12-06; owner name pending]

The Vulkan path draws stars and links but no titles, so a graph reads as dots. This section adds titles. Item 3 of the renderer list asked for a glyph atlas or SDF pass; this section proposes a different route and the owner should confirm it.

- **Route: Avalonia text, not a glyph atlas.** Titles are drawn with Avalonia's own text shaping in the transparent input layer above the GPU surface (`ConstellationCanvas`). The repo has no font asset, and a glyph atlas or SDF needs a new textured pipeline that cannot be checked on the live swapchain here. Moving titles into the Vulkan pass later is a renderer change; the placement below does not depend on it.
- **Placement.** Titles are placed by `ConstellationSpread.PlaceLabels` (right, left, above, below each star; the side with no link, star or title in the way wins). Star positions and link endpoints come from the camera, in device-independent pixels, so titles track pan and zoom.
- **Truncation.** A title is cut to 150 px with a character ellipsis (Avalonia text trimming). The box used for placement is the trimmed size.
- **Count.** At most 200 titles per frame, the stars nearest the centre of the pane first, so a large graph stays responsive.
- **Not included.** Titles for the Git Solar canvas (its own change), titles for stars off screen, and cluster colours.
- **Checks on the live path (no change needed if they hold).** The overlay pass is recorded after the sections and before the nodes in `NodePipeline`, and `VulkanSwapchain.Present` uploads it after the frame fence. Arrowheads, the selection ring and the stale tint use the same pass. These were read in code; the live window was not run.
- **Open for the owner.** Confirm the Avalonia route. If titles must be in the Vulkan pass, a glyph atlas PROPOSED section and a font asset are the next step.

## Testing
- **Layout engine:** xUnit v3, no Avalonia. Fixed seed. Invariants: no NaN, settling, hop ordering, determinism. Barnes-Hut matches brute force within tolerance at 1k nodes.
- **Clustering:** two cliques joined by one edge yield two communities.
- **Projection:** real PostgreSQL fixture. Unresolved links kept. Non-members never see DM nodes. Thinking GCs produce no nodes. Another agent's private memory is absent; the owner sees it. An erasure tombstone removes the node on the next version.
- **Git DAG:** fixture repo with a merge yields one comet edge, read through `IGitProvider`.
- **Client:** Avalonia.Headless with the Vulkan renderer on a software Vulkan device (CI-capable). Golden image at 200 nodes. Hit-test and keyboard-only walk produce the expected `FocusRequest` sequence.
- **Settings:** each setting's default and bounds are tested; a change writes an audit entry.
- **Performance:** benchmark at 1k, 5k and 10k on the owner's PC (spike S14), nightly, not a PR gate.

## Work packages
1. `Bazaar.Contracts`: graph and layout records, JSON source generation; register `graph:<id>` in 02's registry.
2. SQL projection views over `vault_docs` and `vault_links` (18), `gc`, `gc_mention` (04), task tables (12) and PR tables (21), with the visibility filter. Depends on 1 and on those tables existing.
3. Layout core: ForceAtlas2 forces, quadtree Barnes-Hut, tick API. No dependencies.
4. Reverse gravity: hop rings and warm start. Depends on 3.
5. Louvain clustering. Depends on 2.
6. Git DAG indexer through `IGitProvider`. Depends on 2 and on S23.
7. Client renderer: custom control, LOD, interpolation. Depends on 1, 3.
8. Spatial grid hit-testing. Depends on 7.
9. Navigation command model and keymap. Depends on 7.
10. Accessible list mirror. Depends on 7.
11. Git Solar System orbit layout and comet rendering. Depends on 6, 7.
12. Benchmark spike at 5k and 10k on Windows and Android (35 S14). Depends on 7.
13. Settings wiring for the five `constellation.*` keys (03 registry, 27 advanced settings). Depends on 03.

## Conflicts
1. **Git layout.** The research suggests force layout over the commit DAG. This doc proposes deterministic orbits as the default and keeps force layout as a setting (`constellation.git_layout`). The research departure is recorded here; the default is [PROPOSED] and not an owner decision.
2. **Spike target.** The owner's direction asks for 10k nodes at 60 fps. The implementation plan (Wave 4) and 35 S14 gate on 5k, with 10k as stretch (Q1).
3. **Unverified.** `ICustomDrawOperation` usage and Louvain are secondary-sourced. Accessibility beyond Linux AT-SPI2 (UIA, TalkBack) is unverified.
4. **For 18.** Git DAG index table owner is not assigned. The 18 fix list proposes this doc for the Vault repo and 17 for code repos [PROPOSED]; this doc follows that proposal until 18 records it.
5. **Stale deep-dive.** `Bazaar.md` line 75 still says "Mood Board"; the Constellation is the renamed view (register stale-line table). Fix in the deep-dive pass.

## Questions for the owner
ANSWERED: layout runs on the server; clients render only (DECISIONS-LOG round 4, C17).
ANSWERED: DM nodes appear to members, and the owner sees all DMs, per the decided DM rule (CLAUDE.md).

1. **Performance gate.** 5k or 10k at 60 fps on the owner's PC? Default: 5k must pass on the Windows owner's PC desktop; 10k is a stretch. Stays a question: it is an acceptance gate set against the owner's 10k direction (Conflict 2).
2. **Drafts.** Visible to all viewers, or only the owner and author? Default: owner and author, the same rule as DMs. Also confirm `draft` as a Vault document type (18 lists it as [PROPOSED]). Stays a question: visibility is an access rule and the type is a file-layout choice.
3. **Accessibility.** Is the keyboard list mirror required for v1? Default: yes. Product scope.
4. **Memory and Thinking GCs in the graph.** Should other human members see agent memory notes (18's default is owner and owning agent only)? Should Thinking GCs ever be nodes? Default: no and no; the owner can see both through the Vault and GC views. Stays a question: this is an access rule for private material (DECISIONS-LOG round 3, C11).

5. **SQL layout of the Vault, Soul version and embedding tables [OPEN, owner].** `common/0009_vault.sql` (Vault index), `common/0014_soul_versions.sql`, the embedding tables in `common/0008` and `gc/0001_soul_binding.sql` still live in `Bazaar.Server.Sql`. `common/` is a frozen migration namespace, so moving them into the Vault, Souls and Embeddings Postgres modules needs a migration-history relocation (history is keyed by namespace and version), and `gc/0001` shares a number space with the GC module. Only the `souls/` namespace moved (#2197). Not decided; the owner chooses the relocation method.
6. **Git graph visibility [PROPOSED, reversible].** Git nodes (`commit`, `branch`, `merges`) are visible to the owner only, because no repository-to-project access rule exists. Open: which viewers see which repositories.
7. **Screenshot and `mentions` contributors [PROPOSED, owner chose this route 2026-12-06].** Both read `entry_ref` as set out under Screenshot and mention relations. Still open: the `mediaType` snapshot key is not yet written by any attachment path, so screenshot nodes appear only once the upload path records it; `gc_mention` (principals) stays out of the graph.

MOVED TO SETTINGS: constellation.node_cap, constellation.ring_depth, constellation.git_layout, constellation.orbit_radius, constellation.screenshot_sources (DECISIONS-LOG round 13)

## Agent memory governance (GraphDRAG, 2026-11-13)

> Framing (owner, 2026-11-13): agent memory is not a separate store. Memory items are artefacts held in Constellation and in the contents of a Soul. The memory export below selects those artefacts; it does not add a new store.

Status: DECIDED (owner, 2026-11-13) for the placement and the governance rules below. PLANNED to build. Nothing here is built.

- **Placement.** Agent memory and GraphDRAG belong to the Constellation's server side, `Server.Constellation`. They are not a separate module. The client renders the graph and never holds the memory store.
- **Server-held and owner-visible.** Memory is stored on the server. The owner can see all of it. Other humans see only what their role allows.
- **Isolation and roles.** Each agent's memory is isolated from every other agent. Access is scoped by role, and an agent reads only its own scope unless a role grant says otherwise.
- **Retention and crypto-erase.** Retention periods, soft delete, legal hold and crypto-erase from doc 48 apply to memory items in the same way as to other records.
- **Provenance.** Every memory item records its source and its author. The source and author are written to the audit log (doc 48), so each item can be traced to where it came from.
- **Correction and rollback.** A memory item can be corrected or rolled back. A correction keeps the earlier version, as the GC log does.
- **Portability.** Memory moves between servers through the separate memory export in doc 44 (section 4.x). The Soul export does not carry memory (doc 33).
- **Never on the Soul Marketplace.** Memory is never published to the Soul Marketplace (doc 07, "Soul Marketplace: memory exclusion").
