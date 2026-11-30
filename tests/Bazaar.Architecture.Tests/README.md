# Architecture tests

These tests keep the design docs binding. Most rules are shrink-only: the `*-baseline.txt` files list violations that exist today, and the tests only let the lists get shorter.

## Guards

- Server modules are loaded or optional: `ModuleLoadedTests` (`unloaded-modules-baseline.txt`). A module is optional when its component manifest (`ComponentManifest`, Cdax.Core) sets `EnabledByDefault: false`: shipped, but not loaded until the operator switches it on. Optional projects are exempt from the unloaded rule, so they never appear in the baseline. The manifest is the only place to declare it; there is no side list.
- Duplicate `Provides` contracts: `ManifestProvidesTests` (`duplicate-provides-baseline.txt`). Each `Provides` contract name has one owner. Two src projects that both declare the same contract fail, and the message names both projects.
- Module facts (docs/design/BAZAAR-COMPONENTS.md sections 2.2 and 2.3): `ModuleFactsTests` checks that cross-module service lookups are declared as dependencies and that distribution manifests (`distribution.json`) are real and complete (`distribution-coverage-baseline.txt` shrinks).
- One owner per seam: `SingleOwnerSeamTests` (`single-owner-seam-baseline.txt` lists the current extra implementations). Seams are declared with `SingleOwnerSeams` in the owning component's manifest (`ComponentManifest`, Cdax.Core), and there is no side list. A seam declared by two manifests fails, and every declared name must match a real interface (I-prefixed names) or class, record or struct in src.
- No `Fake*`, `InMemory*`, `NoOp*` or `Null*` registered in production composition: `NoFakeInProductionCompositionTests` (`fake-in-production-baseline.txt`).
- Manifests carry metadata: `ManifestMetadataTests` (`manifest-metadata-baseline.txt`, one line per src project). Every `ComponentManifest` must set `Description:` (one line, at most 200 characters) and `Tags:` (at least one lowercase kebab-case tag). A project whose manifest lacks either fails, and the message names what is missing. To shrink its baseline, add `Description:` and `Tags:` named arguments to every manifest in that project, then delete the project's line and lower `manifest-metadata-baseline` in `baseline-counts.txt`.
- Host keeps no feature code or Npgsql (`HostFeatureCodeTests`), no module references `Bazaar.Server` (`ModuleServerReferenceTests`), and the count ratchet freezes every baseline (`BaselineCountRatchetTests`).

## How to shrink a baseline

1. Fix the violation (move the code, delete the duplicate, register the real implementation).
2. Run the architecture tests. The stale-entry test names the lines that no longer offend.
3. Delete those lines from the `*-baseline.txt` file.
4. Lower that file's number in `baseline-counts.txt` to the new line count.

Never add a line to a baseline or raise a count to make a test pass. A new violation must be fixed. For a module that is meant to be optional, set `EnabledByDefault: false` in its manifest.
