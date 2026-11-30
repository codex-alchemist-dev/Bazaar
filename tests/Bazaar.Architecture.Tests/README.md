# Architecture tests

These tests keep the design docs binding. Most rules are shrink-only: the `*-baseline.txt` files list violations that exist today, and the tests only let the lists get shorter.

## Guards

- Server modules are loaded or optional: `ModuleLoadedTests` (`unloaded-modules-baseline.txt`, `optional-modules.txt` with a reason per line).
- One owner per seam: `SingleOwnerSeamTests` (`single-owner-seams.txt` is the seam list, `single-owner-seam-baseline.txt` the current extras). Add a seam by adding a line with a reason.
- No `Fake*`, `InMemory*`, `NoOp*` or `Null*` registered in production composition: `NoFakeInProductionCompositionTests` (`fake-in-production-baseline.txt`).
- Host keeps no feature code or Npgsql (`HostFeatureCodeTests`), no module references `Bazaar.Server` (`ModuleServerReferenceTests`), and the count ratchet freezes every baseline (`BaselineCountRatchetTests`).

## How to shrink a baseline

1. Fix the violation (move the code, delete the duplicate, register the real implementation).
2. Run the architecture tests. The stale-entry test names the lines that no longer offend.
3. Delete those lines from the `*-baseline.txt` file.
4. Lower that file's number in `baseline-counts.txt` to the new line count.

Never add a line to a baseline or raise a count to make a test pass. A new violation must be fixed, or, for a module that is meant to be optional, listed in `optional-modules.txt` with a reason.
