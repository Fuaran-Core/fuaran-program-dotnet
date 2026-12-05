# Archive a report: a state-only first witness

One small job in four forms: a legacy imperative function, the same logic as a
`Fuaran.Program` handler over a closed step vocabulary, the JSON handler document that can be
transmitted, and the file actions a receiving host performs. It is a worked example of a
**state-only witness**: a domain whose program state is a plain model, with no UI tree and no
bindings (`ProgramWitness<Model, Step, Unfilled, Unfilled>`), run by the server placement.

## Run it

```powershell
dotnet run --project samples/archive-report
```

It needs the .NET 10 SDK. The project references the in-tree projects
(`src/Fuaran.Program.Bounded`, `src/Fuaran.Program.Runtime`, `src/Fuaran.Program.Server`) by
`ProjectReference`, not the released packages: it is part of `Fuaran.Program.slnx`, so the
repository's gate builds it and it cannot drift from the API it demonstrates. To copy it
into your own project, replace the three project references with a `PackageReference` to
`Fuaran.Program.Server` (which brings the other two) at the version you use.

It works in a folder under the system temp directory (`archive-example-run`) and touches
nothing else.

## The four forms, in order

`Program.fs` is laid out in four numbered parts.

1. **The legacy code** (`archiveReportLegacy`): copy a finished report to `archive/`, delete the
   original, append it to the index; refuse a draft; do nothing on a dry run.
2. **The same logic as a program**: a closed `Step` vocabulary (load, require, test, when, write,
   delete, append), its `Codec`, the `Model` the plan threads, and the `Witness` that tells the
   interpreter what each step can touch (`reach`) and what it is (`view`). `archiveReport` is the
   handler, built for one report.
3. **The receiving host**: a default-deny `ServerEffectRegistry` bounded to exactly the paths the
   job needs, and the `performer`, the only code that touches the disk.
4. **The run**: sections A to H below.

## What it prints

### A. The legacy function, run with `apply = true`

```text
  exit 0
```

### B. The handler document: canonical bytes, then indented

The program is data. The first line is the canonical wire form (`343` bytes in all); the program
runs only after the receiver decodes it. The run also prints the same document indented, which
is not repeated here.

```json
{"$type":"Handler","name":"archive-report","stages":[{"$type":"Effect","effect":{"$type":"ApplyOps","ops":[{"load":"reports/q3.txt"},{"require":"report-loaded"},{"require":"not-draft"},{"else":[],"then":[{"writeLoaded":"archive/q3.txt"},{"delete":"reports/q3.txt"},{"append":"archive/index.txt","line":"q3.txt"}],"when":"apply-requested"}]}}]}
```

### C. The demanded document, with the host's policy joined on

What the program can ever ask for, read off the document before anything runs, with the
deployer's allow-lists joined on. This is the part to read before deciding to load a document.
(Printed in full by the run; the `constraints` array repeats the `reach` array as allow-lists and is
elided here.)

```text
{
  "kind": "demanded",
  "version": 15,
  "effects": [],
  ...
  "server": {
    "effects": [ "ApplyOps" ],
    "capabilities": [ "ApplyOps" ],
    "reach": [
      { "capability": "ApplyOps", "argument": "append",      "name": "archive/index.txt" },
      { "capability": "ApplyOps", "argument": "delete",      "name": "reports/q3.txt" },
      { "capability": "ApplyOps", "argument": "destination", "name": "local" },
      { "capability": "ApplyOps", "argument": "read",        "name": "reports/q3.txt" },
      { "capability": "ApplyOps", "argument": "write",       "name": "archive/q3.txt" }
    ],
    "constraints": [ ... ],
    ...
  }
}
```

### D. The document received and run, `apply = true`

Compared file for file with the legacy run in A.

```text
  committed   true
  flow        [Chose true]
  performed   ["ApplyOps"; "ApplyOps"; "ApplyOps"; "ApplyOps"]
  diagnostics []
  act         WRITE   archive/q3.txt (21 bytes)
  act         DELETE  reports/q3.txt
  act         APPEND  archive/index.txt += q3.txt
  receipt     {"detail":{},"writes":[]}
  receipt     {"detail":{},"writes":[{"digest":"sha256:cd6521508c2f305590bc33a40c94e1f4b58d0aa69488bc968af0b7aad8e99814","target":"archive/q3.txt"}]}
  receipt     {"detail":{},"writes":[{"kind":"delete","target":"reports/q3.txt"}]}
  receipt     {"detail":{},"writes":[{"digest":"sha256:aeb80082f946c9e901d14cdcdab226e0afb136eb16e476b5a55062e51c13ac56","kind":"append","target":"archive/index.txt"}]}
  same files as legacy: true
  file        archive/index.txt = q1.txt\nq2.txt\nq3.txt\n
  file        archive/q3.txt = Q3 revenue was 4.2m.\n
```

### E. A dry run (`apply = false`): the branch takes its empty arm

```text
  committed   true
  flow        [Chose false]
  performed   ["ApplyOps"]
  diagnostics []
  receipt     {"detail":{},"writes":[]}
  files unchanged: true
```

### F. A draft report: the guard halts the plan, nothing is performed

```text
  committed   false
  flow        []
  performed   []
  diagnostics [Failed ("ApplyOps", "refused: not-draft")]
  files unchanged: true
```

### G. A tampered document: the policy refuses it, nothing is performed

The `delete` now names `archive/index.txt`, which the host's allow-list does not permit.

```text
  differs from the original: true
  committed   false
  flow        []
  performed   []
  diagnostics [Failed ("ApplyOps", "argument-not-allowed:delete")]
  files unchanged: true
```

### H. A document outside the vocabulary: refused at decode

```text
  decode REFUSED: { Class = "malformed-referenced-value"
  Detail = "the op does not decode: not a step of this vocabulary" }
```

## Files

- `Program.fs`: the legacy function, the vocabulary, codec and witness, the program, the host's
  policy and performer, and the run.
- `ArchiveExample.fsproj`: the console project.
