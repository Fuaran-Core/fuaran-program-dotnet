# Contributing

Thank you for looking. This document says what the project expects, so that a change you spend an
afternoon on is not sent back for something you had no way to know.

## The short version

```
pwsh ./run.ps1
```

That is tool restore, Fantomas, the pin preflight, the build, the test suites and the Fable parity
leg. If it is green, your change passes the same gate every other change passes. Run it before you
open a pull request. `pwsh ./run.ps1 -?` lists the switches that skip a stage; a partial run says
what it skipped.

## Ground rules

**F# 10 / .NET 10.** The SDK version is pinned in `global.json`. Do not lower the target framework
or pin `LangVersion` below the implicit default.

**Fantomas formats every F# file.** Run it inside the repository, not on a copy at a temporary path:
a copy misses the repository's `.editorconfig`.

**The four commitments in [README.md](README.md) are the design.** A change that widens a closed
effect vocabulary, admits unbounded recursion or carries code across the wire is a change to the
design, and the place to argue it is an issue first, with its reasoning set against
[DECISIONS.md](DECISIONS.md).

## Keeping your own planning notes

Plan however suits you, but keep the planning out of the repository: this project's own planning is
kept elsewhere, and a pull request should carry the change rather than the notes that led to it.

If you use the maintainers' planning tool, its contributor mode creates a local planning store that
is unsigned, registered nowhere, and ignored by git. The store writes its own `.gitignore`, so
nothing in it can be committed by accident wherever you put it, and this repository needs no entry
for it. When a plan is ready to share, the same mode exports it as a plain markdown proposal — for
each item, its goal, its steps and the files it expects to touch — that you can paste into an issue.
A maintainer takes it into the project's planning from there. Read the proposal before you post it:
it is published as much as a commit is.
