/// No source under `src/` names a step of the evaluator package's pipeline
/// (fuaran#2878, DECISIONS.md D75).
///
/// What a step answers, reads and is called are the evaluator package's facts.
/// A source here that names a step keeps a copy of one of them, and the next
/// step that package releases breaks this repository's build — which is how the
/// raise to Core-Compute 0.47.0 failed. So the step names are read from the
/// package's own union (by reflection, so a step it adds is covered the day it
/// is released) and every `.fs` under `src/` is scanned for them, in the three
/// spellings a step can be named in: `Transform.<step>`,
/// `Fuaran.Compute.<step>`, and a bare match arm `| <step>`.
///
/// PENDING: the sites named in `pending` below copy a fact the package does not
/// yet publish. Each is marked `TODO(compute-gap …)` in its source, and the set
/// is held EXACTLY: a new naming anywhere fails, and so does a pending entry
/// that no longer names anything, so a resolved gap cannot leave its allowance
/// behind.
///
/// The scan is proven able to fail: each spelling is probed over a synthetic
/// line that names a step, and over one that only mentions the module.
module Fuaran.Program.Bounded.Tests.DecouplingTests

open System.IO
open System.Text.RegularExpressions
open Expecto
open Microsoft.FSharp.Reflection
open Fuaran.Compute

/// The repository root, found by walking up from this source file to the
/// solution, so the test reads the tree it was compiled from.
let private repoRoot =
    let rec up (dir: DirectoryInfo) =
        if isNull dir then
            failwith "no Fuaran.Program.slnx above this source file"
        elif File.Exists(Path.Combine(dir.FullName, "Fuaran.Program.slnx")) then
            dir.FullName
        else
            up dir.Parent

    up (DirectoryInfo __SOURCE_DIRECTORY__)

/// Every step the evaluator package's pipeline admits, as that package declares it.
let private steps: string list =
    FSharpType.GetUnionCases(typeof<Transform>) |> Array.map _.Name |> List.ofArray

let private spellings (step: string) : Regex list =
    [ Regex($@"\bTransform\s*\.\s*{step}\b")
      Regex($@"\bFuaran\.Compute\.{step}\b")
      Regex($@"^\s*\|\s*{step}\b(?!\s*\.)") ]

/// The steps a line of source names.
let private namedIn (line: string) : string list =
    steps
    |> List.filter (fun step -> spellings step |> List.exists (fun re -> re.IsMatch line))

/// Every `(file, step)` a source under `src/` names, the file relative to the
/// repository root with forward slashes.
let private namings () : Set<string * string> =
    let src = Path.Combine(repoRoot, "src")

    Directory.EnumerateFiles(src, "*.fs", SearchOption.AllDirectories)
    |> Seq.filter (fun path ->
        let rel = Path.GetRelativePath(src, path).Replace('\\', '/')
        not (rel.Contains "/obj/" || rel.Contains "/bin/"))
    |> Seq.collect (fun path ->
        let rel = Path.GetRelativePath(repoRoot, path).Replace('\\', '/')
        File.ReadLines path |> Seq.collect namedIn |> Seq.map (fun step -> rel, step))
    |> Set.ofSeq

/// The sites pending on the evaluator package, each the fact it waits for.
let private pending: Set<string * string> =
    let at file names =
        names |> List.map (fun step -> file, step)

    // The checks of a step's SECOND table (a join's right-hand keys, a union's
    // peer columns): what a step reads of its peer is not yet published.
    at "src/Fuaran.Program.Bounded/Schema.fs" [ "Join"; "Union" ]
    // The argument policy's reading of the sources a step reads: not yet
    // published for a bare pipeline. Enumerated, because a wildcard is unsound
    // for an allow-list.
    @ at
        "src/Fuaran.Program.Server/ServerEffect.fs"
        [ "Join"
          "Union"
          "Intersect"
          "Except"
          "Predict"
          "Filter"
          "Project"
          "Derive"
          "GroupBy"
          "Window"
          "Pivot"
          "Unpivot"
          "Sort"
          "Distinct"
          "Limit"
          "Define"
          "Fit" ]
    |> Set.ofList

[<Tests>]
let tests =
    testList
        "no source under src/ names a step of the evaluator's pipeline"
        [ test "the step names are read from the package, and include its newest steps" {
              Expect.contains steps "Filter" "the oldest step"
              Expect.contains steps "KMeans" "and one this repository never named"
          }

          test "each spelling is caught, and a mention of the module is not" {
              Expect.equal (namedIn "        | Transform.Filter pred -> []") [ "Filter" ] "qualified by the union"

              Expect.equal
                  (namedIn "        | Fuaran.Compute.Join(source, _, _) -> x")
                  [ "Join" ]
                  "qualified by the namespace"

              Expect.equal (namedIn "    | KMeans spec -> spec.GroupBy") [ "KMeans" ] "a bare match arm"
              Expect.isEmpty (namedIn "        Transform.verbName step") "a function of the module names no step"

              Expect.isEmpty
                  (namedIn "    | Fuaran.Compute.PredictModel.Training source")
                  "a longer name is not the step"
          }

          test "the only steps a source names are the sites pending on the package" {
              let found = namings ()
              let unexpected = Set.difference found pending
              let resolved = Set.difference pending found

              Expect.isEmpty
                  unexpected
                  "a source names a step: ask the evaluator package's walk instead (SchemaWalk.ofTransform, SchemaWalk.readsOf, Transform.verbName)"

              Expect.isEmpty resolved "a pending site no longer names its steps: drop its entry from `pending`"
          } ]
