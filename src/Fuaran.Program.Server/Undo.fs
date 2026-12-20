namespace Fuaran.Program.Server

open Fuaran.Program.Bounded

// ============================================================================
//  The undo posture, and the undo run (Phase 1977, DECISIONS.md D22).
//
//  `Replay.fs` beside this file answers "may this handler be re-run" from its
//  declared form. This file answers the other question a deployer asks before
//  a program runs: "if it runs, can it be undone — and up to where?" Four
//  answers, read off the stages and the state witness's `Undo` member:
//
//    reversible    every edit has an EXACT inverse, every compute stage is in
//                  the fold's reversible fragment, nothing reaches the world:
//                  the run can be undone to the byte;
//    compensable   every edit has an inverse or a DECLARED compensation (a
//                  saga): the run can be undone in effect, not in history;
//    one-way       a step has neither — a publish with no retraction, a host
//                  call, a notification — and the first such stage is named:
//                  everything before it can still be undone, nothing after;
//    unknown       a place this classification does not decide: a patch the
//                  host applies after return, a compute stage outside the
//                  reversible fragment.
//
//  ── Why reversible versus compensable is the line that matters ─────────────
//  Both can be undone. The difference is the LAW: an inverse obeys one (K9 —
//  applied to the state the op produced, it restores the state the op was
//  applied to, byte for byte), and a compensation obeys none. So a reversible
//  plan can be CHECKED before anything performs — the inverses are folded
//  against the recorded entry state, and a witness whose inverse breaks the
//  law is refused rather than performed — where a compensable plan reaches
//  whatever its compensations reach, and the posture says so by its name. A
//  deployer who reads `reversible` is being told the undo is verifiable; one
//  who reads `compensable` is being told it is declared.
//
//  ── The run is a HANDLER run ────────────────────────────────────────────────
//  The inverse plan is one `ApplyOps` effect run through `Handler.runWith`:
//  the same gate decides `ApplyOps`, the same argument policy bounds every
//  inverse's reach, the same registered performers perform them, and the
//  same two-phase staging holds — so a failed undo step reports how far it got
//  in the `PerformFailed` vocabulary because `residual_is_prefix` is a
//  theorem about this run too (`undo_residual_is_prefix`, proofs/Undo.fst).
//  Then the compute stages' binding writes are reversed by the fold's own
//  inverse (Phase 1976, `BoundedActions.reverse` over each stage's trace), in
//  reverse stage order. The posture's soundness — a plan read `reversible`
//  is undone to the entry state — is `undo_run_restores`.
//
//  ── What is deliberately NOT undone ─────────────────────────────────────────
//  A server read lands a table in a query slot of the binding store. Under the
//  in-memory fold, or an evaluator its host declares a pure read, it is a
//  read: it reaches nothing and the slot is the host's cache, which the
//  re-resolution of a restored tree still reads. The undo leaves it as the
//  run left it, and such a read contributes no reason to the posture. A
//  deployer reading `reversible` reads it of the state axis, the world and the
//  fold's writes; a landed read is none of those.
//
//  A read the host could NOT declare a pure read is staged like a host call
//  (D34): the run records it as `Reached` and the undo refuses there. The
//  posture says so before the run, as `staged-query`, read off the host's
//  declared query posture (D44) — the one input to this classification that
//  is not the declared form.
// ============================================================================

/// WHY a handler is not provably reversible — a closed vocabulary of derived
/// facts, on the replay classification's terms: every arm is something the
/// walk demonstrated about a declared form, never a string a document
/// supplied. The model's `defect`.
[<RequireQualifiedAccess>]
type UndoDefect =
    /// An edit whose `Undo` is a declared compensation, not an exact inverse.
    | CompensatedOp
    /// An edit whose `Undo` is neither.
    | OneWayOp
    /// A host call: it commits somewhere this host does not own, and no
    /// inverse vocabulary exists for it.
    | OpaqueHostCall
    /// A notification: it shipped.
    | OutboundNotification
    /// A read answered by an evaluator the host could not declare a pure read:
    /// staged like a host call (D34), it reached somewhere this host does not
    /// own, and the run's trail records it as `Reached` (D44).
    | StagedQuery
    /// A patch, emitted for the host to apply after return: whether it can be
    /// undone is the host's to say.
    | EmittedPatch
    /// A compute stage outside the fold's reversible fragment (Phase 1976): a
    /// branch with no exit assertion, a parameter bound, a call, a leaf.
    | ComputeOutsideFragment

/// The verdict a handler's reasons carry. The model's `verdict`.
[<RequireQualifiedAccess>]
type UndoVerdict =
    | Reversible
    | Compensable
    | OneWay
    | Unknown

/// One reason, positioned by the stage it was found at — an ORDINAL, never a
/// name, for the replay reason's reason.
type UndoReason = { Stage: int; Defect: UndoDefect }

module UndoCode =

    /// The plan holds a step with no inverse and no compensation: a one-way op,
    /// a host call, a notification. Refused before anything is undone.
    [<Literal>]
    let OneWayStep = "undo-one-way-step"

    /// The plan holds a step this run cannot decide: an emitted patch, or a
    /// compute stage outside the reversible fragment or whose trace cannot be
    /// restored. Refused before anything is undone.
    [<Literal>]
    let UndecidableStep = "undo-undecidable-step"

    /// A plan of exact inverses whose inverses do not fold back to the recorded
    /// entry state (step 0), or, in a plan with a compensation, an exact
    /// inverse that does not restore its own edit's recorded pre-state (that
    /// edit's ordinal): the witness's inverse breaks its law. Refused rather
    /// than performed.
    [<Literal>]
    let InverseDrift = "undo-inverse-drift"

    /// A plan whose run rolled back: there is nothing to undo, and the residual
    /// a perform-phase failure left is the forward outcome's to report — its
    /// `Performed` and, per effect, its `Receipts`, a failing stage's partial
    /// receipt among them (Phase 2224, D68). A partially performed stage
    /// contributes no inverse: an inverse is the witness's law over an op
    /// applied, and a performer's partial write is neither.
    [<Literal>]
    let UncommittedPlan = "undo-uncommitted-plan"

/// A refused undo: the code, the ordinal of the step in the plan it was
/// refused at, and the reason — a capability, or the domain's own one-way
/// reason, which is held to a reach's discipline. The model's `refusal`.
type UndoRefusal =
    { Code: string
      Step: int
      Reason: string }

module Undo =

    // ─── the classification ──────────────────────────────────────────────────

    /// The grade one defect forces. Four defects are PROOFS that a step cannot
    /// be undone at all; one that it can be undone only in effect; two are
    /// places this walk does not decide. The model's `grade`.
    let gradeOfDefect (defect: UndoDefect) : UndoVerdict =
        match defect with
        | UndoDefect.CompensatedOp -> UndoVerdict.Compensable
        | UndoDefect.OneWayOp
        | UndoDefect.OpaqueHostCall
        | UndoDefect.OutboundNotification
        | UndoDefect.StagedQuery -> UndoVerdict.OneWay
        | UndoDefect.EmittedPatch
        | UndoDefect.ComputeOutsideFragment -> UndoVerdict.Unknown

    /// One-way dominates unknown, which dominates compensable, which dominates
    /// reversible: a proof that a step cannot be undone outranks a place the
    /// walk could not decide, and either outranks a declared compensation. The
    /// model's `worst`.
    let worst (a: UndoVerdict) (b: UndoVerdict) : UndoVerdict =
        match a, b with
        | UndoVerdict.OneWay, _
        | _, UndoVerdict.OneWay -> UndoVerdict.OneWay
        | UndoVerdict.Unknown, _
        | _, UndoVerdict.Unknown -> UndoVerdict.Unknown
        | UndoVerdict.Compensable, _
        | _, UndoVerdict.Compensable -> UndoVerdict.Compensable
        | _ -> UndoVerdict.Reversible

    /// The verdict a defect list carries: no defect is the only proof of
    /// `Reversible`. The model's `verdict_of`.
    let verdictOfDefects (defects: UndoDefect list) : UndoVerdict =
        defects
        |> List.fold (fun acc d -> worst acc (gradeOfDefect d)) UndoVerdict.Reversible

    let verdictOfReasons (reasons: UndoReason list) : UndoVerdict =
        reasons |> List.map _.Defect |> verdictOfDefects

    /// The defects of an op sequence, read through the state witness's view to
    /// exhaustion: an edit's class and a load's, a guard nothing, a branch BOTH arms — an
    /// untaken arm still counts, because which arm runs is not decided from
    /// the form — a repeat its body once, an `Each` its LOWERED form (every
    /// element's substituted body, since an op's class may differ once the
    /// element is in it; Phase 1990). The model's `view_defects`.
    let rec defectsOfOps (state: StateWitness<'Node, 'Op>) (ops: 'Op list) : UndoDefect list =
        ops
        |> List.collect (fun op ->
            match state.View op with
            // A load (Phase 2829) moved the planned state, so its class is read
            // as an edit's: the undo of the plan undoes what it loaded.
            | OpView.Edit
            | OpView.Load ->
                match state.Undo op with
                | UndoClass.Inverse _ -> []
                | UndoClass.Compensate _ -> [ UndoDefect.CompensatedOp ]
                | UndoClass.OneWay _ -> [ UndoDefect.OneWayOp ]
            | OpView.Require -> []
            | OpView.Choose(_, whenTrue, whenFalse, _) -> defectsOfOps state whenTrue @ defectsOfOps state whenFalse
            | OpView.Repeat(_, body) -> defectsOfOps state body
            | OpView.Each(Collection.Literal elements, placeholder, body) ->
                defectsOfOps state (StateWitness.lowered state elements placeholder body)
            // A store-bound collection's elements are not in the tree (Phase
            // 1991): its body is read once, with the placeholder standing —
            // the class of an op whose address is a placeholder is the
            // domain's answer for that shape, and the undo trail records every
            // lowered edit the run actually planned.
            | OpView.Each(Collection.Stored _, _, body) -> defectsOfOps state body
            // A value the state holds (Phase 2186) is not in the tree either:
            // its body is read once, with the placeholder standing, on the
            // store-bound collection's terms.
            | OpView.Let(_, _, body) -> defectsOfOps state body)

    /// The defects of one stage. A compute stage is read through Phase 1976's
    /// reversible fragment; a read lands a table and reaches nothing, unless
    /// the host's evaluator is staged (D44); the op arm reads the member; a
    /// host call and a notification reached the world; a patch is the host's
    /// to apply; a report (D45) is not an act and contributes nothing. The model's `stage_defects` at a pure read: the model has no
    /// staged evaluator, so it is the `PureRead` case this function reduces to.
    let defectsOfStage
        (query: QueryPosture)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (stage: HandlerStage<'Action, 'Op>)
        : UndoDefect list =
        match stage with
        | Compute action ->
            if BoundedActions.reversible witness action then
                []
            else
                [ UndoDefect.ComputeOutsideFragment ]
        | Effect effect ->
            match effect with
            | ServerEffect.RunQuery _ ->
                match query with
                | QueryPosture.Reaching -> [ UndoDefect.StagedQuery ]
                | QueryPosture.PureRead -> []
            | ServerEffect.ApplyOps ops -> defectsOfOps witness.State ops |> List.distinct
            | ServerEffect.HostCall _ -> [ UndoDefect.OpaqueHostCall ]
            | ServerEffect.EmitPatch _ -> [ UndoDefect.EmittedPatch ]
            | ServerEffect.Notify _ -> [ UndoDefect.OutboundNotification ]
            // A report (Phase 2195, D45) is not an act: it moved no state and
            // reached nothing, so there is no inverse to run, and the undo
            // leaves the finding standing in the trace of the run it undoes.
            | ServerEffect.Report _ -> []

    /// Every reason a handler is not provably reversible, in stage order —
    /// distinct within a stage, as the replay reasons are. The model's
    /// `reasons`.
    let reasons
        (query: QueryPosture)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : UndoReason list =
        handler.Stages
        |> List.mapi (fun index stage ->
            defectsOfStage query witness stage
            |> List.map (fun defect ->
                { UndoReason.Stage = index
                  Defect = defect }))
        |> List.concat

    /// A handler's undo posture, DERIVED from its declared form and the state
    /// witness's member, before it runs. Never declared beside the handler.
    /// The model's `posture`; `undo_run_restores` is what makes `Reversible`
    /// a claim about the run.
    let posture
        (query: QueryPosture)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : UndoVerdict =
        reasons query witness handler |> verdictOfReasons

    /// The wire spelling of a verdict — a stable token, carried in the demanded
    /// document.
    let verdictTag (verdict: UndoVerdict) : string =
        match verdict with
        | UndoVerdict.Reversible -> "reversible"
        | UndoVerdict.Compensable -> "compensable"
        | UndoVerdict.OneWay -> "one-way"
        | UndoVerdict.Unknown -> "unknown"

    /// The wire spelling of a defect.
    let defectTag (defect: UndoDefect) : string =
        match defect with
        | UndoDefect.CompensatedOp -> "compensated-op"
        | UndoDefect.OneWayOp -> "one-way-op"
        | UndoDefect.OpaqueHostCall -> "opaque-host-call"
        | UndoDefect.OutboundNotification -> "outbound-notification"
        | UndoDefect.StagedQuery -> "staged-query"
        | UndoDefect.EmittedPatch -> "emitted-patch"
        | UndoDefect.ComputeOutsideFragment -> "compute-outside-fragment"

    // ─── the projection join ─────────────────────────────────────────────────

    /// One handler's undo posture, as the demanded-projection document carries
    /// it (version 6).
    let postureOf
        (query: QueryPosture)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : UndoPosture =
        let reasons = reasons query witness handler

        { Handler = handler.Name
          Undo = verdictTag (verdictOfReasons reasons)
          Reasons =
            reasons
            |> List.map (fun r ->
                { UndoReasonDemand.Stage = r.Stage
                  Defect = defectTag r.Defect }) }

    /// Join these handlers' undo postures onto a projection's server tier, on
    /// `Replay.withPostures`'s terms: a projection with NO server tier is
    /// returned unchanged, because attaching a posture would turn "not asked"
    /// into "asked".
    let withPostures
        (query: QueryPosture)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handlers: Handler<'Action, 'Op> seq)
        (projection: DemandedProjection)
        : DemandedProjection =
        match projection.Server with
        | None -> projection
        | Some server ->
            let postures = handlers |> Seq.map (postureOf query witness) |> List.ofSeq

            Demanded.withServer
                { server with
                    Undo = server.Undo @ postures }
                projection

    /// The demanded projection for a tree and the handler registration behind
    /// it, with each reachable handler's replay AND undo postures joined on —
    /// both from the same reachability, so the document cannot describe one
    /// handler set in its capabilities and another in either posture.
    let ofTreeAndHandlers
        (query: QueryPosture)
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        : DemandedProjection =
        Replay.ofTreeAndHandlers query witness handlers root
        |> withPostures query witness (ServerDemanded.reachable witness handlers root)

    // ─── the undo run ────────────────────────────────────────────────────────

    /// The first step of the plan the undo cannot perform, with its ordinal: a
    /// one-way op, a step that reached the world, a compute stage outside the
    /// reversible fragment or whose trace cannot be restored, an emitted
    /// patch. `None` when every step can be undone. The model's
    /// `first_refused`.
    let firstRefused
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (steps: UndoStep<'Node, 'Op, 'Action> list)
        : UndoRefusal option =
        steps
        |> List.indexed
        |> List.tryPick (fun (k, step) ->
            match step with
            | UndoStep.Edit(_, op) ->
                match witness.State.Undo op with
                | UndoClass.OneWay reason ->
                    Some
                        { Code = UndoCode.OneWayStep
                          Step = k
                          Reason = reason }
                | UndoClass.Inverse _
                | UndoClass.Compensate _ -> None
            | UndoStep.Compute(action, trace) ->
                let fold = DispatchPosition.fold witness.Dispatch

                if Budget.loweredSize fold.Action action > Budget.maxLoweredActions then
                    match ProgramWire.limitRefusal "loweredActions" Budget.maxLoweredActions "action" with
                    | Error refusal ->
                        Some
                            { Code = refusal.Class
                              Step = k
                              Reason = refusal.Detail }
                    | Ok() -> None
                elif BoundedActions.reversible witness action && Trace.restorable trace then
                    None
                else
                    Some
                        { Code = UndoCode.UndecidableStep
                          Step = k
                          Reason = "a compute stage outside the reversible fragment, or whose trace is not restorable" }
            | UndoStep.Reached capability ->
                Some
                    { Code = UndoCode.OneWayStep
                      Step = k
                      Reason = capability }
            | UndoStep.Emitted capability ->
                Some
                    { Code = UndoCode.UndecidableStep
                      Step = k
                      Reason = capability })

    /// The inverse PLAN: over the steps in REVERSE plan order — the last edit
    /// first — each edit's inverse or compensation computed from the pre-state
    /// recorded with it, concatenated. The one op sequence the undo performs.
    /// A one-way edit contributes nothing; `firstRefused` reaches it first.
    /// The model's `inverse_plan`.
    let inversePlan (state: StateWitness<'Node, 'Op>) (steps: UndoStep<'Node, 'Op, 'Action> list) : 'Op list =
        steps
        |> List.rev
        |> List.collect (fun step ->
            match step with
            | UndoStep.Edit(pre, op) ->
                match state.Undo op with
                | UndoClass.Inverse inverse -> inverse pre
                | UndoClass.Compensate compensation -> compensation pre
                | UndoClass.OneWay _ -> []
            | UndoStep.Compute _
            | UndoStep.Reached _
            | UndoStep.Emitted _ -> [])

    /// Each op applied in turn through the witness's apply — no gate, no view,
    /// no performer: the pure fold the drift check reads. The model's
    /// `apply_all`.
    let foldInverses (state: StateWitness<'Node, 'Op>) (ops: 'Op list) (tree: 'Node) : Result<'Node, string> =
        ops
        |> List.fold (fun acc op -> acc |> Result.bind (state.Stream.Apply op)) (Ok tree)

    /// Whether every edit of the plan has an EXACT inverse — the plan the
    /// drift check applies to. The model's `all_inverse`.
    let private allInverse (state: StateWitness<'Node, 'Op>) (steps: UndoStep<'Node, 'Op, 'Action> list) : bool =
        steps
        |> List.forall (fun step ->
            match step with
            | UndoStep.Edit(_, op) ->
                match state.Undo op with
                | UndoClass.Inverse _ -> true
                | UndoClass.Compensate _
                | UndoClass.OneWay _ -> false
            | UndoStep.Compute _
            | UndoStep.Reached _
            | UndoStep.Emitted _ -> true)

    /// K9 at ONE recorded edit: the op, applied to the pre-state the trail
    /// recorded with it, then its declared exact inverse computed from that
    /// pre-state, answers the pre-state byte for byte through `Canonical`. A
    /// compensation and a one-way op obey no law and pass. The model's
    /// `edit_lawful`.
    let private editLawful (state: StateWitness<'Node, 'Op>) (pre: 'Node) (op: 'Op) : bool =
        match state.Undo op with
        | UndoClass.Inverse inverse ->
            match state.Stream.Apply op pre with
            | Error _ -> false
            | Ok post ->
                match foldInverses state (inverse pre) post with
                | Error _ -> false
                | Ok back -> state.Canonical back = state.Canonical pre
        | UndoClass.Compensate _
        | UndoClass.OneWay _ -> true

    /// The drift check, before anything performs. A plan of exact inverses is
    /// folded whole against the recorded entry state, and a drift names step
    /// 0. A plan with a compensation in it has no entry state to fold back
    /// to, so each of its exact inverses is checked at its own recorded
    /// pre-state and the first that breaks K9 is named by its ordinal:
    /// without it, an inverse that cannot be derived and answers nothing
    /// would run as nothing and be reported undone (D105). The model's `drift`.
    let private drift
        (state: StateWitness<'Node, 'Op>)
        (entry: 'Node)
        (steps: UndoStep<'Node, 'Op, 'Action> list)
        (inverses: 'Op list)
        (post: 'Node)
        : UndoRefusal option =
        if allInverse state steps then
            match foldInverses state inverses post with
            | Ok restored when state.Canonical restored = state.Canonical entry -> None
            | _ ->
                Some
                    { Code = UndoCode.InverseDrift
                      Step = 0
                      Reason = "the declared inverses do not fold back to the recorded entry state" }
        else
            steps
            |> List.indexed
            |> List.tryPick (fun (k, step) ->
                match step with
                | UndoStep.Edit(pre, op) when not (editLawful state pre op) ->
                    Some
                        { Code = UndoCode.InverseDrift
                          Step = k
                          Reason = "an exact inverse does not restore the state its edit was applied to" }
                | _ -> None)

    /// The compute stages' binding writes reversed, in reverse stage order, by
    /// the fold's own inverse (Phase 1976): each stage's `reverse` over its
    /// trace, folded by `runReversed` on the bindings the later stages' undo
    /// left. The model's `restore`, whose restorer is this. A reversed fold's
    /// diagnostics are returned beside the bindings, so a reversal that
    /// halted is reported rather than silent.
    let restoreBindings
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (nodeId: string)
        (steps: UndoStep<'Node, 'Op, 'Action> list)
        (bindings: 'Store)
        : 'Store * ServerDiagnostic list =
        steps
        |> List.rev
        |> List.fold
            (fun (bindings, diagnostics) step ->
                match step with
                | UndoStep.Compute(action, trace) ->
                    let fold = DispatchPosition.fold witness.Dispatch

                    if Budget.loweredSize fold.Action action > Budget.maxLoweredActions then
                        let reason =
                            match ProgramWire.limitRefusal "loweredActions" Budget.maxLoweredActions "action" with
                            | Error refusal -> refusal.Class + ": " + refusal.Detail
                            | Ok() -> ""

                        bindings,
                        diagnostics
                        @ [ ServerDiagnostic.Bounded(
                                BoundedDiagnostic.Refused(nodeId, fold.Action.Describe action, reason)
                            ) ]
                    else
                        let reversed = BoundedActions.reverse witness action trace
                        let outcome = BoundedActions.runReversed witness nodeId reversed bindings

                        outcome.Store, diagnostics @ (outcome.Diagnostics |> List.map ServerDiagnostic.Bounded)
                | UndoStep.Edit _
                | UndoStep.Reached _
                | UndoStep.Emitted _ -> bindings, diagnostics)
            (bindings, [])

    /// UNDO a committed run, through the same registry, performance and
    /// resolver the run went through, against the store it left. In this
    /// order: a plan that did not commit is refused (nothing to undo); the
    /// first step the undo cannot perform is refused, NAMED, before anything
    /// is undone; a plan of exact inverses is checked to fold back to the
    /// recorded entry state, and in a plan with a compensation each exact
    /// inverse is checked at its own recorded pre-state, before anything
    /// performs; then the inverse plan
    /// runs as ONE `ApplyOps` effect through `Handler.runWith` — the gate, the
    /// argument policy, the registered performers and the two-phase staging
    /// the forward run went through — and, on commit, the compute stages'
    /// binding writes are reversed in reverse stage order. The outcome is the
    /// undo's own handler outcome: `Performed` is the inverses that ran, and a
    /// `PerformFailed` names the one that did not, with the ones before it
    /// run and not taken back — the perform-failure vocabulary, because this
    /// IS a handler run (`undo_residual_is_prefix`). The model's `undo_run`.
    let rec run
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (plan: UndoPlan<'Node, 'Op, 'Action>)
        (post: ServerStore<'Node, 'Store>)
        : Result<HandlerOutcome<'Node, 'Store, 'Op, 'Effect>, UndoRefusal> =
        runAt
            (fun undoing store -> Handler.runWith witness registry performance resolve nodeId undoing store, [])
            witness
            nodeId
            plan
            post
        |> Result.map fst

    /// `run` over the way the inverse handler is run: the plain run, or the
    /// run checked at its phase boundary (Phase 2970).
    and private runAt
        (runHandler:
            Handler<'Action, 'Op>
                -> ServerStore<'Node, 'Store>
                -> HandlerOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (nodeId: string)
        (plan: UndoPlan<'Node, 'Op, 'Action>)
        (post: ServerStore<'Node, 'Store>)
        : Result<HandlerOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list, UndoRefusal> =
        if not plan.Committed then
            Error
                { Code = UndoCode.UncommittedPlan
                  Step = 0
                  Reason = "the run rolled back" }
        else
            match firstRefused witness plan.Steps with
            | Some refusal -> Error refusal
            | None ->
                let state = witness.State
                let inverses = inversePlan state plan.Steps

                match drift state plan.Entry plan.Steps inverses post.Tree with
                | Some refusal -> Error refusal
                | None ->
                    let undoing: Handler<'Action, 'Op> =
                        { Name = plan.Handler
                          Stages = [ Effect(ServerEffect.ApplyOps inverses) ] }

                    let outcome, breaches = runHandler undoing post

                    if outcome.Committed then
                        let bindings, diagnostics =
                            restoreBindings witness nodeId plan.Steps outcome.Store.Bindings

                        Ok(
                            { outcome with
                                Store =
                                    { outcome.Store with
                                        Bindings = bindings }
                                Diagnostics = outcome.Diagnostics @ diagnostics },
                            breaches
                        )
                    else
                        Ok(outcome, breaches)

    /// `run`, with the program's declared invariants checked at the end of the
    /// undo (D85 §4): the STATE-form invariants only, at the inverse handler's
    /// phase boundary, against the tree the inverse ops leave. An undo that
    /// would breach performs nothing and leaves the state as it was before the
    /// undo (`Handler.runWithChecked`; the outcome is uncommitted and no
    /// binding is restored), and the breaches are returned beside it. Store
    /// forms are not read here: an undo restores the compute stages' bindings
    /// after its boundary, so the boundary's bindings are not the ones it
    /// leaves. The refusals before anything runs are `run`'s, unchanged.
    let runChecked
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (invariants: Invariant<'Expr, 'Op> list)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (plan: UndoPlan<'Node, 'Op, 'Action>)
        (post: ServerStore<'Node, 'Store>)
        : Result<HandlerOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list, UndoRefusal> =
        let stateForms =
            invariants
            |> List.filter (fun invariant ->
                match invariant.Condition with
                | InvariantCondition.OverState _ -> true
                | InvariantCondition.OverStore _ -> false)

        runAt
            (fun undoing store ->
                Handler.runWithChecked witness stateForms registry performance resolve nodeId undoing store)
            witness
            nodeId
            plan
            post

    /// Human-readable, log-safe rendering of a refusal: the code, the step's
    /// ordinal and the reason — a capability, or the domain's own reason.
    let describe (refusal: UndoRefusal) : string =
        refusal.Code + "@" + string refusal.Step + ": " + refusal.Reason
