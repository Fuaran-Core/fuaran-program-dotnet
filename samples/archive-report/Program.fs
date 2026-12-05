module ArchiveExample

open System
open System.IO
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Runtime
open Fuaran.Program.Server

// ═══ 1. THE LEGACY CODE ═════════════════════════════════════════════════════

/// Archive a finished report: copy it to archive/, delete the original, add it to the index.
let archiveReportLegacy (root: string) (name: string) (apply: bool) : int =
    let src = Path.Combine(root, "reports", name)

    if not (File.Exists src) then
        eprintfn "archive: no report named %s" name
        1
    else
        let text = File.ReadAllText src

        if text.StartsWith "DRAFT" then
            eprintfn "archive: %s is still a draft" name
            1
        elif not apply then
            printfn "archive: would archive %s (dry run)" name
            2
        else
            File.WriteAllText(Path.Combine(root, "archive", name), text)
            File.Delete src
            File.AppendAllText(Path.Combine(root, "archive", "index.txt"), name + "\n")
            0

// ═══ 2. THE SAME LOGIC AS A PROGRAM ═════════════════════════════════════════

/// What a guard or a branch can ask. Closed.
[<RequireQualifiedAccess>]
type Check =
    | ReportLoaded
    | NotDraft
    | ApplyRequested

/// The step vocabulary. Closed: every case names its target by a typed argument.
[<RequireQualifiedAccess>]
type Step =
    | Load of path: string
    | Require of Check
    | Test of Check
    | When of Check * whenTrue: Step list * whenFalse: Step list
    | WriteLoaded of path: string
    | Delete of path: string
    | Append of path: string * line: string

/// The state a plan threads: the invocation's argument and what the load read.
type Model = { Apply: bool; Loaded: string option }

module Check =
    let name (c: Check) =
        match c with
        | Check.ReportLoaded -> "report-loaded"
        | Check.NotDraft -> "not-draft"
        | Check.ApplyRequested -> "apply-requested"

    let all = [ Check.ReportLoaded; Check.NotDraft; Check.ApplyRequested ]

    let holds (c: Check) (m: Model) : bool =
        match c, m.Loaded with
        | Check.ApplyRequested, _ -> m.Apply
        | Check.ReportLoaded, loaded -> loaded.IsSome
        | Check.NotDraft, Some text -> not (text.StartsWith "DRAFT")
        | Check.NotDraft, None -> false

module Codec =
    let rec encode (step: Step) : JVal =
        match step with
        | Step.Load p -> JObj [ "load", JStr p ]
        | Step.Require c -> JObj [ "require", JStr(Check.name c) ]
        | Step.Test c -> JObj [ "test", JStr(Check.name c) ]
        | Step.When(c, t, f) ->
            JObj
                [ "when", JStr(Check.name c)
                  "then", JArr(List.map encode t)
                  "else", JArr(List.map encode f) ]
        | Step.WriteLoaded p -> JObj [ "writeLoaded", JStr p ]
        | Step.Delete p -> JObj [ "delete", JStr p ]
        | Step.Append(p, line) -> JObj [ "append", JStr p; "line", JStr line ]

    let private check (text: string) : Result<Check, string> =
        match Check.all |> List.tryFind (fun c -> Check.name c = text) with
        | Some c -> Ok c
        | None -> Error(sprintf "unknown check '%s'" text)

    let private all (items: Result<'a, string> list) : Result<'a list, string> =
        List.foldBack
            (fun item acc ->
                match item, acc with
                | Ok x, Ok xs -> Ok(x :: xs)
                | Error e, _ -> Error e
                | _, Error e -> Error e)
            items
            (Ok [])

    let rec decode (v: JVal) : Result<Step, string> =
        match v with
        | JObj [ "load", JStr p ] -> Ok(Step.Load p)
        | JObj [ "require", JStr c ] -> check c |> Result.map Step.Require
        | JObj [ "test", JStr c ] -> check c |> Result.map Step.Test
        | JObj [ "when", JStr c; "then", JArr t; "else", JArr f ]
        | JObj [ "else", JArr f; "then", JArr t; "when", JStr c ] ->
            check c
            |> Result.bind (fun c ->
                all (List.map decode t)
                |> Result.bind (fun t -> all (List.map decode f) |> Result.map (fun f -> Step.When(c, t, f))))
        | JObj [ "writeLoaded", JStr p ] -> Ok(Step.WriteLoaded p)
        | JObj [ "delete", JStr p ] -> Ok(Step.Delete p)
        | JObj [ "append", JStr p; "line", JStr line ] -> Ok(Step.Append(p, line))
        | _ -> Error "not a step of this vocabulary"

    let render (step: Step) : string =
        Canonical.write Rendering.CrossHost (encode step)

    let parse (text: string) : Result<Step, string> = Json.parse text |> Result.bind decode

module Model =
    /// One step applied to the plan. `read` is the one world read planning makes.
    let apply (read: string -> string option) (step: Step) (m: Model) : Result<Model, string> =
        match step with
        | Step.Load p -> Ok { m with Loaded = read p }
        | Step.Require c
        | Step.Test c ->
            if Check.holds c m then
                Ok m
            else
                Error("refused: " + Check.name c)
        | Step.When _ -> Error "malformed: a branch is planned through its view"
        | Step.WriteLoaded _ when m.Loaded.IsNone -> Error "malformed: write before load"
        | Step.WriteLoaded _
        | Step.Delete _
        | Step.Append _ -> Ok m

type ArchiveWitness = ProgramWitness<Model, Step, Unfilled, Unfilled>

module Witness =
    let private local (arguments: (string * string) list) : OpReach =
        { Arguments = arguments
          Destination = EffectDestination.Local }

    /// What each step can touch, read statically off the step.
    let reach (step: Step) : OpReach =
        match step with
        | Step.Load p -> local [ "read", p ]
        | Step.WriteLoaded p -> local [ "write", p ]
        | Step.Delete p -> local [ "delete", p ]
        | Step.Append(p, _) -> local [ "append", p ]
        | Step.Require _
        | Step.Test _
        | Step.When _ -> OpReach.nothing

    /// What each step IS to the interpreter.
    let view (step: Step) : OpView<Model, Step> =
        match step with
        | Step.Require _
        | Step.Test _ -> OpView.Require
        | Step.When(c, t, f) -> OpView.Choose(Step.Test c, t, f, Some(Step.Test c))
        | _ -> OpView.Edit

    let create (read: string -> string option) : ArchiveWitness =
        { State =
            { Stream =
                { Apply = Model.apply read
                  Encode = Codec.render
                  Decode = Codec.parse }
              Reach = reach
              AbsoluteTarget =
                function
                | Step.WriteLoaded p
                | Step.Delete p
                | Step.Append(p, _) -> Some p
                | _ -> None
              Canonical =
                fun m ->
                    Canonical.write
                        Rendering.CrossHost
                        (JObj
                            [ "apply", JBool m.Apply
                              "loaded", JArr(m.Loaded |> Option.map JStr |> Option.toList) ])
              Diff = fun _ _ -> []
              View = view
              Undo = fun _ -> UndoClass.OneWay "no step of this vocabulary restores a file"
              Substitute = fun _ _ step -> step
              Placeholders = fun _ -> [] }
          Walk = Unfilled
          Dispatch = Unfilled }

/// The program: one handler, built for one report.
let archiveReport (name: string) : Handler<Nothing, Step> =
    let src = "reports/" + name
    let dst = "archive/" + name

    { Name = "archive-report"
      Stages =
        [ HandlerStage.Effect(
              ServerEffect.ApplyOps
                  [ Step.Load src
                    Step.Require Check.ReportLoaded
                    Step.Require Check.NotDraft
                    Step.When(
                        Check.ApplyRequested,
                        [ Step.WriteLoaded dst
                          Step.Delete src
                          Step.Append("archive/index.txt", name) ],
                        []
                    ) ]
          ) ] }

// ═══ 3. THE RECEIVING HOST ══════════════════════════════════════════════════

/// The deployer's policy: default deny, `ApplyOps` admitted, and bounded to exactly these paths.
let policyFor (name: string) : ServerEffectRegistry =
    ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.withGate (fun capability -> capability = "ApplyOps")
    |> ServerEffectRegistry.constrain
        "ApplyOps"
        [ ServerConstraintClause.AllowList("read", [ "reports/" + name ])
          ServerConstraintClause.AllowList("write", [ "archive/" + name ])
          ServerConstraintClause.AllowList("delete", [ "reports/" + name ])
          ServerConstraintClause.AllowList("append", [ "archive/index.txt" ])
          ServerConstraintClause.AllowList(ServerArgumentPolicy.DestinationArgument, [ "local" ]) ]

/// The performer: the only code that touches the disk. Handed the planned state and one step.
let performer (root: string) (log: string -> unit) (state: Model) (step: Step) : Result<OpReceipt, string> =
    let at (p: string) = Path.Combine(root, p)

    match step, state.Loaded with
    | Step.WriteLoaded p, Some text ->
        File.WriteAllText(at p, text)
        log (sprintf "WRITE   %s (%d bytes)" p (Text.Encoding.UTF8.GetByteCount text))
        Ok(OpReceipt.ofWrites [ WriteReceipt.ofText p text ])
    | Step.Delete p, _ ->
        File.Delete(at p)
        log (sprintf "DELETE  %s" p)
        Ok(OpReceipt.ofWrites [ WriteReceipt.deleted p ])
    | Step.Append(p, line), _ ->
        File.AppendAllText(at p, line + "\n")
        log (sprintf "APPEND  %s += %s" p line)
        Ok(OpReceipt.ofWrites [ WriteReceipt.appendedText p (line + "\n") ])
    | Step.Load _, _ -> Ok OpReceipt.none
    | other, _ -> Error(sprintf "nothing to perform for %A" other)

let noSources (name: string) : Result<Table, Fuaran.Compute.EvalError> =
    Error(Fuaran.Compute.UnresolvedSource name)

/// Decode a received document, then plan and perform it under the policy.
let receive (root: string) (name: string) (apply: bool) (document: string) =
    let read (p: string) =
        let full = Path.Combine(root, p)

        if File.Exists full then
            Some(File.ReadAllText full)
        else
            None

    let witness = Witness.create read
    let acts = Collections.Generic.List<string>()

    match HandlerWire.decodeHandler witness document with
    | Error refusal ->
        printfn "  decode REFUSED: %A" refusal
        None
    | Ok handler ->
        let outcome =
            Handler.runWith
                witness
                (policyFor name)
                (OpPerformance.performedBy (performer root acts.Add))
                noSources
                "archive"
                handler
                { Tree = { Apply = apply; Loaded = None }
                  Bindings = () }

        printfn "  committed   %b" outcome.Committed
        printfn "  flow        %A" outcome.Flow
        printfn "  performed   %A" outcome.Performed
        printfn "  diagnostics %A" outcome.Diagnostics

        for a in acts do
            printfn "  act         %s" a

        for r in outcome.Receipts do
            printfn "  receipt     %s" (Canonical.write Rendering.CrossHost (OpReceipt.encode r))

        Some outcome

// ═══ 4. THE RUN ═════════════════════════════════════════════════════════════

let seed (root: string) (reportText: string) =
    if Directory.Exists root then
        Directory.Delete(root, true)

    Directory.CreateDirectory(Path.Combine(root, "reports")) |> ignore
    Directory.CreateDirectory(Path.Combine(root, "archive")) |> ignore
    File.WriteAllText(Path.Combine(root, "reports", "q3.txt"), reportText)
    File.WriteAllText(Path.Combine(root, "archive", "index.txt"), "q1.txt\nq2.txt\n")

let snapshot (root: string) : (string * string) list =
    Directory.GetFiles(root, "*", SearchOption.AllDirectories)
    |> Array.map (fun f -> Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText f)
    |> Array.sortBy fst
    |> List.ofArray

let pretty (json: string) : string =
    use doc = Text.Json.JsonDocument.Parse json

    Text.Json.JsonSerializer.Serialize(
        doc.RootElement,
        Text.Json.JsonSerializerOptions(
            WriteIndented = true,
            Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        )
    )

[<EntryPoint>]
let main _ =
    let work = Path.Combine(Path.GetTempPath(), "archive-example-run")
    let finished = "Q3 revenue was 4.2m.\n"
    let name = "q3.txt"
    let witness = Witness.create (fun _ -> None)
    let handler = archiveReport name

    printfn "== A. legacy, --apply"
    let legacyRoot = Path.Combine(work, "legacy")
    seed legacyRoot finished
    printfn "  exit %d" (archiveReportLegacy legacyRoot name true)

    printfn "== B. the handler document (canonical bytes, then indented)"

    let document =
        match HandlerWire.encodeHandler witness handler with
        | Ok text -> text
        | Error refusal -> failwithf "encode refused: %A" refusal

    printfn "%s" document
    printfn "%s" (pretty document)
    printfn "  bytes %d" (Text.Encoding.UTF8.GetByteCount document)

    printfn "== C. the demanded document, with the policy joined on"

    let demanded =
        ServerDemanded.withConstraints (policyFor name) (ServerDemanded.ofHandler witness handler)
        |> Demanded.encode

    printfn "%s" (pretty demanded)

    printfn "== D. received and run, apply = true"
    let programRoot = Path.Combine(work, "program")
    seed programRoot finished
    receive programRoot name true document |> ignore
    printfn "  same files as legacy: %b" (snapshot legacyRoot = snapshot programRoot)

    for (path, text) in snapshot programRoot do
        printfn "  file        %s = %s" path (text.Replace("\n", "\\n"))

    printfn "== E. received and run, apply = false (dry run)"
    let dryRoot = Path.Combine(work, "dry")
    seed dryRoot finished
    let before = snapshot dryRoot
    receive dryRoot name false document |> ignore
    printfn "  files unchanged: %b" (before = snapshot dryRoot)

    printfn "== F. received and run against a DRAFT report"
    let draftRoot = Path.Combine(work, "draft")
    seed draftRoot "DRAFT Q3 revenue was 4.2m.\n"
    let before = snapshot draftRoot
    receive draftRoot name true document |> ignore
    printfn "  files unchanged: %b" (before = snapshot draftRoot)

    printfn "== G. a tampered document: the delete now names another file"
    let tamperedRoot = Path.Combine(work, "tampered")
    seed tamperedRoot finished

    let tampered =
        document.Replace("{\"delete\":\"reports/q3.txt\"}", "{\"delete\":\"archive/index.txt\"}")

    printfn "  differs from the original: %b" (tampered <> document)
    let before = snapshot tamperedRoot
    receive tamperedRoot name true tampered |> ignore
    printfn "  files unchanged: %b" (before = snapshot tamperedRoot)

    printfn "== H. a document outside the vocabulary"

    receive tamperedRoot name true (document.Replace("{\"delete\":\"reports/q3.txt\"}", "{\"shell\":\"rm -rf /\"}"))
    |> ignore

    0
