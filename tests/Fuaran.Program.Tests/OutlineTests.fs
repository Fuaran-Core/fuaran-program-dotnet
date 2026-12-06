/// Phase 2834 — a handler document reads as an OUTLINE (`HandlerWire.outline`,
/// DECISIONS.md D83): each stage, each op walked through the state witness's
/// view in the domain's own words, each branch with both arms and its exit
/// assertion, each guard with what it refuses, a load as a step planned and
/// never performed, and beside every op the reach the policy will be asked
/// about. Pinned here: goldens for the verb witness's handlers and for the
/// archive-report worked example's handler; a document the host would refuse
/// is refused, not outlined; every string the document supplies is rendered
/// as data; and the outline's reach is the argument policy's and the demanded
/// document's, over every in-repository witness that has handlers to read.
module Fuaran.Program.Tests.OutlineTests

open Expecto
open Fuaran.Core
open Fuaran.Program.Runtime
open Fuaran.Program.Bounded
open Fuaran.Program.Server

// ─── the verb's words ───────────────────────────────────────────────────────

/// The verb's descriptions: its own words for what each op does, held to a
/// reach's discipline — no path, no target and no content in them; the reach
/// beside each op names what it touches.
let private describeVerb (op: VerbDomain.FileOp) : string =
    match op with
    | VerbDomain.Read _ -> "read the file into the plan"
    | VerbDomain.Write _ -> "write the file"
    | VerbDomain.Delete _ -> "delete the file"
    | VerbDomain.Publish _ -> "publish to the target"
    | VerbDomain.Retract _ -> "withdraw the publish"
    | VerbDomain.Check(VerbDomain.Exists _) -> "the file exists"
    | VerbDomain.Check(VerbDomain.Missing _) -> "the file does not exist"
    | VerbDomain.Check(VerbDomain.Refused _) -> "refuses, always"
    | VerbDomain.Check(VerbDomain.Raises _) -> "raises its refusal"
    // A flow op is named by Program from its view, and never described.
    | VerbDomain.Branch _
    | VerbDomain.Times _
    | VerbDomain.ForEach _ -> "a flow op"

let private outlineVerb (handler: Handler<Nothing, VerbDomain.FileOp>) : HandlerOutline =
    HandlerWire.outlineOf VerbDomain.witness describeVerb handler

/// Repeat and per-element iteration in the verb, for the goldens.
let private sweep: Handler<Nothing, VerbDomain.FileOp> =
    { Name = "sweep"
      Stages =
        [ Effect(
              ServerEffect.ApplyOps
                  [ VerbDomain.Times(2, [ VerbDomain.Publish "origin" ])
                    VerbDomain.ForEach(
                        [ JStr "a"; JStr "b" ],
                        "n",
                        [ VerbDomain.Write("notes/{n}.md", "x")
                          VerbDomain.Check(VerbDomain.Exists "notes/{n}.md") ]
                    ) ]
          ) ] }

/// The arms that are not op-carrying, in the verb: each states its own reach.
let private reaching: Handler<Nothing, VerbDomain.FileOp> =
    { Name = "reaching"
      Stages =
        [ Effect(ServerEffect.HostCall("mail", JObj [ "to", JStr "ops"; "attempts", JInt 2 ], Some "receipt"))
          Effect(ServerEffect.Notify("audit", JObj [ "body", JStr "a payload, never shown" ]))
          Effect(
              ServerEffect.Report
                  { Code = "stale-index"
                    Severity = "warning"
                    Message = "a message, never shown" }
          )
          Effect(ServerEffect.EmitPatch [ VerbDomain.Write("notes/x.md", "patched") ]) ] }

// ─── the archive-report worked example's handler ────────────────────────────

/// The worked example's vocabulary (`samples/archive-report/Program.fs`),
/// mirrored step for step: the sample is a program of its own and is read
/// here, not referenced. Its codec is declared once (D82), so a step outside
/// the vocabulary is refused at decode; a load is viewed as a load (D79).
module private ArchiveReport =

    [<RequireQualifiedAccess>]
    type Check =
        | ReportLoaded
        | NotDraft
        | ApplyRequested

    [<RequireQualifiedAccess>]
    type Step =
        | Load of path: string
        | Require of Check
        | Test of Check
        | When of Check * whenTrue: Step list * whenFalse: Step list
        | WriteLoaded of path: string
        | Delete of path: string
        | Append of path: string * line: string

    type Model = { Apply: bool; Loaded: string option }

    let private codec: Codec<Step> =
        let check =
            match
                Codec.enum
                    [ "report-loaded", Check.ReportLoaded
                      "not-draft", Check.NotDraft
                      "apply-requested", Check.ApplyRequested ]
            with
            | Ok codec -> codec
            | Error faults -> failwithf "%A" faults

        let path (name: string) =
            Codec.record id |> Codec.field name id Codec.string

        let declared =
            ProgramWire.steps "Step" (fun step ->
                let steps = Codec.list step

                [ Codec.case
                      "Load"
                      (function
                      | Step.Load p -> Some p
                      | _ -> None)
                      Step.Load
                      (path "path")
                  Codec.case
                      "Require"
                      (function
                      | Step.Require c -> Some c
                      | _ -> None)
                      Step.Require
                      (Codec.record id |> Codec.field "check" id check)
                  Codec.case
                      "Test"
                      (function
                      | Step.Test c -> Some c
                      | _ -> None)
                      Step.Test
                      (Codec.record id |> Codec.field "check" id check)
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
                      (path "path")
                  Codec.case
                      "Delete"
                      (function
                      | Step.Delete p -> Some p
                      | _ -> None)
                      Step.Delete
                      (path "path")
                  Codec.case
                      "Append"
                      (function
                      | Step.Append(p, line) -> Some(p, line)
                      | _ -> None)
                      Step.Append
                      (Codec.record (fun p line -> p, line)
                       |> Codec.field "path" fst Codec.string
                       |> Codec.field "line" snd Codec.string) ])

        match declared with
        | Ok codec -> codec
        | Error faults -> failwithf "%A" faults

    let private holds (c: Check) (m: Model) : bool =
        match c, m.Loaded with
        | Check.ApplyRequested, _ -> m.Apply
        | Check.ReportLoaded, loaded -> loaded.IsSome
        | Check.NotDraft, Some text -> not (text.StartsWith "DRAFT")
        | Check.NotDraft, None -> false

    let private apply (step: Step) (m: Model) : Result<Model, string> =
        match step with
        | Step.Load _ -> Ok { m with Loaded = Some "Q3" }
        | Step.Require c
        | Step.Test c -> if holds c m then Ok m else Error "refused:-"
        | Step.When _ -> Error "malformed:-: a branch is planned through its view"
        | Step.WriteLoaded _
        | Step.Delete _
        | Step.Append _ -> Ok m

    let private local (arguments: (string * string) list) : OpReach =
        { Arguments = arguments
          Destination = EffectDestination.Local }

    let witness: ProgramWitness<Model, Step, Unfilled, Unfilled> =
        StateWitness.simple
            { Apply = apply
              Encode = ProgramWire.encodeText codec
              Decode = ProgramWire.decodeText codec }
            (function
            | Step.Load p -> local [ "read", p ]
            | Step.WriteLoaded p -> local [ "write", p ]
            | Step.Delete p -> local [ "delete", p ]
            | Step.Append(p, _) -> local [ "append", p ]
            | Step.Require _
            | Step.Test _
            | Step.When _ -> OpReach.nothing)
            (function
            | Step.Load _ -> OpView.Load
            | Step.Require _
            | Step.Test _ -> OpView.Require
            | Step.When(c, t, f) -> OpView.Choose(Step.Test c, t, f, Some(Step.Test c))
            | Step.WriteLoaded _
            | Step.Delete _
            | Step.Append _ -> OpView.Edit)
            (function
            | Step.WriteLoaded p
            | Step.Delete p
            | Step.Append(p, _) -> Some p
            | _ -> None)
            (fun m -> sprintf "%b|%A" m.Apply m.Loaded)
        |> ProgramWitness.stateOnly

    /// The example's words for its steps. The appended line is the report's
    /// name, a payload, and is not in them.
    let describe (step: Step) : string =
        let check c =
            match c with
            | Check.ReportLoaded -> "a report was loaded"
            | Check.NotDraft -> "the report is not a draft"
            | Check.ApplyRequested -> "apply was requested"

        match step with
        | Step.Load _ -> "the report to archive"
        | Step.Require c
        | Step.Test c -> check c
        | Step.When _ -> "a branch"
        | Step.WriteLoaded _ -> "write the loaded report"
        | Step.Delete _ -> "delete the report"
        | Step.Append _ -> "append the report's name"

    /// The example's handler, as `archiveReport "q3.txt"` builds it.
    let handler: Handler<Nothing, Step> =
        { Name = "archive-report"
          Stages =
            [ Effect(
                  ServerEffect.ApplyOps
                      [ Step.Load "reports/q3.txt"
                        Step.Require Check.ReportLoaded
                        Step.Require Check.NotDraft
                        Step.When(
                            Check.ApplyRequested,
                            [ Step.WriteLoaded "archive/q3.txt"
                              Step.Delete "reports/q3.txt"
                              Step.Append("archive/index.txt", "q3.txt") ],
                            []
                        ) ]
              ) ] }

// ─── a grid handler: a store-bound loop, a value, a literal range ──────────

let private describeGrid (op: GridDomain.CellOp) : string =
    match op with
    | GridDomain.Set _ -> "set the cell"
    | GridDomain.Clear _ -> "clear the cell"
    | GridDomain.Copy _ -> "copy one cell onto another"
    | GridDomain.AppendRow _ -> "append a row"
    | GridDomain.DropRow _ -> "drop the last row"
    | GridDomain.Filled _ -> "the cell is filled"
    | GridDomain.LetValue _
    | GridDomain.WhenFilled _
    | GridDomain.ForEach _
    | GridDomain.ForRange _
    | GridDomain.ForRegion _ -> "a flow op"

let private gridHandler: Handler<Nothing, GridDomain.CellOp> =
    { Name = "totals"
      Stages =
        [ Effect(
              ServerEffect.ApplyOps
                  [ GridDomain.ForRegion("orders", 50, "r", [ GridDomain.Set("{r}c4", "0") ])
                    GridDomain.LetValue(
                        "v",
                        GridDomain.Times(GridDomain.CellValue "r1c3", 2),
                        [ GridDomain.Set("r1c4", "{v}") ]
                    )
                    GridDomain.WhenFilled("r1c1", [ GridDomain.Copy("r1c1", "r1c2") ])
                    GridDomain.ForRange(1, 2, "i", [ GridDomain.Clear "r{i}c5" ]) ]
          ) ] }

// ─── helpers ────────────────────────────────────────────────────────────────

let private lines (text: string) : string list = text.Split '\n' |> List.ofArray

let private refusedAs (expected: string) (result: Result<HandlerOutline, WireRefusal>) (what: string) =
    match result with
    | Error refusal -> Expect.equal refusal.Class expected what
    | Ok outline -> failtestf "%s: outlined, expected a %s refusal:\n%s" what expected (HandlerOutline.render outline)

/// The reach the demanded document states for a handler, as triples.
let private demandedReach (projection: DemandedProjection) =
    match projection.Server with
    | Some tier -> tier.Reach |> List.map (fun r -> r.Capability, r.Argument, r.Name) |> Set.ofList
    | None -> failtest "the walk ran, so the document must carry a server tier"

let private outlineReach (outline: HandlerOutline) =
    HandlerOutline.reach outline
    |> List.map (fun r -> r.Capability, r.Argument, r.Name)
    |> Set.ofList

/// The argument policy's reading of every effect stage, as triples.
let private policyReach (state: StateWitness<'Node, 'Op>) (handler: Handler<'Action, 'Op>) =
    handler.Stages
    |> List.collect (fun stage ->
        match stage with
        | Effect effect ->
            ServerArgumentPolicy.arguments state effect
            |> List.map (fun (a, n) -> ServerEffect.capability effect, a, n)
        | Compute _ -> [])
    |> Set.ofList

/// Collections and values the outline names, beside the demanded document's.
let rec private stored (step: OutlineStep) : (string * int) list =
    match step with
    | OutlineStep.Each(OutlineCollection.Stored(name, ceiling), _, body, _) ->
        (name, ceiling) :: (body |> List.collect stored)
    | OutlineStep.Choose(_, t, f, _, _) -> t @ f |> List.collect stored
    | OutlineStep.Repeat(_, body, _)
    | OutlineStep.Each(_, _, body, _)
    | OutlineStep.Let(_, _, body, _) -> body |> List.collect stored
    | _ -> []

let rec private valuesOf (step: OutlineStep) : string list =
    match step with
    | OutlineStep.Let(_, value, body, _) -> value :: (body |> List.collect valuesOf)
    | OutlineStep.Choose(_, t, f, _, _) -> t @ f |> List.collect valuesOf
    | OutlineStep.Repeat(_, body, _)
    | OutlineStep.Each(_, _, body, _) -> body |> List.collect valuesOf
    | _ -> []

let private opsOf (outline: HandlerOutline) : OutlineStep list =
    outline.Stages
    |> List.collect (fun stage ->
        match stage with
        | OutlineStage.Effect effect -> effect.Ops
        | OutlineStage.Compute -> [])

[<Tests>]
let tests =
    testList
        "Phase 2834 — a handler document reads as an outline"
        [ testList
              "goldens: the verb witness's handlers"
              [ test "archive: two guards, a load, two edits and a publish, each with its reach" {
                    Expect.equal
                        (outlineVerb VerbDomain.Handlers.archive |> HandlerOutline.render |> lines)
                        [ "handler \"archive\""
                          "stage 0: ApplyOps"
                          "  require \"the file exists\" (the effect is refused unless it holds); reaches \"path\" = \"notes/x.md\""
                          "  load \"read the file into the plan\" (into the plan, never performed); reaches \"path\" = \"notes/x.md\", \"destination\" = \"local\""
                          "stage 1: ApplyOps"
                          "  edit \"write the file\"; reaches \"path\" = \"notes/archive/x.md\", \"destination\" = \"local\""
                          "  edit \"delete the file\"; reaches \"path\" = \"notes/x.md\", \"destination\" = \"local\""
                          "stage 2: ApplyOps"
                          "  require \"the file does not exist\" (the effect is refused unless it holds); reaches \"path\" = \"notes/x.md\""
                          "  edit \"publish to the target\"; reaches \"target\" = \"origin\", \"destination\" = \"origin\"" ]
                        "the archive verb's outline"
                }

                test "migrate: a branch renders its condition, both arms and its exit assertion" {
                    Expect.equal
                        (outlineVerb VerbDomain.Handlers.migrate |> HandlerOutline.render |> lines)
                        [ "handler \"migrate\""
                          "stage 0: ApplyOps"
                          "  choose on \"the file exists\"; reaches \"path\" = \"notes/x.md\""
                          "    when it holds:"
                          "      edit \"write the file\"; reaches \"path\" = \"notes/x.md\", \"destination\" = \"local\""
                          "    when it does not hold:"
                          "      edit \"write the file\"; reaches \"path\" = \"notes/x.md\", \"destination\" = \"local\""
                          "      edit \"write the file\"; reaches \"path\" = \"notes/created.marker\", \"destination\" = \"local\""
                          "    then asserts \"the file does not exist\" (holds after the first arm, fails after the second); reaches \"path\" = \"notes/created.marker\""
                          "  edit \"publish to the target\"; reaches \"target\" = \"origin\", \"destination\" = \"origin\"" ]
                        "the migrate verb's outline"
                }

                test "sweep: a repeat renders its count, an Each its collection, placeholder and every element's reach" {
                    Expect.equal
                        (outlineVerb sweep |> HandlerOutline.render |> lines)
                        [ "handler \"sweep\""
                          "stage 0: ApplyOps"
                          "  repeat 2 times; reaches \"count\" = \"2\":"
                          "    edit \"publish to the target\"; reaches \"target\" = \"origin\", \"destination\" = \"origin\""
                          "  for each \"n\" in [\"a\", \"b\"]; over its elements it reaches \"path\" = \"notes/a.md\", \"destination\" = \"local\", \"path\" = \"notes/b.md\":"
                          "    edit \"write the file\"; reaches \"path\" = \"notes/{n}.md\", \"destination\" = \"local\""
                          "    require \"the file exists\" (the effect is refused unless it holds); reaches \"path\" = \"notes/{n}.md\"" ]
                        "the sweep's outline"
                }

                test "the arms that carry no ops state their own reach, and never a payload" {
                    let text = outlineVerb reaching |> HandlerOutline.render

                    Expect.equal
                        (lines text)
                        [ "handler \"reaching\""
                          "stage 0: HostCall, gated as \"host:mail\", landing in \"receipt\"; reaches \"to\" = \"ops\", \"attempts\" = \"2\""
                          "stage 1: Notify; reaches \"channel\" = \"audit\""
                          "stage 2: Report; reaches \"code\" = \"stale-index\", \"severity\" = \"warning\""
                          "stage 3: EmitPatch"
                          "  edit \"write the file\"; reaches \"path\" = \"notes/x.md\", \"destination\" = \"local\"" ]
                        "each arm's outline"

                    Expect.isFalse (text.Contains "payload") "a notification's payload is not shown"
                    Expect.isFalse (text.Contains "message") "a finding's message is not shown"
                    Expect.isFalse (text.Contains "patched") "a write's content is not shown"
                }

                test "the structured form is what the text is written from" {
                    let outline = outlineVerb VerbDomain.Handlers.archive

                    Expect.equal
                        outline
                        { Name = "archive"
                          Stages =
                            [ OutlineStage.Effect
                                  { Kind = "ApplyOps"
                                    Capability = "ApplyOps"
                                    Lands = None
                                    Reach = []
                                    Ops =
                                      [ OutlineStep.Require("the file exists", [ "path", "notes/x.md" ])
                                        OutlineStep.Load(
                                            "read the file into the plan",
                                            [ "path", "notes/x.md"; "destination", "local" ]
                                        ) ] }
                              OutlineStage.Effect
                                  { Kind = "ApplyOps"
                                    Capability = "ApplyOps"
                                    Lands = None
                                    Reach = []
                                    Ops =
                                      [ OutlineStep.Edit(
                                            "write the file",
                                            [ "path", "notes/archive/x.md"; "destination", "local" ]
                                        )
                                        OutlineStep.Edit(
                                            "delete the file",
                                            [ "path", "notes/x.md"; "destination", "local" ]
                                        ) ] }
                              OutlineStage.Effect
                                  { Kind = "ApplyOps"
                                    Capability = "ApplyOps"
                                    Lands = None
                                    Reach = []
                                    Ops =
                                      [ OutlineStep.Require("the file does not exist", [ "path", "notes/x.md" ])
                                        OutlineStep.Edit(
                                            "publish to the target",
                                            [ "target", "origin"; "destination", "origin" ]
                                        ) ] } ] }
                        "one walk, one value"

                    Expect.equal
                        (HandlerOutline.render outline)
                        (HandlerOutline.render (outlineVerb VerbDomain.Handlers.archive))
                        "the same handler reads the same way on every run"
                } ]

          testList
              "the worked example"
              [ test "the archive-report handler outlines as its legacy function reads" {
                    // The legacy function: read the report, refuse when there is
                    // none, refuse a draft, and only when asked to apply, write it
                    // to the archive, delete the original and append its name to
                    // the index.
                    let document =
                        match HandlerWire.encodeHandler ArchiveReport.witness ArchiveReport.handler with
                        | Ok text -> text
                        | Error refusal -> failtestf "encode refused: %A" refusal

                    let outline =
                        match HandlerWire.outline ArchiveReport.witness ArchiveReport.describe document with
                        | Ok outline -> outline
                        | Error refusal -> failtestf "outline refused: %A" refusal

                    Expect.equal
                        (HandlerOutline.render outline |> lines)
                        [ "handler \"archive-report\""
                          "stage 0: ApplyOps"
                          "  load \"the report to archive\" (into the plan, never performed); reaches \"read\" = \"reports/q3.txt\", \"destination\" = \"local\""
                          "  require \"a report was loaded\" (the effect is refused unless it holds)"
                          "  require \"the report is not a draft\" (the effect is refused unless it holds)"
                          "  choose on \"apply was requested\""
                          "    when it holds:"
                          "      edit \"write the loaded report\"; reaches \"write\" = \"archive/q3.txt\", \"destination\" = \"local\""
                          "      edit \"delete the report\"; reaches \"delete\" = \"reports/q3.txt\", \"destination\" = \"local\""
                          "      edit \"append the report's name\"; reaches \"append\" = \"archive/index.txt\", \"destination\" = \"local\""
                          "    when it does not hold:"
                          "      nothing"
                          "    then asserts \"apply was requested\" (holds after the first arm, fails after the second)" ]
                        "load, two guards with their refusals, a branch whose true arm writes, deletes and appends at named paths"

                    Expect.equal
                        outline
                        (HandlerWire.outlineOf ArchiveReport.witness ArchiveReport.describe ArchiveReport.handler)
                        "the document outlines as the handler it decodes to"
                } ]

          testList
              "a document the host would refuse is refused, not outlined"
              [ test "an op outside the domain's vocabulary" {
                    let document =
                        match HandlerWire.encodeHandler VerbDomain.witness VerbDomain.Handlers.archive with
                        | Ok text -> text
                        | Error refusal -> failtestf "encode refused: %A" refusal

                    let read = "{\"$type\":\"Read\",\"path\":\"notes/x.md\"}"
                    Expect.stringContains document read "the probe: the document carries the read"

                    let shell = document.Replace(read, "{\"$type\":\"Shell\",\"command\":\"rm -rf /\"}")

                    Expect.notEqual shell document "the probe: the op was replaced"

                    refusedAs
                        RefusalClass.MalformedReferencedValue
                        (HandlerWire.outline VerbDomain.witness describeVerb shell)
                        "an unknown op"
                }

                test "an unknown effect arm, an undeclared member and a document of another kind" {
                    let document =
                        match HandlerWire.encodeHandler VerbDomain.witness VerbDomain.Handlers.archive with
                        | Ok text -> text
                        | Error refusal -> failtestf "encode refused: %A" refusal

                    refusedAs
                        RefusalClass.UnknownEffectArm
                        (HandlerWire.outline
                            VerbDomain.witness
                            describeVerb
                            (document.Replace("\"ApplyOps\"", "\"Exec\"")))
                        "an unknown effect arm"

                    refusedAs
                        RefusalClass.UndeclaredMember
                        (HandlerWire.outline
                            VerbDomain.witness
                            describeVerb
                            (document.Replace("{\"$type\":\"Handler\",", "{\"$type\":\"Handler\",\"comment\":\"x\",")))
                        "an undeclared member"

                    refusedAs
                        RefusalClass.MissingMember
                        (HandlerWire.outline
                            VerbDomain.witness
                            describeVerb
                            (document.Replace("{\"$type\":\"Handler\",", "{\"$type\":\"Outcome\",")))
                        "a document of another kind"
                } ]

          testList
              "every string off the document is rendered as data"
              [ test "a newline, a quote and a forged step stay inside one quoted value" {
                    let forged = "notes/x.md\"\n  edit \"forged\"; reaches nothing"

                    let handler: Handler<Nothing, VerbDomain.FileOp> =
                        { Name = "evil\nstage 9: Compute"
                          Stages = [ Effect(ServerEffect.ApplyOps [ VerbDomain.Delete forged ]) ] }

                    let text = outlineVerb handler |> HandlerOutline.render

                    Expect.equal
                        (lines text)
                        [ "handler \"evil\\u000astage 9: Compute\""
                          "stage 0: ApplyOps"
                          "  edit \"delete the file\"; reaches \"path\" = \"notes/x.md\\\"\\u000a  edit \\\"forged\\\"; reaches nothing\", \"destination\" = \"local\"" ]
                        "three lines: the name and the path are each one escaped value"
                }

                test "a long string is cut, and says how much was cut" {
                    let long = "notes/" + String.replicate 200 "a"

                    let text =
                        outlineVerb
                            { Name = "long"
                              Stages = [ Effect(ServerEffect.ApplyOps [ VerbDomain.Delete long ]) ] }
                        |> HandlerOutline.render

                    let shown = long.Substring(0, HandlerOutline.MaxShownLength)

                    Expect.stringContains
                        text
                        ("\"path\" = \"" + shown + "\"… (+86 characters)")
                        "the path is cut at the bound, outside the quotes"

                    Expect.isFalse (text.Contains long) "and never shown whole"

                    Expect.equal
                        (HandlerOutline.quoted (String.replicate 119 "a" + "\U0001F600"))
                        ("\"" + String.replicate 119 "a" + "\"… (+2 characters)")
                        "a cut never splits a surrogate pair"

                    Expect.equal
                        (outlineVerb
                            { Name = "long"
                              Stages = [ Effect(ServerEffect.ApplyOps [ VerbDomain.Delete long ]) ] })
                            .Stages
                        [ OutlineStage.Effect
                              { Kind = "ApplyOps"
                                Capability = "ApplyOps"
                                Lands = None
                                Reach = []
                                Ops = [ OutlineStep.Edit("delete the file", [ "path", long; "destination", "local" ]) ] } ]
                        "the structured form keeps the string whole"
                }

                test "a domain's description is data too" {
                    let text =
                        HandlerWire.outlineOf
                            VerbDomain.witness
                            (fun _ -> "x\"\nstage 1: Compute")
                            { Name = "words"
                              Stages = [ Effect(ServerEffect.ApplyOps [ VerbDomain.Publish "origin" ]) ] }
                        |> HandlerOutline.render

                    Expect.equal (lines text |> List.length) 3 "a description cannot add a line"
                    Expect.stringContains text "edit \"x\\\"\\u000astage 1: Compute\"" "it is quoted and escaped"
                } ]

          testList
              "the outline's reach is the policy's and the demanded document's"
              [ let verb = [ VerbDomain.Handlers.archive; VerbDomain.Handlers.migrate; sweep ]

                for handler in verb do
                    test $"verb: {handler.Name}" {
                        let outline = outlineVerb handler
                        let reach = outlineReach outline

                        Expect.isNonEmpty reach "the probe: the handler reaches something"

                        Expect.equal
                            reach
                            (demandedReach (ServerDemanded.ofHandler VerbDomain.witness handler))
                            "the demanded document's reach"

                        Expect.equal
                            reach
                            (policyReach VerbDomain.witness.State handler)
                            "the argument policy's reading"
                    }

                test "verb: the arms that carry no ops, against the policy" {
                    Expect.equal
                        (outlineReach (outlineVerb reaching))
                        (policyReach VerbDomain.witness.State reaching)
                        "a host call's arguments, a channel, a finding's tokens and an op's reach"
                }

                test "the archive-report example" {
                    let outline =
                        HandlerWire.outlineOf ArchiveReport.witness ArchiveReport.describe ArchiveReport.handler

                    Expect.equal
                        (outlineReach outline)
                        (demandedReach (ServerDemanded.ofHandler ArchiveReport.witness ArchiveReport.handler))
                        "the demanded document's reach"

                    Expect.equal
                        (outlineReach outline)
                        (Set.ofList
                            [ "ApplyOps", "read", "reports/q3.txt"
                              "ApplyOps", "write", "archive/q3.txt"
                              "ApplyOps", "delete", "reports/q3.txt"
                              "ApplyOps", "append", "archive/index.txt"
                              "ApplyOps", "destination", "local" ])
                        "the load's read is reach, as an edit's is (D79)"
                }

                test "toy: a compute stage is named and not opened, and the op arm agrees with the document" {
                    let handler: Handler<ToyDomain.ToyAction, ToyDomain.ToyOp> =
                        { Name = "relabel"
                          Stages =
                            [ Compute(ToyDomain.Put("status", Some(JStr "relabelled"), None))
                              Effect(ServerEffect.ApplyOps [ ToyDomain.Relabel("title", "Relabelled") ])
                              Effect(ServerEffect.HostCall("audit", JObj [ "note", JStr "relabel" ], None)) ] }

                    let outline =
                        HandlerWire.outlineOf ToyDomain.witness (fun _ -> "relabel the node") handler

                    Expect.equal
                        (HandlerOutline.render outline |> lines)
                        [ "handler \"relabel\""
                          "stage 0: Compute (an action of the dispatch axis, not outlined)"
                          "stage 1: ApplyOps"
                          "  edit \"relabel the node\"; reaches \"target\" = \"title\""
                          "stage 2: HostCall, gated as \"host:audit\"; reaches \"note\" = \"relabel\"" ]
                        "the toy's outline"

                    Expect.equal
                        (outlineReach outline)
                        (policyReach ToyDomain.witness.State handler)
                        "the argument policy's reading"

                    Expect.equal
                        (outlineReach outline |> Set.filter (fun (c, _, _) -> c = "ApplyOps"))
                        (demandedReach (ServerDemanded.ofHandler ToyDomain.witness handler))
                        "the demanded document's reach: the op arm's, a host call's arguments being no reach of its"
                }

                test "grid: a store-bound loop, a value, a branch and a literal range" {
                    let outline = HandlerWire.outlineOf GridDomain.witness describeGrid gridHandler
                    let demanded = ServerDemanded.ofHandler GridDomain.witness gridHandler

                    Expect.equal (outlineReach outline) (demandedReach demanded) "the demanded document's reach"

                    Expect.equal
                        (outlineReach outline)
                        (policyReach GridDomain.witness.State gridHandler)
                        "the argument policy's reading"

                    Expect.equal
                        (opsOf outline |> List.collect stored)
                        (demanded.Iterations |> List.map (fun i -> i.Collection, i.Ceiling))
                        "the collections it iterates, with their ceilings"

                    Expect.equal
                        (opsOf outline |> List.collect valuesOf)
                        (demanded.Values |> List.map (fun v -> v.Value))
                        "the values it resolves"

                    Expect.equal
                        (HandlerOutline.render outline |> lines)
                        [ "handler \"totals\""
                          "stage 0: ApplyOps"
                          "  for each \"r\" in the collection \"orders\", at most 50:"
                          "    edit \"set the cell\"; reaches \"cell\" = \"{r}c4\", \"destination\" = \"local\""
                          "  let \"v\" be the value \"state:r1c3\" read from the plan; reaches \"cell\" = \"r1c3\":"
                          "    edit \"set the cell\"; reaches \"cell\" = \"r1c4\", \"destination\" = \"local\""
                          "  choose on \"the cell is filled\"; reaches \"cell\" = \"r1c1\""
                          "    when it holds:"
                          "      edit \"copy one cell onto another\"; reaches \"cell\" = \"r1c1\", \"cell\" = \"r1c2\", \"destination\" = \"local\""
                          "    when it does not hold:"
                          "      nothing"
                          "  for each \"i\" in [1, 2]; over its elements it reaches \"cell\" = \"r1c5\", \"destination\" = \"local\", \"cell\" = \"r2c5\":"
                          "    edit \"clear the cell\"; reaches \"cell\" = \"r{i}c5\", \"destination\" = \"local\"" ]
                        "the grid's outline"
                } ] ]

// ═══ Phase 2973 — the outline lists a program's declared invariants ═══════════
//
//  The declaration is the PROGRAM's, handed over beside the program and never
//  on the handler document (D85 §1), so the outline takes it as an argument
//  (`HandlerWire.invariantsOf`) and lists it after the stages
//  (`HandlerOutline.renderWithInvariants`, D92). A condition is opaque at the
//  generic tier (D91): a state form shows its guard as a guard step does, a
//  store form what its expression reads. The goldens above are untouched.

/// The toy with an op-channel guard: a relabel whose label starts with `=` is
/// viewed as one, so a state-form invariant can be declared over it.
let private guardedToy
    : FullWitness<
          ToyDomain.ToyNode,
          ToyDomain.ToyAction,
          ToyDomain.ToyExpr,
          ToyDomain.ToyStore,
          ToyDomain.ToyOp,
          ToyDomain.ToyEffect
       > =
    { ToyDomain.witness with
        State =
            { ToyDomain.witness.State with
                View =
                    fun op ->
                        match op with
                        | ToyDomain.Relabel(_, label) when label.StartsWith "=" -> OpView.Require
                        | _ -> OpView.Edit } }

let private toyHandler: Handler<ToyDomain.ToyAction, ToyDomain.ToyOp> =
    { Name = "relabel"
      Stages = [ Effect(ServerEffect.ApplyOps [ ToyDomain.Relabel("title", "Relabelled") ]) ] }

let private describeToy (op: ToyDomain.ToyOp) : string =
    match op with
    | ToyDomain.Relabel(_, label) when label.StartsWith "=" -> "the node holds the label"
    | ToyDomain.Relabel _ -> "relabel the node"

let private outlined (result: Result<OutlineInvariant list, InvariantDeclarationDefect list>) =
    match result with
    | Ok invariants -> invariants
    | Error defects -> failtestf "the declaration was refused: %A" defects

let private verbInvariants: Invariant<Nothing, VerbDomain.FileOp> list =
    [ { Name = "the index exists"
        Condition = InvariantCondition.OverState(VerbDomain.Check(VerbDomain.Exists "notes/index.md")) }
      { Name = "no lock is left"
        Condition = InvariantCondition.OverState(VerbDomain.Check(VerbDomain.Missing "notes/.lock")) } ]

[<Tests>]
let invariantTests =
    testList
        "Phase 2973 — the outline lists a program's declared invariants"
        [ testList
              "goldens"
              [ test "verb: a handler with two state-form invariants" {
                    let invariants =
                        HandlerWire.invariantsOf VerbDomain.witness describeVerb verbInvariants
                        |> outlined

                    Expect.equal
                        (outlineVerb VerbDomain.Handlers.archive
                         |> HandlerOutline.renderWithInvariants invariants
                         |> lines)
                        [ "handler \"archive\""
                          "stage 0: ApplyOps"
                          "  require \"the file exists\" (the effect is refused unless it holds); reaches \"path\" = \"notes/x.md\""
                          "  load \"read the file into the plan\" (into the plan, never performed); reaches \"path\" = \"notes/x.md\", \"destination\" = \"local\""
                          "stage 1: ApplyOps"
                          "  edit \"write the file\"; reaches \"path\" = \"notes/archive/x.md\", \"destination\" = \"local\""
                          "  edit \"delete the file\"; reaches \"path\" = \"notes/x.md\", \"destination\" = \"local\""
                          "stage 2: ApplyOps"
                          "  require \"the file does not exist\" (the effect is refused unless it holds); reaches \"path\" = \"notes/x.md\""
                          "  edit \"publish to the target\"; reaches \"target\" = \"origin\", \"destination\" = \"origin\""
                          "the program declares 2 invariants, each checked on the initial state and at the boundary of every unit, never inside one:"
                          "  invariant \"the index exists\": over the state, \"the file exists\" holds; reaches \"path\" = \"notes/index.md\""
                          "  invariant \"no lock is left\": over the state, \"the file does not exist\" holds; reaches \"path\" = \"notes/.lock\"" ]
                        "the archive verb's outline, then its program's invariants"
                }

                test "toy: store forms show what they read, and a state form its guard" {
                    let declared: Invariant<ToyDomain.ToyExpr, ToyDomain.ToyOp> list =
                        [ { Name = "status is set"
                            Condition = InvariantCondition.OverStore(ToyDomain.Read "status") }
                          { Name = "always"
                            Condition = InvariantCondition.OverStore(ToyDomain.Const(JBool true)) }
                          { Name = "readout is idle"
                            Condition = InvariantCondition.OverState(ToyDomain.Relabel("readout", "=idle")) } ]

                    let invariants =
                        HandlerWire.invariantsOf guardedToy describeToy declared |> outlined

                    Expect.equal
                        invariants
                        [ { Name = "status is set"
                            Condition = OutlineInvariantCondition.OverStore [ BindingUse.State "status" ] }
                          { Name = "always"
                            Condition = OutlineInvariantCondition.OverStore [] }
                          { Name = "readout is idle"
                            Condition =
                              OutlineInvariantCondition.OverState
                                  { Description = "the node holds the label"
                                    Reach = [ "target", "readout" ] } } ]
                        "the structured form the text is written from"

                    Expect.equal
                        (HandlerWire.outlineOf guardedToy describeToy toyHandler
                         |> HandlerOutline.renderWithInvariants invariants
                         |> lines)
                        [ "handler \"relabel\""
                          "stage 0: ApplyOps"
                          "  edit \"relabel the node\"; reaches \"target\" = \"title\""
                          "the program declares 3 invariants, each checked on the initial state and at the boundary of every unit, never inside one:"
                          "  invariant \"status is set\": over the store, an expression reading the binding \"status\""
                          "  invariant \"always\": over the store, an expression that reads no binding"
                          "  invariant \"readout is idle\": over the state, \"the node holds the label\" holds; reaches \"target\" = \"readout\"" ]
                        "the toy's outline, then its program's invariants"
                }

                test "a program declaring none reads as it read before, byte for byte" {
                    let handlers =
                        [ VerbDomain.Handlers.archive; VerbDomain.Handlers.migrate; sweep; reaching ]

                    for handler in handlers do
                        let outline = outlineVerb handler

                        let none = HandlerWire.invariantsOf VerbDomain.witness describeVerb [] |> outlined

                        Expect.isEmpty none "nothing declared, nothing listed"

                        Expect.equal
                            (HandlerOutline.renderWithInvariants none outline)
                            (HandlerOutline.render outline)
                            (sprintf "%s: unchanged" handler.Name)

                    Expect.equal
                        (HandlerOutline.renderWithInvariants
                            []
                            (HandlerWire.outlineOf GridDomain.witness describeGrid gridHandler))
                        (HandlerOutline.render (HandlerWire.outlineOf GridDomain.witness describeGrid gridHandler))
                        "the grid: unchanged"
                }

                test "one invariant is counted as one" {
                    let invariants =
                        HandlerWire.invariantsOf VerbDomain.witness describeVerb [ List.head verbInvariants ]
                        |> outlined

                    Expect.stringContains
                        (outlineVerb sweep |> HandlerOutline.renderWithInvariants invariants)
                        "\nthe program declares 1 invariant, each"
                        "singular"
                } ]

          testList
              "a declaration the host would refuse is refused, not outlined"
              [ test "the same defects as the host's validation, by position" {
                    let declared: Invariant<ToyDomain.ToyExpr, ToyDomain.ToyOp> list =
                        [ { Name = ""
                            Condition = InvariantCondition.OverStore(ToyDomain.Read "status") }
                          { Name = "an edit"
                            Condition = InvariantCondition.OverState(ToyDomain.Relabel("readout", "idle")) }
                          { Name = "an edit"
                            Condition = InvariantCondition.OverStore(ToyDomain.Read "status") } ]

                    let expected = Invariants.validate guardedToy.State declared

                    Expect.equal
                        expected
                        [ InvariantDeclarationDefect.EmptyName 0
                          InvariantDeclarationDefect.NotAGuard 1
                          InvariantDeclarationDefect.RepeatedName(2, 1) ]
                        "the probe: the declaration is defective three ways"

                    Expect.equal
                        (HandlerWire.invariantsOf guardedToy describeToy declared)
                        (Error expected)
                        "refused with the host's defects"
                } ]

          testList
              "every string of a declaration is rendered as data"
              [ test "a hostile name, description and binding key stay inside one quoted value each" {
                    let forged =
                        "x\"\n  invariant \"forged\": over the store, an expression that reads no binding"

                    let declared: Invariant<ToyDomain.ToyExpr, ToyDomain.ToyOp> list =
                        [ { Name = forged
                            Condition = InvariantCondition.OverStore(ToyDomain.Read forged) }
                          { Name = "evil\nstage 9: Compute"
                            Condition = InvariantCondition.OverState(ToyDomain.Relabel(forged, "=idle")) } ]

                    let invariants =
                        HandlerWire.invariantsOf guardedToy (fun _ -> "y\"\nhandler \"other\"") declared
                        |> outlined

                    let text =
                        HandlerWire.outlineOf guardedToy describeToy toyHandler
                        |> HandlerOutline.renderWithInvariants invariants

                    let escaped =
                        "\"x\\\"\\u000a  invariant \\\"forged\\\": over the store, an expression that reads no binding\""

                    Expect.equal
                        (lines text)
                        [ "handler \"relabel\""
                          "stage 0: ApplyOps"
                          "  edit \"relabel the node\"; reaches \"target\" = \"title\""
                          "the program declares 2 invariants, each checked on the initial state and at the boundary of every unit, never inside one:"
                          "  invariant "
                          + escaped
                          + ": over the store, an expression reading the binding "
                          + escaped
                          "  invariant \"evil\\u000astage 9: Compute\": over the state, \"y\\\"\\u000ahandler \\\"other\\\"\" holds; reaches \"target\" = "
                          + escaped ]
                        "five lines: every hostile string is one escaped value"
                }

                test "a long name is cut, and says how much was cut" {
                    let long = String.replicate 200 "n"

                    let invariants =
                        HandlerWire.invariantsOf
                            guardedToy
                            describeToy
                            [ { Name = long
                                Condition = InvariantCondition.OverStore(ToyDomain.Read "status") } ]
                        |> outlined

                    let text =
                        HandlerWire.outlineOf guardedToy describeToy toyHandler
                        |> HandlerOutline.renderWithInvariants invariants

                    Expect.stringContains
                        text
                        ("  invariant \""
                         + long.Substring(0, HandlerOutline.MaxShownLength)
                         + "\"… (+80 characters): over the store")
                        "the name is cut at the bound, outside the quotes"

                    Expect.isFalse (text.Contains long) "and never shown whole"
                    Expect.equal (List.head invariants).Name long "the structured form keeps the name whole"
                } ] ]
