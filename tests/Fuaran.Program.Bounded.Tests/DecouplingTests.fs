/// No source under `src/` names a step of the evaluator package's pipeline, or
/// a case of its evaluation error (fuaran#2878, DECISIONS.md D75).
///
/// What a step answers, reads, reads of its other tables and is called, and
/// what an evaluation error is called, are the evaluator package's facts. A
/// source here that names a step or an error case keeps a copy of one of them,
/// and the next one that package releases breaks this repository's build —
/// which is how the raise to Core-Compute 0.47.0 failed. So the names are read
/// from the package's own unions (by reflection, so a case it adds is covered
/// the day it is released) and every `.fs` under `src/` is scanned for them.
///
/// A STEP may not be named at all, in any of the three spellings a case can take
/// (`Transform.<case>`, `Fuaran.Compute.<case>`, a bare match arm `| <case>`):
/// that is the operator's ruling, and a pipeline here is the host's data, never
/// built by this repository's sources. An ERROR case may not be MATCHED — a
/// match arm, in any of the three spellings, is the per-case copy that breaks
/// the build — but may be constructed: `QueryEvaluatorLaws.resolverOf` answers
/// an unbound name with the resolver protocol's own refusal
/// (`UnresolvedSource`), which is using the union, not copying it.
///
/// The scan is proven able to fail: each spelling is probed over a synthetic
/// line that names a case, and over lines that only mention the module, a
/// longer name, or a union of this repository's own declaring a case of the
/// same name.
module Fuaran.Program.Bounded.Tests.DecouplingTests

open System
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

let private casesOf (union: Type) : string list =
    FSharpType.GetUnionCases union |> Array.map _.Name |> List.ofArray

/// Every case the evaluator package's two unions admit, as that package
/// declares them, each with the union that declares it.
let private cases: (string * string) list =
    [ for t in [ typeof<Transform>; typeof<EvalError> ] do
          for case in casesOf t -> t.Name, case ]

let private spellings (union: string) (case: string) : Regex list =
    // A match arm in any spelling, and not this repository's own union
    // declaring a case of the same name (`| UnknownColumn of …`).
    let arm =
        Regex($@"^\s*\|\s*(?:(?:Fuaran\.Compute\.)?{union}\s*\.\s*|Fuaran\.Compute\.)?{case}\b(?!\s*\.)(?!\s+of\b)")

    if union = "Transform" then
        [ Regex($@"\b{union}\s*\.\s*{case}\b")
          Regex($@"\bFuaran\.Compute\.{case}\b")
          arm ]
    else
        [ arm ]

/// The cases a line of source names, as `<Union>.<case>`.
let private namedIn (line: string) : string list =
    cases
    |> List.filter (fun (union, case) -> spellings union case |> List.exists (fun re -> re.IsMatch line))
    |> List.map (fun (union, case) -> union + "." + case)

/// Every `file: <Union>.<case>` a source under `src/` names, the file relative
/// to the repository root with forward slashes.
let private namings () : string list =
    let src = Path.Combine(repoRoot, "src")

    Directory.EnumerateFiles(src, "*.fs", SearchOption.AllDirectories)
    |> Seq.filter (fun path ->
        let rel = Path.GetRelativePath(src, path).Replace('\\', '/')
        not (rel.Contains "/obj/" || rel.Contains "/bin/"))
    |> Seq.collect (fun path ->
        let rel = Path.GetRelativePath(repoRoot, path).Replace('\\', '/')

        File.ReadLines path
        |> Seq.collect namedIn
        |> Seq.map (fun named -> rel + ": " + named))
    |> Seq.distinct
    |> List.ofSeq

[<Tests>]
let tests =
    testList
        "no source under src/ names a case of the evaluator package's pipeline or error"
        [ test "the names are read from the package, and include its newest cases" {
              let names = cases |> List.map snd
              Expect.contains names "Filter" "the oldest step"
              Expect.contains names "KMeans" "a step this repository never named"
              Expect.contains names "UnknownColumn" "the oldest error"
              Expect.contains names "BootstrapError" "an error this repository never named"
          }

          test "each spelling is caught" {
              Expect.equal
                  (namedIn "        | Transform.Filter pred -> []")
                  [ "Transform.Filter" ]
                  "qualified by the union"

              Expect.equal
                  (namedIn "        | Fuaran.Compute.Join(source, _, _) -> x")
                  [ "Transform.Join" ]
                  "qualified by the namespace"

              Expect.equal (namedIn "    | KMeans spec -> spec.GroupBy") [ "Transform.KMeans" ] "a bare match arm"

              Expect.equal
                  (namedIn "        | Fuaran.Compute.FitError _ -> \"FitError\"")
                  [ "EvalError.FitError" ]
                  "an error case"

              Expect.equal
                  (namedIn "    | UnknownColumn(name, _) -> name")
                  [ "EvalError.UnknownColumn" ]
                  "a bare error arm"
          }

          test "a mention that names no case is not caught" {
              Expect.isEmpty (namedIn "        Transform.verbName step") "a function of the module"
              Expect.isEmpty (namedIn "        Fuaran.Compute.EvalError.kind error") "a function of the error's module"
              Expect.isEmpty (namedIn "    | Fuaran.Compute.PredictModel.Training source") "a longer name"

              Expect.isEmpty
                  (namedIn "    | QuerySchemaFinding.UnknownColumn(q, _, _, _, _) -> q")
                  "another union's case"

              Expect.isEmpty
                  (namedIn "    | UnknownColumn of query: QueryOrigin * step: int")
                  "this repository's own union declaring a case of that name"

              Expect.isEmpty
                  (namedIn "            | None -> Error(Fuaran.Compute.UnresolvedSource name)")
                  "an error constructed, not matched"
          }

          test "a step is caught wherever it is named, not only in a match arm" {
              Expect.equal
                  (namedIn "    let step = Fuaran.Compute.Distinct")
                  [ "Transform.Distinct" ]
                  "a step constructed by its namespace"

              Expect.equal (namedIn "    [ Transform.Sort by ]") [ "Transform.Sort" ] "a step constructed by its union"
          }

          test "no source under src/ names one" {
              Expect.equal
                  (namings ())
                  []
                  "a source names a case of the evaluator package's pipeline or error: ask the package instead (SchemaWalk.ofTransform, readsOf, peerReadsOf, namesMustMatch; Transform.verbName, sourcesOf; EvalError.kind)"
          } ]
