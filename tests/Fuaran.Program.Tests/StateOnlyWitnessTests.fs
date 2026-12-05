/// Phase 2831 — a state-only witness is built from five members, and the four
/// a domain with nothing to say leaves vacuous have a STATED default
/// (`StateWitness.simple`, `ProgramWitness.stateOnly`). A witness built that
/// way plans, performs and encodes a handler; its undo posture reads one-way,
/// never reversible; it behaves as the same witness filled by hand; and what
/// it does with an `Each` is what the defaults say, pinned here: no
/// placeholder is read, so the identity substitution leaves the body as
/// written.
module Fuaran.Program.Tests.StateOnlyWitnessTests

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Program.Runtime
open Fuaran.Program.Bounded
open Fuaran.Program.Server

// ─── a small domain: an append-only log of notes ────────────────────────────

type Notes = string list

type NoteOp =
    | Note of string
    | NoteEach of elements: string list * body: NoteOp list

let private encodeOp (op: NoteOp) : string =
    let rec json op =
        match op with
        | Note text -> JObj [ "note", JStr text ]
        | NoteEach(elements, body) ->
            JObj [ "each", JArr(elements |> List.map JStr); "body", JArr(body |> List.map json) ]

    Canonical.write Rendering.CrossHost (json op)

let private decodeOp (text: string) : Result<NoteOp, string> =
    let rec op value =
        match value with
        | JObj [ "note", JStr text ] -> Ok(Note text)
        | JObj [ "each", JArr elements; "body", JArr body ] ->
            let texts =
                elements
                |> List.choose (function
                    | JStr s -> Some s
                    | _ -> None)

            let ops = body |> List.map op

            match
                ops
                |> List.tryPick (function
                    | Error e -> Some e
                    | Ok _ -> None)
            with
            | Some e -> Error e
            | None -> Ok(NoteEach(texts, ops |> List.choose Result.toOption))
        | other -> Error(sprintf "not a note op: %A" other)

    match Json.parse text with
    | Ok value -> op value
    | Error e -> Error(sprintf "%A" e)

let private apply (op: NoteOp) (notes: Notes) : Result<Notes, string> =
    match op with
    | Note text -> Ok(notes @ [ text ])
    | NoteEach _ -> Error "a flow op reached apply"

let private reach (op: NoteOp) : OpReach =
    match op with
    | Note text ->
        { Arguments = [ "note", text ]
          Destination = EffectDestination.Local }
    | NoteEach _ -> OpReach.nothing

let private view (op: NoteOp) : OpView<Notes, NoteOp> =
    match op with
    | Note _ -> OpView.Edit
    | NoteEach(elements, body) -> OpView.Each(Collection.Literal(elements |> List.map JStr), "p", body)

let private canonical (notes: Notes) : string =
    Canonical.write Rendering.CrossHost (JArr(notes |> List.map JStr))

let private stream: StreamWitness<NoteOp, Notes, string> =
    { Apply = apply
      Encode = encodeOp
      Decode = decodeOp }

/// The short form: five members said, four defaulted.
let private shortForm: ProgramWitness<Notes, NoteOp, Unfilled, Unfilled> =
    StateWitness.simple stream reach view (fun _ -> None) canonical
    |> ProgramWitness.stateOnly

/// The same witness, every member written out.
let private handFilled: ProgramWitness<Notes, NoteOp, Unfilled, Unfilled> =
    { State =
        { Stream = stream
          Reach = reach
          AbsoluteTarget = fun _ -> None
          Canonical = canonical
          Diff = fun _ _ -> []
          View = view
          Undo = fun _ -> UndoClass.OneWay "this witness states no inverse for its ops"
          Substitute = fun _ _ op -> op
          Placeholders = fun _ -> [] }
      Walk = Unfilled
      Dispatch = Unfilled }

let private registry: ServerEffectRegistry =
    ServerEffectRegistry.permissive ServerEffectRegistry.denyAll

let private handler (ops: NoteOp list) : Handler<Nothing, NoteOp> =
    { Name = "notes"
      Stages = [ Effect(ServerEffect.ApplyOps ops) ] }

let private run (witness: ProgramWitness<Notes, NoteOp, Unfilled, Unfilled>) (ops: NoteOp list) =
    let performed = System.Collections.Generic.List<NoteOp>()

    let outcome =
        Handler.runWith
            witness
            registry
            (OpPerformance.performedWithDetail (fun _ op ->
                performed.Add op
                Ok(JObj [ "noted", JStr(encodeOp op) ])))
            DataFrame.noResolve
            "notes"
            (handler ops)
            { Tree = [ "first" ]; Bindings = () }

    outcome, List.ofSeq performed

[<Tests>]
let tests =
    testList
        "Phase 2831 — a state-only witness built from its short form"
        [ test "it plans, performs and encodes a handler" {
              let ops = [ Note "a"; Note "b" ]
              let outcome, performed = run shortForm ops
              Expect.isTrue outcome.Committed "the handler committed"
              Expect.equal outcome.Store.Tree [ "first"; "a"; "b" ] "the plan applied both ops to the state"
              Expect.equal performed ops "the performer was handed both, in order"

              let encoded =
                  match HandlerWire.encodeHandler shortForm (handler ops) with
                  | Ok document -> document
                  | Error refusal -> failtestf "does not encode: %A" refusal

              Expect.equal
                  (HandlerWire.decodeHandler shortForm encoded)
                  (Ok(handler ops))
                  "the document decodes to the handler"
          }

          test "its undo posture is one-way, with the stage named, and never reversible" {
              let h = handler [ Note "a" ]

              Expect.equal
                  (Undo.posture QueryPosture.PureRead shortForm h)
                  UndoVerdict.OneWay
                  "a witness that stated no inverse promises no restore"

              Expect.equal
                  (Undo.reasons QueryPosture.PureRead shortForm h)
                  [ { UndoReason.Stage = 0
                      Defect = UndoDefect.OneWayOp } ]
                  "the one-way op's stage is named"

              match shortForm.State.Undo(Note "a") with
              | UndoClass.OneWay reason -> Expect.isNotEmpty reason "the default carries a stated reason"
              | other ->
                  failtestf "the default must be one-way, got a reversible or compensating class: %A" other.GetType
          }

          test "the vacuous members are the safe answer: no diff, identity substitution, no placeholders" {
              let state = shortForm.State
              Expect.isEmpty (state.Diff [ "a" ] [ "b" ]) "Diff offers no ops"
              Expect.equal (state.Substitute "p" (JStr "x") (Note "{p}")) (Note "{p}") "Substitute is the identity"
              Expect.isEmpty (state.Placeholders(Note "{p}")) "no op reads a placeholder"
          }

          test
              "an Each over it reads no placeholder: scope is clean and the identity lowering leaves the body as written" {
              // Sharpened from the shard's "an Each over it is refused at
              // validation": with no placeholder declared there is no read for
              // the scope check to refuse, so the Each is admitted and each
              // element lowers to the body unsubstituted.
              let each = NoteEach([ "x"; "y" ], [ Note "{p}" ])
              Expect.isEmpty (StateWitness.scopeDefects shortForm.State [ each ]) "no read, no scope defect"

              Expect.equal
                  (StateWitness.lowered shortForm.State [ JStr "x"; JStr "y" ] "p" [ Note "{p}" ])
                  [ Note "{p}"; Note "{p}" ]
                  "the element never reaches the operand"

              let outcome, _ = run shortForm [ each ]
              Expect.equal outcome.Store.Tree [ "first"; "{p}"; "{p}" ] "the literal text was planned, once per element"
          }

          test "a witness written with the short form behaves as its hand-filled form" {
              let probes =
                  [ Note "a"
                    Note "{p}"
                    NoteEach([ "x" ], [ Note "{p}" ])
                    NoteEach([ "x"; "y" ], [ Note "a"; Note "b" ]) ]

              let tagOf (undo: UndoClass<Notes, NoteOp>) =
                  match undo with
                  | UndoClass.Inverse _ -> "inverse"
                  | UndoClass.Compensate _ -> "compensate"
                  | UndoClass.OneWay reason -> "one-way:" + reason

              for probe in probes do
                  let a, b = shortForm.State, handFilled.State
                  Expect.equal (a.Reach probe) (b.Reach probe) "reach"
                  Expect.equal (a.AbsoluteTarget probe) (b.AbsoluteTarget probe) "absolute target"
                  Expect.equal (a.Diff [ "a" ] [ "b" ]) (b.Diff [ "a" ] [ "b" ]) "diff"
                  Expect.equal (tagOf (a.Undo probe)) (tagOf (b.Undo probe)) "undo"
                  Expect.equal (a.Placeholders probe) (b.Placeholders probe) "placeholders"
                  Expect.equal (a.Substitute "p" (JStr "x") probe) (b.Substitute "p" (JStr "x") probe) "substitute"
                  Expect.equal (a.View probe |> sprintf "%A") (b.View probe |> sprintf "%A") "view"

                  Expect.equal
                      (HandlerWire.encodeHandler shortForm (handler [ probe ]))
                      (HandlerWire.encodeHandler handFilled (handler [ probe ]))
                      "the handler document"

                  let shortOutcome, shortPerformed = run shortForm [ probe ]
                  let handOutcome, handPerformed = run handFilled [ probe ]
                  Expect.equal shortOutcome.Store handOutcome.Store "the run's store"
                  Expect.equal shortOutcome.Performed handOutcome.Performed "what performed"
                  Expect.equal shortPerformed handPerformed "what the performer was handed"

                  Expect.equal
                      (Undo.posture QueryPosture.PureRead shortForm (handler [ probe ]))
                      (Undo.posture QueryPosture.PureRead handFilled (handler [ probe ]))
                      "posture"
          }

          test "a member graduates by record update: the rest keep their defaults" {
              let graduated: ProgramWitness<Notes, NoteOp, Unfilled, Unfilled> =
                  { shortForm with
                      State =
                          { shortForm.State with
                              Undo = fun _ -> UndoClass.Inverse(fun before -> [ Note(sprintf "%d" before.Length) ]) } }

              Expect.equal
                  (Undo.posture QueryPosture.PureRead graduated (handler [ Note "a" ]))
                  UndoVerdict.Reversible
                  "the member the domain wrote reads as written"

              Expect.isEmpty (graduated.State.Placeholders(Note "a")) "the others keep the default"
          } ]
