namespace Fuaran.Program.Server

open Fuaran.Core
open Fuaran.Program.Bounded

// ============================================================================
//  The program wire — this placement's half.
//
//  The handler declared form, the server-effect vocabulary and the outcome
//  report, as documents. The shared half — the canonical discipline, the
//  refusal vocabulary, the referenced positions and the replay classification
//  of an action — is `ProgramWire`, and everything below reaches it rather than
//  re-deriving any of it.
//
//  ── What the cut changed, and what it did not ───────────────────────────────
//  It changed no algorithm. A handler still runs exactly as it ran before: two
//  phases, one atomicity unit, one staged arm. What it changed is that a
//  handler can now ARRIVE from somewhere, and the consequence is a rule about
//  what this code is allowed to SAY rather than about what it does — every
//  string in a wire-carried handler is attacker-chosen, so a diagnostic carries
//  the derived capability and never a name the document supplied.
//
//  The compensation for that thinness is here too: the declared form is
//  CHECKABLE before it runs. The vocabularies are closed, the landing slot is
//  checked at decode, an undeclared member is refused rather than ignored, and
//  a handler's replay safety is derived from the document itself.
//
//  ── One structural property to preserve ─────────────────────────────────────
//  This package matches on an `Action` NOWHERE — the shared fold is the one
//  place this domain interprets one, and a test greps for it. So the two places
//  this file would naturally have reached for an action arm both go through
//  `ProgramWire` instead: decoding a compute stage's action (through the tree
//  codec's own reader), and classifying one for replay (over the encoded
//  document). Neither is a workaround; both are the same rule this repository
//  already applies to a foreign vocabulary.
// ============================================================================

/// What one handler run produced, as a document.
///
/// It is deliberately NOT `HandlerOutcome`: that carries the store the handler
/// ran against, which is this host's own state and not something a caller is
/// told. The report is the projection a caller receives, and `ofOutcome` is the
/// only way to build one from a run.
type HandlerReport<'Op> =
    {
        Committed: bool
        Diagnostics: ServerDiagnostic list
        Notifications: (string * JVal) list
        Patches: 'Op list
        /// EXECUTION order, not stage order — staging defers every host call to
        /// the perform phase, so one declared first appears after the
        /// capabilities the plan phase ran.
        Performed: string list
    }

module HandlerReport =

    /// A diagnostic as the report carries it: a `Failed` whose reason is in the
    /// canonical refusal form (`OpRefusal`, Phase 2828, D73) by its
    /// discriminator, `<class>:<code>`, so the refusal's detail — a witness's
    /// text, which may quote an operand the program supplied — stays on the
    /// host's outcome. Every other diagnostic, and a reason in no canonical
    /// form, is carried as it was.
    let private reported (diagnostic: ServerDiagnostic) : ServerDiagnostic =
        match diagnostic with
        | ServerDiagnostic.Failed(capability, reason) ->
            match OpRefusal.tryParse reason with
            | Some refusal -> ServerDiagnostic.Failed(capability, OpRefusal.discriminator refusal)
            | None -> diagnostic
        | _ -> diagnostic

    /// The projection of a run. Everything it drops is state the caller does not
    /// receive; everything it keeps is what the specification's outcome document
    /// declares. A refusal's detail is dropped too: a `Failed` diagnostic in the
    /// canonical refusal form is reported by its discriminator.
    let ofOutcome (outcome: HandlerOutcome<'Node, 'Store, 'Op, 'Effect>) : HandlerReport<'Op> =
        { Committed = outcome.Committed
          Diagnostics = outcome.Diagnostics |> List.map reported
          Notifications = outcome.Notifications
          Patches = outcome.Patches
          Performed = outcome.Performed }

// ─── the outline: a handler as a reviewer reads it (Phase 2834, D83) ────────

/// A CONDITION in an outline: a branch's entry or its exit assertion. An op
/// applied for its answer and never viewed, so it carries the domain's
/// description of it and its own reach, and nothing beneath it.
type OutlineCondition =
    {
        /// The domain's words for what the condition asks.
        Description: string
        /// What the condition op reaches, as the argument policy reads it.
        Reach: (string * string) list
    }

/// Where an outlined `Each` takes its elements from.
[<RequireQualifiedAccess>]
type OutlineCollection =
    /// Elements written in the document. `reach` is what the body reaches over
    /// them, every element substituted: what the argument policy and the
    /// demanded document read, since the outlined body is shown with the
    /// placeholder STANDING.
    | Literal of elements: JVal list * reach: (string * string) list
    /// A collection the planned state holds, read once at the loop's entry
    /// under a ceiling (D36): its name and the most elements it walks.
    | Stored of collection: string * ceiling: int

/// One op of a handler, as its outline shows it: the shape Program reads
/// through the state witness's `View`, the domain's DESCRIPTION of every op
/// the outline names as a step, and every op's OWN reach — the
/// `(argument, value)` pairs the argument policy reads off it, with what is
/// beneath a flow op shown beneath it rather than folded into its line.
[<RequireQualifiedAccess>]
type OutlineStep =
    /// An op that moves the state; performed after the plan commits.
    | Edit of description: string * reach: (string * string) list
    /// An op that moves only the plan (D79): applied while planning and never
    /// performed, so no performer is handed it. Its reach is still read by the
    /// policy, as an edit's is.
    | Load of description: string * reach: (string * string) list
    /// A guard: the effect is refused unless it holds.
    | Require of description: string * reach: (string * string) list
    /// A branch: its condition, both arms and, when it carries one, the exit
    /// assertion that must hold after the first arm and fail after the second.
    /// `reach` is the branch op's own.
    | Choose of
        entry: OutlineCondition *
        whenTrue: OutlineStep list *
        whenFalse: OutlineStep list *
        exit: OutlineCondition option *
        reach: (string * string) list
    /// A bounded repeat: the body, `count` times.
    | Repeat of count: int * body: OutlineStep list * reach: (string * string) list
    /// Per-element iteration: the body once per element, `placeholder` standing
    /// for the element.
    | Each of
        collection: OutlineCollection *
        placeholder: string *
        body: OutlineStep list *
        reach: (string * string) list
    /// The value channel (D42): `value`, by the name the demanded document
    /// states, resolved from the plan and standing for `placeholder` in the body.
    | Let of placeholder: string * value: string * body: OutlineStep list * reach: (string * string) list

/// One effect stage of an outline.
type OutlineEffect =
    {
        /// Program's discriminator for the arm (`ServerEffect.kind`).
        Kind: string
        /// The capability the gate is asked about (`ServerEffect.capability`):
        /// for a host call it carries the function the document names.
        Capability: string
        /// The slot a host call or a query lands its result in, if any.
        Lands: string option
        /// The effect's own reach as the argument policy reads it — a host
        /// call's arguments, a query's sources, a notification's channel, a
        /// finding's tokens. Empty for the two op-carrying arms, whose ops
        /// carry theirs.
        Reach: (string * string) list
        /// The ops of an op-carrying arm, outlined; empty for every other arm.
        Ops: OutlineStep list
    }

/// One stage of an outline.
[<RequireQualifiedAccess>]
type OutlineStage =
    /// A compute stage: an action the shared fold runs against the bindings.
    /// Its action is not opened here (D83).
    | Compute
    | Effect of OutlineEffect

/// A handler as a reviewer reads it (Phase 2834, DECISIONS.md D83): the
/// structured form `HandlerWire.outline` produces, and the one value its text
/// (`HandlerOutline.render`) is written from, so the two cannot disagree.
type HandlerOutline =
    {
        /// The registration key the document names.
        Name: string
        /// The stages, in order.
        Stages: OutlineStage list
    }

/// What the outline shows of a declared invariant's condition (Phase 2973,
/// DECISIONS.md D92). The condition is opaque at the generic tier (D91), so
/// the outline shows only what the contract already answers of it.
[<RequireQualifiedAccess>]
type OutlineInvariantCondition =
    /// A store form: what the expression READS, through `ExprWitness.Uses` —
    /// never what it computes, and no value.
    | OverStore of reads: BindingUse list
    /// A state form: its guard op as a guard step shows one — the domain's
    /// words for it and the op's own reach.
    | OverState of guard: OutlineCondition

/// One invariant the program declares (D85), as the outline lists it beside a
/// handler. The declaration is the PROGRAM's, handed over beside the program
/// and never on the handler document, so the outline takes it as an argument
/// (`HandlerWire.invariantsOf`). The name is author-chosen and shown as data.
type OutlineInvariant =
    {
        /// The declared name.
        Name: string
        /// What the outline shows of its condition.
        Condition: OutlineInvariantCondition
    }

module HandlerOutline =

    /// The most characters of one document string the TEXT shows (D83). The
    /// structured form keeps every string whole; the text bounds each, so a
    /// document cannot make its outline unreadable by the length of a name.
    [<Literal>]
    let MaxShownLength = 120

    /// A string the outline did not write, rendered as DATA: cut to
    /// `MaxShownLength` characters (never inside a surrogate pair) and quoted
    /// as a JSON string, so a quote, a newline or a control character in it is
    /// escaped and it cannot read as a sentence, a line or a step of the
    /// outline. A cut string says how much was cut, outside the quotes.
    let quoted (text: string) : string =
        if text.Length <= MaxShownLength then
            ProgramWire.render (JStr text)
        else
            let cut =
                if System.Char.IsHighSurrogate text.[MaxShownLength - 1] then
                    MaxShownLength - 1
                else
                    MaxShownLength

            ProgramWire.render (JStr(text.Substring(0, cut)))
            + "… (+"
            + string (text.Length - cut)
            + " characters)"

    /// A value of the document: a string quoted as data, anything else in its
    /// canonical rendering, cut as a string is.
    let private shownValue (value: JVal) : string =
        match value with
        | JStr text -> quoted text
        | other ->
            let text = ProgramWire.render other

            if text.Length <= MaxShownLength then text else quoted text

    /// A reach as the text shows it: each distinct pair once, in the order
    /// the policy reads them, after `lead`; nothing for an empty reach.
    let private reachAfter (lead: string) (reach: (string * string) list) : string =
        match reach with
        | [] -> ""
        | pairs ->
            lead
            + (pairs
               |> List.distinct
               |> List.map (fun (argument, value) -> quoted argument + " = " + quoted value)
               |> String.concat ", ")

    let private reachClause (reach: (string * string) list) : string = reachAfter "; reaches " reach

    let rec private stepLines (depth: int) (step: OutlineStep) : string list =
        let indent = String.replicate depth "  "

        let body steps =
            steps |> List.collect (stepLines (depth + 1))

        let arm steps =
            match steps with
            | [] -> [ String.replicate (depth + 2) "  " + "nothing" ]
            | _ -> steps |> List.collect (stepLines (depth + 2))

        match step with
        | OutlineStep.Edit(description, reach) -> [ indent + "edit " + quoted description + reachClause reach ]
        | OutlineStep.Load(description, reach) ->
            [ indent
              + "load "
              + quoted description
              + " (into the plan, never performed)"
              + reachClause reach ]
        | OutlineStep.Require(description, reach) ->
            [ indent
              + "require "
              + quoted description
              + " (the effect is refused unless it holds)"
              + reachClause reach ]
        | OutlineStep.Choose(entry, whenTrue, whenFalse, exit, reach) ->
            [ indent
              + "choose on "
              + quoted entry.Description
              + reachClause entry.Reach
              + reachAfter "; the branch itself reaches " reach
              indent + "  when it holds:" ]
            @ arm whenTrue
            @ [ indent + "  when it does not hold:" ]
            @ arm whenFalse
            @ (exit
               |> Option.map (fun exit ->
                   indent
                   + "  then asserts "
                   + quoted exit.Description
                   + " (holds after the first arm, fails after the second)"
                   + reachClause exit.Reach)
               |> Option.toList)
        | OutlineStep.Repeat(count, steps, reach) ->
            (indent + "repeat " + string count + " times" + reachClause reach + ":")
            :: body steps
        | OutlineStep.Each(OutlineCollection.Literal(elements, lowered), placeholder, steps, reach) ->
            (indent
             + "for each "
             + quoted placeholder
             + " in ["
             + (elements |> List.map shownValue |> String.concat ", ")
             + "]"
             + reachClause reach
             + reachAfter "; over its elements it reaches " lowered
             + ":")
            :: body steps
        | OutlineStep.Each(OutlineCollection.Stored(collection, ceiling), placeholder, steps, reach) ->
            (indent
             + "for each "
             + quoted placeholder
             + " in the collection "
             + quoted collection
             + ", at most "
             + string ceiling
             + reachClause reach
             + ":")
            :: body steps
        | OutlineStep.Let(placeholder, value, steps, reach) ->
            (indent
             + "let "
             + quoted placeholder
             + " be the value "
             + quoted value
             + " read from the plan"
             + reachClause reach
             + ":")
            :: body steps

    let private stageLines (index: int) (stage: OutlineStage) : string list =
        let header = "stage " + string index + ": "

        match stage with
        | OutlineStage.Compute -> [ header + "Compute (an action of the dispatch axis, not outlined)" ]
        | OutlineStage.Effect effect ->
            (header
             + effect.Kind
             + (if effect.Capability = effect.Kind then
                    ""
                else
                    ", gated as " + quoted effect.Capability)
             + (effect.Lands
                |> Option.map (fun slot -> ", landing in " + quoted slot)
                |> Option.defaultValue "")
             + reachClause effect.Reach)
            :: (effect.Ops |> List.collect (stepLines 1))

    /// The outline as TEXT: one line per step, two spaces per level, no
    /// trailing newline. Every word in it is Program's; every string the
    /// document or the domain supplied is `quoted`.
    let render (outline: HandlerOutline) : string =
        ("handler " + quoted outline.Name)
        :: (outline.Stages
            |> List.indexed
            |> List.collect (fun (i, stage) -> stageLines i stage))
        |> String.concat "\n"

    let private invariantLine (invariant: OutlineInvariant) : string =
        "  invariant "
        + quoted invariant.Name
        + match invariant.Condition with
          | OutlineInvariantCondition.OverState guard ->
              ": over the state, "
              + quoted guard.Description
              + " holds"
              + reachClause guard.Reach
          | OutlineInvariantCondition.OverStore [] -> ": over the store, an expression that reads no binding"
          | OutlineInvariantCondition.OverStore reads ->
              ": over the store, an expression reading "
              + (reads
                 |> List.distinct
                 |> List.map (fun read ->
                     match read with
                     | BindingUse.State key -> "the binding " + quoted key
                     | BindingUse.Query name -> "the query " + quoted name)
                 |> String.concat ", ")

    /// The outline as TEXT with the program's declared invariants listed after
    /// its stages (Phase 2973, D92): one line per invariant, in declaration
    /// order, every string `quoted`. With none declared it is `render`, byte
    /// for byte.
    let renderWithInvariants (invariants: OutlineInvariant list) (outline: HandlerOutline) : string =
        match invariants with
        | [] -> render outline
        | declared ->
            render outline
            + "\n"
            + ("the program declares "
               + string declared.Length
               + (if declared.Length = 1 then " invariant" else " invariants")
               + ", each checked on the initial state and at the boundary of every unit, never inside one:"
               :: (declared |> List.map invariantLine)
               |> String.concat "\n")

    /// Every reach the outline shows, paired with its stage's capability, as
    /// the argument policy reads it: each op's own, a literal `Each` over its
    /// elements rather than its body as written (the body's addresses are the
    /// substituted ones), and an effect's own arguments. Distinct, in outline
    /// order. What `ServerArgumentPolicy.arguments` reads of each effect stage,
    /// and what the demanded document carries as reach for the arms it states
    /// reach for; the tests hold all three to one another.
    let reach (outline: HandlerOutline) : OpReachDemand list =
        let rec ofStep (step: OutlineStep) : (string * string) list =
            match step with
            | OutlineStep.Edit(_, reach)
            | OutlineStep.Load(_, reach)
            | OutlineStep.Require(_, reach) -> reach
            | OutlineStep.Choose(entry, whenTrue, whenFalse, exit, reach) ->
                reach
                @ entry.Reach
                @ (whenTrue @ whenFalse |> List.collect ofStep)
                @ (exit |> Option.map (fun exit -> exit.Reach) |> Option.defaultValue [])
            | OutlineStep.Each(OutlineCollection.Literal(_, lowered), _, _, reach) -> reach @ lowered
            | OutlineStep.Repeat(_, body, reach)
            | OutlineStep.Each(OutlineCollection.Stored _, _, body, reach)
            | OutlineStep.Let(_, _, body, reach) -> reach @ (body |> List.collect ofStep)

        outline.Stages
        |> List.collect (fun stage ->
            match stage with
            | OutlineStage.Compute -> []
            | OutlineStage.Effect effect ->
                effect.Reach @ (effect.Ops |> List.collect ofStep)
                |> List.map (fun (argument, name) ->
                    { Capability = effect.Capability
                      Argument = argument
                      Name = name }))
        |> List.distinct

module HandlerWire =

    // Every codec here runs under EVERY composition (Phase 1982, H1): it reads
    // its dispatch position through `IDispatchPosition`, as the handler loop
    // and the demand walk already do, so a domain that fills only the state
    // axis encodes and decodes its handlers as Program documents. The fold is
    // read for exactly two things — a compute stage's action codec, which a
    // composition without one cannot hold, and the host-reserved namespace a
    // landing slot is checked against, which a composition without a binding
    // channel does not have.
    let private foldOf
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        : DispatchFold<'Action, 'Expr, 'Store, 'Effect> option =
        (witness.Dispatch :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>).Fold

    // ─── the server-effect vocabulary ────────────────────────────────────────

    let encodeEffect
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (effect: ServerEffect<'Op>)
        : Result<JVal, WireRefusal> =
        match effect with
        | ServerEffect.RunQuery(name, source, pipeline) ->
            ProgramWire.encodePipeline pipeline
            |> Result.map (fun steps ->
                Canonical.typed
                    "RunQuery"
                    [ "name", JStr name
                      "pipeline", steps
                      "source", ProgramWire.encodeSource source ])

        | ServerEffect.ApplyOps ops ->
            ops
            |> ProgramWire.traverse (ProgramWire.encodeOp witness)
            |> Result.map (fun encoded -> Canonical.typed "ApplyOps" [ "ops", JArr encoded ])

        | ServerEffect.EmitPatch ops ->
            ops
            |> ProgramWire.traverse (ProgramWire.encodeOp witness)
            |> Result.map (fun encoded -> Canonical.typed "EmitPatch" [ "ops", JArr encoded ])

        | ServerEffect.HostCall(fn, args, into) ->
            // The capability is NOT emitted. It is derived — `host:` + fn — and
            // a document that carried it would put the untrusted side in charge
            // of a fact this host computes.
            Ok(
                Canonical.typed
                    "HostCall"
                    ([ "args", args; "fn", JStr fn ]
                     @ (into |> Option.map (fun slot -> [ "into", JStr slot ]) |> Option.defaultValue []))
            )

        | ServerEffect.Notify(channel, payload) ->
            Ok(Canonical.typed "Notify" [ "channel", JStr channel; "payload", payload ])

        | ServerEffect.Report finding -> Ok(Canonical.typed FindingRecorder.Capability (Finding.members finding))

    let decodeEffect
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (value: JVal)
        : Result<ServerEffect<'Op>, WireRefusal> =
        match ProgramWire.tag value with
        | None -> ProgramWire.refuse RefusalClass.MissingMember "required member '$type' is absent"

        | Some "RunQuery" ->
            ProgramWire.declaredOnly [ "$type"; "name"; "pipeline"; "source" ] value
            |> Result.bind (fun () -> ProgramWire.requireNonEmpty "name" value)
            |> Result.bind (fun name ->
                ProgramWire.requireMember "source" value
                |> Result.bind ProgramWire.decodeSource
                |> Result.bind (fun source ->
                    ProgramWire.requireMember "pipeline" value
                    |> Result.bind ProgramWire.decodePipeline
                    |> Result.map (fun pipeline -> ServerEffect.RunQuery(name, source, pipeline))))

        | Some "ApplyOps" ->
            ProgramWire.declaredOnly [ "$type"; "ops" ] value
            |> Result.bind (fun () -> ProgramWire.requireArray "ops" value)
            |> Result.bind (ProgramWire.traverse (ProgramWire.decodeOp witness))
            |> Result.map ServerEffect.ApplyOps

        | Some "EmitPatch" ->
            ProgramWire.declaredOnly [ "$type"; "ops" ] value
            |> Result.bind (fun () -> ProgramWire.requireArray "ops" value)
            |> Result.bind (ProgramWire.traverse (ProgramWire.decodeOp witness))
            |> Result.map ServerEffect.EmitPatch

        | Some "HostCall" ->
            ProgramWire.declaredOnly [ "$type"; "args"; "fn"; "into" ] value
            |> Result.bind (fun () -> ProgramWire.requireNonEmpty "fn" value)
            |> Result.bind (fun fn -> ProgramWire.requireMember "args" value |> Result.map (fun args -> fn, args))
            |> Result.bind (fun (fn, args) ->
                // The host-reserved namespace is closed at DECODE, which is one
                // step earlier than the interpreter closes it at PLAN. Both are
                // before anything external runs; refusing here means the
                // document never becomes a handler at all.
                //
                // A composition with no dispatch axis has no binding channel and
                // so no reserved namespace: its slot decodes, and the handler
                // refuses it while planning (`Handler.NoBindingChannel`), which is
                // still before anything external runs.
                match ProgramWire.tryMember "into" value, foldOf witness with
                | None, _ -> Ok(ServerEffect.HostCall(fn, args, None))
                // Omission is the one spelling of a call that lands nowhere;
                // the empty string is refused rather than read as a third
                // (Phase 2620, §2's non-empty rule).
                | Some(JStr ""), _ -> ProgramWire.refuse RefusalClass.MissingMember "member 'into' is empty"
                | Some(JStr slot), Some fold when fold.Store.IsReserved slot ->
                    ProgramWire.refuse
                        RefusalClass.HostReservedLandingSlot
                        ("the landing slot is under the host-reserved '"
                         + fold.Store.ReservedPrefix
                         + "' namespace")
                | Some(JStr slot), _ -> Ok(ServerEffect.HostCall(fn, args, Some slot))
                | Some _, _ -> ProgramWire.refuse RefusalClass.MissingMember "member 'into' is not a string")

        | Some "Notify" ->
            ProgramWire.declaredOnly [ "$type"; "channel"; "payload" ] value
            |> Result.bind (fun () -> ProgramWire.requireNonEmpty "channel" value)
            |> Result.bind (fun channel ->
                ProgramWire.requireMember "payload" value
                |> Result.map (fun payload -> ServerEffect.Notify(channel, payload)))

        // A finding (Phase 2195, D45): the host's two tokens and the message.
        // The tokens must be non-empty, as a host function's name must — an
        // empty code names nothing a host's vocabulary could hold.
        | Some FindingRecorder.Capability ->
            ProgramWire.declaredOnly
                [ "$type"; Finding.CodeMember; Finding.MessageMember; Finding.SeverityMember ]
                value
            |> Result.bind (fun () -> ProgramWire.requireNonEmpty Finding.CodeMember value)
            |> Result.bind (fun code ->
                ProgramWire.requireNonEmpty Finding.SeverityMember value
                |> Result.bind (fun severity ->
                    ProgramWire.requireString Finding.MessageMember value
                    |> Result.map (fun message ->
                        ServerEffect.Report
                            { Code = code
                              Severity = severity
                              Message = message })))

        | Some other ->
            ProgramWire.refuse
                RefusalClass.UnknownEffectArm
                ("'" + other + "' is not an arm of the closed server-effect vocabulary")

    // ─── the handler declared form ───────────────────────────────────────────

    /// The specification's cap on a registration key.
    [<Literal>]
    let MaxHandlerNameLength = 256

    let encodeStage
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (stage: HandlerStage<'Action, 'Op>)
        : Result<JVal, WireRefusal> =
        match stage with
        // An action exists only at a composition that fills the dispatch axis,
        // so the fold is there whenever this arm is reached.
        | Compute action ->
            Ok(Canonical.typed "Compute" [ "action", (DispatchPosition.fold witness.Dispatch).Action.Encode action ])
        | Effect effect ->
            encodeEffect witness effect
            |> Result.map (fun e -> Canonical.typed "Effect" [ "effect", e ])

    let decodeStage
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (value: JVal)
        : Result<HandlerStage<'Action, 'Op>, WireRefusal> =
        match ProgramWire.tag value with
        | Some "Compute" ->
            ProgramWire.declaredOnly [ "$type"; "action" ] value
            |> Result.bind (fun () -> ProgramWire.requireMember "action" value)
            |> Result.bind (fun action ->
                match foldOf witness with
                | Some fold -> ProgramWire.decodeActionIn fold.Action action
                // No dispatch axis, no action vocabulary: the referenced value
                // has nothing to decode it, which is the referenced-value
                // refusal the specification already names.
                | None ->
                    ProgramWire.refuse
                        RefusalClass.MalformedReferencedValue
                        "this composition fills no dispatch axis, so it holds no compute stage")
            |> Result.map Compute
        | Some "Effect" ->
            ProgramWire.declaredOnly [ "$type"; "effect" ] value
            |> Result.bind (fun () -> ProgramWire.requireMember "effect" value)
            |> Result.bind (decodeEffect witness)
            |> Result.map Effect
        | Some other ->
            ProgramWire.refuse
                RefusalClass.UnknownStageKind
                ("'"
                 + other
                 + "' is not a stage kind; there are exactly two, and sequencing is not a third")
        | None -> ProgramWire.refuse RefusalClass.MissingMember "a stage carries no '$type'"

    let encodeHandlerJson
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : Result<JVal, WireRefusal> =
        handler.Stages
        |> ProgramWire.traverse (encodeStage witness)
        |> Result.map (fun stages -> Canonical.typed "Handler" [ "name", JStr handler.Name; "stages", JArr stages ])

    let encodeHandler
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : Result<string, WireRefusal> =
        encodeHandlerJson witness handler |> Result.map ProgramWire.render

    /// The content address of a handler's document (Phase 1982, H1): the
    /// specification's `sha256:` form over the canonical encoding, so the
    /// same handler addresses the same on every runtime. What a signed
    /// envelope over a handler registration binds the approval to
    /// (`SignedEnvelope.signAddressed`) when there is no tree to hash.
    let contentAddress
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : Result<string, WireRefusal> =
        encodeHandler witness handler
        |> Result.map (fun document -> ProgramWire.ContentAddressPrefix + Hash.sha256Hex document)

    let decodeHandlerJson
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (value: JVal)
        : Result<Handler<'Action, 'Op>, WireRefusal> =
        ProgramWire.requireDocument "Handler" "a handler document" value
        |> Result.bind (fun () -> ProgramWire.declaredOnly [ "$type"; "name"; "stages" ] value)
        |> Result.bind (fun () -> ProgramWire.requireString "name" value)
        |> Result.bind (fun name ->
            // Empty and absent are different claims and are refused on different
            // classes: one says the document forgot the key, the other says it
            // supplied one that cannot address anything.
            if name = "" then
                ProgramWire.refuse RefusalClass.EmptyName "the registration key is empty"
            elif name.Length > MaxHandlerNameLength then
                ProgramWire.refuse
                    RefusalClass.NameTooLong
                    ("the registration key exceeds " + string MaxHandlerNameLength + " characters")
            else
                Ok name)
        |> Result.bind (fun name ->
            ProgramWire.requireArray "stages" value
            |> Result.bind (
                List.indexed
                >> ProgramWire.traverse (fun (i, stage) ->
                    decodeStage witness stage |> Result.mapError (ProgramWire.withinStage i))
            )
            |> Result.bind (fun stages ->
                // §2.11's actions-per-program bound is the HANDLER's: each
                // compute stage was held to it alone above, and here the
                // stages are summed, in order, refused at the stage that
                // passes it.
                match foldOf witness with
                | None -> Ok stages
                | Some fold ->
                    stages
                    |> List.indexed
                    |> List.fold
                        (fun acc (i, stage) ->
                            match stage with
                            | Compute action ->
                                acc
                                |> Result.bind (fun counted ->
                                    ProgramWire.checkActionShape
                                        fold.Action
                                        ("stages[" + string i + "].action")
                                        counted
                                        action)
                            | Effect _ -> acc)
                        (Ok 0)
                    |> Result.map (fun _ -> stages))
            |> Result.map (fun stages -> { Name = name; Stages = stages }))

    let decodeHandler
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (json: string)
        : Result<Handler<'Action, 'Op>, WireRefusal> =
        ProgramWire.parseDocument json |> Result.bind (decodeHandlerJson witness)

    // ─── the derived replay classification ───────────────────────────────────

    /// WHY a handler is not provably re-runnable, in stage order — the
    /// primitive from which the classification below is derived.
    ///
    /// A verdict alone says a handler cannot be resumed; it does not say what to
    /// change. These do, and they do it without naming anything the document
    /// supplied: a closed defect vocabulary and a stage ORDINAL, so a reason is
    /// as log-safe as the verdict it explains.
    ///
    /// Reasons within one stage are DISTINCT — an `ApplyOps` carrying nine
    /// relatively-addressed ops is one fact about that stage, not nine — while
    /// two stages with the same defect keep both entries, because they are two
    /// places to go and look.
    ///
    /// The action half runs over the ENCODED action rather than over the action
    /// value, which is what keeps this package free of a second `Action` match
    /// AND keeps this rule literally identical to the one the conformance
    /// corpus's own emitter applies.
    ///
    /// `query` is the HOST's declaration of its query evaluator
    /// (`ServerEffectRegistry.queryPosture`) — the one input that is not the
    /// declared form (D44). A read answered by an evaluator the host could not
    /// declare a pure read is staged like a host call (D34), and the durable
    /// interpreter journals it as one, so it reports `staged-query`; under a
    /// pure read, and under the in-memory fold, a read reports nothing, as it
    /// always has. A required parameter rather than a default, so a host
    /// cannot publish a posture without saying which evaluator it runs.
    let replayReasons
        (query: QueryPosture)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : ReplayReason list =
        let ofEffect effect =
            match effect with
            | ServerEffect.RunQuery _ ->
                match query with
                | QueryPosture.Reaching -> [ ReplayDefect.StagedQuery ]
                | QueryPosture.PureRead -> []
            | ServerEffect.ApplyOps ops
            | ServerEffect.EmitPatch ops -> ops |> List.collect (ProgramWire.replayDefectsOfOp witness)
            // Both reach outside: one commits somewhere this host does not own,
            // the other ships a message a second run would duplicate.
            | ServerEffect.HostCall _ -> [ ReplayDefect.OpaqueHostCall ]
            | ServerEffect.Notify _ -> [ ReplayDefect.OutboundNotification ]
            // A report records a finding and reaches nothing (D45): re-running
            // it records the same finding, and the durable tier serves it.
            | ServerEffect.Report _ -> []

        handler.Stages
        |> List.mapi (fun index stage ->
            let defects =
                match stage with
                | Effect effect -> ofEffect effect
                | Compute action ->
                    ProgramWire.replayDefectsOfActionIn (DispatchPosition.fold witness.Dispatch).Action action

            // Qualified: the projection document declares a record with the same
            // two field names, and its `Defect` is the wire TOKEN rather than
            // the value. The two are one conversion apart and inference cannot
            // be left to pick.
            defects
            |> List.distinct
            |> List.map (fun defect ->
                { ReplayReason.Stage = index
                  Defect = defect }))
        |> List.concat

    /// A handler's replay safety, DERIVED from its declared form.
    ///
    /// It is never declared beside the handler: a declaration is free to drift
    /// from the thing it describes, and this one need not exist at all.
    ///
    /// Derived from `replayReasons` rather than walked a second time. The two
    /// therefore cannot disagree by construction, which matters more than it
    /// looks: the corpus pins this function's answer per vector, so a reasons
    /// walk that drifted from it would be a set of explanations for a verdict
    /// nobody reached.
    let replaySafety
        (query: QueryPosture)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : ReplaySafety =
        replayReasons query witness handler |> ProgramWire.verdictOfReasons

    // ─── the outline (Phase 2834, D83) ───────────────────────────────────────

    // An op's OWN reach, read through the policy's one reading of an op
    // (`ServerArgumentPolicy.reachOfOp`) over a view that opens nothing, so
    // the ops beneath a flow op are outlined beneath it rather than folded
    // into its line, and no second reading of a reach is written.
    let private ownReach (state: StateWitness<'Node, 'Op>) (op: 'Op) : (string * string) list =
        ServerEffectInvocation.reachOfOp { state with View = OpView.edits } op

    /// A handler's OUTLINE: each stage, each op walked through the state
    /// witness's `View` — a branch with its condition, both arms and its exit
    /// assertion, a repeat with its count, an `Each` with its collection and
    /// placeholder, a `Let` with its value, a guard with what it refuses, a
    /// load as a step planned and never performed — and beside every op the
    /// reach the argument policy will be asked about.
    ///
    /// `describe` is the DOMAIN's words for an op (D83), asked of every op the
    /// outline names as a step or a condition — an edit, a load, a guard, a
    /// branch's entry and exit — and never of a flow op, whose shape Program
    /// states from the view. It is held to a reach's discipline: the domain's
    /// own words, never an operand's payload; and since a domain's words for an
    /// op it read off a document could carry the document's text, the outline
    /// renders them as data, as it renders every string the document supplied.
    ///
    /// Total and deterministic: the same handler and the same descriptions
    /// read the same way, on every run. The obligation that `View` unfolds a
    /// finite tree is the witness's, as it is for the handler itself.
    let outlineOf
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (describe: 'Op -> string)
        (handler: Handler<'Action, 'Op>)
        : HandlerOutline =
        let state = witness.State
        let own = ownReach state

        let condition (op: 'Op) : OutlineCondition =
            { Description = describe op
              Reach = own op }

        let rec step (op: 'Op) : OutlineStep =
            match state.View op with
            | OpView.Edit -> OutlineStep.Edit(describe op, own op)
            | OpView.Load -> OutlineStep.Load(describe op, own op)
            | OpView.Require -> OutlineStep.Require(describe op, own op)
            | OpView.Choose(entry, whenTrue, whenFalse, exit) ->
                OutlineStep.Choose(
                    condition entry,
                    whenTrue |> List.map step,
                    whenFalse |> List.map step,
                    exit |> Option.map condition,
                    own op
                )
            | OpView.Repeat(count, body) -> OutlineStep.Repeat(count, body |> List.map step, own op)
            | OpView.Each(Collection.Literal elements, placeholder, body) ->
                // The policy reads the LOWERED body (`OpView.beneath`), so the
                // reach shown for the elements is that of every substituted op.
                let lowered =
                    StateWitness.lowered state elements placeholder body
                    |> List.collect (ServerEffectInvocation.reachOfOp state)

                OutlineStep.Each(
                    OutlineCollection.Literal(elements, lowered),
                    placeholder,
                    body |> List.map step,
                    own op
                )
            | OpView.Each(Collection.Stored(collection, ceiling), placeholder, body) ->
                OutlineStep.Each(
                    OutlineCollection.Stored(collection.Name, ceiling),
                    placeholder,
                    body |> List.map step,
                    own op
                )
            | OpView.Let(placeholder, value, body) ->
                OutlineStep.Let(placeholder, value.Name, body |> List.map step, own op)

        let stage (s: HandlerStage<'Action, 'Op>) : OutlineStage =
            match s with
            | Compute _ -> OutlineStage.Compute
            | Effect effect ->
                let ops, lands =
                    match effect with
                    | ServerEffect.ApplyOps ops
                    | ServerEffect.EmitPatch ops -> ops, None
                    | ServerEffect.HostCall(_, _, into) -> [], into
                    | ServerEffect.RunQuery(name, _, _) -> [], Some name
                    | ServerEffect.Notify _
                    | ServerEffect.Report _ -> [], None

                OutlineStage.Effect
                    { Kind = ServerEffect.kind effect
                      Capability = ServerEffect.capability effect
                      Lands = lands
                      Reach =
                        match effect with
                        | ServerEffect.ApplyOps _
                        | ServerEffect.EmitPatch _ -> []
                        | _ -> ServerEffectInvocation.arguments state effect
                      Ops = ops |> List.map step }

        { Name = handler.Name
          Stages = handler.Stages |> List.map stage }

    /// The outline of a handler DOCUMENT: decoded exactly as a received
    /// handler is (`decodeHandler`), so a document the host would refuse —
    /// an op outside the domain's vocabulary, an unknown effect arm, a member
    /// the specification does not declare — is refused with the same refusal
    /// and never outlined.
    let outline
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (describe: 'Op -> string)
        (json: string)
        : Result<HandlerOutline, WireRefusal> =
        decodeHandler witness json |> Result.map (outlineOf witness describe)

    /// The program's declared invariants as the outline lists them (Phase
    /// 2973, D92), for `HandlerOutline.renderWithInvariants`. The declaration
    /// is the PROGRAM's, handed over beside the program and never on the
    /// handler document (D85 §1), so it is read here as an argument. It is
    /// validated exactly as a host validates it (`Invariants.validate`): a
    /// declaration the host would refuse is refused with the same defects,
    /// and never outlined.
    ///
    /// A condition is opaque at the generic tier (D91), so the outline shows
    /// only what the contract already answers of one: of a state form, the
    /// domain's words for its guard op (`describe`, as for a guard step) and
    /// the op's own reach; of a store form, what the expression reads
    /// (`ExprWitness.Uses`), never what it computes. A store form is read
    /// through the composition's dispatch axis; at a composition that fills
    /// none the expression type has no values, so none exists to read.
    let invariantsOf
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (describe: 'Op -> string)
        (declared: Invariant<'Expr, 'Op> list)
        : Result<OutlineInvariant list, InvariantDeclarationDefect list> =
        match Invariants.validate witness.State declared with
        | [] ->
            declared
            |> List.map (fun invariant ->
                { Name = invariant.Name
                  Condition =
                    match invariant.Condition with
                    | InvariantCondition.OverStore condition ->
                        OutlineInvariantCondition.OverStore(
                            (DispatchPosition.fold witness.Dispatch).Expr.Uses condition
                        )
                    | InvariantCondition.OverState guard ->
                        OutlineInvariantCondition.OverState
                            { Description = describe guard
                              Reach = ownReach witness.State guard } })
            |> Ok
        | defects -> Error defects

    // ─── the outcome report ──────────────────────────────────────────────────

    let private encodeBounded (diagnostic: BoundedDiagnostic) : JVal =
        match diagnostic with
        | BoundedDiagnostic.UnsupportedOnBoundedPath(nodeId, action) ->
            Canonical.typed "UnsupportedOnBoundedPath" [ "action", JStr action; "nodeId", JStr nodeId ]
        | BoundedDiagnostic.Refused(nodeId, action, reason) ->
            Canonical.typed "Refused" [ "action", JStr action; "nodeId", JStr nodeId; "reason", JStr reason ]

    let private decodeBounded (value: JVal) : Result<BoundedDiagnostic, WireRefusal> =
        match ProgramWire.tag value with
        | Some "UnsupportedOnBoundedPath" ->
            ProgramWire.declaredOnly [ "$type"; "action"; "nodeId" ] value
            |> Result.bind (fun () -> ProgramWire.requireString "action" value)
            |> Result.bind (fun action ->
                ProgramWire.requireString "nodeId" value
                |> Result.map (fun nodeId -> BoundedDiagnostic.UnsupportedOnBoundedPath(nodeId, action)))
        | Some "Refused" ->
            ProgramWire.declaredOnly [ "$type"; "action"; "nodeId"; "reason" ] value
            |> Result.bind (fun () -> ProgramWire.requireString "action" value)
            |> Result.bind (fun action ->
                ProgramWire.requireString "nodeId" value
                |> Result.bind (fun nodeId ->
                    ProgramWire.requireString "reason" value
                    |> Result.map (fun reason -> BoundedDiagnostic.Refused(nodeId, action, reason))))
        | _ -> ProgramWire.refuse RefusalClass.UnknownEffectArm "not an arm of the shared diagnostic vocabulary"

    let private encodeDenial (denial: ServerEffectDenial) : JVal =
        match denial with
        | ServerEffectDenial.Unregistered capability -> Canonical.typed "Unregistered" [ "capability", JStr capability ]
        | ServerEffectDenial.GateRefused capability -> Canonical.typed "GateRefused" [ "capability", JStr capability ]

    let private decodeDenial (value: JVal) : Result<ServerEffectDenial, WireRefusal> =
        ProgramWire.declaredOnly [ "$type"; "capability" ] value
        |> Result.bind (fun () -> ProgramWire.requireNonEmpty "capability" value)
        |> Result.bind (fun capability ->
            match ProgramWire.tag value with
            | Some "Unregistered" -> Ok(ServerEffectDenial.Unregistered capability)
            | Some "GateRefused" -> Ok(ServerEffectDenial.GateRefused capability)
            | _ -> ProgramWire.refuse RefusalClass.UnknownEffectArm "not an arm of the denial vocabulary")

    let private encodeDiagnostic (diagnostic: ServerDiagnostic) : JVal =
        match diagnostic with
        | ServerDiagnostic.Bounded inner -> Canonical.typed "Bounded" [ "diagnostic", encodeBounded inner ]
        | ServerDiagnostic.Denied denial -> Canonical.typed "Denied" [ "denial", encodeDenial denial ]
        | ServerDiagnostic.Failed(capability, reason) ->
            Canonical.typed "Failed" [ "capability", JStr capability; "reason", JStr reason ]
        | ServerDiagnostic.PerformFailed(capability, reason) ->
            Canonical.typed "PerformFailed" [ "capability", JStr capability; "reason", JStr reason ]
        // It carries NO member, and that is the rule rather than an omission:
        // the endpoint it could not resolve is the one string that always comes
        // off the wire.
        | ServerDiagnostic.HandlerUnregistered -> Canonical.typed "HandlerUnregistered" []

    let private decodeDiagnostic (value: JVal) : Result<ServerDiagnostic, WireRefusal> =
        match ProgramWire.tag value with
        | Some "Bounded" ->
            ProgramWire.declaredOnly [ "$type"; "diagnostic" ] value
            |> Result.bind (fun () -> ProgramWire.requireMember "diagnostic" value)
            |> Result.bind decodeBounded
            |> Result.map ServerDiagnostic.Bounded
        | Some "Denied" ->
            ProgramWire.declaredOnly [ "$type"; "denial" ] value
            |> Result.bind (fun () -> ProgramWire.requireMember "denial" value)
            |> Result.bind decodeDenial
            |> Result.map ServerDiagnostic.Denied
        | Some "Failed" ->
            ProgramWire.declaredOnly [ "$type"; "capability"; "reason" ] value
            |> Result.bind (fun () -> ProgramWire.requireNonEmpty "capability" value)
            |> Result.bind (fun capability ->
                ProgramWire.requireString "reason" value
                |> Result.map (fun reason -> ServerDiagnostic.Failed(capability, reason)))
        | Some "PerformFailed" ->
            ProgramWire.declaredOnly [ "$type"; "capability"; "reason" ] value
            |> Result.bind (fun () -> ProgramWire.requireNonEmpty "capability" value)
            |> Result.bind (fun capability ->
                ProgramWire.requireString "reason" value
                |> Result.map (fun reason -> ServerDiagnostic.PerformFailed(capability, reason)))
        | Some "HandlerUnregistered" ->
            // Its own class, not the generic undeclared-member one. A reader
            // told "there is an extra member here" would go looking for a schema
            // mistake; a reader told the endpoint was echoed knows a wire-carried
            // string reached a log, which is a different and worse problem.
            match value with
            | JObj [ _ ] -> Ok ServerDiagnostic.HandlerUnregistered
            | _ ->
                ProgramWire.refuse
                    RefusalClass.EndpointEchoed
                    "the unregistered-handler diagnostic carries a member; it names no endpoint"
        | Some other -> ProgramWire.refuse RefusalClass.UnknownEffectArm ("'" + other + "' is not a diagnostic arm")
        | None -> ProgramWire.refuse RefusalClass.MissingMember "a diagnostic carries no '$type'"

    let private encodeNotification (channel: string, payload: JVal) : JVal =
        JObj [ "channel", JStr channel; "payload", payload ]

    let private decodeNotification (value: JVal) : Result<string * JVal, WireRefusal> =
        ProgramWire.declaredOnly [ "channel"; "payload" ] value
        |> Result.bind (fun () -> ProgramWire.requireNonEmpty "channel" value)
        |> Result.bind (fun channel ->
            ProgramWire.requireMember "payload" value
            |> Result.map (fun payload -> channel, payload))

    let encodeReportJson
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (report: HandlerReport<'Op>)
        : Result<JVal, WireRefusal> =
        report.Patches
        |> ProgramWire.traverse (ProgramWire.encodeOp witness)
        |> Result.map (fun patches ->
            Canonical.typed
                "HandlerReport"
                [ "committed", JBool report.Committed
                  "diagnostics", JArr(report.Diagnostics |> List.map encodeDiagnostic)
                  "notifications", JArr(report.Notifications |> List.map encodeNotification)
                  "patches", JArr patches
                  "performed", JArr(report.Performed |> List.map JStr) ])

    let encodeReport
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (report: HandlerReport<'Op>)
        : Result<string, WireRefusal> =
        encodeReportJson witness report |> Result.map ProgramWire.render

    let decodeReportJson
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (value: JVal)
        : Result<HandlerReport<'Op>, WireRefusal> =
        // Every member is required even when empty: an omitted array and an
        // empty array would be two spellings of one fact, and a reader would
        // have to guess which producer it was talking to.
        ProgramWire.requireDocument "HandlerReport" "an outcome document" value
        |> Result.bind (fun () ->
            ProgramWire.declaredOnly
                [ "$type"; "committed"; "diagnostics"; "notifications"; "patches"; "performed" ]
                value)
        |> Result.bind (fun () -> ProgramWire.requireBool "committed" value)
        |> Result.bind (fun committed ->
            ProgramWire.requireArray "diagnostics" value
            |> Result.bind (ProgramWire.traverse decodeDiagnostic)
            |> Result.bind (fun diagnostics ->
                ProgramWire.requireArray "notifications" value
                |> Result.bind (ProgramWire.traverse decodeNotification)
                |> Result.bind (fun notifications ->
                    ProgramWire.requireArray "patches" value
                    |> Result.bind (ProgramWire.traverse (ProgramWire.decodeOp witness))
                    |> Result.bind (fun patches ->
                        ProgramWire.requireArray "performed" value
                        |> Result.bind (
                            ProgramWire.traverse (fun item ->
                                match item with
                                | JStr "" ->
                                    ProgramWire.refuse RefusalClass.MissingMember "a performed entry is empty"
                                | JStr capability -> Ok capability
                                | _ ->
                                    ProgramWire.refuse
                                        RefusalClass.MissingMember
                                        "a performed entry is not a capability string")
                        )
                        |> Result.map (fun performed ->
                            { Committed = committed
                              Diagnostics = diagnostics
                              Notifications = notifications
                              Patches = patches
                              Performed = performed })))))
        |> Result.bind (fun report ->
            // The impossible pairing. Two-phase staging leaves exactly one case
            // in which an uncommitted run performed anything, and it is the case
            // a perform-phase failure names — so an uncommitted report claiming
            // work with nothing to explain it is not a document any conformant
            // run produces.
            let performFailed =
                report.Diagnostics
                |> List.exists (fun d ->
                    match d with
                    | ServerDiagnostic.PerformFailed _ -> true
                    | _ -> false)

            if not report.Committed && not (List.isEmpty report.Performed) && not performFailed then
                ProgramWire.refuse
                    RefusalClass.ImpossibleOutcome
                    "an uncommitted outcome reports work performed with no perform-phase failure to explain it"
            else
                Ok report)

    let decodeReport
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (json: string)
        : Result<HandlerReport<'Op>, WireRefusal> =
        ProgramWire.parseDocument json |> Result.bind (decodeReportJson witness)
