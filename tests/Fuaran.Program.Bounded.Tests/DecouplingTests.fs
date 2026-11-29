/// No source under `src/` names a step of the evaluator package's pipeline, or
/// matches a case of its evaluation error (fuaran#2878, DECISIONS.md D75).
///
/// What a step answers, reads, reads of its other tables and is called, and
/// what an evaluation error is called, are the evaluator package's facts. A
/// source here that names a step or matches an error case keeps a copy of one
/// of them, and the next one that package releases breaks this repository's
/// build — which is how the raise to Core-Compute 0.47.0 failed. So the names
/// are read from the package's own unions (by reflection, so a case it adds is
/// covered the day it is released) and every `.fs` under `src/` is scanned.
///
/// A STEP may not be named at all: qualified (`Transform.<case>`,
/// `Fuaran.Compute.<case>`), anywhere in a pattern (`| <case> ->`,
/// `| Some(<case> _) ->`), as a case test (`.Is<case>`), or bare in the code
/// of a file that opens `Fuaran.Compute` (`[ Distinct ]`). That is the
/// operator's ruling, and a pipeline here is the host's data, never built by
/// this repository's sources. An ERROR case may not be MATCHED — anywhere in a
/// pattern, nested or not, in any spelling, or by a case test — because a match
/// is the per-case copy that breaks the build; it may be constructed:
/// `QueryEvaluatorLaws.resolverOf` answers an unbound name with the resolver
/// protocol's own refusal (`UnresolvedSource`), which is using the union, not
/// copying it.
///
/// The scan is proven able to fail: each pattern is probed over synthetic lines
/// it must catch and lines it must not (a function of the module, a longer
/// name, another union's case, this repository's own union declaring a case of
/// the same name, a construction, a comment or a string), and the scan itself
/// must have read the tree — a scan that read nothing would pass vacuously.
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

let private steps = casesOf typeof<Transform>
let private errors = casesOf typeof<EvalError>

// ─── the patterns ───────────────────────────────────────────────────────────

/// The pattern of a match arm: the text between its leading `|` and its `->`
/// (the whole rest of the line where the arrow is on a later one). `None` for
/// a line that is no arm — a pipe (`|>`) or a boolean continuation (`||`).
let private patternOf (line: string) : string option =
    let t = line.TrimStart()

    if t.StartsWith "|" && not (t.StartsWith "|>") && not (t.StartsWith "||") then
        let rest = t.Substring 1

        match rest.IndexOf "->" with
        | -1 -> Some rest
        | at -> Some(rest.Substring(0, at))
    else
        None

/// A case named inside a pattern, in any spelling — and not this repository's
/// own union declaring a case of the same name (`| UnknownColumn of …`), nor
/// another union's case of that name (`QuerySchemaFinding.UnknownColumn`).
let private inPattern (union: string) (case: string) =
    Regex($@"(?<![\w.])(?:Fuaran\.Compute\.)?(?:{union}\s*\.\s*)?{case}\b(?!\s*\.)(?!\s+of\b)")

/// A case test on a value of the union: `step.IsKMeans`, `error.IsFitError`.
let private caseTest (case: string) = Regex($@"\.Is{case}\b")

/// A step named by its union or its namespace, wherever it stands.
let private qualifiedStep (case: string) =
    Regex($@"\bTransform\s*\.\s*{case}\b|\bFuaran\.Compute\.{case}\b")

/// A step named bare, in code: what `open Fuaran.Compute` lets a construction
/// spell (`[ Distinct; Limit(n, o) ]`).
let private bareStep (case: string) =
    Regex($@"(?<![\w.'`])({case})\b(?!\s*\.)")

/// The cases a RAW line names: comments included (a stricter reading for the
/// qualified spellings), but only where a pattern or a case test can stand.
let private namedIn (line: string) : string list =
    let pattern = patternOf line

    let inArm union case =
        pattern |> Option.exists (fun p -> (inPattern union case).IsMatch p)

    [ for case in steps do
          if
              (qualifiedStep case).IsMatch line
              || inArm "Transform" case
              || (caseTest case).IsMatch line
          then
              "Transform." + case
      for case in errors do
          if inArm "EvalError" case || (caseTest case).IsMatch line then
              "EvalError." + case ]

/// A source's CODE: block comments, string literals and line comments blanked,
/// lines kept, so a bare step in prose or in a message is not read as one.
let private codeOf (text: string) : string =
    let blank (m: Match) =
        String(m.Value |> Seq.filter (fun c -> c = '\n') |> Array.ofSeq)

    let noBlocks =
        Regex.Replace(text, @"\(\*.*?\*\)", MatchEvaluator blank, RegexOptions.Singleline)

    let noStrings = Regex.Replace(noBlocks, "\"(?:[^\"\\\\\\n]|\\\\.)*\"", "\"\"")
    Regex.Replace(noStrings, @"//[^\n]*", "")

let private opensCompute (text: string) : bool =
    Regex.IsMatch(text, @"^\s*open\s+Fuaran\.Compute\s*$", RegexOptions.Multiline)

/// The steps a source's code names bare, where it opens `Fuaran.Compute`.
let private bareIn (text: string) : string list =
    if opensCompute text then
        let code = codeOf text

        [ for case in steps do
              if (bareStep case).IsMatch code then
                  "Transform." + case ]
    else
        []

/// Every `.fs` under `src/` (build output excluded), relative to the repository
/// root with forward slashes, and every `file: <Union>.<case>` they name.
let private scan () : string list * string list =
    let src = Path.Combine(repoRoot, "src")

    let files =
        Directory.EnumerateFiles(src, "*.fs", SearchOption.AllDirectories)
        |> Seq.map (fun path -> path, Path.GetRelativePath(repoRoot, path).Replace('\\', '/'))
        |> Seq.filter (fun (_, rel) -> not (rel.Contains "/obj/" || rel.Contains "/bin/"))
        |> List.ofSeq

    let named =
        files
        |> List.collect (fun (path, rel) ->
            let text = File.ReadAllText path

            (text.Split '\n' |> Seq.collect namedIn |> List.ofSeq) @ bareIn text
            |> List.distinct
            |> List.map (fun named -> rel + ": " + named))

    files |> List.map snd, named

[<Tests>]
let tests =
    testList
        "no source under src/ names a step of the evaluator's pipeline, or matches a case of its error"
        [ test "the names are read from the package, and include its newest cases" {
              Expect.contains steps "Filter" "the oldest step"
              Expect.contains steps "KMeans" "a step this repository never named"
              Expect.contains errors "UnknownColumn" "the oldest error"
              Expect.contains errors "BootstrapError" "an error this repository never named"
          }

          test "a step is caught however it is named" {
              let caught line expected what =
                  Expect.equal (namedIn line) [ expected ] what

              caught "        | Transform.Filter pred -> []" "Transform.Filter" "an arm, qualified by the union"
              caught "        | Fuaran.Compute.Join(source, _, _) -> x" "Transform.Join" "an arm, by the namespace"
              caught "    | KMeans spec -> spec.GroupBy" "Transform.KMeans" "a bare arm"
              caught "    | Some(Distinct) -> 0" "Transform.Distinct" "nested in a pattern"
              caught "    let step = Fuaran.Compute.Distinct" "Transform.Distinct" "constructed by the namespace"
              caught "    [ Transform.Sort by ]" "Transform.Sort" "constructed by the union"
              caught "    if step.IsKMeans then 1 else 0" "Transform.KMeans" "a case test"
          }

          test "an error case is caught wherever it is matched" {
              let caught line expected what =
                  Expect.equal (namedIn line) [ expected ] what

              caught
                  "        | Fuaran.Compute.FitError _ -> \"FitError\""
                  "EvalError.FitError"
                  "an arm, by the namespace"

              caught "    | UnknownColumn(name, _) -> name" "EvalError.UnknownColumn" "a bare arm"
              caught "    | Error(UnknownColumn _) -> 1" "EvalError.UnknownColumn" "nested in a result"
              caught "    | _, FitError _ -> 2" "EvalError.FitError" "in a tuple pattern"
              caught "    | Error(Fuaran.Compute.JoinError _) -> 3" "EvalError.JoinError" "nested, qualified"
              caught "    | Error(EvalError.TypeError detail) -> detail" "EvalError.TypeError" "nested, by the union"
              caught "    if error.IsKMeansError then 1 else 0" "EvalError.KMeansError" "a case test"
          }

          test "a mention that names no case is not caught" {
              let clean line what = Expect.isEmpty (namedIn line) what

              clean "        Transform.verbName step" "a function of the module"
              clean "        Fuaran.Compute.EvalError.kind error" "a function of the error's module"
              clean "    | Fuaran.Compute.PredictModel.Training source" "a longer name"
              clean "    | QuerySchemaFinding.UnknownColumn(q, _, _, _, _) -> q" "another union's case"
              clean "    | UnknownColumn of query: QueryOrigin * step: int" "this repository's own union's declaration"

              clean
                  "            | None -> Error(Fuaran.Compute.UnresolvedSource name)"
                  "an error constructed, not matched"

              clean "            Error(UnknownColumn(name, []))" "an error constructed on a line of its own"
              clean "        |> List.filter (fun step -> step.Name = name)" "a pipe, which is no arm"
              clean "        || Distinct = x" "a boolean continuation, which is no arm"
              clean "        if store.IsReserved key then" "another type's case test"
          }

          test "a bare step is caught in the code of a file that opens the package, and only there" {
              let opened body =
                  "namespace X\n\nopen Fuaran.Compute\n\n" + body

              Expect.equal
                  (bareIn (opened "let p = [ Distinct; Limit(5, 0) ]\n"))
                  [ "Transform.Distinct"; "Transform.Limit" ]
                  "constructed bare"

              Expect.isEmpty (bareIn "namespace X\n\nlet p = [ Distinct ]\n") "a file that does not open the package"
              Expect.isEmpty (bareIn (opened "// a Distinct step\nlet x = 1\n")) "a line comment"
              Expect.isEmpty (bareIn (opened "(* a Join\n   of two tables *)\nlet x = 1\n")) "a block comment"
              Expect.isEmpty (bareIn (opened "let message = \"a Union of two\"\n")) "a string"
              Expect.isEmpty (bareIn (opened "let x = Transform.verbName step\n")) "a function of the module"

              Expect.isEmpty
                  (bareIn (opened "let windowed = Windowing.Fit\n"))
                  "a longer name, or another module's member"
          }

          test "the scan reads the tree" {
              let files, _ = scan ()
              Expect.isGreaterThan files.Length 10 "every source under src/ is read"
              Expect.contains files "src/Fuaran.Program.Bounded/Schema.fs" "the query-schema check among them"
              Expect.contains files "src/Fuaran.Program.Server/ServerEffect.fs" "and the argument policy"
          }

          test "no source under src/ names one" {
              let _, named = scan ()

              Expect.equal
                  named
                  []
                  "a source names a step of the evaluator package's pipeline or matches an error case: ask the package instead (SchemaWalk.ofTransform, readsOf, peerReadsOf, namesMustMatch; Transform.verbName, sourcesOf; EvalError.kind)"
          } ]
