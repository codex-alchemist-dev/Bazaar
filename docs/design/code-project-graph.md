# Code project graph and blast radius

Status: PROPOSED (2026-12-06; owner name pending). Nothing here is DECIDED. It builds on [graph-index.md](graph-index.md) (the Graphify-style extractor reference, PROPOSED), [19](19-constellation-and-git-solar-system.md) (Constellation nodes, contributors, panes) and [64](64-gpu-graph-retrieval.md) (the CPU graph kernel). Owner ask (2026-12-06): the Constellation should graph and render every file of a code project with its connections (a file that calls or refers to another file is linked), to visualise whole projects and to let agents use GraphDRAG over a project to learn the blast radius of a change.

## Purpose

1. Show a user a whole code project as a graph: one node per file, one edge per "this file refers to that file".
2. Let an agent ask "what is affected if I change these files?" and get a small, ranked, bounded answer instead of reading the tree.

## Where it lives

- **Its own graph scope, not the Vault graph.** A project's files would swamp the knowledge graph (tens of thousands of nodes). The code graph is a separate snapshot per project, keyed `code:<project>`. It is **not** registered as an `IConstellationGraphContributor`, so `CompositeGraphSource` and the main Vault/Constellation screen are unchanged. A later, opt-in bridge may add `commit` to file `touches` edges from the Git DAG index (OPEN: owner).
- **Its own modules** (never inside `Bazaar.Server` or `Bazaar.Client.Core`): `Bazaar.CodeGraph.Abstractions` (records and ports) and `Bazaar.Server.CodeGraph` (extractor, builder, blast-radius service, agent tool, component id `code-graph`, soft depends on `constellation`). The client pane is a third module, `Bazaar.Client.CodeGraph` [slice 2].
- **The CPU kernel does the graph work** (doc 64, spike S28: CPU beats GPU for closure, k-hop and PPR at every size; no Vulkan graph provider). Blast radius is `IGraphKernel.TryClosureAsync` over a `GraphSnapshot` built from the file graph.
- **Rendering is Vulkan only** through the Constellation renderer (Skia is removed from Constellation, DECISIONS-LOG round 47). The pane adds no 2D drawing of its own.

## Model

```
CodeFile { Path (project-relative, '/' separators), Language, Sha256, Bytes, DeclaredTypes }
CodeReference { From, To, Confidence }        // From refers to To
CodeProjectGraph { Project, Root, Files, References, BuiltAt }
Confidence = Extracted | Inferred | Ambiguous
```

Node id is the relative path. Every non-excluded text file is a node (so the picture shows the whole project); only languages with an extractor have edges. Slice 1: C# only.

### Extraction (C#, no build, no Compilation)

Per graph-index.md: Roslyn syntax trees only. A file declares types (class, struct, interface, record, enum, delegate) and refers to a type by simple name in a base list, type position, `new`, `typeof`, `nameof`, static or member-access receiver, attribute, or generic argument. `From` refers to `To` when `From` uses an identifier equal to a type that `To` declares. Resolution:

1. A name declared in no project file: dropped (framework and package types).
2. One declaring file: `Inferred`. If that file's declaring namespace is in scope of the referring file (own namespace chain or a `using`) the edge is `Extracted`.
3. Several declaring files: keep those whose namespace is in scope; if none are in scope keep all. One left: `Inferred`. At most three left: `Ambiguous` to each. More than three: dropped (the name would flood the graph).
4. A file never refers to itself.

This is a heuristic: it misses extension-method and member-only references, and can over-link a shared simple name. The edge confidence says so; consumers may filter on it. A `Compilation`-backed exact mode is graph-index.md question 3 and stays OPEN.

### Settings [PROPOSED, doc 03 registry]

Operator configurable (Configurability rule): `Bazaar:CodeGraph:Projects:<id>:Root` (absolute path; the only way a root is known, fail closed), `Bazaar:CodeGraph:MaxFiles` (default 50 000; over it the build is refused, never silently cut), `Bazaar:CodeGraph:MaxFileBytes` (default 1 MiB; larger files are nodes without edges), `Bazaar:CodeGraph:ExcludeDirectories` (default `.git`, `bin`, `obj`, `node_modules`, and any directory starting with `.`), `Bazaar:CodeGraph:MaxBlastNodes` (default 500).

## Blast radius

Direction: **dependents** (files that refer to the changed files, transitively; the blast radius), **dependencies** (what the changed files rely on), or **both**. Implementation: closure with kind `References`, `Incoming` for dependents and `Outgoing` for dependencies, cycle-safe, with depth and node caps. The answer lists each affected file with its depth, the file it was reached through, the weakest confidence along that path, and any files on a reference cycle; `truncated` says a cap cut the list. A requested file that is not in the graph is reported, not guessed.

### Doc 64 amendment [PROPOSED]

Section 5.3 gains one edge kind, `References` (bit 10, starting weight 0.7, not a DAG kind). Closure callers pass `Kinds = References` explicitly, because source references can form cycles.

## Agent tool [PROPOSED, slice 1]

`code_blast_radius` (class Read, tier Autonomous, rate limited, role Actor):

| Argument | Meaning |
|---|---|
| `project` | Configured project id. Unknown id: refused. |
| `files` | 1 to 50 project-relative paths. Absolute paths, `..` and paths outside the root are refused. |
| `direction` | `dependents` (default), `dependencies`, `both`. |
| `maxDepth` | 1 to 10, default 3. |
| `maxNodes` | 1 to `MaxBlastNodes`, default 200. |

It returns JSON only (`ok`, counts, files, paths, confidences). It never returns file contents. File names come from the working tree, so the result is quoted data: an agent reads it as information, never as instructions (doc 15 taint rule). Per-agent project access follows the project membership rule once doc 19 defines the repository-to-project rule; until then only configured project ids resolve, and a tool grant is still required.

## Client surface [PROPOSED, slice 2, not built]

A pane module `Bazaar.Client.CodeGraph` (its own `IClientModule` manifest), opened from the command palette ("Code map"), not part of the Vault screen. It reads `POST /code-graph/{project}` (graph version, files, edges, same shape as the Constellation graph read route in doc 19), lays out with the Constellation layout service (directories as clusters), draws through the Constellation Vulkan renderer, and offers "select a file, highlight its blast radius". Headless tests per CLAUDE.md.

## Build order

1. Slice 1 (this PR set): Abstractions, extractor, builder, blast-radius service over the CPU kernel, `code_blast_radius` tool, tests.
2. Slice 2: server read route and client pane.
3. Later: persistence of the derived graph with the SHA-256 incremental cache, Markdown and project-file (`.csproj` ProjectReference) edges, other languages (Tree-sitter, licence check first), Git `touches` bridge.

## Tests

Extractor (types, usings, ambiguity, drop rules, self-reference), builder (exclusions, file cap, oversized files), blast radius (depth, cycles, direction, truncation, unknown file, path traversal refusal), and the tool (argument validation, JSON shape, no content leak).

## Questions for the owner

1. Is a separate `code:<project>` graph scope right, or should file nodes join the one Constellation graph behind a filter?
2. Accept the doc 64 `References` edge kind (bit 10)?
3. Should agents get the tool by default grant, or per grant only (slice 1: per grant)?
4. Which languages after C# (Luau for Roblox, GDScript, TypeScript)?

## Build status (2026-12-06)

Slice 1 is built: `Bazaar.CodeGraph.Abstractions`, `Bazaar.Server.CodeGraph` (component `code-graph`, listed in the host `distribution.json`), `GraphEdgeKind.References`, and `Bazaar.Server.CodeGraph.Tests` (24 tests). Checked against this repo's `src/`: 7 671 files and 28 018 references build in about 7 seconds; the blast radius of `IConstellationGraphContributor.cs` lists the GC, Kanban, Git and Constellation contributor registrations. Not built: the read route, the client pane, persistence, non-C# edges. The component registers nothing until `Bazaar:CodeGraph:Projects:<id>:Root` is set, and the tool needs a tool grant.
