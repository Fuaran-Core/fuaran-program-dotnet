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

/// The step vocabulary's wire form, declared ONCE on Core's `Codec` combinators
/// (D82): each case is its `$type` tag and its named members, and the writer and
/// the strict reader both come from the declaration, so they cannot disagree.
/// A check is a closed name (`Codec.enum`); a branch nests its arms as steps.
module StepWire =
    let private unwrap (declared: Result<Codec<'T>, CodecDeclarationFault list>) : Codec<'T> =
        match declared with
        | Ok codec -> codec
        | Error faults -> failwith (faults |> List.map CodecDeclarationFault.describe |> String.concat "; ")

    let check: Codec<Check> =
        Codec.enum [ for c in Check.all -> Check.name c, c ] |> unwrap

    let private path: CodecFields<string, string> =
        Codec.record id |> Codec.field "path" id Codec.string

    let private aCheck: CodecFields<Check, Check> =
        Codec.record id |> Codec.field "check" id check

    let codec: Codec<Step> =
        ProgramWire.steps "Step" (fun step ->
            let steps = Codec.list step

            [ Codec.case
                  "Load"
                  (function
                  | Step.Load p -> Some p
                  | _ -> None)
                  Step.Load
                  path
              Codec.case
                  "Require"
                  (function
                  | Step.Require c -> Some c
                  | _ -> None)
                  Step.Require
                  aCheck
              Codec.case
                  "Test"
                  (function
                  | Step.Test c -> Some c
                  | _ -> None)
                  Step.Test
                  aCheck
              Codec.case
                  "When"
                  (function
                  | Step.When(c, t, f) -> Some(c, t, f)
                  | _ -> None)
                  Step.When
                  (Codec.record (fun c t f -> c, t, f)
                   |> Codec.field "check" (fun (c, _, _) -> c) check
                   |> Codec.field "then" (fun (_, t, _) -> t) steps
                   |> Codec.field "else" (fun (_, _, f) -> f) steps)
              Codec.case
                  "WriteLoaded"
                  (function
                  | Step.WriteLoaded p -> Some p
                  | _ -> None)
                  Step.WriteLoaded
                  path
              Codec.case
                  "Delete"
                  (function
                  | Step.Delete p -> Some p
                  | _ -> None)
                  Step.Delete
                  path
              Codec.case
                  "Append"
                  (function
                  | Step.Append(p, line) -> Some(p, line)
                  | _ -> None)
                  Step.Append
                  (Codec.record (fun p line -> p, line)
                   |> Codec.field "path" fst Codec.string
                   |> Codec.field "line" snd Codec.string) ])
        |> unwrap

    let render (step: Step) : string = ProgramWire.encodeText codec step

    let parse (text: string) : Result<Step, string> = ProgramWire.decodeText codec text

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
          Destination = Some "local" }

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
        // The load moves the PLAN and reaches nothing a performer does (D79):
        // planned as an edit, never staged, so no performer is handed it.
        | Step.Load _ -> OpView.Load
        | Step.WriteLoaded _
        | Step.Delete _
        | Step.Append _ -> OpView.Edit

    /// The state-only short form (D81): `Diff`, `Substitute` and
    /// `Placeholders` are its defaults. `Undo` keeps the default class,
    /// `OneWay`, and only states this vocabulary's own reason.
    let create (read: string -> string option) : ArchiveWitness =
        let state =
            StateWitness.simple
                { Apply = Model.apply read
                  Encode = StepWire.render
                  Decode = StepWire.parse }
                reach
                view
                (function
                | Step.WriteLoaded p
                | Step.Delete p
                | Step.Append(p, _) -> Some p
                | _ -> None)
                (fun m ->
                    Canonical.write
                        Rendering.CrossHost
                        (JObj
                            [ "apply", JBool m.Apply
                              "loaded", JArr(m.Loaded |> Option.map JStr |> Option.toList) ]))

        ProgramWitness.stateOnly
            { state with
                Undo = fun _ -> UndoClass.OneWay "no step of this vocabulary restores a file" }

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

/// The deployer's policy: default deny, `ApplyOps` admitted, and bounded to
/// exactly these paths through Core's `PolicyGate` seam, with the canonical
/// policy document attached by value.
let policyFor (name: string) : ServerEffectRegistry =
    let allowed =
        Map.ofList
            [ "read", [ "reports/" + name ]
              "write", [ "archive/" + name ]
              "delete", [ "reports/" + name ]
              "append", [ "archive/index.txt" ]
              ServerEffectInvocation.DestinationArgument, [ "local" ] ]

    let gate: PolicyGate<ServerGateContext, string, ServerEffectInvocation> =
        PolicyGate.ignoringContext "archive-report-policy" (fun _ inv ->
            let violation =
                [ "read"
                  "write"
                  "delete"
                  "append"
                  ServerEffectInvocation.DestinationArgument ]
                |> List.tryFind (fun arg ->
                    let permitted = Map.find arg allowed

                    inv.Pairs
                    |> List.exists (fun (k, v) -> k = arg && not (List.contains v permitted)))

            match violation with
            | Some arg -> PolicyDecision.deny ("argument-not-allowed:" + arg)
            | None -> PolicyDecision.Allow)

    let policyDoc =
        JObj
            [ "actions",
              JArr
                  [ JObj
                        [ "actionId", JStr "ApplyOps"
                          "allowLists",
                          JObj(
                              allowed
                              |> Map.toList
                              |> List.sortBy fst
                              |> List.map (fun (k, vs) -> k, JArr(vs |> List.map JStr))
                          ) ] ]
              "formatVersion", JInt 1
              "policyId", JStr "archive-report-policy" ]

    ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.withGate (fun capability -> capability = "ApplyOps")
    |> ServerEffectRegistry.withPolicyGate gate
    |> ServerEffectRegistry.withPolicyDocument policyDoc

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
        ServerDemanded.withPolicy (policyFor name) (ServerDemanded.ofHandler witness handler)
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
        document.Replace(
            "{\"$type\":\"Delete\",\"path\":\"reports/q3.txt\"}",
            "{\"$type\":\"Delete\",\"path\":\"archive/index.txt\"}"
        )

    printfn "  differs from the original: %b" (tampered <> document)
    let before = snapshot tamperedRoot
    receive tamperedRoot name true tampered |> ignore
    printfn "  files unchanged: %b" (before = snapshot tamperedRoot)

    printfn "== H. a document outside the vocabulary"

    receive
        tamperedRoot
        name
        true
        (document.Replace(
            "{\"$type\":\"Delete\",\"path\":\"reports/q3.txt\"}",
            "{\"$type\":\"Shell\",\"command\":\"rm -rf /\"}"
        ))
    |> ignore

    0
