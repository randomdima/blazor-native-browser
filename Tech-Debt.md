# Blazor Native Browser — Tech debt

Open defects, cleanups and simplifications. Each item says where the problem is, what is wrong, the intended fix, its size (S/M/L) and the phase that closes it: a stage of [Browser-Plan.md](Browser-Plan.md) §7 (SP0–SP4, B0, JS1–JS9, WP1–WP5, NET0–NET2, BR1–BR3), **Later**, or **Any** (independent; take it whenever convenient).

Remove an item when it is fixed: git history keeps the record. IDs are stable, a letter for the area and a number never reused: **J** the JavaScript compiler and runtime, **W** the web platform, **N** the network layer, **B** the browser app, **C** the build, tests and layout. A reference such as `Tech-Debt J4` finds its row here. Rows stay in ID order.

What the browser waits for in Blazor Native or os.net is not an item here: it is listed in Browser-Plan §4.2 and §4.3, and tracked in those projects' registers.

- **A fix cites its evidence:** the faulting site, a reproducer, or a test that failed before the fix and passes after it. A plausible cause without one is a lead, and the item stays open.
- **An item whose root cause is unknown stays open.** Not recurring is not a fix.
  - It closes when the cause is found, or by a recorded decision to stop chasing it that says what would reopen it.
  - Until then it keeps its trap: what to record on the next occurrence.
- **Never run.** Code written for a target it has never run on (os.net in QEMU, the device) has an item. The item says "never run" and what was checked instead ([CLAUDE.md](CLAUDE.md), "Verified on target").
- **Every bug found goes in,** however small, with where it was seen.

| ID | Where | Problem | Fix | Size | Phase |
|---|---|---|---|---|---|
| C1 | `common/tests/Test262`, `common/build/Test262.targets` | The runner reports pass rates but keeps no baseline: a drop in a feature's rate (CLAUDE.md, Gates) is found only by comparing reports by hand | Keep the last accepted per-feature and per-directory rates in the repository; the `Test262` target fails when one drops and says which | S | JS1 |
| C2 | the build | Browser-Plan B0 lists "Blazor Native consumed as packages", but nothing uses Blazor Native yet, so no project references its packages and its feed and version are not set up | Add the package source (Blazor Native's `build/packages`) and `BlazorNativeVersion` to `Directory.Packages.props` with the first project that needs the engine | S | WP2 |
