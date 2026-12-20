module Fuaran.Program.Tests.ToyStagingOracleTests

// ============================================================================
//  fuaran#2017 — the differential hosts for the proved staging (Phase 1717),
//  the proved undo (Phase 1977) and the proved effect gate (Phase 1759, with
//  the op contract of Phases 1981 and 1984), at the TOY witness.
//
//  The three models (`proofs/oracle/Staging.fs`, `Undo.fs`, `EffectGate.fs`)
//  are generic in the tree, the bindings, the values, the ops, the queries,
//  the actions, the client effects and the fold's diagnostics. Until this
//  file, the only host that ran them beside production instantiated them at
//  the UI tier's types — so the evidence that the extractions ARE the code
//  was evidence about one witness, and it lived in a test project that
//  reaches the UI tier. Here the same comparisons run at the toy witness
//  (`ToyDomain`: node `ToyNode`, action `ToyAction`, store `ToyStore`, op
//  `ToyOp`, effect `ToyEffect`), in a project that reaches no UI type at all.
//
//  The structure is the UI host's, case for case: a translation layer that
//  builds the model's witness and registry from PRODUCTION's members (the
//  assumed rung), so that the only thing that can disagree with production is
//  the extraction; a scripted performer that fails at every position of a
//  staged list; and the three checks — outcomes, the performers' logs, and
//  the handler's claim about what ran outside against the log — every one of
//  which a GO RED case below shows losing.
//
//  Where the UI corpus leans on something the shipped toy witness does not
//  have, it is COMPOSED here over the toy's own types, never added to the
//  toy: an apply that can refuse (the toy's relabel is total), an op-channel
//  guard, and an undo classing some ops compensable and one-way. Each
//  composition is named and explained where it is declared.
//
//  Since fuaran#2212 the models reach the two arms the suites alone used to
//  pin: a read under a REACHING query evaluator (staged like a host call,
//  D34/D44) and the `Report` arm (D45). The corpus draws handlers under a
//  staging evaluator posture and reporting programs, the effect mapping
//  carries `Report`, the postures compare both closed defect vocabularies,
//  and a durable host at the end of the file runs the journaled read and the
//  journaled finding beside `Durable.run`.
// ============================================================================

open System
open Expecto
open Fuaran.Core
open Fuaran.Policy
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

// ─── The toy witness, composed ──────────────────────────────────────────────

type private ToyWitness = FullWitness<ToyNode, ToyAction, ToyExpr, ToyStore, ToyOp, ToyEffect>
type private ToyHandler = Handler<ToyAction, ToyOp>
type private ToyStage = HandlerStage<ToyAction, ToyOp>
type private ToyServerStore = ServerStore<ToyNode, ToyStore>
type private ToyOutcome = HandlerOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>

/// A label that CHECKS rather than writes: `Relabel(id, "=x")` asks that node
/// `id` holds the literal label `x`. Under the strict apply below it refuses
/// when the node holds anything else; applied as an edit it writes the label
/// `"=x"` itself, so an edit of this shape is visible in the tree and a guard
/// of this shape, whose answer is discarded, is not.
let private checks (label: string) =
    label.StartsWith("=", StringComparison.Ordinal)

let rec private find (id: string) (node: ToyNode) : ToyNode option =
    if node.Id = id then
        Some node
    else
        node.Children |> List.tryPick (find id)

/// The toy's relabel is TOTAL — it answers `Ok` for a node that is not in the
/// tree — so the shipped toy has no apply refusal, and the `ApplyOps` arm's
/// halt clause would be unreachable at it. This apply refuses a relabel of an
/// absent node and a check whose node does not hold the label it names, and
/// otherwise IS the toy's own apply. Every case below runs over it: the
/// halt clause is what several of the UI corpus's cases exist to reach.
let private strictApply (op: ToyOp) (tree: ToyNode) : Result<ToyNode, string> =
    match op with
    | Relabel(id, label) ->
        match find id tree with
        | None -> Error(sprintf "no node '%s' in the tree" id)
        | Some node when checks label && node.Label <> Const(JStr(label.Substring 1)) ->
            Error(sprintf "node '%s' does not hold '%s'" id (label.Substring 1))
        | Some _ -> ToyDomain.witness.State.Stream.Apply op tree

let private witness: ToyWitness =
    { ToyDomain.witness with
        State =
            { ToyDomain.witness.State with
                Stream =
                    { ToyDomain.witness.State.Stream with
                        Apply = strictApply } } }

/// The toy with an op-channel GUARD (Phase 1974): a CHECK relabel is viewed as
/// one. It resolves to a refusal exactly when its node does not hold the label
/// as planned, and the label it would have written is discarded. The toy
/// itself views every op as an edit; this composition exists so the
/// differential reaches the guard clause of the `ApplyOps` arm.
let private guardedWitness: ToyWitness =
    { witness with
        State =
            { witness.State with
                View =
                    fun op ->
                        match op with
                        | Relabel(_, label) when checks label -> OpView.Require
                        | _ -> OpView.Edit } }

/// A relabel whose label starts with `~` is a LOAD (Phase 2979, D79): applied
/// to the plan as the relabel it is, the marker stripped, and never staged.
let private loads (label: string) =
    label.StartsWith("~", StringComparison.Ordinal)

/// The toy with a plan-only op (Phase 2979): a `~` relabel is viewed as a
/// load. It moves the planned state exactly as an edit does — the ops after
/// it plan against what it wrote — and is never staged, so no performer is
/// handed it and no receipt answers for it. Built over the guard composition,
/// so a check after a load reads what the load loaded, as the verb witness's
/// `load-then-write` does (`VerbWitnessTests`, Phase 2829). This composition
/// exists so the differential reaches the `OLoad` clause of the `ApplyOps`
/// arm, and the state a performer is handed when a load FOLLOWS the last edit.
let private loadingWitness: ToyWitness =
    { guardedWitness with
        State =
            { guardedWitness.State with
                Stream =
                    { guardedWitness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) when loads label ->
                                    strictApply (Relabel(id, label.Substring 1)) tree
                                | _ -> strictApply op tree }
                View =
                    fun op ->
                        match op with
                        | Relabel(_, label) when loads label -> OpView.Load
                        | _ -> guardedWitness.State.View op } }

/// The canonical bytes every comparison below reads a tree by. NOT the
/// witness's `Canonical`, which renders ids and children only — a relabel is
/// invisible to it — but the toy codec's full rendering, labels included, so
/// two trees that differ in any label compare unequal.
let private render (node: ToyNode) : string = ToyWire.renderNode node

// ─── Translation: production ⇄ the model ────────────────────────────────────

type private Query = DataSource * Fuaran.Compute.Transform list
type private Performer = JVal -> Result<JVal, string>

type private ModelWitness =
    Staging.witness<ToyNode, ToyStore, JVal, ToyOp, Query, ToyAction, ToyEffect, BoundedDiagnostic>

type private ModelRegistry = Staging.registry<ToyNode, JVal, ToyOp, Query, Performer>
type private ModelStage = Staging.stage<ToyAction, JVal, ToyOp, Query>
type private ModelStore = Staging.store<ToyNode, ToyStore>

type private ModelOutcome = Staging.outcome<ToyNode, ToyStore, JVal, ToyOp, ToyEffect, BoundedDiagnostic>

let private modelOpt (value: 'T option) : Staging.opt<'T> =
    match value with
    | Some v -> Staging.OSome v
    | None -> Staging.ONone

let private modelRes (value: Result<'T, string>) : Staging.res<'T> =
    match value with
    | Ok v -> Staging.ROk v
    | Error e -> Staging.RErr e

/// The model's finding is production's, member for member (Phase 2212).
let private modelFinding (finding: Finding) : Staging.finding =
    { f_code = finding.Code
      f_severity = finding.Severity
      f_message = finding.Message }

let private productionFinding (finding: Staging.finding) : Finding =
    { Code = finding.f_code
      Severity = finding.f_severity
      Message = finding.f_message }

/// The host's query posture as the model reads it (Phase 2212, D44).
let private modelPosture (posture: QueryPosture) : Staging.query_posture =
    match posture with
    | QueryPosture.PureRead -> Staging.PureRead
    | QueryPosture.Reaching -> Staging.Reaching

/// The evaluator production asks: the registry's, or the in-memory fold where
/// the host registered none (Phase 1905, D34) — the member `Handler.runEffect`
/// reads, so a declared pure read is asked through the host's own evaluator
/// here too, and a reaching one is what the staged call closes over.
let private evaluatorOf (registry: ServerEffectRegistry) : QueryEvaluator =
    registry.QueryEvaluator |> Option.defaultValue QueryEvaluator.inMemory

let private modelWitness
    (witness: ToyWitness)
    (registry: ServerEffectRegistry)
    (resolve: string -> Result<Table, Fuaran.Compute.EvalError>)
    : ModelWitness =
    let evaluator = evaluatorOf registry

    { w_compute =
        fun nodeId action bindings ->
            let outcome = BoundedActions.runInert witness nodeId action bindings

            { bo_store = outcome.Store
              bo_effects = outcome.Effects
              bo_diagnostics = outcome.Diagnostics }
      // What undoes a compute stage's binding writes (Phase 1977): the fold's
      // own reversal over the trace the traced run records — production's
      // `Undo.restoreBindings` step, built from the same `reverse` and
      // `runReversed` — or nothing when the action is outside the reversible
      // fragment or the trace is not restorable.
      w_undo_compute =
        fun nodeId action bindings ->
            let _, (), trace =
                BoundedActions.runTraced witness HandlerArm.inert nodeId action bindings ()

            if BoundedActions.reversible witness action && Trace.restorable trace then
                Staging.OSome(fun (b: ToyStore) ->
                    (BoundedActions.runReversed witness nodeId (BoundedActions.reverse witness action trace) b).Store)
            else
                Staging.ONone
      // The pure read: production's evaluator asked, its fault described as
      // the halt reason, its table landed — `QueryFault.describe` is the one
      // mapping, read from production rather than restated arm by arm, so an
      // arm whose text moved would surface here as a divergence.
      w_query =
        fun name (source, pipeline) bindings ->
            evaluator.Evaluate source pipeline resolve
            |> Result.map (fun table -> witness.Dispatch.Store.LandQuery name table bindings)
            |> Result.mapError QueryFault.describe
            |> modelRes
      // A staged read's answer landed (Phase 2212): the value the durable
      // wrapper carries — the table in the column codec's canonical form —
      // decoded and landed in its query slot, production's `decodeAnswer`
      // then `LandQuery`. The model's arrow is TOTAL, and a value that does
      // not decode cannot reach it: an invoked evaluator answers through
      // `encodeAnswer`, and a served record that does not decode is read as
      // a refusal at the journal snapshot (`plainJournal`, below) — the
      // model's stated assumption — so the arm below is unreachable and
      // says so rather than inventing a landing.
      w_land_query =
        fun slot value bindings ->
            match QueryEvaluator.decodeAnswer (Ok value) with
            | Ok table -> witness.Dispatch.Store.LandQuery slot table bindings
            | Error _ ->
                invalidOp
                    "unreachable: a staged read's answer that does not decode is a snapshot refusal, never a landing"
      w_apply = fun op tree -> witness.State.Stream.Apply op tree |> modelRes
      // The production `View`, taken to exhaustion — the model's `w_op_view`.
      // The toy's op is only ever an edit or (under the guard composition) a
      // guard, but the translation is total, as the UI host's is, so a
      // composition that viewed a relabel as a branch, a repeat or an `Each`
      // would reach the model translated rather than refused.
      w_op_view =
        let rec view (op: ToyOp) : Staging.op_view<JVal, ToyOp> =
            match witness.State.View op with
            | OpView.Edit -> Staging.OEdit op
            // A load (Phase 2829, D79): the model's plan-only op (Phase 2979),
            // applied to the planned state as an edit is and never staged.
            | OpView.Load -> Staging.OLoad op
            | OpView.Require -> Staging.ORequire op
            | OpView.Choose(entry, whenTrue, whenFalse, exit) ->
                Staging.OChoose(entry, whenTrue |> List.map view, whenFalse |> List.map view, modelOpt exit)
            | OpView.Repeat(count, body) -> Staging.ORepeat(bigint count, body |> List.map view)
            | OpView.Each(Collection.Literal elements, placeholder, body) ->
                Staging.OEach(
                    elements
                    |> List.map (fun element -> body |> List.map (witness.State.Substitute placeholder element >> view))
                )
            // A collection the state holds (Phase 1991): the toy's state holds
            // none and no toy op views as one, so the translation is total
            // over an extent the toy never answers — `w_read_extent` below
            // answers none, and the model refuses the shape exactly as the
            // plan would refuse a collection the state does not hold. The
            // shape is exercised at the grid witness (`GridWitnessTests`).
            | OpView.Each(Collection.Stored(collection, ceiling), _, _) ->
                Staging.OEachOf(collection.Name, bigint (max ceiling 0), [], [])
            // A value the state holds (Phase 2186): the toy's state holds
            // none and no toy op views as a binding, so the translation is
            // total over a value the toy never resolves — `w_resolve` below
            // answers none, and the model refuses the shape exactly as the
            // plan would refuse an unresolved value. The shape is exercised
            // at the grid witness (`GridWitnessTests`, Phase 2186).
            | OpView.Let(_, value, _) -> Staging.OLetOf(value.Name, JArr [], [])

        view
      // The toy's state holds no collection, and no value.
      w_read_extent = fun _ _ -> Staging.ONone
      w_resolve = fun _ _ -> Staging.NotResolved
      w_assign = witness.Dispatch.Store.Assign
      // The landing-slot refusal as production renders it: the
      // reserved-namespace text over this witness's predicate and prefix.
      w_slot_refused =
        fun key ->
            if witness.Dispatch.Store.IsReserved key then
                Staging.OSome(
                    sprintf
                        "landing slot is under the host-reserved '%s' namespace"
                        witness.Dispatch.Store.ReservedPrefix
                )
            else
                Staging.ONone }

let private modelEffect (effect: ServerEffect<ToyOp>) : Staging.server_effect<JVal, ToyOp, Query> =
    match effect with
    | ServerEffect.RunQuery(name, source, pipeline) -> Staging.RunQuery(name, (source, pipeline))
    | ServerEffect.ApplyOps ops -> Staging.ApplyOps ops
    | ServerEffect.HostCall(fn, args, into) -> Staging.HostCall(fn, args, modelOpt into)
    | ServerEffect.EmitPatch ops -> Staging.EmitPatch ops
    | ServerEffect.Notify(channel, payload) -> Staging.Notify(channel, payload)
    | ServerEffect.Report finding -> Staging.Report(modelFinding finding)

/// `modelEffect` reversed, for the checks whose vocabulary is production's.
let private productionEffect (effect: Staging.server_effect<JVal, ToyOp, Query>) : ServerEffect<ToyOp> =
    match effect with
    | Staging.RunQuery(name, (source, pipeline)) -> ServerEffect.RunQuery(name, source, pipeline)
    | Staging.ApplyOps ops -> ServerEffect.ApplyOps ops
    | Staging.HostCall(fn, args, into) ->
        ServerEffect.HostCall(
            fn,
            args,
            (match into with
             | Staging.OSome key -> Some key
             | Staging.ONone -> None)
        )
    | Staging.EmitPatch ops -> ServerEffect.EmitPatch ops
    | Staging.Notify(channel, payload) -> ServerEffect.Notify(channel, payload)
    | Staging.Report finding -> ServerEffect.Report(productionFinding finding)

let private modelStage (stage: ToyStage) : ModelStage =
    match stage with
    | Compute action -> Staging.SCompute action
    | Effect effect -> Staging.SEffect(modelEffect effect)

/// The registry, split as the model splits it: the LOOKUP answers the closure
/// as an opaque token, and the BEHAVIOUR applies it. The argument policy is
/// consulted on the production effect, through production's own check over
/// the toy's state axis, because the policy's vocabulary is production's.
let private modelRegistry
    (performance: OpPerformance<ToyNode, ToyOp>)
    (resolve: string -> Result<Table, Fuaran.Compute.EvalError>)
    (registry: ServerEffectRegistry)
    : ModelRegistry =
    let evaluator = evaluatorOf registry

    { r_gate = registry.Gate
      r_policy =
        fun effect ->
            match ServerEffectRegistry.decideEffect witness.State registry (productionEffect effect) with
            | Ok() -> Staging.ONone
            | Error reason -> Staging.OSome reason
      r_lookup = fun fn -> Map.tryFind fn registry.HostFunctions |> modelOpt
      r_perf = fun performer args -> performer args |> modelRes
      // The host's declaration, off the registry (Phase 2212, D44): the one
      // fact the run and the static postures consult.
      r_query_posture = modelPosture (ServerEffectRegistry.queryPosture registry)
      // What a reaching read is staged AS (Phase 2212): production's own
      // closure over the evaluator, the source, the pipeline and the
      // resolver, answering through `encodeAnswer` — the value the durable
      // wrapper journals — with an inert argument, the shape `r_op_perform`
      // already takes.
      r_query_stage =
        fun _ (source, pipeline) ->
            (fun (_: JVal) -> QueryEvaluator.encodeAnswer (evaluator.Evaluate source pipeline resolve)), JObj []
      // The recorder (Phase 2212, D45): production's own, over the model's
      // finding — the finding itself here, the journaled record under the
      // durable host at the end of this file.
      r_record =
        fun finding ->
            registry.RecordFinding(productionFinding finding)
            |> Result.map modelFinding
            |> modelRes
      // The op performer, split as the model splits it: the TOKEN is
      // production's own closure over the state as of the op and the op, the
      // argument inert — the shape production stages.
      r_op_perform =
        match performance with
        | OpPerformance.InMemory -> Staging.ONone
        // The prefix (Phase 2165) is outside the Staging model's token: the
        // performers this oracle stages read none of it, so the model's side
        // hands the entry prefix — `proofs.json`, `op-prefix-out-of-model`.
        | OpPerformance.Performed perform ->
            // The model's receipt is the DETAIL (Phase 2197, D43): the
            // performers this oracle stages name no typed write.
            Staging.OSome(fun state op ->
                (fun (_: JVal) ->
                    perform (OpPrefix.atEntry state) state op
                    |> Result.map _.Detail
                    |> Result.mapError _.Reason),
                JObj []) }

let private productionDiagnostic (diagnostic: Staging.diagnostic<BoundedDiagnostic>) : ServerDiagnostic =
    match diagnostic with
    | Staging.Bounded inner -> ServerDiagnostic.Bounded inner
    | Staging.Denied(Staging.Unregistered capability) ->
        ServerDiagnostic.Denied(ServerEffectDenial.Unregistered capability)
    | Staging.Denied(Staging.GateRefused capability) ->
        ServerDiagnostic.Denied(ServerEffectDenial.GateRefused capability)
    | Staging.Failed(capability, reason) -> ServerDiagnostic.Failed(capability, reason)
    | Staging.PerformFailed(capability, reason) -> ServerDiagnostic.PerformFailed(capability, reason)

/// The model's outcome in production's shape, so ONE projection serves both.
let private productionShaped (outcome: ModelOutcome) : ToyOutcome =
    { Store =
        { Tree = outcome.oc_store.st_tree
          Bindings = outcome.oc_store.st_bindings }
      Committed = outcome.oc_committed
      Performed = outcome.oc_performed
      Patches = outcome.oc_patches
      Notifications = outcome.oc_notifications
      ClientEffects = outcome.oc_client_effects
      Diagnostics = outcome.oc_diagnostics |> List.map productionDiagnostic
      // The model carries no flow decisions (DECISIONS.md D25), and the
      // projection below does not compare them.
      Flow = []
      // Nor any typed receipts (Phase 2197, D43): its performers return a
      // detail, and the projection below does not compare them.
      Receipts = []
      // The findings, in program order (Phase 2212, D45).
      Findings = outcome.oc_findings |> List.map productionFinding }

/// The comparable projection: the tree by the toy codec's canonical bytes
/// (labels included), the store — whose one channel is where the toy lands a
/// query too, so the query slots are compared here rather than apart — the
/// verdict, the audit trail, the patches, the notifications, the effects by
/// the toy's shipped emitter, the diagnostics, and the findings in order
/// (Phase 2212).
let private projectionOf (outcome: ToyOutcome) =
    {| Tree = render outcome.Store.Tree
       State = outcome.Store.Bindings |> Map.map (fun _ v -> sprintf "%A" v)
       Committed = outcome.Committed
       Performed = outcome.Performed
       Patches = outcome.Patches |> List.map (sprintf "%A")
       Notifications = outcome.Notifications
       Effects = outcome.ClientEffects |> List.map ToyWire.encodeEffect
       Diagnostics = outcome.Diagnostics |> List.map (sprintf "%A")
       Findings = outcome.Findings |}

let private runModel
    (witness: ToyWitness)
    (performance: OpPerformance<ToyNode, ToyOp>)
    (registry: ServerEffectRegistry)
    (resolve: string -> Result<Table, Fuaran.Compute.EvalError>)
    (nodeId: string)
    (handler: ToyHandler)
    (store: ToyServerStore)
    : ToyOutcome =
    Staging.run
        (modelWitness witness registry resolve)
        (modelRegistry performance resolve registry)
        nodeId
        (handler.Stages |> List.map modelStage)
        { st_tree = store.Tree
          st_bindings = store.Bindings }
    |> productionShaped

// ─── The scripted performer ─────────────────────────────────────────────────

/// What a performer actually did: the CAPABILITIES it was invoked under, in
/// invocation order — `host:<fn>` for a host function, `ApplyOps` for an op
/// under a registered op performer. The ground truth every claim below is
/// checked against.
type private Log = System.Collections.Generic.List<string>

/// A scripted performer's two faces over ONE counter: the host functions, by
/// name, and the op performer. One counter, because the perform phase runs
/// ops and host calls through one loop in plan order, and a failure position
/// counts across both.
type private Scripted =
    {
        Host: string -> Performer
        Op: ToyNode -> ToyOp -> Result<JVal, string>
        /// The REACHING evaluator (Phase 2212): the in-memory fold behind the
        /// same counter, under `RunQuery`, so a staged read is a position of
        /// the one staged list and a failure position counts it beside the
        /// host calls and the ops.
        Query: QueryEvaluator
        /// The state the op performer was handed with each op, canonically
        /// rendered, in invocation order — compared across the two sides, so
        /// the model's `staged_from` and production's staged op agree on
        /// WHICH state travels with each op, not only on which op.
        Handed: System.Collections.Generic.List<string>
    }

/// A performer that counts its invocations across every name it is
/// registered under — and every op it performs — and refuses at ONE position,
/// or never. Each run builds a fresh one, so production and the model each
/// start from zero.
let private scripted (log: Log) (failAt: int option) : Scripted =
    let calls = ref 0
    let handed = System.Collections.Generic.List<string>()

    let ask (capability: string) : Result<unit, string> =
        let position = calls.Value
        calls.Value <- position + 1
        log.Add capability

        match failAt with
        | Some k when k = position -> Error(sprintf "scripted refusal at position %d" k)
        | _ -> Ok()

    { Host = fun name -> fun _ -> ask ("host:" + name) |> Result.map (fun () -> JStr(sprintf "ran:%s" name))
      Op =
        fun state _ ->
            handed.Add(render state)
            ask "ApplyOps" |> Result.map (fun () -> JObj [])
      Query =
        QueryEvaluator.reaching (fun source pipeline resolve ->
            match ask "RunQuery" with
            | Error reason -> Error(QueryFault.Host reason)
            | Ok() ->
                // The fold's OWN refusal — an unresolvable source — is a
                // perform-phase failure the script did not choose; the log
                // marks it so the claim against the log can stop there.
                match QueryEvaluator.fold source pipeline resolve with
                | Ok table -> Ok table
                | Error fault ->
                    log.Add "refused:RunQuery"
                    Error fault)
      Handed = handed }

type private StagingCase =
    {
        Name: string
        Origin: string
        Functions: string list
        Handler: ToyHandler
        Store: ToyServerStore
        /// Wraps the permissive, fully-registered registry — the gate and the
        /// constraints a case narrows with.
        Shape: ServerEffectRegistry -> ServerEffectRegistry
        Resolve: string -> Result<Table, Fuaran.Compute.EvalError>
        /// Whether this case registers the scripted OP performer, making
        /// `ApplyOps` a staged arm; `false` is in memory.
        PerformOps: bool
        /// Whether this case runs under the guard composition.
        Guarded: bool
        /// Whether this case runs under the loading composition (Phase 2979),
        /// which carries the guard composition too.
        Loading: bool
        /// Whether this case registers the scripted REACHING evaluator (Phase
        /// 2212), making `RunQuery` a staged arm; `false` is the host's
        /// declared posture — the fold, or whatever `Shape` registers.
        StagedReads: bool
    }

let private witnessOf (case: StagingCase) : ToyWitness =
    if case.Loading then loadingWitness
    elif case.Guarded then guardedWitness
    else witness

let private performanceOf (case: StagingCase) (s: Scripted) : OpPerformance<ToyNode, ToyOp> =
    if case.PerformOps then
        OpPerformance.performedWithDetail s.Op
    else
        OpPerformance.InMemory

let private registryFor (case: StagingCase) (s: Scripted) : ServerEffectRegistry =
    case.Functions
    |> List.fold (fun r fn -> ServerEffectRegistry.register fn (s.Host fn) r) ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.permissive
    |> (if case.StagedReads then
            ServerEffectRegistry.withQueryEvaluator s.Query
        else
            id)
    |> case.Shape

/// One run of one case, on both sides, at one failure position.
type private Run =
    { Production: ToyOutcome
      ProductionLog: string list
      ProductionHanded: string list
      Model: ToyOutcome
      ModelLog: string list
      ModelHanded: string list }

let private runCase (case: StagingCase) (failAt: int option) : Run =
    let productionLog = Log()
    let modelLog = Log()

    let productionScript = scripted productionLog failAt
    let modelScript = scripted modelLog failAt

    let production =
        Handler.runWith
            (witnessOf case)
            (registryFor case productionScript)
            (performanceOf case productionScript)
            case.Resolve
            "call"
            case.Handler
            case.Store

    let model =
        runModel
            (witnessOf case)
            (performanceOf case modelScript)
            (registryFor case modelScript)
            case.Resolve
            "call"
            case.Handler
            case.Store

    { Production = production
      ProductionLog = List.ofSeq productionLog
      ProductionHanded = List.ofSeq productionScript.Handed
      Model = model
      ModelLog = List.ofSeq modelLog
      ModelHanded = List.ofSeq modelScript.Handed }

/// `Performed`'s external suffix — what the handler CLAIMS ran outside: its
/// host calls; under a registered op performer, its ops; under a reaching
/// evaluator, its reads (Phase 2212). In memory an `ApplyOps` entry is the
/// plan phase's and is not a claim about the outside, and under a pure read
/// neither is a `RunQuery` entry.
let private claimedExternal (case: StagingCase) (outcome: ToyOutcome) =
    outcome.Performed
    |> List.filter (fun c ->
        c.StartsWith("host:", StringComparison.Ordinal)
        || (case.PerformOps && c = "ApplyOps")
        || (case.StagedReads && c = "RunQuery"))

/// The whole comparison, as a reported divergence or nothing. Three checks:
/// the two outcomes project equal; the two performers were asked the same
/// things in the same order (and the op performers handed the same states);
/// and production's claim about what ran outside is the performer's own log,
/// bar the refused call. The third is the one the go-red case defeats.
let private divergence (case: StagingCase) (failAt: int option) (run: Run) : string option =
    let where =
        sprintf
            "%s (%s), failure at %s"
            case.Name
            case.Origin
            (failAt |> Option.map string |> Option.defaultValue "none")

    let production = projectionOf run.Production
    let model = projectionOf run.Model

    if production <> model then
        Some(sprintf "%s: the outcomes differ\n  production: %A\n  model:      %A" where production model)
    elif run.ProductionLog <> run.ModelLog then
        Some(
            sprintf
                "%s: the performers were asked different things\n  production: %A\n  model:      %A"
                where
                run.ProductionLog
                run.ModelLog
        )
    elif run.ProductionHanded <> run.ModelHanded then
        Some(
            sprintf
                "%s: the op performers were handed different states\n  production: %A\n  model:      %A"
                where
                run.ProductionHanded
                run.ModelHanded
        )
    else
        // What ran, per the log, minus the refused call — the log records an
        // invocation the moment it is asked, and a refused one is asked and
        // not performed: the scripted refusal at the position, or a staged
        // read's own refusal, which the evaluator marks (Phase 2212).
        let isMarker (e: string) =
            e.StartsWith("refused:", StringComparison.Ordinal)

        let asked =
            let before = run.ProductionLog |> List.takeWhile (not << isMarker)

            // Everything asked before a marked refusal, less the asked call
            // the marker refuses; the whole log when nothing was marked.
            if List.length before < List.length run.ProductionLog then
                List.truncate (List.length before - 1) before
            else
                before

        let ran =
            match failAt with
            | Some k when k < List.length asked -> List.take k asked
            | _ -> asked

        if claimedExternal case run.Production <> ran then
            Some(
                sprintf
                    "%s: Performed claims %A outside, but the performer's log says %A ran"
                    where
                    (claimedExternal case run.Production)
                    ran
            )
        else
            None

// ─── The corpus ─────────────────────────────────────────────────────────────

let private rows: Table =
    { Table.empty with
        Columns = [ Column.ofInts "n" (Vector.ofList [ 1; 2; 3 ]) AllValid ] }

let private limitTwo =
    [ Fuaran.Compute.Limit(Fuaran.Compute.Slot.Lit 2, Fuaran.Compute.Slot.Lit 0) ]

let private leaf (id: string) (label: string) : ToyNode =
    { Id = id
      Label = Const(JStr label)
      Handlers = []
      Children = [] }

/// The handler-loop tree: one node the handlers address — `call`, the toy
/// counterpart of the UI host's one button.
let private loopTree: ToyNode =
    { leaf "root" "root" with
        Children = [ leaf "call" "call" ] }

/// The durable tree: the two nodes the refresh handler addresses — `refresh`,
/// and `readout`, which holds the label `idle`.
let private durableTree: ToyNode =
    { leaf "root" "root" with
        Children = [ leaf "refresh" "refresh"; leaf "readout" "idle" ] }

let private loopStore: ToyServerStore =
    { Tree = loopTree
      Bindings = Map.empty }

let private durableStore: ToyServerStore =
    { Tree = durableTree
      Bindings = Map.empty }

/// The edits the corpus makes, in place of the UI host's node removals: each
/// moves the tree visibly, has an exact inverse at the toy, and names a node
/// that is there — except `absent`, which the strict apply refuses.
let private touch (id: string) = Relabel(id, id + "-touched")
let private absent = Relabel("absent", "never")

/// A CHECK of `readout`'s entry label: a guard under the guard composition,
/// and under the plain one an edit writing `=idle`.
let private readoutCheck = Relabel("readout", "=idle")

let private case
    (origin: string)
    (name: string)
    (functions: string list)
    (store: ToyServerStore)
    (stages: ToyStage list)
    =
    { Name = name
      Origin = origin
      Functions = functions
      Handler = { Name = name; Stages = stages }
      Store = store
      Shape = id
      Resolve = Fuaran.Compute.DataFrame.noResolve
      PerformOps = false
      Guarded = false
      Loading = false
      StagedReads = false }

let private shaped (shape: ServerEffectRegistry -> ServerEffectRegistry) (c: StagingCase) = { c with Shape = shape }
let private performingOps (c: StagingCase) = { c with PerformOps = true }
let private guarded (c: StagingCase) = { c with Guarded = true }
let private loading (c: StagingCase) = { c with Loading = true }
let private stagedReads (c: StagingCase) = { c with StagedReads = true }

/// A host that DECLARES its evaluator a pure read (Phase 2212): the fold
/// under a declaration, asked while planning exactly as the absent case is.
let private declaredPureRead (c: StagingCase) =
    c
    |> shaped (ServerEffectRegistry.withQueryEvaluator (QueryEvaluator.pureRead QueryEvaluator.fold))

/// A finding, in the host's vocabulary the reporting cases declare below.
let private finding (code: string) (severity: string) (message: string) : Finding =
    { Code = code
      Severity = severity
      Message = message }

let private report (code: string) (severity: string) (message: string) : ToyStage =
    Effect(ServerEffect.Report(finding code severity message))

/// The host's finding vocabulary, as the `Report` capability's bound (D45) —
/// `ReportTests`' shape: a code or a severity outside it is refused by the
/// argument policy while planning.
let private findingVocabulary: ServerEffectRegistry -> ServerEffectRegistry =
    PolicyHost.constrain
        "Report"
        [ PolicyClause.AllowList(Finding.CodeMember, [ "started"; "archived"; "note-missing" ])
          PolicyClause.AllowList(Finding.SeverityMember, [ "info"; "problem" ]) ]

let private loopOrigin = "handler loop"
let private durableOrigin = "durable interpreter"

/// The handler loop's staging cases, at the toy: the shapes the UI host
/// re-declares from the handler loop's suite, with toy writes for its state
/// writes and relabels for its tree edits.
let private loopCases: StagingCase list =
    [ case
          loopOrigin
          "a query, a state write, a host call, a patch and a notification"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Compute(Put("status", Some(JStr "written"), None))
            Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
            Effect(ServerEffect.EmitPatch [ touch "call" ])
            Effect(ServerEffect.Notify("channel", JStr "note")) ]
      case
          loopOrigin
          "execution order, not stage order"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, []))
            Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [])
            Effect(ServerEffect.EmitPatch [])
            Effect(ServerEffect.Notify("channel", JStr "note")) ]
      case
          loopOrigin
          "a host call landing in its declared slot"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited")) ]
      case
          loopOrigin
          "three host calls"
          [ "first"; "second"; "third" ]
          loopStore
          [ Effect(ServerEffect.HostCall("first", JStr "a", Some "landed"))
            Effect(ServerEffect.HostCall("second", JStr "b", None))
            Effect(ServerEffect.HostCall("third", JStr "c", None)) ]
      case
          loopOrigin
          "a host call staged, then the plan fails"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
            Compute(Put("status", Some(JStr "written"), None))
            Effect(ServerEffect.ApplyOps [ absent ]) ]
      case
          loopOrigin
          "a later stage reading an earlier host call's result"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
            Compute(Put("echo", None, Some(Read "audited"))) ]
      case
          loopOrigin
          "the gate refuses the host call"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None)) ]
      |> shaped (ServerEffectRegistry.withGate (fun _ -> false))
      case
          loopOrigin
          "an unresolvable query source"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Ref "elsewhere", []))
            Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.Notify("channel", JStr "never")) ] ]

/// The durable interpreter's staging cases, at the toy.
let private durableCases: StagingCase list =
    [ case
          durableOrigin
          "the refresh handler — one arm of every capability"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Compute(Put("rows", Some(JStr "2 rows"), None))
            Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.HostCall("audit", JStr "refreshed", None))
            Effect(ServerEffect.EmitPatch [ touch "readout" ])
            Effect(ServerEffect.Notify("audit", JStr "refreshed")) ]
      case
          durableOrigin
          "two host calls, both landing"
          [ "alpha"; "beta" ]
          durableStore
          [ Effect(ServerEffect.HostCall("alpha", JStr "one", Some "first"))
            Effect(ServerEffect.HostCall("beta", JStr "two", Some "second")) ]
      case
          durableOrigin
          "the same function staged twice"
          [ "boom" ]
          durableStore
          [ Effect(ServerEffect.HostCall("boom", JStr "one", Some "first"))
            Effect(ServerEffect.HostCall("boom", JStr "two", Some "second")) ]
      case
          durableOrigin
          "every effect arm once, with the host call in the middle"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, []))
            Effect(ServerEffect.ApplyOps [ touch "readout" ])
            Effect(ServerEffect.HostCall("audit", JStr "a", None))
            Effect(ServerEffect.EmitPatch [])
            Effect(ServerEffect.Notify("audit", JStr "a")) ] ]

let private stagedOrigin = "staged read"

/// Handlers under a STAGING evaluator posture (Phase 2212; D34, D44): the
/// host registers the scripted reaching evaluator, so every read is a staged
/// call — asked after the plan, in plan order beside the host calls, a
/// position the scripted performer fails at — and lands its table then. The
/// declared-pure-read case is the control: a declaration is not a staging.
let private stagedReadCases: StagingCase list =
    [ case
          stagedOrigin
          "a staged read, a state write, a host call, a patch and a notification"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Compute(Put("status", Some(JStr "written"), None))
            Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
            Effect(ServerEffect.EmitPatch [ touch "call" ])
            Effect(ServerEffect.Notify("channel", JStr "note")) ]
      |> stagedReads
      case
          stagedOrigin
          "two staged reads around a host call"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
            Effect(ServerEffect.RunQuery("again", Embedded rows, [])) ]
      |> stagedReads
      case
          stagedOrigin
          "a staged read of an unresolvable source fails in the perform phase, not the plan"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.RunQuery("rows", Ref "elsewhere", []))
            Effect(ServerEffect.Notify("channel", JStr "never")) ]
      |> stagedReads
      case
          stagedOrigin
          "a staged read, then the plan fails: nothing is asked"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Effect(ServerEffect.ApplyOps [ absent ]) ]
      |> stagedReads
      case
          stagedOrigin
          "a later compute stage reads the slot a staged read lands in only after the plan"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Compute(Put("echo", None, Some(Read "rows")))
            Effect(ServerEffect.HostCall("audit", JStr "note", None)) ]
      |> stagedReads
      case
          stagedOrigin
          "a staged read beside performed ops"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.HostCall("audit", JStr "refreshed", None))
            Effect(ServerEffect.ApplyOps [ touch "readout" ]) ]
      |> stagedReads
      |> performingOps
      case
          stagedOrigin
          "the gate refuses the staged read"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo)) ]
      |> stagedReads
      |> shaped (ServerEffectRegistry.withGate (fun cap -> cap <> "RunQuery"))
      case
          stagedOrigin
          "a DECLARED pure read is asked while planning, exactly as the fold is"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
            Effect(ServerEffect.RunQuery("again", Ref "elsewhere", [])) ]
      |> declaredPureRead ]

let private reportOrigin = "report"

/// Reporting programs (Phase 2212, D45): a finding before and after the work,
/// a finding that survives a plan-phase refusal, one the argument policy
/// refuses, one the gate refuses, and reports between staged calls at every
/// failure position.
let private reportCases: StagingCase list =
    [ case
          reportOrigin
          "a report before and after an op and a host call"
          [ "audit" ]
          durableStore
          [ report "started" "info" "archiving"
            Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
            report "archived" "info" "archived" ]
      |> shaped findingVocabulary
      case
          reportOrigin
          "a report, then the plan refuses: the finding survives the rollback"
          [ "audit" ]
          loopStore
          [ report "note-missing" "problem" "nothing to archive"
            Effect(ServerEffect.ApplyOps [ absent ])
            report "archived" "info" "never" ]
      |> shaped findingVocabulary
      case
          reportOrigin
          "a report outside the host's vocabulary is refused by the argument policy"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            report "unknown-code" "info" "refused while planning" ]
      |> shaped findingVocabulary
      case
          reportOrigin
          "the gate refuses the report"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            report "started" "info" "denied" ]
      |> shaped (ServerEffectRegistry.withGate (fun cap -> cap <> "Report"))
      case
          reportOrigin
          "reports between two host calls, under a staged read"
          [ "first"; "second" ]
          loopStore
          [ report "started" "info" "one"
            Effect(ServerEffect.HostCall("first", JStr "a", Some "landed"))
            report "started" "info" "two"
            Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo))
            Effect(ServerEffect.HostCall("second", JStr "b", None))
            report "archived" "info" "three" ]
      |> shaped findingVocabulary
      |> stagedReads
      case
          reportOrigin
          "a report under an unconstrained host: every token admitted"
          []
          loopStore
          [ report "anything" "whatever" "an unconstrained host bounds nothing" ] ]

/// The plan-halt arms the two suites' staging cases do not reach, so every
/// `halt` and `deny` in the model is exercised against production's.
let private planHaltCases: StagingCase list =
    [ case
          "plan-halt"
          "a host call naming no registered performer"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.HostCall("missing", JStr "note", None)) ]
      case
          "plan-halt"
          "a host call whose arguments the declared policy refuses"
          [ "fetch" ]
          loopStore
          [ Effect(ServerEffect.HostCall("fetch", JStr(String.replicate 64 "x"), None)) ]
      |> shaped (PolicyHost.constrain "host:fetch" [ PolicyClause.ByteCeiling 16 ])
      case
          "plan-halt"
          "a host call landing under the host-reserved namespace"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", Some "first"))
            Effect(ServerEffect.HostCall("audit", JStr "note", Some(witness.Dispatch.Store.ReservedPrefix + "x"))) ]
      case
          "plan-halt"
          "an op the apply engine refuses, after a host call was staged"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ touch "refresh"; absent ]) ]
      case
          "plan-halt"
          "a query the evaluator refuses, after a host call was staged"
          [ "audit" ]
          loopStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.RunQuery("rows", Ref "nowhere", [])) ] ]

/// The cases that register an OP PERFORMER (Phase 1967). The first is the same
/// handler as the second run in memory, so the two placements of one handler
/// are compared under one roof.
let private opCases: StagingCase list =
    [ case
          "op-performer"
          "ops and a host call, in memory: nothing but the host call runs outside"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ touch "readout" ]) ]
      case
          "op-performer"
          "ops and a host call, performed: each op is its own staged call, in plan order"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ touch "readout" ]) ]
      |> performingOps
      case
          "op-performer"
          "two ops in one stage, then a host call landing"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; touch "readout" ])
            Compute(Put("status", Some(JStr "planned"), None))
            Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited")) ]
      |> performingOps
      case
          "op-performer"
          "a plan that halts after ops were staged performs none of them"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ absent ]) ]
      |> performingOps
      case
          "op-performer"
          "an op sequence the policy refuses is refused before anything performs"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ touch "refresh" ]) ]
      |> performingOps
      |> shaped (PolicyHost.constrain "ApplyOps" [ PolicyClause.AllowList("target", [ "readout" ]) ]) ]

/// The cases with an OP-CHANNEL GUARD (Phase 1974): a check of `readout`'s
/// entry label. A guard that holds stages nothing and moves nothing; a guard
/// after an edit that changed what it checks refuses on the PLAN; and under a
/// performer every edit is handed the state it produced.
let private guardCases: StagingCase list =
    [ case
          "op-guard"
          "a guard that holds, performed: the edits are staged, the guard is not"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; readoutCheck ])
            Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ touch "readout" ]) ]
      |> performingOps
      |> guarded
      case
          "op-guard"
          "a guard that holds, in memory: the state does not move for it"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ readoutCheck ])
            Effect(ServerEffect.HostCall("audit", JStr "note", None)) ]
      |> guarded
      case
          "op-guard"
          "a guard after an edit that changed what it checks refuses on the plan"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ touch "readout"; readoutCheck ]) ]
      |> performingOps
      |> guarded ]

/// `readout` LOADED with `ready` (Phase 2979): applied to the plan, never
/// staged; and the check that reads it there.
let private readoutLoad = Relabel("readout", "~ready")
let private readyCheck = Relabel("readout", "=ready")

/// The tree the ops leave, applied in order through the strict apply — what a
/// planned state is expected to be, rendered.
let private applied (ops: ToyOp list) : string =
    ops
    |> List.fold
        (fun tree op ->
            match strictApply op tree with
            | Ok tree' -> tree'
            | Error reason -> failtestf "expected %A to apply: %s" op reason)
        durableTree
    |> render

/// The cases with a LOAD (Phase 2979, D79). Under a performer a load after the
/// last edit moves the plan and is not staged, so the state the performer was
/// handed with the last edit is the plan AS OF THAT EDIT and not the committed
/// tree (`performer_handed_the_plan`); a guard after a load reads what the load
/// loaded; in memory a load is an edit; and a load whose apply refuses halts
/// the plan on the apply's reason, as an edit's does.
let private loadCases: StagingCase list =
    [ case
          "op-load"
          "a load after the last edit, performed: the edit is staged from the state as of it, the load moves the plan and is not staged"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; readoutLoad ])
            Effect(ServerEffect.HostCall("audit", JStr "note", None)) ]
      |> performingOps
      |> loading
      case
          "op-load"
          "a load before a guard that reads what it loaded, performed: the load is not staged, the guard holds against the plan"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ readoutLoad; readyCheck; touch "refresh" ]) ]
      |> performingOps
      |> loading
      case
          "op-load"
          "a load in memory: the plan moves for it as for an edit"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ readoutLoad; touch "refresh" ]) ]
      |> loading
      case
          "op-load"
          "a load whose apply refuses halts the plan with the apply's reason"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; Relabel("absent", "~never") ]) ]
      |> performingOps
      |> loading
      case
          "op-load"
          "a load after the last edit with no host call, performed: the trail holds the load beside the edit and the undo is not one-way"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; readoutLoad ]) ]
      |> performingOps
      |> loading ]

/// The failure positions a case is run at: every position of its staged list,
/// and none. A position past what the plan phase actually staged is never
/// reached, and the run is then the all-succeed run again, compared all the
/// same.
let private positions (case: StagingCase) : int option list =
    let staged =
        case.Handler.Stages
        |> List.sumBy (fun stage ->
            match stage with
            | Effect(ServerEffect.HostCall _) -> 1
            | Effect(ServerEffect.ApplyOps ops) when case.PerformOps -> List.length ops
            | Effect(ServerEffect.RunQuery _) when case.StagedReads -> 1
            | _ -> 0)

    None :: [ for k in 0 .. staged - 1 -> Some k ]

/// A differential host's verdict: no divergences, and if there are some the
/// message names how many and shows the first.
let private expectNoDivergence (subject: string) (divergences: string list) =
    Expect.isEmpty
        divergences
        (sprintf
            "%s diverged on %d case(s); the first: %s"
            subject
            (List.length divergences)
            (divergences |> List.truncate 1 |> String.concat " | "))

let private divergences (cases: StagingCase list) : string list =
    [ for c in cases do
          for failAt in positions c do
              match divergence c failAt (runCase c failAt) with
              | Some report -> report
              | None -> () ]

// ─── Phase 2970 — the checked handler run beside `run_planned_checked` ──────
//
// `Handler.runWithChecked` against the extraction's `run_checked` at the same
// declarations, over the whole corpus at every failure position. The model's
// declarations are built from the production ones constructor for
// constructor; its store-form resolver is the toy's own `resolveWith` over the
// bindings, and its refusal reason reaches production's shape through
// `OpRefusal.parse`, the one reading production makes of it (D73).

type private ToyInvariant = Invariant<ToyExpr, ToyOp>

let private modelDeclarations (invariants: ToyInvariant list) : Staging.declarations<ToyStore, JVal, ToyExpr, ToyOp> =
    { dc_list =
        invariants
        |> List.map (fun invariant ->
            { Staging.i_name = invariant.Name
              Staging.i_condition =
                match invariant.Condition with
                | InvariantCondition.OverStore condition -> Staging.OverStore condition
                | InvariantCondition.OverState guard -> Staging.OverState guard })
      dc_resolve =
        fun bindings expr ->
            match resolveWith (fun key -> Map.tryFind key bindings) expr with
            | ExprResolution.Resolved value -> Staging.Resolved value
            | ExprResolution.NotResolved -> Staging.NotResolved
            | ExprResolution.Errored message -> Staging.Errored message
      dc_is_true = fun value -> value = JBool true }

let private productionBreach (b: Staging.breach<JVal>) : InvariantBreach =
    { Invariant = b.br_name
      Reading =
        match b.br_reading with
        | Staging.NotTrue value -> InvariantReading.NotTrue value
        | Staging.Unresolved -> InvariantReading.Unresolved
        | Staging.Erroring message -> InvariantReading.Errored message
        | Staging.RefusedWith reason -> InvariantReading.Refused(OpRefusal.parse reason) }

/// A declaration over the durable tree's `readout` (a state form, which the
/// cases that touch `readout`, and every case over the loop tree, breach) and
/// a store form that holds; and one that breaches on every reading.
let private readoutIdle: ToyInvariant list =
    [ { Name = "readout is idle"
        Condition = InvariantCondition.OverState(Relabel("readout", "=idle")) }
      { Name = "always"
        Condition = InvariantCondition.OverStore(Const(JBool true)) } ]

let private neverHolds: ToyInvariant list =
    [ { Name = "unresolved"
        Condition = InvariantCondition.OverStore Missing }
      { Name = "errored"
        Condition = InvariantCondition.OverStore(Fail "boom") }
      { Name = "not true"
        Condition = InvariantCondition.OverStore(Const(JStr "yes")) } ]

type private CheckedRun =
    { Run: Run
      ProductionBreaches: InvariantBreach list
      ModelBreaches: InvariantBreach list }

type private CheckedHandler =
    ToyInvariant list
        -> ToyWitness
        -> ServerEffectRegistry
        -> OpPerformance<ToyNode, ToyOp>
        -> (string -> Result<Table, Fuaran.Compute.EvalError>)
        -> string
        -> ToyHandler
        -> ToyServerStore
        -> ToyOutcome * InvariantBreach list

let private checkedProduction: CheckedHandler =
    fun invariants witness registry performance resolve nodeId handler store ->
        Handler.runWithChecked witness invariants registry performance resolve nodeId handler store

let private runChecked
    (production: CheckedHandler)
    (invariants: ToyInvariant list)
    (case: StagingCase)
    (failAt: int option)
    : CheckedRun =
    let productionLog = Log()
    let modelLog = Log()
    let productionScript = scripted productionLog failAt
    let modelScript = scripted modelLog failAt

    let outcome, breaches =
        production
            invariants
            (witnessOf case)
            (registryFor case productionScript)
            (performanceOf case productionScript)
            case.Resolve
            "call"
            case.Handler
            case.Store

    let modelRegistry' = registryFor case modelScript

    let model, modelBreaches =
        Staging.run_checked
            (modelWitness (witnessOf case) modelRegistry' case.Resolve)
            (modelRegistry (performanceOf case modelScript) case.Resolve modelRegistry')
            (modelDeclarations invariants)
            "call"
            (case.Handler.Stages |> List.map modelStage)
            { st_tree = case.Store.Tree
              st_bindings = case.Store.Bindings }

    { Run =
        { Production = outcome
          ProductionLog = List.ofSeq productionLog
          ProductionHanded = List.ofSeq productionScript.Handed
          Model = productionShaped model
          ModelLog = List.ofSeq modelLog
          ModelHanded = List.ofSeq modelScript.Handed }
      ProductionBreaches = breaches
      ModelBreaches = modelBreaches |> List.map productionBreach }

let private allStagingCases () : StagingCase list =
    loopCases
    @ durableCases
    @ planHaltCases
    @ opCases
    @ guardCases
    @ loadCases
    @ stagedReadCases
    @ reportCases

/// Every divergence of the checked run from the model's, over the whole corpus
/// at every failure position, and how many runs breached and how many held.
let private checkedDivergences (production: CheckedHandler) (invariants: ToyInvariant list) =
    let runs =
        [ for c in allStagingCases () do
              for failAt in positions c do
                  yield c, failAt, runChecked production invariants c failAt ]

    let found =
        [ for c, failAt, checkedRun in runs do
              match divergence c failAt checkedRun.Run with
              | Some report -> yield report
              | None ->
                  if checkedRun.ProductionBreaches <> checkedRun.ModelBreaches then
                      yield
                          sprintf
                              "%s (%s), failure at %A: the breaches differ\n  production: %A\n  model:      %A"
                              c.Name
                              c.Origin
                              failAt
                              checkedRun.ProductionBreaches
                              checkedRun.ModelBreaches ]

    let breached =
        runs |> List.filter (fun (_, _, r) -> not (List.isEmpty r.ProductionBreaches))

    found, List.length breached, List.length runs - List.length breached

// ─── The tests ──────────────────────────────────────────────────────────────

[<Tests>]
let stagingTests =
    testList
        "Phase 1717 - the proved staging as oracle at the toy witness"
        [ test "the corpus stages something, and fails at every position of a staged list" {
              // A corpus whose every run committed — or whose every run halted
              // while planning — would report the same green while exercising
              // none of the perform phase.
              let all = allStagingCases ()

              let verdicts =
                  [ for c in all do
                        for failAt in positions c do
                            let run = runCase c failAt

                            yield
                                {| Committed = run.Production.Committed
                                   PerformedOutside = List.length (claimedExternal c run.Production)
                                   Asked = List.length run.ProductionLog |} ]

              Expect.isGreaterThanOrEqual (List.length all) 25 "the corpus is smaller than the UI host's 25 cases"
              Expect.isTrue (verdicts |> List.exists (fun v -> v.Committed)) "no run committed"

              Expect.isTrue
                  (verdicts |> List.exists (fun v -> not v.Committed && v.Asked > 0))
                  "no run reached the perform phase and failed there"

              Expect.isTrue
                  (verdicts |> List.exists (fun v -> not v.Committed && v.PerformedOutside >= 2))
                  "no run left a residual of two or more host calls — the prefix is never longer than one"

              Expect.isTrue
                  (verdicts |> List.exists (fun v -> not v.Committed && v.Asked = 0))
                  "no run halted while planning"
          }

          test "the oracle agrees with production on the handler loop's staging cases at every failure position" {
              expectNoDivergence "the extracted model and production" (divergences loopCases)
          }

          test "the oracle agrees with production on the durable interpreter's staging cases at every failure position" {
              expectNoDivergence "the extracted model and production" (divergences durableCases)
          }

          test "the oracle agrees with production when ops are PERFORMED after the plan, at every failure position" {
              expectNoDivergence "the extracted model and production" (divergences opCases)

              let performed = opCases |> List.filter _.PerformOps
              Expect.isGreaterThanOrEqual (List.length performed) 3 "the corpus registers an op performer"

              // The two placements of ONE handler differ exactly as D19 says.
              let inMemory = runCase opCases.Head None
              let performedRun = runCase opCases.[1] None
              Expect.isTrue inMemory.Production.Committed "in memory: committed"
              Expect.equal inMemory.ProductionLog [ "host:audit" ] "in memory: only the host call ran outside"

              Expect.equal
                  inMemory.Production.Performed
                  [ "ApplyOps"; "ApplyOps"; "host:audit" ]
                  "in memory: plan-phase applies, then the staged host call"

              Expect.isTrue performedRun.Production.Committed "performed: committed"

              Expect.equal
                  performedRun.ProductionLog
                  [ "ApplyOps"; "host:audit"; "ApplyOps" ]
                  "performed: each op is a staged call, in plan order beside the host call"

              Expect.equal
                  performedRun.Production.Performed
                  performedRun.ProductionLog
                  "performed: `Performed` is exactly the log — execution order, nothing at plan time"

              let partWay = runCase opCases.[1] (Some 2)
              Expect.isFalse partWay.Production.Committed "part-way: rolled back"
              Expect.equal partWay.Production.Performed [ "ApplyOps"; "host:audit" ] "part-way: the prefix that ran"

              Expect.equal
                  (partWay.Production.Diagnostics |> List.last)
                  (ServerDiagnostic.PerformFailed("ApplyOps", "scripted refusal at position 2"))
                  "part-way: the failure names the op's capability and the performer's reason"

              Expect.isTrue
                  (LanguagePrimitives.PhysicalEquality partWay.Production.Store.Tree durableStore.Tree)
                  "part-way: the planned tree is discarded"

              // The policy refusal and the apply halt reach no performer at all.
              for c in
                  opCases
                  |> List.filter (fun c -> c.PerformOps && c.Name.Contains "refused" || c.Name.Contains "halts") do
                  let run = runCase c None
                  Expect.isFalse run.Production.Committed (sprintf "%s: committed" c.Name)
                  Expect.isEmpty run.ProductionLog (sprintf "%s: a performer ran" c.Name)
                  Expect.isEmpty run.Production.Performed (sprintf "%s: something is reported performed" c.Name)
          }

          test "the oracle agrees with production on STAGED READS at every failure position (Phase 2212, D34/D44)" {
              expectNoDivergence "the extracted model and production" (divergences stagedReadCases)

              // The read is a staged call in plan order beside the host call:
              // asked after the plan, landing then.
              let staged = runCase stagedReadCases.[0] None
              Expect.isTrue staged.Production.Committed "staged: committed"

              Expect.equal
                  staged.ProductionLog
                  [ "RunQuery"; "host:audit" ]
                  "staged: the read was asked in the perform phase, before the host call"

              Expect.equal
                  staged.Production.Performed
                  [ "EmitPatch"; "Notify"; "RunQuery"; "host:audit" ]
                  "staged: the plan-phase arms, then the staged calls in plan order"

              Expect.isTrue
                  (Map.containsKey "rows" staged.Production.Store.Bindings)
                  "staged: the table landed in its query slot"

              // Failing AT the read: nothing after it ran, nothing landed.
              let atRead = runCase stagedReadCases.[0] (Some 0)
              Expect.isFalse atRead.Production.Committed "at the read: rolled back"
              Expect.equal atRead.ProductionLog [ "RunQuery" ] "at the read: the host call was never asked"
              Expect.isEmpty atRead.Production.Performed "at the read: nothing performed"

              Expect.equal
                  (List.last atRead.Production.Diagnostics)
                  (ServerDiagnostic.PerformFailed("RunQuery", "scripted refusal at position 0"))
                  "at the read: the failure names the read's capability"

              // A declared pure read is NOT staged: asked while planning, no
              // position of the staged list, its unresolvable sibling a plan
              // halt rather than a perform failure.
              let declared = runCase (List.last stagedReadCases) None
              Expect.equal declared.ProductionLog [] "declared: nothing was asked of the scripted performer"
              Expect.isFalse declared.Production.Committed "declared: the unresolvable read halted the plan"

              Expect.isTrue
                  (declared.Production.Diagnostics
                   |> List.exists (fun d ->
                       match d with
                       | ServerDiagnostic.Failed("RunQuery", _) -> true
                       | _ -> false))
                  "declared: the halt is the plan phase's, under RunQuery"
          }

          test "the oracle agrees with production on REPORTING programs at every failure position (Phase 2212, D45)" {
              expectNoDivergence "the extracted model and production" (divergences reportCases)

              // Findings land in program order, on commit and on rollback.
              let committed = runCase reportCases.[0] None
              Expect.isTrue committed.Production.Committed "committed: the verb committed"

              Expect.equal
                  committed.Production.Findings
                  [ finding "started" "info" "archiving"; finding "archived" "info" "archived" ]
                  "committed: both findings, in program order"

              Expect.equal
                  committed.Production.Performed
                  [ "Report"; "ApplyOps"; "Report"; "host:audit" ]
                  "committed: a report is performed in the plan phase and stages nothing"

              let refused = runCase reportCases.[1] None
              Expect.isFalse refused.Production.Committed "refused: rolled back"

              Expect.equal
                  refused.Production.Findings
                  [ finding "note-missing" "problem" "nothing to archive" ]
                  "refused: the finding before the refusal survives the rollback; the one after it was never reached"

              let outside = runCase reportCases.[2] None
              Expect.isFalse outside.Production.Committed "outside: refused"
              Expect.isEmpty outside.Production.Findings "outside: a refused report records nothing"
              Expect.isEmpty outside.ProductionLog "outside: refused while planning, so the host call was never asked"

              // Failing at every position of a staged list around reports
              // leaves every finding standing.
              for failAt in positions reportCases.[4] do
                  let run = runCase reportCases.[4] failAt

                  Expect.equal
                      run.Production.Findings
                      [ finding "started" "info" "one"
                        finding "started" "info" "two"
                        finding "archived" "info" "three" ]
                      (sprintf "around staged calls, failing at %A: the findings are the program's" failAt)
          }

          test "the oracle agrees with production on the OP-CHANNEL GUARD and the performer's state (Phase 1974)" {
              expectNoDivergence "the extracted model and production" (divergences guardCases)

              let holds = runCase guardCases.[0] None
              Expect.isTrue holds.Production.Committed "holds: committed"

              Expect.equal
                  holds.ProductionLog
                  [ "ApplyOps"; "host:audit"; "ApplyOps" ]
                  "holds: two edits and the host call — the guard was not staged"

              // The performer is handed the state each edit PRODUCED; the last
              // is the committed tree.
              Expect.equal (List.length holds.ProductionHanded) 2 "holds: one handed state per edit"

              Expect.equal
                  (List.last holds.ProductionHanded)
                  (render holds.Production.Store.Tree)
                  "holds: the last state handed is the committed plan"

              // In memory the guard moves nothing: had it been applied as an
              // edit it would have written the label `=idle`.
              let inMemory = runCase guardCases.[1] None
              Expect.isTrue inMemory.Production.Committed "in memory: committed"

              Expect.equal
                  (render inMemory.Production.Store.Tree)
                  (render durableStore.Tree)
                  "in memory: the label the guard would have written is discarded"

              // A guard over the PLAN: the edit before it relabelled the node
              // it checks, so it refuses — and nothing reaches any performer.
              let refuses = runCase guardCases.[2] None
              Expect.isFalse refuses.Production.Committed "refuses: halted"
              Expect.isEmpty refuses.ProductionLog "refuses: no performer ran"

              match refuses.Production.Diagnostics |> List.last with
              | ServerDiagnostic.Failed("ApplyOps", _) -> ()
              | other -> failtestf "refuses: expected the op channel's halt, got %A" other
          }

          test
              "the oracle agrees with production on a LOAD after the last edit: the plan, the staged list and the state handed (Phase 2979, D79)" {
              expectNoDivergence "the extracted model and production" (divergences loadCases)

              // A load AFTER the last edit: the edit is staged and the host call
              // runs; nothing is staged for the load, and no receipt answers it.
              let after = runCase loadCases.[0] None
              Expect.isTrue after.Production.Committed "after: committed"

              Expect.equal
                  after.ProductionLog
                  [ "ApplyOps"; "host:audit" ]
                  "after: the edit and the host call — the load was not staged"

              Expect.equal (List.length after.ProductionHanded) 1 "after: one handed state, the edit's"

              // The performer was handed the plan AS OF THE EDIT. The load moved
              // the plan after it, so the committed tree is not the handed state
              // and holds what the load loaded (`performer_handed_the_plan`,
              // restated by Phase 2979; `performer_handed_the_final_plan` is the
              // reading that needs no load after the last edit).
              Expect.equal
                  (List.head after.ProductionHanded)
                  (applied [ touch "refresh" ])
                  "after: the state handed is the plan as of the last edit"

              Expect.equal
                  (render after.Production.Store.Tree)
                  (applied [ touch "refresh"; Relabel("readout", "ready") ])
                  "after: the committed plan is the handed state with the load applied"

              // A guard after a load holds only because the load moved the plan.
              let guarded = runCase loadCases.[1] None
              Expect.isTrue guarded.Production.Committed "guarded: the check after the load held against the plan"

              Expect.equal
                  guarded.ProductionLog
                  [ "ApplyOps" ]
                  "guarded: one edit staged — neither the load nor the guard"

              // In memory a load is an edit: the plan moves, nothing is staged.
              let inMemory = runCase loadCases.[2] None
              Expect.isTrue inMemory.Production.Committed "in memory: committed"
              Expect.isEmpty inMemory.ProductionLog "in memory: no performer ran"

              Expect.equal
                  (render inMemory.Production.Store.Tree)
                  (applied [ Relabel("readout", "ready"); touch "refresh" ])
                  "in memory: the plan holds what the load loaded"

              // A load whose apply refuses halts the plan, and nothing reaches
              // any performer: the edit before it was staged and never run.
              let refuses = runCase loadCases.[3] None
              Expect.isFalse refuses.Production.Committed "refuses: halted"
              Expect.isEmpty refuses.ProductionLog "refuses: no performer ran"

              match refuses.Production.Diagnostics |> List.last with
              | ServerDiagnostic.Failed("ApplyOps", _) -> ()
              | other -> failtestf "refuses: expected the op channel's halt, got %A" other
          }

          test "the oracle agrees with production on every plan-phase halt — gate, policy, lookup, slot, apply, query" {
              expectNoDivergence "the extracted model and production" (divergences planHaltCases)

              for c in planHaltCases do
                  let run = runCase c None
                  Expect.isFalse run.Production.Committed (sprintf "%s: the handler committed" c.Name)
                  Expect.isEmpty run.ProductionLog (sprintf "%s: a performer ran during a plan-phase halt" c.Name)
                  Expect.isEmpty run.Production.Performed (sprintf "%s: something is reported performed" c.Name)
          }

          test "the residual is the prefix that ran, in order, and the store is the entry store" {
              let reached =
                  [ for c in loopCases @ durableCases @ opCases do
                        for failAt in positions c do
                            match failAt with
                            | Some k ->
                                let run = runCase c failAt

                                if k < List.length run.ProductionLog then
                                    yield c, k, run
                            | None -> () ]

              Expect.isTrue (List.length reached >= 3) "fewer than three runs failed inside the perform phase"

              for c, k, run in reached do
                  let where = sprintf "%s (%s), failure at %d" c.Name c.Origin k
                  let outcome = run.Production

                  Expect.isFalse outcome.Committed (sprintf "%s: committed past a perform-phase failure" where)

                  Expect.isTrue
                      (LanguagePrimitives.PhysicalEquality outcome.Store.Tree c.Store.Tree)
                      (sprintf "%s: the tree is not the entry tree" where)

                  Expect.equal outcome.Store.Bindings c.Store.Bindings (sprintf "%s: the state moved" where)
                  Expect.isEmpty outcome.Patches (sprintf "%s: patches survived a rollback" where)
                  Expect.isEmpty outcome.Notifications (sprintf "%s: notifications survived a rollback" where)
                  Expect.isEmpty outcome.ClientEffects (sprintf "%s: client effects survived a rollback" where)

                  Expect.equal
                      outcome.Performed
                      (List.take k run.ProductionLog)
                      (sprintf "%s: Performed is not exactly the first %d staged calls, in order" where k)

                  Expect.equal
                      (List.length run.ProductionLog)
                      (k + 1)
                      (sprintf "%s: the perform phase did not stop at the refused call" where)
          }

          test "GO RED: a performer that reports success for a call it did not run loses the comparison" {
              let c =
                  loopCases |> List.find (fun c -> c.Functions = [ "first"; "second"; "third" ])

              Expect.isNone
                  (divergence c None (runCase c None))
                  "production, the oracle and the log disagree on the very case the defect is committed against"

              // `second` answers Ok WITHOUT running — nothing logged, a result
              // returned — on both sides, so the two outcomes still agree with
              // each other. The check that has to catch it is the claim
              // against the log.
              let lying (log: Log) : Scripted =
                  let honest = scripted log None

                  { honest with
                      Host =
                          fun name ->
                              if name = "second" then
                                  (fun _ -> Ok(JStr "ran:second"))
                              else
                                  honest.Host name }

              let productionLog = Log()
              let modelLog = Log()

              let run =
                  { Production =
                      Handler.run witness (registryFor c (lying productionLog)) c.Resolve "call" c.Handler c.Store
                    ProductionLog = List.ofSeq productionLog
                    ProductionHanded = []
                    Model =
                      runModel
                          witness
                          OpPerformance.InMemory
                          (registryFor c (lying modelLog))
                          c.Resolve
                          "call"
                          c.Handler
                          c.Store
                    ModelLog = List.ofSeq modelLog
                    ModelHanded = [] }

              Expect.equal
                  (projectionOf run.Production)
                  (projectionOf run.Model)
                  "the lie is not a divergence between production and the model — both believed it"

              Expect.equal
                  (claimedExternal c run.Production)
                  [ "host:first"; "host:second"; "host:third" ]
                  "the handler claims all three ran — the lie was believed"

              Expect.equal run.ProductionLog [ "host:first"; "host:third" ] "the log says two ran — the lie was not"

              match divergence c None run with
              | Some report ->
                  Expect.stringContains
                      report
                      "Performed claims"
                      "the harness reported a divergence, but not the claim-versus-log one"
              | None ->
                  failtest
                      "the comparison harness did not report a performer that lied — a harness that cannot lose is not evidence"
          }

          test "the checked handler run agrees with the model's run_checked at every failure position (Phase 2970)" {
              let found, breached, held = checkedDivergences checkedProduction readoutIdle
              expectNoDivergence "the checked handler run" found
              Expect.isGreaterThan breached 0 "a run breached at its phase boundary"
              Expect.isGreaterThan held 0 "a run held at its phase boundary"

              // A breach performs nothing (`breach_performs_nothing`): asked
              // directly of production, at a case that stages host calls.
              let c =
                  loopCases |> List.find (fun c -> c.Functions = [ "first"; "second"; "third" ])

              let r = runChecked checkedProduction readoutIdle c None
              Expect.isNonEmpty r.ProductionBreaches "the loop tree has no readout, so the state form refuses"
              Expect.isEmpty r.Run.ProductionLog "a breach at the boundary asked no performer"
              Expect.isFalse r.Run.Production.Committed "a breach at the boundary does not commit"

              Expect.equal
                  (render r.Run.Production.Store.Tree, r.Run.Production.Store.Bindings)
                  (render c.Store.Tree, c.Store.Bindings)
                  "a breach at the boundary leaves the entry store"
          }

          test
              "with nothing declared, and at every reading a store form has, the checked handler run agrees with the model (Phase 2970)" {
              let found, breached, _ = checkedDivergences checkedProduction []
              expectNoDivergence "the checked handler run, nothing declared" found
              Expect.equal breached 0 "nothing declared, nothing breached"

              // Nothing declared IS the unchecked run (`checked_undeclared_is_run`).
              for c in allStagingCases () do
                  let checkedRun = runChecked checkedProduction [] c None

                  Expect.equal
                      (projectionOf checkedRun.Run.Production)
                      (projectionOf (runCase c None).Production)
                      c.Name

              // A declaration that cannot hold breaches every run whose plan
              // completed; a run whose plan halted is not checked
              // (`checked_holding_is_run`), so those alone hold here.
              let found, breached, _ = checkedDivergences checkedProduction neverHolds
              expectNoDivergence "the checked handler run, every reading" found
              Expect.isGreaterThan breached 0 "a run breached every reading"
          }

          test "GO RED: a checked handler run that performs past a breach loses the comparison (Phase 2970)" {
              // The defect `breach_performs_nothing` rules out: report the
              // breach and run the handler anyway.
              let performing: CheckedHandler =
                  fun invariants witness registry performance resolve nodeId handler store ->
                      let _, breaches =
                          Handler.runWithChecked witness invariants registry performance resolve nodeId handler store

                      Handler.runWith witness registry performance resolve nodeId handler store, breaches

              let found, _, _ = checkedDivergences performing readoutIdle

              Expect.isNonEmpty
                  found
                  "a checked run that performs past a breach MUST diverge from the proved model — a comparison that cannot lose is not evidence"
          } ]

// ═══════════════════════════════════════════════════════════════════════════
//  Phase 1977 — the proved undo as oracle, at the toy witness.
//
//  `Undo.posture` and `Undo.run` over `Handler.runPlanned`'s plan, beside the
//  extraction's `posture`, `reasons`, `run_planned` and `undo_run`, with the
//  scripted performer refusing at every position of the undo's own staged
//  list. Four things must agree: the posture and its reasons, the recorded
//  plan step by step, the undo's answer, and the undo performer's log.
// ═══════════════════════════════════════════════════════════════════════════

type private ModelStep = Staging.step<ToyNode, ToyStore, ToyOp>

/// Production's `Undo` member in the model's shape.
let private modelUndoClass (witness: ToyWitness) (op: ToyOp) : global.Undo.undo_class<ToyNode, ToyOp> =
    match witness.State.Undo op with
    | UndoClass.Inverse inverse -> global.Undo.Inverse inverse
    | UndoClass.Compensate compensation -> global.Undo.Compensate compensation
    | UndoClass.OneWay reason -> global.Undo.OneWay reason

/// The toy with two kinds of op CLASSED for the undo: a CHECK relabel is
/// one-way, and a relabel of `readout` carries its exact inverse but is
/// DECLARED a compensation. The toy classes every relabel an exact inverse;
/// this composition exists so the differential reaches the compensable and
/// one-way clauses of the posture and the run. The check clause comes first,
/// because a check of `readout` is a relabel of `readout` too.
let private classedWitness: ToyWitness =
    { witness with
        State =
            { witness.State with
                Undo =
                    fun op ->
                        match op with
                        | Relabel(_, label) when checks label -> UndoClass.OneWay "a check is one-way here"
                        | Relabel("readout", _) ->
                            match witness.State.Undo op with
                            | UndoClass.Inverse inverse -> UndoClass.Compensate inverse
                            | other -> other
                        | _ -> witness.State.Undo op } }

/// The classed composition with the one exact inverse left, `refresh`'s,
/// unable to answer: it answers nothing. A plan holding it beside the
/// compensated `readout` has no entry state to fold back to, so only the
/// per-edit check can catch it (the undo's drift check in a mixed plan).
/// The toy's `Canonical` reads ids and structure alone, so no relabel could
/// drift under it; this composition reads through the fuller rendering the
/// comparisons use, so a label left unrestored is seen, on both sides.
let private underivableWitness: ToyWitness =
    { classedWitness with
        State =
            { classedWitness.State with
                Canonical = render
                Undo =
                    fun op ->
                        match op with
                        | Relabel("refresh", label) when not (checks label) -> UndoClass.Inverse(fun _ -> [])
                        | _ -> classedWitness.State.Undo op } }

let private projectStep (step: UndoStep<ToyNode, ToyOp, ToyAction>) : string =
    match step with
    | UndoStep.Edit(pre, op) -> "edit " + witness.State.Stream.Encode op + " before " + render pre
    | UndoStep.Compute(action, trace) ->
        "compute "
        + sprintf "%A" (BoundedActions.reverse witness action trace |> BoundedActions.Reversed.encode)
    | UndoStep.Reached capability -> "reached " + capability
    | UndoStep.Emitted capability -> "emitted " + capability

let private projectModelStep (step: ModelStep) : string =
    match step with
    | Staging.TEdit(pre, op) -> "edit " + witness.State.Stream.Encode op + " before " + render pre
    // The model's compute step carries its restorer, opaque; the kind is what
    // is compared, and the restored bindings are compared through the outcome.
    | Staging.TCompute _ -> "compute"
    | Staging.TReached capability -> "reached " + capability
    | Staging.TEmitted capability -> "emitted " + capability

let private sameKind (production: string) (model: string) =
    production = model
    || (production.StartsWith("compute ", StringComparison.Ordinal) && model = "compute")

type private UndoCase = { Case: StagingCase; Classed: bool }

let private undoWitnessOf (u: UndoCase) : ToyWitness =
    if u.Classed then classedWitness
    elif u.Case.Loading then loadingWitness
    elif u.Case.Guarded then guardedWitness
    else witness

/// A store that already holds `status`, so a compute stage that writes it
/// leaves a RESTORABLE trace.
let private statusStore: ToyServerStore =
    { Tree = durableTree
      Bindings = witness.Dispatch.Store.Assign "status" (JStr "idle") Map.empty }

let private undoCases: UndoCase list =
    let plain (c: StagingCase) = { Case = c; Classed = false }
    let classed (c: StagingCase) = { Case = c; Classed = true }

    [ case
          "undo"
          "two edits performed, reversible"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.ApplyOps [ touch "readout" ]) ]
      |> performingOps
      |> plain
      case
          "undo"
          "two edits in memory, reversible"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; touch "readout" ]) ]
      |> plain
      case
          "undo"
          "a compute stage in the fragment with a restorable trace, beside an edit"
          []
          statusStore
          [ Compute(Put("status", Some(JStr "written"), None))
            Effect(ServerEffect.ApplyOps [ touch "refresh" ]) ]
      |> performingOps
      |> plain
      case
          "undo"
          "a compute stage whose trace is not restorable: the key was absent"
          []
          durableStore
          [ Compute(Put("status", Some(JStr "written"), None))
            Effect(ServerEffect.ApplyOps [ touch "refresh" ]) ]
      |> performingOps
      |> plain
      case
          "undo"
          "a host call among the edits is one-way at its step"
          [ "audit" ]
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.HostCall("audit", JStr "note", None))
            Effect(ServerEffect.ApplyOps [ touch "readout" ]) ]
      |> performingOps
      |> plain
      case
          "undo"
          "a notification is one-way"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.Notify("channel", JStr "note")) ]
      |> performingOps
      |> plain
      case
          "undo"
          "an emitted patch is undecidable"
          []
          durableStore
          [ Effect(ServerEffect.EmitPatch [ touch "readout" ])
            Effect(ServerEffect.ApplyOps [ touch "refresh" ]) ]
      |> performingOps
      |> plain
      case
          "undo"
          "a compensable edit: declared, undone in effect"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; touch "readout" ]) ]
      |> performingOps
      |> classed
      case
          "undo"
          "a one-way edit, after a reversible one"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
            Effect(ServerEffect.ApplyOps [ readoutCheck ]) ]
      |> performingOps
      |> classed
      case
          "undo"
          "a guard among the edits is not a step"
          []
          durableStore
          [ Effect(ServerEffect.ApplyOps [ touch "refresh"; readoutCheck ]) ]
      |> performingOps
      |> guarded
      |> plain ]

type private UndoRun =
    {
        Posture: UndoVerdict * UndoReason list
        ModelPosture: global.Undo.verdict * (bigint * global.Undo.defect) list
        /// The replay reasons of the effect stages, on both sides (Phase 2212).
        Replay: (int * string) list
        ModelReplay: (int * string) list
        Plan: string list
        ModelPlan: string list
        Production: Result<ToyOutcome, UndoRefusal>
        ProductionLog: string list
        Model: Result<ToyOutcome, string>
        ModelLog: string list
    }

let private modelReplayDefectText (d: global.Undo.replay_defect) =
    match d with
    | global.Undo.ReplayStagedQuery -> "staged-query"
    | global.Undo.ReplayOpaqueHostCall -> "opaque-host-call"
    | global.Undo.ReplayOutboundNotification -> "outbound-notification"

/// The replay reasons of a handler's EFFECT stages, positioned — production's
/// `HandlerWire.replayReasons` restricted to the stages the model's
/// `replay_defects_of_effect` decides (Phase 2212): a compute stage's reasons
/// are the wire module's walk over the encoded action and are outside the
/// model, so they are outside the comparison.
let private effectReplayReasons (query: QueryPosture) (w: ToyWitness) (handler: ToyHandler) =
    HandlerWire.replayReasons query w handler
    |> List.filter (fun r ->
        match handler.Stages.[r.Stage] with
        | Effect _ -> true
        | Compute _ -> false)
    |> List.map (fun r -> r.Stage, ProgramWire.replayDefectTag r.Defect)

let private modelEffectReplayReasons (query: Staging.query_posture) (stages: ToyStage list) =
    stages
    |> List.mapi (fun index stage ->
        match stage with
        | Effect effect ->
            global.Undo.replay_defects_of_effect query (modelEffect effect)
            |> List.map (fun d -> index, modelReplayDefectText d)
        | Compute _ -> [])
    |> List.concat

let rec private runUndoCase (u: UndoCase) (failAt: int option) : UndoRun =
    runUndoCaseWith (undoWitnessOf u) u failAt

/// `runUndoCase` under a witness the case does not name.
and private runUndoCaseWith (w: ToyWitness) (u: UndoCase) (failAt: int option) : UndoRun =
    let c = u.Case
    let cls = modelUndoClass w

    // The forward run, on both sides, never failing.
    let forwardLog = Log()
    let forwardScript = scripted forwardLog None
    let forwardRegistry = registryFor c forwardScript

    let outcome, plan =
        Handler.runPlanned w forwardRegistry (performanceOf c forwardScript) c.Resolve "call" c.Handler c.Store

    let modelForwardLog = Log()
    let modelForwardScript = scripted modelForwardLog None
    let modelForwardRegistry = registryFor c modelForwardScript
    let mw = modelWitness w modelForwardRegistry c.Resolve

    let modelOutcome, modelSteps =
        Staging.run_planned
            mw
            (modelRegistry (performanceOf c modelForwardScript) c.Resolve modelForwardRegistry)
            "call"
            (c.Handler.Stages |> List.map modelStage)
            { st_tree = c.Store.Tree
              st_bindings = c.Store.Bindings }

    // The undo, on both sides, under a fresh performer that fails at the
    // position.
    let undoLog = Log()
    let undoScript = scripted undoLog failAt

    let production =
        Fuaran.Program.Server.Undo.run
            w
            (registryFor c undoScript)
            (performanceOf c undoScript)
            c.Resolve
            "call"
            plan
            outcome.Store

    let modelUndoLog = Log()
    let modelUndoScript = scripted modelUndoLog failAt

    // The drift check's canonical form is the witness's own `Canonical` on
    // both sides — production's member, handed to the model — and not the
    // fuller rendering the comparisons use: the model must reach the same
    // verdict production reaches, by the same test.
    let model =
        match
            global.Undo.undo_run
                mw
                (modelRegistry (performanceOf c modelUndoScript) c.Resolve (registryFor c modelUndoScript))
                "call"
                cls
                w.State.Canonical
                c.Store.Tree
                modelOutcome.oc_committed
                modelSteps
                modelOutcome.oc_store
        with
        | Staging.ROk out -> Ok(productionShaped out)
        | Staging.RErr reason -> Error reason

    // The static postures read the host's declaration off the registry the
    // run is given (D44), on both sides.
    let query = ServerEffectRegistry.queryPosture forwardRegistry
    let modelQuery = modelPosture query
    let modelStages = c.Handler.Stages |> List.map modelStage

    { Posture =
        Fuaran.Program.Server.Undo.posture query w c.Handler, Fuaran.Program.Server.Undo.reasons query w c.Handler
      ModelPosture =
        global.Undo.posture mw modelQuery cls (BoundedActions.reversible w) modelStages,
        global.Undo.reasons mw modelQuery cls (BoundedActions.reversible w) modelStages
      Replay = effectReplayReasons query w c.Handler
      ModelReplay = modelEffectReplayReasons modelQuery c.Handler.Stages
      Plan = plan.Steps |> List.map projectStep
      ModelPlan = modelSteps |> List.map projectModelStep
      Production = production
      ProductionLog = List.ofSeq undoLog
      Model = model
      ModelLog = List.ofSeq modelUndoLog }

let private verdictText (v: UndoVerdict) = Fuaran.Program.Server.Undo.verdictTag v

let private modelVerdictText (v: global.Undo.verdict) =
    match v with
    | global.Undo.Reversible -> "reversible"
    | global.Undo.Compensable -> "compensable"
    | global.Undo.OneWayVerdict -> "one-way"
    | global.Undo.Unknown -> "unknown"

let private defectText (d: UndoDefect) = Fuaran.Program.Server.Undo.defectTag d

let private modelDefectText (d: global.Undo.defect) =
    match d with
    | global.Undo.CompensatedOp -> "compensated-op"
    | global.Undo.OneWayOp -> "one-way-op"
    | global.Undo.OpaqueHostCall -> "opaque-host-call"
    | global.Undo.OutboundNotification -> "outbound-notification"
    | global.Undo.EmittedPatch -> "emitted-patch"
    | global.Undo.ComputeOutsideFragment -> "compute-outside-fragment"
    | global.Undo.StagedQuery -> "staged-query"

let private undoDivergence (u: UndoCase) (failAt: int option) (run: UndoRun) : string option =
    let where =
        sprintf
            "%s (%s), undo failure at %s"
            u.Case.Name
            u.Case.Origin
            (failAt |> Option.map string |> Option.defaultValue "none")

    let posture =
        let v, rs = run.Posture
        verdictText v, rs |> List.map (fun r -> r.Stage, defectText r.Defect)

    let modelPosture =
        let v, rs = run.ModelPosture
        modelVerdictText v, rs |> List.map (fun (k, d) -> int k, modelDefectText d)

    let answer =
        match run.Production with
        | Ok outcome -> Choice1Of2(projectionOf outcome)
        | Error refusal -> Choice2Of2(Fuaran.Program.Server.Undo.describe refusal)

    let modelAnswer =
        match run.Model with
        | Ok outcome -> Choice1Of2(projectionOf outcome)
        | Error reason -> Choice2Of2 reason

    if posture <> modelPosture then
        Some(sprintf "%s: the postures differ\n  production: %A\n  model:      %A" where posture modelPosture)
    elif run.Replay <> run.ModelReplay then
        Some(
            sprintf "%s: the replay reasons differ\n  production: %A\n  model:      %A" where run.Replay run.ModelReplay
        )
    elif
        List.length run.Plan <> List.length run.ModelPlan
        || not (List.forall2 sameKind run.Plan run.ModelPlan)
    then
        Some(sprintf "%s: the plans differ\n  production: %A\n  model:      %A" where run.Plan run.ModelPlan)
    elif answer <> modelAnswer then
        Some(sprintf "%s: the undo answers differ\n  production: %A\n  model:      %A" where answer modelAnswer)
    elif run.ProductionLog <> run.ModelLog then
        Some(
            sprintf
                "%s: the undo performers were asked different things\n  production: %A\n  model:      %A"
                where
                run.ProductionLog
                run.ModelLog
        )
    else
        None

/// The failure positions an undo is run at: every position of its own staged
/// list — read off the all-succeed undo's `Performed` — and none.
let private undoPositions (u: UndoCase) : int option list =
    let staged =
        match (runUndoCase u None).Production with
        | Ok outcome when u.Case.PerformOps -> outcome.Performed |> List.filter (fun c -> c = "ApplyOps") |> List.length
        | _ -> 0

    None :: [ for k in 0 .. staged - 1 -> Some k ]

let private undoDivergences (cases: UndoCase list) : string list =
    [ for u in cases do
          for failAt in undoPositions u do
              match undoDivergence u failAt (runUndoCase u failAt) with
              | Some report -> report
              | None -> () ]

let private corpusAsUndo: UndoCase list =
    loopCases
    @ durableCases
    @ opCases
    @ guardCases
    @ loadCases
    @ stagedReadCases
    @ reportCases
    |> List.map (fun c -> { Case = c; Classed = false })

/// One read, at stage 0 — the handler whose postures turn on the host alone
/// (Phase 2212; `StagedQueryPostureTests`' subject, at the oracle).
let private oneRead: StagingCase =
    case stagedOrigin "one read" [] loopStore [ Effect(ServerEffect.RunQuery("rows", Embedded rows, limitTwo)) ]

[<Tests>]
let undoOracleTests =
    testList
        "Phase 1977 - the proved undo as oracle at the toy witness"
        [ test
              "the corpus reaches every answer: a restored run, a compensated one, a refusal of each kind, a failed undo step" {
              let answers =
                  [ for u in undoCases do
                        for failAt in undoPositions u do
                            let run = runUndoCase u failAt

                            yield
                                match run.Production with
                                | Ok outcome when outcome.Committed -> "committed:" + verdictText (fst run.Posture)
                                | Ok _ -> "rolled-back"
                                | Error refusal -> refusal.Code ]

              Expect.isGreaterThanOrEqual (List.length undoCases) 10 "the undo corpus is smaller than the UI host's"
              Expect.contains answers ("committed:" + "reversible") "no reversible run was undone"
              Expect.contains answers ("committed:" + "compensable") "no compensable run was undone"
              Expect.contains answers UndoCode.OneWayStep "no one-way step was refused"
              Expect.contains answers UndoCode.UndecidableStep "no undecidable step was refused"
              Expect.contains answers "rolled-back" "no undo failed inside its perform phase"
          }

          test "the oracle agrees with production on the undo cases at every failure position of the undo" {
              expectNoDivergence "the extracted model and production" (undoDivergences undoCases)
          }

          test "an exact inverse that answers nothing, beside a compensation, is refused on both sides at its step" {
              let u =
                  undoCases |> List.find (fun u -> u.Case.Name.StartsWith "a compensable edit")

              let run = runUndoCaseWith underivableWitness u None
              Expect.isNone (undoDivergence u None run) "production and the oracle disagree"

              match run.Production with
              | Ok _ -> failtest "an underivable inverse was reported as undone"
              | Error refusal ->
                  Expect.equal refusal.Code UndoCode.InverseDrift "refused for drift"
                  Expect.equal refusal.Step 0 "naming the refresh, the plan's first step"

              Expect.isEmpty run.ProductionLog "no performer was asked"
          }

          test
              "a load is on the trail beside the edit, with the state it was applied to, and the undo undoes it (Phase 2979, D79)" {
              let u =
                  { Case = loadCases.[4]
                    Classed = false }

              // The case with the host call (`loadCases.[0]`) is one-way at the
              // call's step, so the undo of it is refused; the trail is read
              // from the host-call-free twin.
              let run = runUndoCase u None
              Expect.isNone (undoDivergence u None run) "the load case diverged"

              // The trail records the load as it records the edit: the step and
              // the state it was applied to — here the plan as of the edit.
              Expect.equal
                  (run.Plan
                   |> List.filter (fun step -> step.StartsWith("edit ", StringComparison.Ordinal)))
                  [ "edit "
                    + witness.State.Stream.Encode(touch "refresh")
                    + " before "
                    + render durableTree
                    "edit "
                    + witness.State.Stream.Encode readoutLoad
                    + " before "
                    + applied [ touch "refresh" ] ]
                  "the trail holds the edit and the load, each with its pre-state"

              Expect.equal run.Plan run.ModelPlan "the model's trail is production's"

              // The load moved the planned state, so the undo undoes it too
              // (D79 section 2): the restored tree is the entry tree.
              match run.Production with
              | Ok outcome ->
                  Expect.isTrue outcome.Committed "the undo committed"

                  Expect.equal
                      (render outcome.Store.Tree)
                      (render durableTree)
                      "the undo restored the entry tree, the load included"
              | Error refusal -> failtestf "the undo was refused: %A" refusal
          }

          test
              "a staged read is `staged-query` in BOTH postures and the undo is refused at it; a pure read is in neither (Phase 2212, D44)" {
              let reaching =
                  runUndoCase
                      { Case = stagedReads oneRead
                        Classed = false }
                      None

              let pureRead = runUndoCase { Case = oneRead; Classed = false } None

              let declared =
                  runUndoCase
                      { Case = declaredPureRead oneRead
                        Classed = false }
                      None

              Expect.isNone
                  (undoDivergence
                      { Case = stagedReads oneRead
                        Classed = false }
                      None
                      reaching)
                  "reaching: diverged"

              Expect.isNone (undoDivergence { Case = oneRead; Classed = false } None pureRead) "pure read: diverged"

              Expect.isNone
                  (undoDivergence
                      { Case = declaredPureRead oneRead
                        Classed = false }
                      None
                      declared)
                  "declared: diverged"

              // The undo vocabulary.
              Expect.equal (verdictText (fst reaching.Posture)) "one-way" "reaching: the undo posture is one-way"

              Expect.equal
                  (snd reaching.Posture |> List.map (fun r -> r.Stage, defectText r.Defect))
                  [ 0, "staged-query" ]
                  "reaching: the one undo reason is the read, staged-query"

              // The replay vocabulary.
              Expect.equal
                  reaching.Replay
                  [ 0, "staged-query" ]
                  "reaching: the one replay reason is the read, staged-query"

              // The run: the read reached the world, and the undo refuses there.
              Expect.equal reaching.Plan [ "reached RunQuery" ] "reaching: the trail holds the reached read"

              match reaching.Production with
              | Error refusal ->
                  Expect.equal refusal.Code UndoCode.OneWayStep "reaching: refused one-way"
                  Expect.equal refusal.Reason "RunQuery" "reaching: naming the read"
              | Ok _ -> failtest "reaching: the undo of a staged read was not refused"

              // Under a pure read — absent or declared — the same program names
              // nothing, trails nothing, and its undo commits.
              for label, run in [ "pure read", pureRead; "declared", declared ] do
                  Expect.equal (verdictText (fst run.Posture)) "reversible" (label + ": reversible")
                  Expect.isEmpty (snd run.Posture) (label + ": no undo reason")
                  Expect.isEmpty run.Replay (label + ": no replay reason")
                  Expect.isEmpty run.Plan (label + ": nothing on the trail")

                  match run.Production with
                  | Ok outcome -> Expect.isTrue outcome.Committed (label + ": the undo committed")
                  | Error refusal -> failtest (sprintf "%s: the undo was refused: %A" label refusal)
          }

          test
              "a report names no defect in either posture, and the postures of a reporting verb are its work's (Phase 2212, D45)" {
              let reporting =
                  { Case = reportCases.[0]
                    Classed = false }

              let run = runUndoCase reporting None
              Expect.isNone (undoDivergence reporting None run) "reporting: diverged"

              // The verb's one host call is the whole posture: the two reports
              // contribute nothing to either vocabulary.
              Expect.equal
                  (snd run.Posture |> List.map (fun r -> r.Stage, defectText r.Defect))
                  [ 2, "opaque-host-call" ]
                  "reporting: the host call is the only undo reason"

              Expect.equal run.Replay [ 2, "opaque-host-call" ] "reporting: the host call is the only replay reason"

              Expect.equal
                  (run.Plan |> List.map (fun step -> step.Split(' ').[0]))
                  [ "edit"; "reached" ]
                  "reporting: the trail holds the op and the host call, and no step for a report"
          }

          test "the oracle agrees with production on the staging corpus, undone" {
              expectNoDivergence "the extracted model and production" (undoDivergences corpusAsUndo)
          }

          test "a REVERSIBLE run is undone to the entry state, bindings included, through the performers" {
              let u =
                  undoCases
                  |> List.find (fun u -> u.Case.Name.StartsWith "a compute stage in the fragment")

              let run = runUndoCase u None
              Expect.equal (fst run.Posture) UndoVerdict.Reversible "read reversible"

              match run.Production with
              | Error refusal -> failtestf "refused: %s" (Fuaran.Program.Server.Undo.describe refusal)
              | Ok undone ->
                  Expect.isTrue undone.Committed "the undo commits"
                  Expect.equal (render undone.Store.Tree) (render u.Case.Store.Tree) "the tree is the entry tree"

                  Expect.equal
                      undone.Store.Bindings
                      u.Case.Store.Bindings
                      "the binding the compute stage wrote is restored to what it held"

                  Expect.isNonEmpty run.ProductionLog "the inverses were performed"
                  Expect.all run.ProductionLog ((=) "ApplyOps") "through the op performer, and nothing else"

              // And without the key present before the run, the compute stage's
              // trace is not restorable and the undo refuses, naming the step.
              let absentKey =
                  undoCases
                  |> List.find (fun u -> u.Case.Name.StartsWith "a compute stage whose trace")

              match (runUndoCase absentKey None).Production with
              | Error refusal ->
                  Expect.equal refusal.Code UndoCode.UndecidableStep "undecidable"
                  Expect.equal refusal.Step 0 "the compute stage is step 0"
              | Ok _ -> failtest "an unrestorable compute stage was undone"
          }

          test "a one-way step is refused before anything is undone, at the FIRST such step" {
              let hostCall =
                  undoCases |> List.find (fun u -> u.Case.Name.StartsWith "a host call among")

              let run = runUndoCase hostCall None
              Expect.equal (fst run.Posture) UndoVerdict.OneWay "read one-way"

              Expect.equal
                  (snd run.Posture)
                  [ { UndoReason.Stage = 1
                      Defect = UndoDefect.OpaqueHostCall } ]
                  "the host call's stage is named"

              match run.Production with
              | Error refusal ->
                  Expect.equal refusal.Code UndoCode.OneWayStep "one-way"
                  Expect.equal refusal.Step 1 "the edit is step 0, the host call step 1"
                  Expect.equal refusal.Reason "host:audit" "named by its capability"
              | Ok _ -> failtest "a plan with a host call was undone"

              Expect.isEmpty run.ProductionLog "no performer was asked"
          }

          test "GO RED: an undo whose model is handed the wrong class for an op loses the differential" {
              // The UI host has no go-red case of its own for the undo; the
              // comparison above could be one that never loses. So: the
              // compensable case, with the model handed the toy's SHIPPED
              // class (every relabel an exact inverse) while production runs
              // the classed composition. The posture must then disagree —
              // production reads `compensable`, the mis-classed model
              // `reversible` — and the harness must say so.
              let u =
                  undoCases |> List.find (fun u -> u.Case.Name.StartsWith "a compensable edit")

              Expect.isNone
                  (undoDivergence u None (runUndoCase u None))
                  "production and the oracle disagree on the very case the mis-classing is run against"

              let honest = runUndoCase u None
              let stages = u.Case.Handler.Stages |> List.map modelStage
              let registry = registryFor u.Case (scripted (Log()) None)
              let mw = modelWitness classedWitness registry u.Case.Resolve
              let query = modelPosture (ServerEffectRegistry.queryPosture registry)
              let wrongClass = modelUndoClass witness

              let misClassed =
                  { honest with
                      ModelPosture =
                          global.Undo.posture mw query wrongClass (BoundedActions.reversible classedWitness) stages,
                          global.Undo.reasons mw query wrongClass (BoundedActions.reversible classedWitness) stages }

              Expect.equal (fst honest.Posture) UndoVerdict.Compensable "production reads the declared compensation"

              match undoDivergence u None misClassed with
              | Some report ->
                  Expect.stringContains
                      report
                      "postures differ"
                      "the harness reported a divergence, but not the posture one"
              | None ->
                  failtest
                      "the comparison harness did not report a model handed the wrong undo class - a harness that cannot lose is not evidence"
          } ]

// ═══════════════════════════════════════════════════════════════════════════
//  Phase 1759 — the proved effect gate as oracle, at the toy witness.
//
//  The model wraps the RAW performer with the EXTRACTED `checked_by` while
//  production wraps it with its own `registerChecked`, and the two are
//  compared over the registry shapes and generated (capability, gate,
//  performer) triples: the outcomes, the performers' logs, the DENIAL STREAM
//  (production's `OnDenied` sink against both sides' `Denied` diagnostics)
//  and the ORDER of events — every performer invocation preceded by the
//  gate's decision on its capability.
// ═══════════════════════════════════════════════════════════════════════════

type private GateToken = string * Performer

type private GateModelRegistry = Staging.registry<ToyNode, JVal, ToyOp, Query, GateToken>

type private GateAccumulator =
    Staging.accumulator<ToyNode, ToyStore, JVal, ToyOp, ToyEffect, BoundedDiagnostic, GateToken>

/// What happened, in order: `gate:<capability>`, `perform:<fn>`,
/// `deny:<kind>:<capability>`.
type private Events = System.Collections.Generic.List<string>

type private Behaviour =
    /// Answers a string — the value the `text` contract admits.
    | Answers
    /// Answers a number — admitted by no contract, so a checked function
    /// refuses it and an unchecked one lands it.
    | AnswersWrongly
    /// Refuses outright, with the host's own reason.
    | Refuses

let private behave (events: Events) (behaviour: Behaviour) : string -> Performer =
    fun name ->
        fun _ ->
            events.Add("perform:" + name)

            match behaviour with
            | Answers -> Ok(JStr("ran:" + name))
            | AnswersWrongly -> Ok(JInt 1)
            | Refuses -> Error("host refused " + name)

let private textContract: ReturnContract =
    { Name = "text"
      Holds =
        fun value ->
            match value with
            | JStr _ -> true
            | _ -> false }

/// `audit` behind the contract, `raw` without one; `missing` is never
/// registered and is what the lookup misses.
let private checkedFunctions = [ "audit", Some textContract; "raw", None ]

type private GateShape =
    { Label: string
      Gate: string -> bool
      Narrow: ServerEffectRegistry -> ServerEffectRegistry }

let private gateShapes: GateShape list =
    [ { Label = "deny-all"
        Gate = (fun _ -> false)
        Narrow = id }
      { Label = "permissive"
        Gate = (fun _ -> true)
        Narrow = id }
      { Label = "reads-only"
        Gate = (fun cap -> cap = "RunQuery")
        Narrow = id }
      { Label = "host-only"
        Gate = (fun cap -> cap.StartsWith("host:", StringComparison.Ordinal))
        Narrow = id }
      { Label = "an-exact-set"
        Gate = (fun cap -> List.contains cap [ "ApplyOps"; "host:audit"; "Notify" ])
        Narrow = id }
      { Label = "permissive, with the notification channel allow-listed elsewhere"
        Gate = (fun _ -> true)
        Narrow = PolicyHost.constrain "Notify" [ PolicyClause.AllowList("channel", [ "other" ]) ] }
      { Label = "permissive, with a four-byte ceiling on audit"
        Gate = (fun _ -> true)
        Narrow = PolicyHost.constrain "host:audit" [ PolicyClause.ByteCeiling 4 ] }
      // A REACHING evaluator (Phase 2212, D34): every read is staged.
      { Label = "permissive, reaching evaluator"
        Gate = (fun _ -> true)
        Narrow = ServerEffectRegistry.withQueryEvaluator (QueryEvaluator.reaching QueryEvaluator.fold) }
      // The host's finding vocabulary (Phase 2212, D45): a report outside it
      // is refused by the argument policy.
      { Label = "permissive, with the finding vocabulary bounded"
        Gate = (fun _ -> true)
        Narrow = findingVocabulary } ]

/// One effect per capability the corpus can name, including the unregistered
/// host function.
let private effects: (string * ServerEffect<ToyOp>) list =
    [ "RunQuery", ServerEffect.RunQuery("rows", Embedded rows, limitTwo)
      "ApplyOps", ServerEffect.ApplyOps [ touch "call" ]
      "host:audit", ServerEffect.HostCall("audit", JStr "note", Some "audited")
      "host:raw", ServerEffect.HostCall("raw", JStr "note", Some "rawed")
      "host:missing", ServerEffect.HostCall("missing", JStr "note", None)
      "EmitPatch", ServerEffect.EmitPatch [ touch "call" ]
      "Notify", ServerEffect.Notify("channel", JStr "note")
      // Two reports under one capability: one inside the finding vocabulary
      // the bounded shape declares, one outside it.
      "Report", ServerEffect.Report(finding "archived" "info" "within the vocabulary")
      "Report", ServerEffect.Report(finding "unknown-code" "info" "outside the vocabulary") ]

let private programs (effect: ServerEffect<ToyOp>) : (string * ToyStage list) list =
    [ "alone", [ Effect effect ]
      "after audit",
      [ Effect(ServerEffect.HostCall("audit", JStr "first", Some "first"))
        Effect effect ]
      "after raw and audit",
      [ Effect(ServerEffect.HostCall("raw", JStr "one", None))
        Effect(ServerEffect.HostCall("audit", JStr "two", Some "second"))
        Effect effect ] ]

type private Triple =
    { Capability: string
      Program: string
      Stages: ToyStage list
      Shape: GateShape
      Behaviour: Behaviour }

let private triples: Triple list =
    [ for capability, effect in effects do
          for program, stages in programs effect do
              for shape in gateShapes do
                  for behaviour in [ Answers; AnswersWrongly; Refuses ] do
                      { Capability = capability
                        Program = program
                        Stages = stages
                        Shape = shape
                        Behaviour = behaviour } ]

let private productionRegistry (events: Events) (triple: Triple) : ServerEffectRegistry =
    let performer = behave events triple.Behaviour

    checkedFunctions
    |> List.fold
        (fun r (fn, contract) ->
            match contract with
            | Some c -> ServerEffectRegistry.registerChecked fn c (performer fn) r
            | None -> ServerEffectRegistry.register fn (performer fn) r)
        ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.withGate (fun cap ->
        events.Add("gate:" + cap)
        triple.Shape.Gate cap)
    |> triple.Shape.Narrow
    |> ServerEffectRegistry.onDenied (fun denial ->
        match denial with
        | ServerEffectDenial.Unregistered cap -> events.Add("deny:unregistered:" + cap)
        | ServerEffectDenial.GateRefused cap -> events.Add("deny:gate:" + cap))

/// The model's registry for the same triple: the gate and the argument policy
/// are production's own members; the lookup answers the RAW closure as a
/// token, and the behaviour is the EXTRACTED `checked_by` over it.
let private gateModelRegistry (events: Events) (triple: Triple) : GateModelRegistry =
    let performer = behave events triple.Behaviour

    let raw =
        checkedFunctions |> List.map (fun (fn, _) -> fn, performer fn) |> Map.ofList

    let contracts =
        checkedFunctions
        |> List.choose (fun (fn, contract) -> contract |> Option.map (fun c -> fn, c))
        |> Map.ofList

    let policyBearer =
        ServerEffectRegistry.denyAll
        |> ServerEffectRegistry.withGate (fun cap ->
            events.Add("gate:" + cap)
            triple.Shape.Gate cap)
        |> triple.Shape.Narrow
        |> modelRegistry OpPerformance.InMemory Fuaran.Compute.DataFrame.noResolve

    let contractOf ((fn, _): GateToken) : Staging.opt<EffectGate.contract<JVal>> =
        contracts
        |> Map.tryFind fn
        |> Option.map (fun c ->
            { EffectGate.ct_name = c.Name
              EffectGate.ct_holds = c.Holds })
        |> modelOpt

    let rawBehaviour ((_, perf): GateToken) (args: JVal) : Staging.res<JVal> = perf args |> modelRes

    { r_gate = policyBearer.r_gate
      r_policy = policyBearer.r_policy
      r_lookup = fun fn -> raw |> Map.tryFind fn |> Option.map (fun perf -> fn, perf) |> modelOpt
      r_perf = EffectGate.checked_by contractOf rawBehaviour
      r_op_perform = Staging.ONone
      r_query_posture = policyBearer.r_query_posture
      // A staged read's token under this keying: the registry's closure,
      // keyed as `RunQuery`, which no contract names.
      r_query_stage =
        fun name query ->
            let token, args = policyBearer.r_query_stage name query
            ("RunQuery", token), args
      r_record = policyBearer.r_record }

let private handlerOf (triple: Triple) : ToyHandler =
    { Name = triple.Capability
      Stages = triple.Stages }

let private modelStore: ModelStore =
    { st_tree = loopStore.Tree
      st_bindings = loopStore.Bindings }

type private GateRun =
    { Production: ToyOutcome
      ProductionEvents: string list
      Model: ToyOutcome
      ModelEvents: string list }

let private runTripleWith
    (run: ModelWitness -> GateModelRegistry -> string -> ModelStage list -> ModelStore -> ToyOutcome)
    (triple: Triple)
    : GateRun =
    let productionEvents = Events()
    let modelEvents = Events()

    let production =
        Handler.run
            witness
            (productionRegistry productionEvents triple)
            Fuaran.Compute.DataFrame.noResolve
            "call"
            (handlerOf triple)
            loopStore

    let model =
        run
            (modelWitness witness (productionRegistry (Events()) triple) Fuaran.Compute.DataFrame.noResolve)
            (gateModelRegistry modelEvents triple)
            "call"
            (triple.Stages |> List.map modelStage)
            modelStore

    { Production = production
      ProductionEvents = List.ofSeq productionEvents
      Model = model
      ModelEvents = List.ofSeq modelEvents }

let private runTriple (triple: Triple) : GateRun =
    runTripleWith (fun w reg nodeId stages store -> Staging.run w reg nodeId stages store |> productionShaped) triple

let private deniedIn (outcome: ToyOutcome) : string list =
    outcome.Diagnostics
    |> List.choose (fun d ->
        match d with
        | ServerDiagnostic.Denied(ServerEffectDenial.Unregistered cap) -> Some("deny:unregistered:" + cap)
        | ServerDiagnostic.Denied(ServerEffectDenial.GateRefused cap) -> Some("deny:gate:" + cap)
        | _ -> None)

let private sinkLog (events: string list) =
    events |> List.filter (fun e -> e.StartsWith("deny:", StringComparison.Ordinal))

let private performerLog (events: string list) =
    events
    |> List.filter (fun e -> e.StartsWith("perform:", StringComparison.Ordinal))

let private describeTriple (triple: Triple) =
    sprintf "%s, %s, gate %s, performer %A" triple.Capability triple.Program triple.Shape.Label triple.Behaviour

let private gateDivergence (triple: Triple) (run: GateRun) : string option =
    let where = describeTriple triple
    let production = projectionOf run.Production
    let model = projectionOf run.Model

    if production <> model then
        Some(sprintf "%s: the outcomes differ\n  production: %A\n  model:      %A" where production model)
    elif performerLog run.ProductionEvents <> performerLog run.ModelEvents then
        Some(
            sprintf
                "%s: the performers were asked different things\n  production: %A\n  model:      %A"
                where
                (performerLog run.ProductionEvents)
                (performerLog run.ModelEvents)
        )
    elif sinkLog run.ProductionEvents <> deniedIn run.Production then
        Some(
            sprintf
                "%s: production's sink saw %A but its diagnostics carry %A"
                where
                (sinkLog run.ProductionEvents)
                (deniedIn run.Production)
        )
    elif deniedIn run.Production <> deniedIn run.Model then
        Some(
            sprintf
                "%s: the denial streams differ\n  production: %A\n  model:      %A"
                where
                (deniedIn run.Production)
                (deniedIn run.Model)
        )
    else
        None

/// `gate_before_perform`, read off production's event log.
let private performerPrecededByGate (events: string list) : string option =
    let indexed = events |> List.indexed

    indexed
    |> List.tryPick (fun (i, e) ->
        if e.StartsWith("perform:", StringComparison.Ordinal) then
            let capability = "host:" + e.Substring("perform:".Length)

            let gated = indexed |> List.exists (fun (j, g) -> j < i && g = "gate:" + capability)

            if gated then
                None
            else
                Some(sprintf "%s ran with no prior gate decision on %s: %A" e capability events)
        else
            None)

/// The registry shapes the effect registry's own suite pins, as triples: the
/// default refuses every kind; registration does not permit; permission does
/// not register; a host call is namespaced away from the built-in arms.
let private registryShapeTriples: Triple list =
    let shape label gate =
        { Label = label
          Gate = gate
          Narrow = id }

    [ for capability, effect in effects do
          { Capability = capability
            Program = "alone"
            Stages = [ Effect effect ]
            Shape = shape "deny-all (the default)" (fun _ -> false)
            Behaviour = Answers }
      { Capability = "host:audit"
        Program = "alone"
        Stages = [ Effect(ServerEffect.HostCall("audit", JStr "note", None)) ]
        Shape = shape "everything but host:audit" (fun cap -> cap <> "host:audit")
        Behaviour = Answers }
      { Capability = "host:missing"
        Program = "alone"
        Stages = [ Effect(ServerEffect.HostCall("missing", JStr "note", None)) ]
        Shape = shape "permissive" (fun _ -> true)
        Behaviour = Answers }
      { Capability = "host:ApplyOps"
        Program = "alone"
        Stages = [ Effect(ServerEffect.HostCall("ApplyOps", JStr "note", None)) ]
        Shape = shape "ApplyOps only" (fun cap -> cap = "ApplyOps")
        Behaviour = Answers } ]

// ─── The go-red mutant: lookup before the gate ──────────────────────────────

let private lookupFirstPlanStage
    (w: ModelWitness)
    (reg: GateModelRegistry)
    (nodeId: string)
    (stage: ModelStage)
    (acc: GateAccumulator)
    : GateAccumulator =
    match stage with
    | Staging.SEffect(Staging.HostCall(fn, _, _) as effect) ->
        match reg.r_lookup fn with
        | Staging.ONone -> Staging.deny (Staging.Unregistered(Staging.capability effect)) acc
        | Staging.OSome _ -> Staging.plan_stage w reg nodeId stage acc
    | _ -> Staging.plan_stage w reg nodeId stage acc

let rec private lookupFirstPlan
    (w: ModelWitness)
    (reg: GateModelRegistry)
    (nodeId: string)
    (stages: ModelStage list)
    (acc: GateAccumulator)
    : GateAccumulator =
    match stages with
    | [] -> acc
    | stage :: rest ->
        lookupFirstPlan
            w
            reg
            nodeId
            rest
            (if acc.ac_halted then
                 acc
             else
                 lookupFirstPlanStage w reg nodeId stage acc)

/// `Staging.run` with the mutant plan phase; the phase boundary, the perform
/// phase and the two outcome constructors are the extraction's.
let private lookupFirstRun
    (w: ModelWitness)
    (reg: GateModelRegistry)
    (nodeId: string)
    (stages: ModelStage list)
    (store: ModelStore)
    : ToyOutcome =
    let planned = lookupFirstPlan w reg nodeId stages (Staging.start store)

    let final =
        if planned.ac_halted then
            planned
        else
            Staging.perform w reg (Staging.rev planned.ac_staged) planned

    productionShaped (Staging.finish store final)

// ─── Phase 1984 — the op contract at the handler, keyed on the op token ─────
//
//  This host stages a token that CARRIES what the model keys on — the planned
//  state and the op — and keys the model's contract on it, beside
//  production's handler under `OpPerformance.performedChecked`, where the
//  contract is composed into the closure instead (DECISIONS.md D27).

type private KeyedToken =
    | HostToken of fn: string * performer: Performer
    | OpToken of state: ToyNode * op: ToyOp

type private KeyedModelRegistry = Staging.registry<ToyNode, JVal, ToyOp, Query, KeyedToken>

/// The receipt an honest op performer answers: the planned state's hash, over
/// the canonical rendering WITH labels (so a receipt for the entry tree and
/// one for a relabelled tree differ), beside the op's content address.
let private receiptText (state: ToyNode) (op: ToyOp) : string =
    Hash.sha256Hex (render state) + "/" + Durable.opSubject witness.State op

let private receiptFor (state: ToyNode) (op: ToyOp) : JVal = JStr(receiptText state op)

let private opContractName = "names-the-planned-op"

let private plannedOpContract: OpContract<ToyNode, ToyOp> =
    OpContract.at opContractName (fun state op receipt -> receipt.Detail = receiptFor state op)

let private modelOpContract: EffectGate.op_contract<ToyNode, ToyOp, JVal> =
    { EffectGate.oc_name = opContractName
      EffectGate.oc_holds = fun state op receipt -> receipt = receiptFor state op }

type private OpBehaviour =
    | Honest
    | Elsewhere
    | HonestThenElsewhere
    | RefusesOps

type private KeyedLog = System.Collections.Generic.List<string>

let private keyedHost (log: KeyedLog) (fn: string) : Performer =
    fun _ ->
        log.Add("host:" + fn)
        Ok(JStr("ran:" + fn))

let private keyedOp
    (log: KeyedLog)
    (receipts: System.Collections.Generic.List<ToyNode * ToyOp * JVal>)
    (behaviour: OpBehaviour)
    : ToyNode -> ToyOp -> Result<JVal, string> =
    let calls = ref 0

    fun state op ->
        let n = calls.Value
        calls.Value <- n + 1
        log.Add("ApplyOps:" + receiptText state op)

        let answer =
            match behaviour with
            | Honest -> Ok(receiptFor state op)
            | Elsewhere -> Ok(JStr "elsewhere")
            | HonestThenElsewhere ->
                if n = 0 then
                    Ok(receiptFor state op)
                else
                    Ok(JStr "elsewhere")
            | RefusesOps -> Error "op performer refused"

        match answer with
        | Ok receipt -> receipts.Add((state, op, receipt))
        | Error _ -> ()

        answer

type private OpKeying =
    | KeyedOnToken
    | Uncontracted
    | KeyedOnEntryState of ToyNode

let private keyedContract (keying: OpKeying) (token: KeyedToken) : Staging.opt<EffectGate.contract<JVal>> =
    match token, keying with
    | HostToken("audit", _), _ ->
        Staging.OSome
            { EffectGate.ct_name = textContract.Name
              EffectGate.ct_holds = textContract.Holds }
    | HostToken _, _ -> Staging.ONone
    | OpToken(state, op), KeyedOnToken -> Staging.OSome(EffectGate.op_at modelOpContract state op)
    | OpToken _, Uncontracted -> Staging.ONone
    | OpToken(_, op), KeyedOnEntryState entry -> Staging.OSome(EffectGate.op_at modelOpContract entry op)

let private keyedPlans: (string * ToyStage list) list =
    [ "an op alone", [ Effect(ServerEffect.ApplyOps [ touch "refresh" ]) ]
      "two ops in one stage", [ Effect(ServerEffect.ApplyOps [ touch "refresh"; touch "readout" ]) ]
      "an op, then a checked host call landing",
      [ Effect(ServerEffect.ApplyOps [ touch "refresh" ])
        Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited")) ]
      "a checked host call, then an op",
      [ Effect(ServerEffect.HostCall("audit", JStr "note", Some "audited"))
        Effect(ServerEffect.ApplyOps [ touch "refresh" ]) ]
      "host call, op, host call, op",
      [ Effect(ServerEffect.HostCall("audit", JStr "one", None))
        Effect(ServerEffect.ApplyOps [ touch "refresh" ])
        Compute(Put("status", Some(JStr "planned"), None))
        Effect(ServerEffect.HostCall("raw", JStr "two", None))
        Effect(ServerEffect.ApplyOps [ touch "readout" ]) ] ]

type private KeyedCase =
    { Plan: string
      Stages: ToyStage list
      Behaviour: OpBehaviour
      Contracted: bool }

let private keyedCases: KeyedCase list =
    [ for plan, stages in keyedPlans do
          for behaviour in [ Honest; Elsewhere; HonestThenElsewhere; RefusesOps ] do
              for contracted in [ true; false ] do
                  { Plan = plan
                    Stages = stages
                    Behaviour = behaviour
                    Contracted = contracted } ]

let private describeKeyed (c: KeyedCase) =
    sprintf "%s / %A / %s" c.Plan c.Behaviour (if c.Contracted then "contracted" else "uncontracted")

type private KeyedSide =
    { Log: KeyedLog
      Receipts: System.Collections.Generic.List<ToyNode * ToyOp * JVal>
      Op: ToyNode -> ToyOp -> Result<JVal, string> }

let private keyedSide (behaviour: OpBehaviour) : KeyedSide =
    let log = KeyedLog()
    let receipts = System.Collections.Generic.List<_>()

    { Log = log
      Receipts = receipts
      Op = keyedOp log receipts behaviour }

let private keyedProduction (c: KeyedCase) (side: KeyedSide) =
    let registry =
        ServerEffectRegistry.denyAll
        |> ServerEffectRegistry.registerChecked "audit" textContract (keyedHost side.Log "audit")
        |> ServerEffectRegistry.register "raw" (keyedHost side.Log "raw")
        |> ServerEffectRegistry.permissive

    let performance =
        if c.Contracted then
            OpPerformance.performedChecked [ plannedOpContract ] (fun _ state op ->
                side.Op state op |> Result.map OpReceipt.ofDetail)
        else
            OpPerformance.performedWithDetail side.Op

    registry, performance

let private keyedModel
    (keying: OpKeying)
    (side: KeyedSide)
    (answers: System.Collections.Generic.List<Staging.res<JVal>>)
    : KeyedModelRegistry =
    let bridge =
        ServerEffectRegistry.denyAll
        |> ServerEffectRegistry.permissive
        |> modelRegistry OpPerformance.InMemory Fuaran.Compute.DataFrame.noResolve

    let raw (token: KeyedToken) (args: JVal) : Staging.res<JVal> =
        match token with
        | HostToken(_, performer) -> performer args |> modelRes
        | OpToken(state, op) -> side.Op state op |> modelRes

    let checkedBehaviour = EffectGate.checked_by (keyedContract keying) raw

    { r_gate = bridge.r_gate
      r_policy = bridge.r_policy
      r_lookup =
        fun fn ->
            if fn = "audit" || fn = "raw" then
                Staging.OSome(HostToken(fn, keyedHost side.Log fn))
            else
                Staging.ONone
      r_perf =
        fun token args ->
            let answer = checkedBehaviour token args
            answers.Add answer
            answer
      r_op_perform = Staging.OSome(fun state op -> OpToken(state, op), JObj [])
      r_query_posture = bridge.r_query_posture
      r_query_stage =
        fun name query ->
            let token, args = bridge.r_query_stage name query
            HostToken("RunQuery", token), args
      r_record = bridge.r_record }

let private keyedModelStore: ModelStore =
    { st_tree = durableStore.Tree
      st_bindings = durableStore.Bindings }

let private keyedHandler (c: KeyedCase) : ToyHandler = { Name = c.Plan; Stages = c.Stages }

type private KeyedRun =
    { Production: ToyOutcome
      ProductionLog: string list
      ProductionReceipts: (ToyNode * ToyOp * JVal) list
      Model: ToyOutcome
      ModelLog: string list }

let private runKeyed (keying: OpKeying) (c: KeyedCase) : KeyedRun =
    let productionSide = keyedSide c.Behaviour
    let modelSide = keyedSide c.Behaviour
    let registry, performance = keyedProduction c productionSide

    let production =
        Handler.runWith
            witness
            registry
            performance
            Fuaran.Compute.DataFrame.noResolve
            "call"
            (keyedHandler c)
            durableStore

    let keyingFor = if c.Contracted then keying else Uncontracted

    let model =
        Staging.run
            (modelWitness witness ServerEffectRegistry.denyAll Fuaran.Compute.DataFrame.noResolve)
            (keyedModel keyingFor modelSide (System.Collections.Generic.List<_>()))
            "call"
            (c.Stages |> List.map modelStage)
            keyedModelStore
        |> productionShaped

    { Production = production
      ProductionLog = List.ofSeq productionSide.Log
      ProductionReceipts = List.ofSeq productionSide.Receipts
      Model = model
      ModelLog = List.ofSeq modelSide.Log }

let private keyedDivergence (c: KeyedCase) (run: KeyedRun) : string option =
    let where = describeKeyed c
    let production = projectionOf run.Production
    let model = projectionOf run.Model

    if production <> model then
        Some(sprintf "%s: the outcomes differ\n production: %A\n model:      %A" where production model)
    elif run.ProductionLog <> run.ModelLog then
        Some(
            sprintf
                "%s: the performers were asked different things\n production: %A\n model:      %A"
                where
                run.ProductionLog
                run.ModelLog
        )
    else
        None

/// A journal record reduced to what both sides can say about a DECIDED step.
let private decidedOf (entries: JournalEntry list) =
    entries
    |> List.filter (fun e -> e.Step <> Journal.InvocationStep)
    |> List.choose (fun e ->
        match e.Phase with
        | JournalPhase.Completed value -> Some(e.Step, e.Capability, e.Subject, Ok value)
        | JournalPhase.Refused(reason, _) -> Some(e.Step, e.Capability, e.Subject, Error reason)
        | _ -> None)

/// The journal snapshot as the model reads it, from the production journal's
/// own entries: `stepOf` for the step's reading, `capabilityOf` and `subjectOf`
/// for the recorded identity — the one adaptor every model-beside-production
/// suite reads through. A RETRYABLE refusal (Phase 2792, D69) reduces to the
/// model's states: unrun while the run has not completed — nothing the journal
/// must serve, so the step is attempted again — and a refusal once it has.
let internal keyedJournal (entries: JournalEntry list) : Staging.journal<JVal> =
    let complete = Journal.isComplete entries

    { j_step =
        fun k ->
            match Journal.stepOf entries (int k) with
            | JournaledStep.Unrun -> Staging.JUnrun
            | JournaledStep.Value v -> Staging.JValue v
            | JournaledStep.Refusal(r, _) -> Staging.JRefusal r
            | JournaledStep.Retryable(r, _) when complete -> Staging.JRefusal r
            | JournaledStep.Retryable _ -> Staging.JUnrun
            | JournaledStep.Indeterminate _ -> Staging.JIndeterminate
      j_recorded =
        fun k ->
            match Journal.capabilityOf entries (int k), Journal.subjectOf entries (int k) with
            | Some capability, Some subject -> Staging.OSome(capability, modelOpt subject)
            | _ -> Staging.ONone }

let private keyedSubject (call: Staging.staged_call<JVal, KeyedToken>) : Staging.opt<string> =
    match call.sc_performer with
    | OpToken(_, op) -> Staging.OSome(Durable.opSubject witness.State op)
    | HostToken _ -> Staging.ONone

type private ModelDurableOutcome = Staging.durable_outcome<ToyNode, ToyStore, JVal, ToyOp, ToyEffect, BoundedDiagnostic>

type private DurableKeyedRun =
    { Production: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>
      ProductionDecided: (int * string * string option * Result<JVal, string>) list
      Model: ModelDurableOutcome
      ModelDecided: (int * string * string option * Result<JVal, string>) list
      Resumed: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>
      ModelResumed: ModelDurableOutcome }

let private runKeyedDurably (c: KeyedCase) : DurableKeyedRun =
    let journal = Journal.inMemory ()
    let services = DurableServices.create |> DurableServices.withJournal journal

    let durableFor (entries: JournalEntry list) : Staging.durable<JVal, KeyedToken> =
        { d_journal = keyedJournal entries
          d_subject = keyedSubject
          d_idempotent =
            fun call ->
                match call.sc_performer with
                | OpToken _ -> PerformerFacets.opPerformerFacet services.Performers = IdempotencyFacet.Idempotent
                | HostToken(fn, _) -> PerformerFacets.facetOf fn services.Performers = IdempotencyFacet.Idempotent
          d_reinvoke = services.ReinvokeIndeterminate }

    let keying = if c.Contracted then KeyedOnToken else Uncontracted

    let mw =
        modelWitness witness ServerEffectRegistry.denyAll Fuaran.Compute.DataFrame.noResolve

    let stages = c.Stages |> List.map modelStage

    let runProduction () =
        let side = keyedSide c.Behaviour
        let registry, performance = keyedProduction c side

        Durable.runWith
            witness
            services
            "inv"
            registry
            performance
            Fuaran.Compute.DataFrame.noResolve
            "call"
            (keyedHandler c)
            durableStore

    let runModel (entries: JournalEntry list) =
        let answers = System.Collections.Generic.List<Staging.res<JVal>>()
        let registry = keyedModel keying (keyedSide c.Behaviour) answers

        let outcome =
            Staging.durable_run mw registry (durableFor entries) "call" stages keyedModelStore

        // The staged list the perform phase walked, read off the plan — the
        // plan phase never applies a behaviour, so this asks no performer.
        let staged =
            (Staging.plan mw registry "call" stages (Staging.start keyedModelStore)).ac_staged
            |> Staging.rev
            |> Array.ofList

        let decided =
            List.zip (outcome.do_invoked |> List.map int) (List.ofSeq answers)
            |> List.map (fun (k, answer) ->
                let call = staged.[k]

                k,
                call.sc_capability,
                (match keyedSubject call with
                 | Staging.OSome s -> Some s
                 | Staging.ONone -> None),
                (match answer with
                 // Production journals an op stage's TYPED receipt as its
                 // encoding (Phase 2197, D43); the model's receipt is the
                 // detail of a receipt naming no write, so the bridge is
                 // `encode (ofDetail v)` at an op stage and the identity at a
                 // host call.
                 | Staging.ROk v when call.sc_capability = OpPerformance.RegistrationKey ->
                     Ok(OpReceipt.encode (OpReceipt.ofDetail v))
                 | Staging.ROk v -> Ok v
                 | Staging.RErr r -> Error r))

        outcome, decided

    let production = runProduction ()
    let first = journal.Read "inv"
    let model, modelDecided = runModel []
    let resumed = runProduction ()
    let modelResumed, _ = runModel first

    { Production = production
      ProductionDecided = decidedOf first
      Model = model
      ModelDecided = modelDecided
      Resumed = resumed
      ModelResumed = modelResumed }

let private durableKeyedDivergence (c: KeyedCase) (run: DurableKeyedRun) : string option =
    let where = describeKeyed c
    let ordinals (xs: bigint list) = xs |> List.map int

    let compareOne
        (leg: string)
        (production: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>)
        (model: ModelDurableOutcome)
        =
        let p = projectionOf production.Outcome
        let m = projectionOf (productionShaped model.do_outcome)

        if p <> m then
            Some(sprintf "%s (%s): the outcomes differ\n production: %A\n model:      %A" where leg p m)
        elif
            (production.Replayed, production.Invoked, production.Indeterminate)
            <> (ordinals model.do_replayed, ordinals model.do_invoked, ordinals model.do_indeterminate)
        then
            Some(
                sprintf
                    "%s (%s): the ordinal lists differ\n production: %A\n model:      %A"
                    where
                    leg
                    (production.Replayed, production.Invoked, production.Indeterminate)
                    (model.do_replayed, model.do_invoked, model.do_indeterminate)
            )
        else
            None

    match compareOne "first run" run.Production run.Model with
    | Some report -> Some report
    | None ->
        if run.ProductionDecided <> run.ModelDecided then
            Some(
                sprintf
                    "%s: the decided steps differ\n production's journal: %A\n model:                %A"
                    where
                    run.ProductionDecided
                    run.ModelDecided
            )
        else
            compareOne "resumed" run.Resumed run.ModelResumed

// ─── The tests ──────────────────────────────────────────────────────────────

[<Tests>]
let effectGateTests =
    testList
        "Phase 1759 - the proved effect gate as oracle at the toy witness"
        [ test
              "the corpus reaches every verdict - a gate refusal, a missing performer, a policy halt, a contract refusal, a raw refusal and a commit" {
              let runs = triples |> List.map (fun t -> t, runTriple t)

              let has (predicate: Triple -> GateRun -> bool) =
                  runs |> List.exists (fun (t, r) -> predicate t r)

              let hasDiagnostic (predicate: ServerDiagnostic -> bool) =
                  has (fun _ r -> r.Production.Diagnostics |> List.exists predicate)

              Expect.equal
                  (List.length triples)
                  729
                  "the generated corpus is nine effects, three programs, nine gate shapes and three behaviours"

              Expect.isTrue (has (fun _ r -> r.Production.Committed)) "no run committed"

              Expect.isTrue
                  (has (fun _ r -> deniedIn r.Production |> List.exists (fun d -> d.StartsWith "deny:gate:")))
                  "no run was refused at the gate"

              Expect.isTrue
                  (has (fun _ r ->
                      deniedIn r.Production
                      |> List.exists (fun d -> d.StartsWith "deny:unregistered:")))
                  "no run missed a performer"

              Expect.isTrue
                  (hasDiagnostic (fun d ->
                      match d with
                      | ServerDiagnostic.Failed(_, reason) ->
                          reason.StartsWith "argument-not-allowed:"
                          || reason.StartsWith "payload-over-ceiling:"
                      | _ -> false))
                  "no run halted on the argument policy"

              Expect.isTrue
                  (hasDiagnostic (fun d ->
                      match d with
                      | ServerDiagnostic.PerformFailed(_, reason) -> reason = ReturnContract.describe textContract
                      | _ -> false))
                  "no run had a result refused by the return contract"

              Expect.isTrue
                  (hasDiagnostic (fun d ->
                      match d with
                      | ServerDiagnostic.PerformFailed(_, reason) -> reason.StartsWith "host refused"
                      | _ -> false))
                  "no run had a performer refuse outright"

              Expect.isTrue
                  (has (fun t r ->
                      t.Capability = "host:raw"
                      && t.Behaviour = AnswersWrongly
                      && r.Production.Committed))
                  "no unchecked function landed the value the contract would have refused"
          }

          test "the oracle agrees with production on the effect registry's own shapes" {
              let divergences =
                  registryShapeTriples |> List.choose (fun t -> gateDivergence t (runTriple t))

              expectNoDivergence "the extracted model and production" divergences
          }

          test
              "the oracle agrees with production on every generated (capability, gate, performer) triple - outcome, denial stream, performed set" {
              let divergences = triples |> List.choose (fun t -> gateDivergence t (runTriple t))

              expectNoDivergence "the extracted model and production" divergences
          }

          test "the gate is consulted before any performer, and every performed capability is one the gate admitted" {
              for t in triples @ registryShapeTriples do
                  let run = runTriple t
                  let where = describeTriple t

                  match performerPrecededByGate run.ProductionEvents with
                  | Some report -> failtest (sprintf "%s: %s" where report)
                  | None -> ()

                  Expect.isTrue
                      (EffectGate.admitted t.Shape.Gate run.Production.Performed)
                      (sprintf
                          "%s: Performed carries a capability the gate did not admit: %A"
                          where
                          run.Production.Performed)

                  Expect.isTrue
                      (EffectGate.admitted t.Shape.Gate run.Model.Performed)
                      (sprintf "%s: the model's Performed carries a capability the gate did not admit" where)
          }

          test
              "a refused capability lands exactly one denial carrying the capability, and nothing after it is planned or performed" {
              let refused =
                  [ for t in triples do
                        let before =
                            t.Stages
                            |> List.take (List.length t.Stages - 1)
                            |> List.forall (fun s ->
                                match s with
                                | Effect e -> t.Shape.Gate(ServerEffect.capability e)
                                | Compute _ -> true)

                        if before && not (t.Shape.Gate t.Capability) then
                            yield t, runTriple t ]

              Expect.isTrue (List.length refused >= 20) "fewer than twenty triples end in a gate refusal"

              for t, run in refused do
                  let where = describeTriple t
                  let outcome = run.Production
                  Expect.isFalse outcome.Committed (sprintf "%s: committed past a refusal" where)

                  Expect.isTrue
                      (LanguagePrimitives.PhysicalEquality outcome.Store.Tree loopStore.Tree)
                      (sprintf "%s: the tree is not the entry tree" where)

                  Expect.isEmpty outcome.Performed (sprintf "%s: something is reported performed" where)
                  Expect.isEmpty (performerLog run.ProductionEvents) (sprintf "%s: a performer ran" where)

                  Expect.equal
                      (deniedIn outcome |> List.filter (fun d -> d.StartsWith "deny:gate:"))
                      [ "deny:gate:" + t.Capability ]
                      (sprintf "%s: not exactly one gate denial naming the capability" where)

                  match List.tryLast outcome.Diagnostics with
                  | Some(ServerDiagnostic.Denied(ServerEffectDenial.GateRefused cap)) ->
                      Expect.equal cap t.Capability (sprintf "%s: the denial names another capability" where)
                  | other -> failtest (sprintf "%s: the last diagnostic is %A, not the denial" where other)
          }

          test
              "a result the return contract rejects is a typed refusal naming the contract, the handler rolls back, and the store never sees it" {
              let rejected =
                  [ for t in triples do
                        if t.Behaviour = AnswersWrongly && t.Shape.Label = "permissive" then
                            let staged =
                                t.Stages
                                |> List.choose (fun s ->
                                    match s with
                                    | Effect(ServerEffect.HostCall(fn, _, _)) when fn <> "missing" -> Some fn
                                    | _ -> None)

                            // The theorem's hypothesis is that the plan completed.
                            let plans =
                                t.Stages
                                |> List.forall (fun s ->
                                    match s with
                                    | Effect(ServerEffect.HostCall("missing", _, _)) -> false
                                    | _ -> true)

                            match List.tryFindIndex ((=) "audit") staged with
                            | Some k when plans -> yield t, k, staged, runTriple t
                            | _ -> () ]

              Expect.isTrue (List.length rejected >= 3) "fewer than three triples reach a contract refusal"

              for t, k, staged, run in rejected do
                  let where = describeTriple t
                  let outcome = run.Production
                  Expect.isFalse outcome.Committed (sprintf "%s: committed past a contract refusal" where)

                  Expect.isTrue
                      (LanguagePrimitives.PhysicalEquality outcome.Store.Tree loopStore.Tree)
                      (sprintf "%s: the tree is not the entry tree" where)

                  Expect.equal outcome.Store.Bindings loopStore.Bindings (sprintf "%s: the state moved" where)

                  Expect.equal
                      outcome.Performed
                      (staged |> List.take k |> List.map (fun fn -> "host:" + fn))
                      (sprintf "%s: Performed is not exactly the %d calls before the rejected one" where k)

                  Expect.equal
                      (performerLog run.ProductionEvents)
                      (staged |> List.take (k + 1) |> List.map (fun fn -> "perform:" + fn))
                      (sprintf "%s: the perform phase did not stop at the rejected result" where)

                  match List.tryLast outcome.Diagnostics with
                  | Some(ServerDiagnostic.PerformFailed(cap, reason)) ->
                      Expect.equal cap "host:audit" (sprintf "%s: the refusal names another capability" where)

                      Expect.equal
                          reason
                          "return-contract:text"
                          (sprintf "%s: the refusal is not the contract's name" where)
                  | other -> failtest (sprintf "%s: the last diagnostic is %A, not the typed refusal" where other)

                  Expect.isNone (gateDivergence t run) (sprintf "%s: the model disagrees" where)
          }

          test "GO RED: a model that looks up the performer before consulting the gate loses the differential" {
              let t =
                  { Capability = "host:missing"
                    Program = "alone"
                    Stages = [ Effect(ServerEffect.HostCall("missing", JStr "note", None)) ]
                    Shape = gateShapes |> List.find (fun s -> s.Label = "deny-all")
                    Behaviour = Answers }

              Expect.isNone
                  (gateDivergence t (runTriple t))
                  "production and the oracle disagree on the very triple the mutant is run against"

              // The mutant agrees whenever the gate admits — so it is the ORDER
              // it gets wrong, not the arm.
              let admitted =
                  { t with
                      Shape = gateShapes |> List.find (fun s -> s.Label = "permissive") }

              Expect.isNone
                  (gateDivergence admitted (runTripleWith lookupFirstRun admitted))
                  "the mutant diverges even where the ordering is unobservable"

              let run = runTripleWith lookupFirstRun t

              Expect.equal
                  (deniedIn run.Production)
                  [ "deny:gate:host:missing" ]
                  "production did not refuse at the gate"

              Expect.equal
                  (deniedIn run.Model)
                  [ "deny:unregistered:host:missing" ]
                  "the mutant did not report the lookup's denial"

              match gateDivergence t run with
              | Some report ->
                  Expect.stringContains report "differ" "the harness reported a divergence, but not the outcome one"
              | None ->
                  failtest
                      "the comparison harness did not report a model that consulted the lookup before the gate - a harness that cannot lose is not evidence"
          }

          test
              "the op contract wrapper agrees with the extracted check_op over every receipt, verdict and refusal (Phase 1981)" {
              // Instantiated at the toy's OWN state and op types — the UI host
              // instantiates the wrapper at strings — so the generic wrapper is
              // run here at a node and an op the witness defines.
              let states = [ loopTree; durableTree ]
              let ops = [ touch "call"; Relabel("readout", "done") ]

              let named (s: ToyNode) (o: ToyOp) =
                  JStr(
                      s.Id
                      + "/"
                      + string (List.length s.Children)
                      + "/"
                      + witness.State.Stream.Encode o
                  )

              let behaviours: (string * (ToyNode -> ToyOp -> Result<JVal, string>)) list =
                  [ "answers-the-op", (fun s o -> Ok(named s o))
                    "answers-elsewhere", (fun _ _ -> Ok(JStr "elsewhere"))
                    "answers-an-object", (fun _ _ -> Ok(JObj [ "n", JStr "7" ]))
                    "refuses", (fun _ _ -> Error "host refused") ]

              let verdicts: (string * (ToyNode -> ToyOp -> JVal -> bool)) list =
                  [ "names-the-op", (fun s o r -> r = named s o)
                    "any-text",
                    (fun _ _ r ->
                        match r with
                        | JStr _ -> true
                        | _ -> false)
                    "nothing", (fun _ _ _ -> false) ]

              let mutable cases = 0

              for state in states do
                  for op in ops do
                      for (bLabel, behaviour) in behaviours do
                          for (vLabel, verdict) in verdicts do
                              let productionSeen = ResizeArray<string * string>()
                              let modelSeen = ResizeArray<string * string>()

                              let production: OpContract<ToyNode, ToyOp> =
                                  OpContract.at vLabel (fun s o r ->
                                      productionSeen.Add(render s, witness.State.Stream.Encode o)
                                      verdict s o r.Detail)

                              let model: EffectGate.op_contract<ToyNode, ToyOp, JVal> =
                                  { EffectGate.oc_name = vLabel
                                    EffectGate.oc_holds =
                                      fun s o r ->
                                          modelSeen.Add(render s, witness.State.Stream.Encode o)
                                          verdict s o r }

                              let modelPerform (s: ToyNode) (o: ToyOp) = behaviour s o |> modelRes

                              let expected =
                                  OpContract.check
                                      production
                                      (fun _ s o -> behaviour s o |> Result.map OpReceipt.ofDetail |> OpFailure.lift)
                                      (OpPrefix.atEntry state)
                                      state
                                      op
                                  |> Result.map _.Detail
                                  |> Result.mapError _.Reason
                                  |> modelRes

                              let actual = EffectGate.check_op model modelPerform state op

                              let label =
                                  sprintf "%s / %s / %s / %s" state.Id (witness.State.Stream.Encode op) bLabel vLabel

                              Expect.equal actual expected (sprintf "check_op and OpContract.check differ on %s" label)

                              Expect.equal
                                  (List.ofSeq modelSeen)
                                  (List.ofSeq productionSeen)
                                  (sprintf "the contract was handed different (state, op) on the two sides for %s" label)

                              Expect.equal
                                  (EffectGate.check_return
                                      (EffectGate.op_at model state op)
                                      (fun (_: unit) (_: JVal) -> modelPerform state op)
                                      ()
                                      (JObj []))
                                  actual
                                  (sprintf "check_op is not check_return at the state and the op for %s" label)

                              cases <- cases + 1

              Expect.equal cases 48 "the corpus is two states, two ops, four behaviours and three verdicts"
          }

          test
              "the op-contract host reaches every verdict at the handler - a receipt landed, refused by its contract first, refused after a host call ran, and a raw refusal (Phase 1984)" {
              let runs =
                  keyedCases
                  |> List.filter _.Contracted
                  |> List.map (fun c -> c, runKeyed KeyedOnToken c)

              let refusedByContract (r: KeyedRun) =
                  match List.tryLast r.Production.Diagnostics with
                  | Some(ServerDiagnostic.PerformFailed("ApplyOps", reason)) ->
                      reason = OpContract.describe plannedOpContract
                  | _ -> false

              Expect.equal (List.length keyedCases) 40 "five plans, four behaviours, contracted and not"

              Expect.isTrue
                  (runs
                   |> List.exists (fun (_, r) -> r.Production.Committed && not (List.isEmpty r.ProductionReceipts)))
                  "no contracted run landed an op receipt"

              Expect.isTrue
                  (runs
                   |> List.exists (fun (_, r) -> refusedByContract r && List.isEmpty r.Production.Performed))
                  "no run had its FIRST stage refused by the op contract"

              Expect.isTrue
                  (runs
                   |> List.exists (fun (_, r) ->
                       refusedByContract r
                       && r.Production.Performed
                          |> List.exists (fun c -> c.StartsWith("host:", StringComparison.Ordinal))))
                  "no run had an op refused by its contract AFTER a host call ran"

              Expect.isTrue
                  (runs
                   |> List.exists (fun (_, r) -> refusedByContract r && List.contains "ApplyOps" r.Production.Performed))
                  "no run had a LATER op refused after an earlier op landed"

              Expect.isTrue
                  (runs
                   |> List.exists (fun (_, r) ->
                       match List.tryLast r.Production.Diagnostics with
                       | Some(ServerDiagnostic.PerformFailed("ApplyOps", "op performer refused")) -> true
                       | _ -> false))
                  "no run had the op performer refuse outright"
          }

          test
              "the extracted handler under an op contract keyed on the op token agrees with production's handler under performedChecked - outcome, performer log, the refusal and the rollback (Phase 1984)" {
              let divergences =
                  keyedCases |> List.choose (fun c -> keyedDivergence c (runKeyed KeyedOnToken c))

              expectNoDivergence "the extracted handler and production" divergences

              for c in keyedCases |> List.filter _.Contracted do
                  let run = runKeyed KeyedOnToken c
                  let where = describeKeyed c
                  let outcome = run.Production

                  if outcome.Committed then
                      for state, op, receipt in run.ProductionReceipts do
                          Expect.isTrue
                              (plannedOpContract.Holds (OpPrefix.atEntry state) state op (OpReceipt.ofDetail receipt))
                              (sprintf "%s: a committed run landed a receipt its contract rejects" where)

                  match List.tryLast outcome.Diagnostics with
                  | Some(ServerDiagnostic.PerformFailed("ApplyOps", reason)) when
                      reason = OpContract.describe plannedOpContract
                      ->
                      Expect.isFalse outcome.Committed (sprintf "%s: committed past a contract refusal" where)

                      Expect.isTrue
                          (LanguagePrimitives.PhysicalEquality outcome.Store.Tree durableStore.Tree)
                          (sprintf "%s: the tree is not the entry tree" where)

                      Expect.equal
                          outcome.Performed
                          (run.ProductionLog
                           |> List.take (List.length run.ProductionLog - 1)
                           |> List.map (fun e -> if e.StartsWith "host:" then e else "ApplyOps"))
                          (sprintf "%s: Performed is not exactly the stages before the rejected op" where)

                      Expect.isTrue
                          ((List.last run.ProductionLog).StartsWith "ApplyOps:")
                          (sprintf "%s: the perform phase did not stop at the rejected op" where)

                      Expect.isFalse
                          (outcome.Diagnostics
                           |> List.exists (fun d -> (sprintf "%A" d).Contains "elsewhere"))
                          (sprintf "%s: the rejected receipt is echoed in a diagnostic" where)
                  | _ ->
                      Expect.isFalse
                          (c.Behaviour = Elsewhere && outcome.Committed)
                          (sprintf "%s: a receipt naming nothing was accepted" where)

              // op_contract_keyed, as an instance against the model.
              for c in keyedCases do
                  let staged =
                      let planned =
                          Staging.plan
                              (modelWitness witness ServerEffectRegistry.denyAll Fuaran.Compute.DataFrame.noResolve)
                              (keyedModel KeyedOnToken (keyedSide c.Behaviour) (System.Collections.Generic.List<_>()))
                              "call"
                              (c.Stages |> List.map modelStage)
                              (Staging.start keyedModelStore)

                      Staging.rev planned.ac_staged

                  for call in staged do
                      match call.sc_performer with
                      | OpToken(state, op) ->
                          match keyedContract KeyedOnToken call.sc_performer with
                          | Staging.OSome contract ->
                              Expect.equal contract.ct_name opContractName "the op token is keyed to another contract"

                              Expect.isTrue
                                  (contract.ct_holds (receiptFor state op))
                                  (sprintf "%s: the keyed contract rejects the honest receipt" (describeKeyed c))

                              Expect.isFalse
                                  (contract.ct_holds (JStr "elsewhere"))
                                  (sprintf "%s: the keyed contract admits a foreign receipt" (describeKeyed c))
                          | Staging.ONone -> failtest "an op token carries no contract"
                      | HostToken _ -> ()
          }

          test
              "under Durable.runWith a contract-rejected receipt journals as Refused at its ordinal in the model's durable_run and in production alike, and a resume serves that refusal (Phase 1984)" {
              let runs = keyedCases |> List.map (fun c -> c, runKeyedDurably c)

              let divergences = runs |> List.choose (fun (c, run) -> durableKeyedDivergence c run)

              expectNoDivergence "the extracted durable run and production" divergences

              let refused =
                  [ for c, run in runs do
                        match List.tryLast run.ProductionDecided with
                        | Some(k, "ApplyOps", Some _, Error reason) when reason = OpContract.describe plannedOpContract ->
                            yield c, k, run
                        | _ -> () ]

              Expect.isTrue (List.length refused >= 3) "fewer than three durable runs journal a contract refusal"

              Expect.isTrue
                  (refused |> List.exists (fun (_, k, _) -> k > 0))
                  "no contract refusal was journaled past ordinal 0"

              for c, k, run in refused do
                  let where = describeKeyed c

                  Expect.isFalse
                      run.Production.Outcome.Committed
                      (sprintf "%s: committed past a journaled refusal" where)

                  Expect.equal
                      (List.last run.Production.Invoked)
                      k
                      (sprintf "%s: the refusal is not at the last invoked ordinal" where)

                  Expect.isFalse
                      (run.ProductionDecided
                       |> List.exists (fun (step, _, _, answer) ->
                           step = k
                           && (match answer with
                               | Ok _ -> true
                               | Error _ -> false)))
                      (sprintf "%s: the refused ordinal is journaled as completed" where)

                  Expect.isEmpty run.Resumed.Invoked (sprintf "%s: the resume invoked a performer" where)

                  Expect.equal
                      run.Resumed.Replayed
                      [ 0..k ]
                      (sprintf "%s: the resume did not serve every decided step" where)

                  Expect.equal
                      run.Resumed.Outcome.Diagnostics
                      run.Production.Outcome.Diagnostics
                      (sprintf "%s: the resume did not serve the same refusal" where)
          }

          test
              "GO RED: a model whose op contract is keyed on the entry state rather than the op token's own loses the handler-level differential (Phase 1984)" {
              let misKeyed = KeyedOnEntryState durableStore.Tree

              let single =
                  keyedCases
                  |> List.find (fun c -> c.Plan = "an op alone" && c.Behaviour = RefusesOps && c.Contracted)

              Expect.isNone
                  (keyedDivergence single (runKeyed misKeyed single))
                  "the mis-keyed model diverges even where no receipt reaches the contract"

              let honestTwo =
                  keyedCases
                  |> List.find (fun c -> c.Plan = "two ops in one stage" && c.Behaviour = Honest && c.Contracted)

              Expect.isNone
                  (keyedDivergence honestTwo (runKeyed KeyedOnToken honestTwo))
                  "production and the honestly keyed model disagree on the very case the mis-keying is run against"

              let run = runKeyed misKeyed honestTwo
              Expect.isTrue run.Production.Committed "production refused an honest receipt"
              Expect.isFalse run.Model.Committed "the mis-keyed model accepted every receipt"

              match keyedDivergence honestTwo run with
              | Some report ->
                  Expect.stringContains report "differ" "the harness reported a divergence, but not the outcome one"
              | None ->
                  failtest
                      "the comparison harness did not report a contract keyed on the wrong state - a harness that cannot lose is not evidence"

              let misKeyedDivergences =
                  keyedCases |> List.choose (fun c -> keyedDivergence c (runKeyed misKeyed c))

              Expect.isNonEmpty misKeyedDivergences "the mis-keyed model lost no case of the corpus"
          }

          // ── Phase 2260 — the windowed gate's decision as oracle ──────────────
          //
          //  `WindowedLimits.decide` is the ONE function that reads the state a
          //  windowed clause is judged from; the model's `decide` is it clause
          //  for clause, and the theorems about it (`window_refuses_full`,
          //  `window_admits_after`, the two bounds, the two dwell lemmas) are
          //  checked here as instances against production over a grid of
          //  declarations, instants and quantities, each counter reached by the
          //  decisions before it — so the comparison walks real traces rather
          //  than isolated states.
          test
              "the extracted window decision and WindowedLimits.decide agree over every declaration, instant and quantity of the grid, along traces" {
              let toModelLimit (limit: PolicyHost.FoldedWindow) : EffectGate.window_limit =
                  { EffectGate.wl_count =
                      match limit.Count with
                      | Some(cap, window) -> Staging.OSome(bigint cap, bigint window)
                      | None -> Staging.ONone
                    EffectGate.wl_quantity =
                      match limit.Quantity with
                      | Some(_, cap, window) -> Staging.OSome(bigint cap, bigint window)
                      | None -> Staging.ONone
                    EffectGate.wl_dwell =
                      match limit.Dwell with
                      | Some dwell -> Staging.OSome(bigint dwell)
                      | None -> Staging.ONone }

              let toModelCounter (c: Fuaran.Policy.WindowCounter) : EffectGate.window_counter =
                  { EffectGate.wc_since = bigint c.Since
                    EffectGate.wc_count = bigint c.Count
                    EffectGate.wc_qsince = bigint c.QuantitySince
                    EffectGate.wc_quantity = bigint c.Quantity
                    EffectGate.wc_last =
                      match c.LastAt with
                      | Some last -> Staging.OSome(bigint last)
                      | None -> Staging.ONone }

              let activeView (limit: PolicyHost.FoldedWindow) (c: EffectGate.window_counter) =
                  (if limit.Count.IsSome then
                       Some(c.wc_since, c.wc_count)
                   else
                       None),
                  (if limit.Quantity.IsSome then
                       Some(c.wc_qsince, c.wc_quantity)
                   else
                       None),
                  c.wc_last

              /// The model's decision rendered in production's active counter projection & refusal vocabulary.
              let describeModel (limit: PolicyHost.FoldedWindow) (d: EffectGate.window_decision) =
                  match d with
                  | EffectGate.Admitted c -> Choice1Of2(activeView limit c)
                  | EffectGate.WithinDwell -> Choice2Of2 "within-dwell"
                  | EffectGate.OverCount -> Choice2Of2 "admissions-over-window"
                  | EffectGate.OverQuantity -> Choice2Of2 "quantity-over-window"

              let describeProduction (limit: PolicyHost.FoldedWindow) (d: Result<Fuaran.Policy.WindowCounter, string>) =
                  match d with
                  | Ok c -> Choice1Of2(activeView limit (toModelCounter c))
                  | Error reason -> Choice2Of2(reason.Split(':').[0])

              let declarations: PolicyHost.FoldedWindow list =
                  [ for count in [ None; Some(0, 5); Some(1, 5); Some(2, 3) ] do
                        for quantity in [ None; Some("amount", 4L, 5); Some("amount", 9L, 2) ] do
                            for dwell in [ None; Some 1; Some 3 ] do
                                if count.IsSome || quantity.IsSome || dwell.IsSome then
                                    ({ Dwell = dwell
                                       Count = count
                                       Quantity = quantity }
                                    : PolicyHost.FoldedWindow) ]

              let instants = [ 0L; 1L; 2L; 3L; 4L; 5L; 6L; 8L; 11L; 12L ]
              let quantities = [ 0L; 1L; 3L ]

              let mutable compared = 0
              let mutable admissions = 0

              for limit in declarations do
                  let model = toModelLimit limit

                  for quantity in quantities do
                      // One trace per (declaration, quantity): the instants in
                      // order, the counter carried forward by every admission.
                      let mutable counter = Fuaran.Policy.WindowCounter.empty

                      for now in instants do
                          let production =
                              PolicyHost.evaluateWindowThroughPolicy
                                  ServerGateContext.empty
                                  "host:audit"
                                  limit
                                  quantity
                                  now
                                  counter

                          let extracted =
                              EffectGate.decide model (bigint now) (bigint quantity) (toModelCounter counter)

                          Expect.equal
                              (describeProduction limit production)
                              (describeModel limit extracted)
                              $"Fuaran.Policy and the EffectGate model disagree at now={now} q={quantity} under %A{limit} over %A{counter}"

                          compared <- compared + 1

                          // The theorems, as instances.
                          match limit.Count with
                          | Some(cap, _) when counter.Count <= cap ->
                              match production with
                              | Ok next -> Expect.isLessThanOrEqual next.Count cap "window_count_bounded"
                              | _ -> ()
                          | _ -> ()

                          match limit.Quantity, production with
                          | Some(_, cap, _), Ok next when counter.Quantity <= cap ->
                              Expect.isLessThanOrEqual next.Quantity cap "window_quantity_bounded"
                          | _ -> ()

                          match limit.Dwell, counter.LastAt with
                          | Some dwell, Some last when now - last < int64 dwell ->
                              Expect.equal production (Error($"within-dwell:%d{dwell}")) "dwell_refuses_inside"
                          | _ -> ()

                          match production with
                          | Ok next ->
                              admissions <- admissions + 1
                              counter <- next
                          | Error _ -> ()

              Expect.isGreaterThan compared 1000 "the grid was walked"
              Expect.isGreaterThan admissions 100 "and it admitted along the way, so the counters moved"
          }

          test
              "the N+1th inside the window is refused and the first past it admitted, in production and in the extraction alike" {
              let limit: PolicyHost.FoldedWindow =
                  { Count = Some(2, 10)
                    Quantity = None
                    Dwell = None }

              let model: EffectGate.window_limit =
                  { EffectGate.wl_count = Staging.OSome(bigint 2, bigint 10)
                    EffectGate.wl_quantity = Staging.ONone
                    EffectGate.wl_dwell = Staging.ONone }

              let full =
                  { Fuaran.Policy.WindowCounter.empty with
                      Since = 100L
                      Count = 2
                      LastAt = Some 105L }

              Expect.equal
                  (PolicyHost.evaluateWindowThroughPolicy ServerGateContext.empty "host:audit" limit 0L 109L full)
                  (Error "admissions-over-window:2/10")
                  "Fuaran.Policy: the third inside the window"

              Expect.isTrue
                  (EffectGate.uu___is_OverCount (
                      EffectGate.decide
                          model
                          (bigint 109)
                          (bigint 0)
                          { EffectGate.wc_since = bigint 100
                            EffectGate.wc_count = bigint 2
                            EffectGate.wc_qsince = bigint 0
                            EffectGate.wc_quantity = bigint 0
                            EffectGate.wc_last = Staging.OSome(bigint 105) }
                  ))
                  "the model: window_refuses_full"

              match PolicyHost.evaluateWindowThroughPolicy ServerGateContext.empty "host:audit" limit 0L 110L full with
              | Ok next ->
                  Expect.equal
                      (next.Since, next.Count, next.LastAt)
                      (110L, 1, Some 110L)
                      "Fuaran.Policy: a fresh window at the roll-over"
              | Error refused -> failtestf "Fuaran.Policy refused past the window: %s" refused
          } ]

// ═══════════════════════════════════════════════════════════════════════════
//  Phase 2212 — the staged read and the report under the DURABLE interpreter.
//
//  A staged read is a staged call (D34), so the durable discipline the model
//  already proves decides it; what this host checks is that it does so beside
//  `Durable.run` — journaled at its ordinal on a first run, SERVED on the
//  resume with the evaluator not asked again, its table landed in the query
//  slot. A finding is recorded while PLANNING through the recorder the
//  durable interpreter installs (`journalFinding`); the model's
//  `journal_finding` is that recorder at an ordinal, and it is compared with
//  production over every journal shape a report's ordinal can hold, with a
//  go-red bend. The two are compared at different grains for the reason
//  DECISIONS.md D48 records: production keeps ONE cursor for the plan-phase
//  reports and the perform-phase calls, and the model addresses a report by
//  its own ordinal.
// ═══════════════════════════════════════════════════════════════════════════

/// The journal snapshot as the model reads it for the staging corpus
/// (Phase 2212): `keyedJournal`'s reading, plus the model's stated assumption
/// about a served query record — a value at a `RunQuery` ordinal that no
/// longer decodes as a table is read as the REFUSAL production's
/// `decodeAnswer` turns it into, so the model's total `w_land_query` never
/// meets it.
let private plainJournal (entries: JournalEntry list) : Staging.journal<JVal> =
    let keyed = keyedJournal entries

    { keyed with
        j_step =
            fun k ->
                match keyed.j_step k, Journal.capabilityOf entries (int k) with
                | Staging.JValue value, Some capability when
                    capability = Durable.QueryStageCapability
                    && Result.isError (QueryEvaluator.decodeAnswer (Ok value))
                    ->
                    Staging.JRefusal QueryEvaluator.AnswerUndecodable
                | step, _ -> step }

/// The model's durable reading over the staging corpus's registries, whose
/// tokens are `Performer` closures: a host call's identity is its capability
/// alone and a staged read's is `RunQuery` with no subject (`journalQuery`'s),
/// so no call here carries a subject; the facet is the host function's, or
/// the query evaluator's for a read. The corpus registers no op performer
/// here — an op stage's subject is its content address, which a closure
/// cannot answer, and the keyed host above is where op stages replay.
let private plainDurable (services: DurableServices) (entries: JournalEntry list) : Staging.durable<JVal, Performer> =
    { d_journal = plainJournal entries
      d_subject = fun _ -> Staging.ONone
      d_idempotent =
        fun call ->
            if call.sc_capability = Durable.QueryStageCapability then
                PerformerFacets.queryEvaluatorFacet services.Performers = IdempotencyFacet.Idempotent
            else
                PerformerFacets.facetOf (call.sc_capability.Substring "host:".Length) services.Performers = IdempotencyFacet.Idempotent
      d_reinvoke = services.ReinvokeIndeterminate }

type private DurableReadRun =
    { Production: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>
      Resumed: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>
      Model: ModelDurableOutcome
      ModelResumed: ModelDurableOutcome
      ProductionLog: string list
      ModelLog: string list }

/// One staging case run durably on both sides, twice: a first run against an
/// empty journal, then a resume against what the first run left. Each side
/// keeps one scripted performer across its two runs, so its log says how many
/// times the evaluator was asked in all.
let private runDurably (c: StagingCase) : DurableReadRun =
    let journal = Journal.inMemory ()
    let services = DurableServices.create |> DurableServices.withJournal journal

    let productionLog = Log()
    let productionScript = scripted productionLog None
    let registry = registryFor c productionScript

    let run () =
        Durable.run (witnessOf c) services "inv" registry c.Resolve "call" c.Handler c.Store

    let production = run ()
    let entries = journal.Read "inv"
    let resumed = run ()

    let modelLog = Log()
    let modelScript = scripted modelLog None
    let modelRegistry' = registryFor c modelScript
    let mw = modelWitness (witnessOf c) modelRegistry' c.Resolve
    let mr = modelRegistry OpPerformance.InMemory c.Resolve modelRegistry'
    let stages = c.Handler.Stages |> List.map modelStage

    let store: ModelStore =
        { st_tree = c.Store.Tree
          st_bindings = c.Store.Bindings }

    let model = Staging.durable_run mw mr (plainDurable services []) "call" stages store

    let modelResumed =
        Staging.durable_run mw mr (plainDurable services entries) "call" stages store

    { Production = production
      Resumed = resumed
      Model = model
      ModelResumed = modelResumed
      ProductionLog = List.ofSeq productionLog
      ModelLog = List.ofSeq modelLog }

let private durableReadDivergence (c: StagingCase) (run: DurableReadRun) : string option =
    let where = sprintf "%s (%s), durably" c.Name c.Origin
    let ordinals (xs: bigint list) = xs |> List.map int

    let compareOne
        (leg: string)
        (production: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>)
        (model: ModelDurableOutcome)
        =
        let p = projectionOf production.Outcome
        let m = projectionOf (productionShaped model.do_outcome)

        if p <> m then
            Some(sprintf "%s (%s): the outcomes differ\n production: %A\n model:      %A" where leg p m)
        elif
            (production.Replayed, production.Invoked, production.Indeterminate)
            <> (ordinals model.do_replayed, ordinals model.do_invoked, ordinals model.do_indeterminate)
        then
            Some(
                sprintf
                    "%s (%s): the ordinal lists differ\n production: %A\n model:      %A"
                    where
                    leg
                    (production.Replayed, production.Invoked, production.Indeterminate)
                    (model.do_replayed, model.do_invoked, model.do_indeterminate)
            )
        else
            None

    match compareOne "first run" run.Production run.Model with
    | Some report -> Some report
    | None ->
        match compareOne "resumed" run.Resumed run.ModelResumed with
        | Some report -> Some report
        | None ->
            if run.ProductionLog <> run.ModelLog then
                Some(
                    sprintf
                        "%s: the performers were asked different things across the two runs\n production: %A\n model:      %A"
                        where
                        run.ProductionLog
                        run.ModelLog
                )
            else
                None

/// The staged-read cases the plain durable reading can carry: no op performer
/// (an op stage's subject is outside a closure token) and no report (a report
/// moves the one cursor, which the model does not thread — D48).
let private durableReadCases: StagingCase list =
    stagedReadCases
    |> List.filter (fun c ->
        not c.PerformOps
        && c.Handler.Stages
           |> List.forall (fun stage ->
               match stage with
               | Effect(ServerEffect.Report _) -> false
               | _ -> true))

// ─── the journaled finding, shape by shape ──────────────────────────────────

let private journalEntry
    (step: int)
    (capability: string)
    (subject: string option)
    (phase: JournalPhase)
    : JournalEntry =
    { Invocation = "inv"
      Step = step
      Capability = capability
      Subject = subject
      Phase = phase }

let private reportingRegistry: ServerEffectRegistry =
    ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.permissive
    |> findingVocabulary

let private reportOf (f: Finding) : ToyHandler =
    { Name = "report"
      Stages = [ Effect(ServerEffect.Report f) ] }

/// What production's recorder answered the one-report plan, observed through
/// the outcome: the finding the trace carries on commit, or the reason the
/// handler halted under `Report`.
let private productionRecorded (entries: JournalEntry list) (f: Finding) : Result<Finding list, string> =
    let journal = Journal.inMemory ()
    entries |> List.iter journal.Append
    let services = DurableServices.create |> DurableServices.withJournal journal

    let run =
        Durable.run
            witness
            services
            "inv"
            reportingRegistry
            Fuaran.Compute.DataFrame.noResolve
            "call"
            (reportOf f)
            loopStore

    if run.Outcome.Committed then
        Ok run.Outcome.Findings
    else
        run.Outcome.Diagnostics
        |> List.tryPick (fun d ->
            match d with
            | ServerDiagnostic.Failed("Report", reason) -> Some(Error reason)
            | _ -> None)
        |> Option.defaultWith (fun () ->
            failtest (sprintf "the report halted under another diagnostic: %A" run.Outcome.Diagnostics))

/// The model's recorder at the report's ordinal — `journal_finding` over the
/// same entries, the content address, the codec and the finding production's
/// own members supply. `subject` is a parameter so a go-red case can hand the
/// model another address.
let private modelRecorded
    (subject: Staging.finding -> string)
    (entries: JournalEntry list)
    (f: Finding)
    : Result<Finding list, string> =
    match
        Staging.journal_finding
            (plainJournal entries)
            (bigint 0)
            subject
            (productionFinding >> Finding.encode)
            (fun value -> Finding.decode value |> Result.map modelFinding |> modelRes)
            (modelFinding f)
    with
    | Staging.ROk recorded -> Ok [ productionFinding recorded ]
    | Staging.RErr reason -> Error reason

let private honestSubject: Staging.finding -> string =
    productionFinding >> Finding.subject

let private archived = finding "archived" "info" "notes/x.md archived"
let private started = finding "started" "info" "archiving notes/x.md"

let private findingShapes: (string * JournalEntry list) list =
    let under (f: Finding) = Some(Finding.subject f)

    [ "nothing recorded", []
      "the finding completed",
      [ journalEntry 0 "Report" (under archived) JournalPhase.Attempted
        journalEntry 0 "Report" (under archived) (JournalPhase.Completed(Finding.encode archived)) ]
      "another finding's record under this finding's identity",
      [ journalEntry 0 "Report" (under archived) JournalPhase.Attempted
        journalEntry 0 "Report" (under archived) (JournalPhase.Completed(Finding.encode started)) ]
      "another finding recorded at the ordinal",
      [ journalEntry 0 "Report" (under started) JournalPhase.Attempted
        journalEntry 0 "Report" (under started) (JournalPhase.Completed(Finding.encode started)) ]
      "an entry read recorded at the ordinal",
      [ journalEntry 0 Durable.EntryReadCapability (Some "bundle") JournalPhase.Attempted
        journalEntry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.Completed(JStr "read")) ]
      "a host call recorded at the ordinal",
      [ journalEntry 0 "host:audit" None JournalPhase.Attempted
        journalEntry 0 "host:audit" None (JournalPhase.Completed(JStr "ran")) ]
      "the record refused",
      [ journalEntry 0 "Report" (under archived) JournalPhase.Attempted
        journalEntry 0 "Report" (under archived) (JournalPhase.Refused("the host could not record", None)) ]
      "attempted and undecided", [ journalEntry 0 "Report" (under archived) JournalPhase.Attempted ]
      "a record that is not a finding",
      [ journalEntry 0 "Report" (under archived) JournalPhase.Attempted
        journalEntry 0 "Report" (under archived) (JournalPhase.Completed(JStr "junk")) ] ]

[<Tests>]
let stagedReadAndReportTests =
    testList
        "Phase 2212 - the staged read and the report as oracle at the toy witness"
        [ test
              "a staged read is journaled at its ordinal and SERVED on resume, beside Durable.run, on every staged-read case" {
              Expect.isGreaterThanOrEqual (List.length durableReadCases) 5 "the durable read corpus is too small"

              let divergences =
                  durableReadCases
                  |> List.choose (fun c -> durableReadDivergence c (runDurably c))

              expectNoDivergence "the extracted durable_run and Durable.run" divergences

              // The read: invoked on the first run, replayed on the second, the
              // evaluator asked once in all, the same table landed.
              let run = runDurably stagedReadCases.[0]
              Expect.isTrue run.Production.Outcome.Committed "first run: committed"
              Expect.equal run.Production.Invoked [ 0; 1 ] "first run: the read then the host call were invoked"
              Expect.equal run.Resumed.Replayed [ 0; 1 ] "resumed: both served"
              Expect.equal run.Resumed.Invoked [] "resumed: nothing invoked"

              Expect.equal
                  run.ProductionLog
                  [ "RunQuery"; "host:audit" ]
                  "across both runs the evaluator was asked exactly once, on the first"

              Expect.equal
                  run.Resumed.Outcome.Store.Bindings.["rows"]
                  run.Production.Outcome.Store.Bindings.["rows"]
                  "resumed: the served table landed in the query slot"
          }

          test
              "a resume whose journal holds a query record that no longer decodes is refused at the read, on both sides" {
              // The model's stated assumption, exercised: production's
              // `decodeAnswer` refuses the served record; the model's snapshot
              // reads it as that refusal, and its total landing is never met.
              let c = stagedReadCases.[0]
              let journal = Journal.inMemory ()
              let services = DurableServices.create |> DurableServices.withJournal journal
              let script = scripted (Log()) None
              let registry = registryFor c script

              Durable.run (witnessOf c) services "inv" registry c.Resolve "call" c.Handler c.Store
              |> ignore

              let corrupted =
                  journal.Read "inv"
                  |> List.map (fun e ->
                      match e.Phase with
                      | JournalPhase.Completed _ when e.Capability = Durable.QueryStageCapability ->
                          { e with
                              Phase = JournalPhase.Completed(JStr "not a table") }
                      | _ -> e)

              let replaced = Journal.inMemory ()
              corrupted |> List.iter replaced.Append
              let services' = DurableServices.create |> DurableServices.withJournal replaced

              let production =
                  Durable.run (witnessOf c) services' "inv" registry c.Resolve "call" c.Handler c.Store

              let modelScript = scripted (Log()) None
              let mreg = registryFor c modelScript

              let model =
                  Staging.durable_run
                      (modelWitness (witnessOf c) mreg c.Resolve)
                      (modelRegistry OpPerformance.InMemory c.Resolve mreg)
                      (plainDurable services' corrupted)
                      "call"
                      (c.Handler.Stages |> List.map modelStage)
                      { st_tree = c.Store.Tree
                        st_bindings = c.Store.Bindings }

              Expect.isFalse production.Outcome.Committed "production: refused"

              Expect.equal
                  (projectionOf production.Outcome)
                  (projectionOf (productionShaped model.do_outcome))
                  "the two outcomes differ on an undecodable query record"

              Expect.equal
                  (List.last production.Outcome.Diagnostics)
                  (ServerDiagnostic.PerformFailed("RunQuery", QueryEvaluator.AnswerUndecodable))
                  "the refusal is the read's, named"

              Expect.equal
                  production.Replayed
                  (model.do_replayed |> List.map int)
                  "the served ordinal is reported replayed on both sides"
          }

          test
              "the journaled finding: the extracted journal_finding and Durable.run's recorder agree over every journal shape" {
              for label, entries in findingShapes do
                  Expect.equal
                      (modelRecorded honestSubject entries archived)
                      (productionRecorded entries archived)
                      (sprintf "%s: the recorder's answer differs" label)

              // And the shapes land where D45 says: served, diverged, live.
              Expect.equal (productionRecorded [] archived) (Ok [ archived ]) "nothing recorded: the live finding"

              Expect.equal
                  (productionRecorded (snd findingShapes.[2]) archived)
                  (Ok [ started ])
                  "the record under this identity is SERVED, whatever the live finding says"

              Expect.equal
                  (productionRecorded (snd findingShapes.[3]) archived)
                  (Error DurableCode.ReplayDivergence)
                  "a resume that would report a different finding is refused"

              Expect.equal
                  (productionRecorded (snd findingShapes.[4]) archived)
                  (Error(DurableCode.entryReadDiverged "bundle"))
                  "a report where the recorded run read is refused naming the read"

              Expect.equal
                  (productionRecorded (snd findingShapes.[8]) archived)
                  (Error Finding.Malformed)
                  "a record that is not a finding is refused as malformed"
          }

          test "the finding comparison can go red: a model handed another content address disagrees with production" {
              let elsewhere: Staging.finding -> string = fun _ -> "sha256:elsewhere"
              let entries = snd findingShapes.[1]

              Expect.notEqual
                  (modelRecorded elsewhere entries archived)
                  (productionRecorded entries archived)
                  "the harness did not notice a model keyed on the wrong address"
          } ]

// ═══════════════════════════════════════════════════════════════════════════
//  Phase 2970 — declared invariants at the server placements, at the toy.
//
//  The declaration's validation, the check on the initial state, the session's
//  per-handler and per-event checks, the durable boundary and the end of an
//  undo, each over the guard composition, where a CHECK relabel is a guard.
// ═══════════════════════════════════════════════════════════════════════════

let private stateInvariant (name: string) (guard: ToyOp) : ToyInvariant =
    { Name = name
      Condition = InvariantCondition.OverState guard }

let private storeInvariant (name: string) (condition: ToyExpr) : ToyInvariant =
    { Name = name
      Condition = InvariantCondition.OverStore condition }

let private readoutStaysIdle =
    [ stateInvariant "readout is idle" (Relabel("readout", "=idle")) ]

let private touchReadout: ToyHandler =
    { Name = "touch-readout"
      Stages = [ Effect(ServerEffect.ApplyOps [ touch "readout" ]) ] }

let private touchRefresh: ToyHandler =
    { Name = "touch-refresh"
      Stages = [ Effect(ServerEffect.ApplyOps [ touch "refresh" ]) ] }

let private sessionServices =
    ServerServices.createPermissive guardedWitness
    |> ServerServices.withHandler "/readout" touchReadout
    |> ServerServices.withHandler "/refresh" touchRefresh

let private ring (endpoint: string) : ToyAction = Ring(endpoint, false, ignore)

let private openSession (invariants: ToyInvariant list) (store: ToyStore) =
    match ServerSession.initChecked invariants sessionServices store durableTree with
    | Ok session -> session
    | Error breaches -> failtestf "the initial state breached: %A" breaches

[<Tests>]
let declaredInvariantTests =
    testList
        "Phase 2970 - declared invariants at the server placements, at the toy witness"
        [ test "a declaration is validated by position, never echoing a name" {
              let declared =
                  [ stateInvariant "" (Relabel("readout", "=idle"))
                    stateInvariant (String.replicate (Invariants.MaxNameLength + 1) "n") (Relabel("readout", "=idle"))
                    storeInvariant "ok" (Read "ok")
                    storeInvariant "ok" (Read "ok")
                    stateInvariant "an edit" (touch "readout") ]

              let defects = Invariants.validate guardedWitness.State declared

              Expect.equal
                  defects
                  [ InvariantDeclarationDefect.EmptyName 0
                    InvariantDeclarationDefect.NameTooLong 1
                    InvariantDeclarationDefect.RepeatedName(3, 2)
                    InvariantDeclarationDefect.NotAGuard 4 ]
                  "each defect, in declaration order"

              Expect.equal
                  (defects |> List.map InvariantDeclarationDefect.token)
                  [ "invariant-name-empty"
                    "invariant-name-too-long"
                    "invariant-name-repeated"
                    "invariant-not-a-guard" ]
                  "the stable tokens"

              Expect.isEmpty
                  (Invariants.validate guardedWitness.State (readoutStaysIdle @ [ storeInvariant "ok" (Read "ok") ]))
                  "a well-formed declaration has no defect"
          }

          test "a session whose initial state breaches is refused, naming every breach" {
              let busy =
                  { durableTree with
                      Children = [ leaf "refresh" "refresh"; leaf "readout" "busy" ] }

              match ServerSession.initChecked readoutStaysIdle sessionServices Map.empty busy with
              | Ok _ -> failtest "a breaching initial state opened a session"
              | Error breaches ->
                  Expect.equal (breaches |> List.map _.Invariant) [ "readout is idle" ] "the breach names its invariant"

                  match breaches with
                  | [ { Reading = InvariantReading.Refused refusal } ] ->
                      Expect.equal refusal.Class OpRefusalClass.Refused "a guard that answers false is a refusal"
                  | other -> failtestf "expected one refused reading, got %A" other

              match
                  ServerSession.initChecked
                      [ storeInvariant "ok" (Read "ok") ]
                      sessionServices
                      (Map.ofList [ "ok", JBool true ])
                      durableTree
              with
              | Ok session ->
                  Expect.equal session.Store (Map.ofList [ "ok", JBool true ]) "the session opens on its store"
              | Error breaches -> failtestf "a holding initial state was refused: %A" breaches
          }

          test "a handler that would breach performs nothing and rolls itself back; the event carries on" {
              let session = openSession readoutStaysIdle Map.empty

              let session', output, breaches =
                  ServerSession.dispatchChecked readoutStaysIdle session "call" (ring "/readout")

              Expect.isFalse output.Committed "the event reports the handler that rolled back"
              Expect.equal (render session'.BaseTree) (render durableTree) "the tree is as the session opened"

              match breaches with
              | [ Some "touch-readout", [ { Invariant = "readout is idle" } ] ] -> ()
              | other -> failtestf "expected the handler's breach by its name, got %A" other

              // A handler that holds commits as the unchecked one does.
              let checkedSession, checkedOutput, none =
                  ServerSession.dispatchChecked readoutStaysIdle session "call" (ring "/refresh")

              let plainSession, plainOutput =
                  ServerSession.dispatch session "call" (ring "/refresh")

              Expect.isEmpty none "nothing breached"
              Expect.isTrue checkedOutput.Committed "the holding handler committed"
              Expect.equal (render checkedSession.BaseTree) (render plainSession.BaseTree) "the same tree"
              Expect.equal checkedOutput.Ops plainOutput.Ops "the same diff"
          }

          test
              "an event whose run breaches a store form rolls back to the last checked state, behind any committed handler" {
              let okay = [ storeInvariant "ok" (Read "ok") ]
              let session = openSession okay (Map.ofList [ "ok", JBool true ])

              // The handler commits, and its edit stands; the event's own write
              // breaches, so the bindings are the ones the handler left.
              let session', output, breaches =
                  ServerSession.dispatchChecked
                      okay
                      session
                      "call"
                      (Seq [ ring "/refresh"; Put("ok", Some(JBool false), None) ])

              Expect.equal session'.Store (Map.ofList [ "ok", JBool true ]) "the bindings are the last checked ones"
              Expect.isFalse output.Committed "the event reports itself uncommitted"
              Expect.isEmpty output.ClientEffects "and emits nothing"

              Expect.notEqual
                  (render session'.BaseTree)
                  (render durableTree)
                  "the committed handler's edit stands: the rollback never passes a committed handler"

              match breaches with
              | [ None,
                  [ { Invariant = "ok"
                      Reading = InvariantReading.NotTrue(JBool false) } ] ] -> ()
              | other -> failtestf "expected the event's breach, got %A" other

              // Nothing declared: the checked step IS the step.
              let plainSession, plainOutput =
                  ServerSession.dispatch session "call" (Seq [ ring "/refresh"; Put("ok", Some(JBool false), None) ])

              let checkedSession, checkedOutput, none =
                  ServerSession.dispatchChecked
                      []
                      session
                      "call"
                      (Seq [ ring "/refresh"; Put("ok", Some(JBool false), None) ])

              Expect.isEmpty none "nothing declared, nothing breached"
              Expect.equal checkedSession.Store plainSession.Store "the same bindings"
              Expect.equal checkedOutput.Committed plainOutput.Committed "the same verdict"
              Expect.equal checkedOutput.Ops plainOutput.Ops "the same diff"
          }

          test "the durable boundary: a breach performs and journals nothing; nothing declared is the durable run" {
              let performed = Log()

              let registry =
                  ServerEffectRegistry.denyAll
                  |> ServerEffectRegistry.register "audit" (fun _ ->
                      performed.Add "audit"
                      Ok(JStr "noted"))
                  |> ServerEffectRegistry.permissive

              let handler: ToyHandler =
                  { Name = "audit-then-touch"
                    Stages =
                      [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
                        Effect(ServerEffect.ApplyOps [ touch "readout" ]) ] }

              let services () =
                  DurableServices.create |> DurableServices.withJournal (Journal.inMemory ())

              let outcome, breaches =
                  Durable.runChecked
                      guardedWitness
                      readoutStaysIdle
                      (services ())
                      "inv"
                      registry
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      handler
                      durableStore

              Expect.isNonEmpty breaches "the planned state breaches"
              Expect.isFalse outcome.Outcome.Committed "the run rolled back"
              Expect.isEmpty outcome.Invoked "no performer was invoked"
              Expect.isEmpty performed "the host call did not run"

              let checkedRun, none =
                  Durable.runChecked
                      guardedWitness
                      []
                      (services ())
                      "inv"
                      registry
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      handler
                      durableStore

              let plain =
                  Durable.runWith
                      guardedWitness
                      (services ())
                      "inv"
                      registry
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      handler
                      durableStore

              Expect.isEmpty none "nothing declared, nothing breached"
              Expect.equal (projectionOf checkedRun.Outcome) (projectionOf plain.Outcome) "the same outcome"
              Expect.equal checkedRun.Invoked plain.Invoked "the same invocations"
          }

          test "the end of an undo: a breaching undo leaves the state as before it; a holding one is the undo" {
              let forward, plan =
                  Handler.runPlanned
                      guardedWitness
                      (ServerEffectRegistry.permissive ServerEffectRegistry.denyAll)
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      touchRefresh
                      durableStore

              Expect.isTrue forward.Committed "the forward run committed"

              let undo invariants =
                  Undo.runChecked
                      guardedWitness
                      invariants
                      (ServerEffectRegistry.permissive ServerEffectRegistry.denyAll)
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      plan
                      forward.Store

              // The undo would put `refresh` back; a declaration that it stays
              // touched refuses that, and a store form is not read here.
              let staysTouched =
                  [ stateInvariant "refresh stays touched" (Relabel("refresh", "=refresh-touched"))
                    storeInvariant "never read at an undo" Missing ]

              match undo staysTouched with
              | Error refusal -> failtestf "the undo was refused before running: %A" refusal
              | Ok(outcome, breaches) ->
                  Expect.equal (breaches |> List.map _.Invariant) [ "refresh stays touched" ] "the state form alone"
                  Expect.isFalse outcome.Committed "the undo rolled back"

                  Expect.equal
                      (render outcome.Store.Tree)
                      (render forward.Store.Tree)
                      "the state is as it was before the undo"

              let plain =
                  Undo.run
                      guardedWitness
                      (ServerEffectRegistry.permissive ServerEffectRegistry.denyAll)
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      plan
                      forward.Store

              match undo readoutStaysIdle, plain with
              | Ok(outcome, []), Ok expected ->
                  Expect.equal (projectionOf outcome) (projectionOf expected) "a holding undo is the undo"
                  Expect.equal (render outcome.Store.Tree) (render durableTree) "and it undid the edit"
              | other -> failtestf "expected a holding undo, got %A" other
          } ]

// ═══════════════════════════════════════════════════════════════════════════
//  Phase 3018 — a durable SESSION checks its declared invariants, at the toy.
//
//  The checked forms of the durable session's entry points: the arm a
//  transport is handed (`Durable.armChecked`, `DurableControls.armChecked`),
//  the step (`Durable.stepViaChecked`, `DurableControls.stepViaChecked`) and
//  the controlled run (`DurableControls.runWithChecked`). Each is held to its
//  unchecked form where the declaration holds or is empty, and to the plain
//  session's `dispatchChecked` where it breaches; the journal is read for
//  what a breach leaves in it, and the same invocation is replayed.
// ═══════════════════════════════════════════════════════════════════════════

type private ToySession = ServerSession<ToyNode, ToyAction, ToyExpr, ToyStore, ToyOp, ToyEffect>
type private ToyStepOutput = ServerStepOutput<ToyNode, ToyOp, ToyEffect, string>

/// A host call, then the edit the idle readout refuses: a handler whose
/// breach would otherwise reach a performer.
let private auditThenTouch: ToyHandler =
    { Name = "audit-then-touch"
      Stages =
        [ Effect(ServerEffect.HostCall("audit", JStr "note", None))
          Effect(ServerEffect.ApplyOps [ touch "readout" ]) ] }

/// The session's host: the two edits above, and `/audit` behind a performer
/// that logs each call it is handed.
let private auditingServices (performed: Log) =
    { sessionServices with
        Effects =
            ServerEffectRegistry.denyAll
            |> ServerEffectRegistry.register "audit" (fun _ ->
                performed.Add "audit"
                Ok(JStr "noted"))
            |> ServerEffectRegistry.permissive }
    |> ServerServices.withHandler "/audit" auditThenTouch

let private freshDurable () =
    DurableServices.create |> DurableServices.withJournal (Journal.inMemory ())

/// The toy transport in both shapes: the arm form `stepVia` takes, and the
/// dispatch form the checked steps take. Neither has a gate of its own; a
/// session that may not dispatch is rejected as a transport's G1 rejects it.
let private overArm (action: ToyAction) =
    fun arm (session: ToySession) ->
        if session.Services.CanDispatch action then
            ServerSession.dispatchWith arm session "call" action
        else
            session, ServerSession.rejected session (ServerReject.Gate "not dispatchable")

let private overDispatch (action: ToyAction) =
    fun (dispatch: ToySession -> string -> ToyAction -> ToySession * ToyStepOutput) (session: ToySession) ->
        if session.Services.CanDispatch action then
            dispatch session "call" action
        else
            session, ServerSession.rejected session (ServerReject.Gate "not dispatchable")

/// Every record a step's FIRST handler invocation left, rendered.
let private recordsOf (services: DurableServices) (invocation: string) =
    services.Journal.Read(invocation + "/0") |> List.map Journal.render

/// The records a performer's run leaves: everything but the invocation marker.
let private performRecords (services: DurableServices) (invocation: string) =
    services.Journal.Read(invocation + "/0")
    |> List.filter (fun entry -> entry.Capability <> Journal.InvocationCapability)

let private sameStep
    (label: string)
    ((checkedSession: ToySession), (checkedOutput: ToyStepOutput))
    ((plainSession: ToySession), (plainOutput: ToyStepOutput))
    =
    Expect.equal checkedSession.Store plainSession.Store (label + ": the same bindings")
    Expect.equal (render checkedSession.BaseTree) (render plainSession.BaseTree) (label + ": the same tree")
    Expect.equal checkedOutput.Committed plainOutput.Committed (label + ": the same verdict")
    Expect.equal checkedOutput.Ops plainOutput.Ops (label + ": the same diff")
    Expect.equal checkedOutput.ClientEffects plainOutput.ClientEffects (label + ": the same client effects")
    Expect.equal checkedOutput.Rejected plainOutput.Rejected (label + ": the same rejection")

let private revokeAudit =
    Controls.revoke (ControlActor.operator "ops") "withdrawn" "audit"

let private revokeOps =
    Controls.revoke (ControlActor.operator "ops") "withdrawn" OpPerformance.RegistrationKey

let private suspendAll = Controls.suspend (ControlActor.operator "ops") "halt"

let private controlsWith (requests: ControlRequest list) =
    let controls =
        ControlServices.create "session"
        |> ControlServices.withJournal (Controls.inMemory ())

    for request in requests do
        DurableControls.record controls request |> ignore

    controls

[<Tests>]
let durableSessionInvariantTests =
    testList
        "Phase 3018 - declared invariants at the durable session, at the toy witness"
        [ test "a holding step is the durable step, journal and all; with nothing declared a breaching one is too" {
              let session = openSession readoutStaysIdle Map.empty

              for invariants, endpoint, label in
                  [ readoutStaysIdle, "/refresh", "holding"; [], "/readout", "nothing declared" ] do
                  let checkedServices = freshDurable ()
                  let plainServices = freshDurable ()

                  let checkedSession, checkedOutput, breaches =
                      Durable.stepViaChecked (overDispatch (ring endpoint)) invariants checkedServices "ev" session

                  let plain = Durable.stepVia (overArm (ring endpoint)) plainServices "ev" session

                  Expect.isEmpty breaches (label + ": nothing breached")
                  sameStep label (checkedSession, checkedOutput) plain

                  Expect.equal
                      (recordsOf checkedServices "ev")
                      (recordsOf plainServices "ev")
                      (label + ": the same journal")
          }

          test
              "a handler that would breach performs nothing, journals no perform record, and a replay reaches the same breach" {
              let performed = Log()

              let session =
                  match
                      ServerSession.initChecked readoutStaysIdle (auditingServices performed) Map.empty durableTree
                  with
                  | Ok session -> session
                  | Error breaches -> failtestf "the initial state breached: %A" breaches

              let services = freshDurable ()

              let step () =
                  Durable.stepViaChecked (overDispatch (ring "/audit")) readoutStaysIdle services "ev" session

              let session', output, breaches = step ()

              Expect.isFalse output.Committed "the step reports the handler that rolled back"
              Expect.equal (render session'.BaseTree) (render durableTree) "the session's tree is as it opened"
              Expect.equal session'.Store session.Store "and its bindings"
              Expect.isEmpty performed "the host call was never performed"
              Expect.isEmpty (performRecords services "ev") "the journal holds no perform record"

              match breaches with
              | [ Some "audit-then-touch", [ { Invariant = "readout is idle" } ] ] -> ()
              | other -> failtestf "expected the handler's breach by its name, got %A" other

              // The same invocation again, against the same journal.
              let journal = recordsOf services "ev"
              let replayed, replayedOutput, again = step ()

              Expect.equal again breaches "the replay reaches the same breach"
              sameStep "the replay" (replayed, replayedOutput) (session', output)
              Expect.isEmpty performed "and performs nothing"
              Expect.equal (recordsOf services "ev") journal "and appends nothing"
          }

          test
              "an event breach rolls back to the last checked state, behind a committed handler, as dispatchChecked does" {
              let okay = [ storeInvariant "ok" (Read "ok") ]
              let session = openSession okay (Map.ofList [ "ok", JBool true ])
              let event = Seq [ ring "/refresh"; Put("ok", Some(JBool false), None) ]

              let session', output, breaches =
                  Durable.stepViaChecked (overDispatch event) okay (freshDurable ()) "ev" session

              let plainSession, plainOutput, plainBreaches =
                  ServerSession.dispatchChecked okay session "call" event

              Expect.equal session'.Store (Map.ofList [ "ok", JBool true ]) "the bindings are the last checked ones"
              Expect.isFalse output.Committed "the step reports itself uncommitted"
              Expect.isEmpty output.ClientEffects "and emits nothing"

              Expect.notEqual
                  (render session'.BaseTree)
                  (render durableTree)
                  "the committed handler's edit stands: the rollback never passes a committed handler"

              Expect.equal breaches plainBreaches "the breaches, by unit, are the plain session's"
              sameStep "against dispatchChecked" (session', output) (plainSession, plainOutput)
          }

          test "the checked arm rolls a breaching handler back and names it; with nothing declared it is the arm" {
              let session = openSession readoutStaysIdle Map.empty
              let recorded = ResizeArray<string * InvariantBreach list>()

              let host = session.Services

              let session', output =
                  ServerSession.dispatchWith
                      (Durable.armChecked readoutStaysIdle recorded.Add (freshDurable ()) "ev" host)
                      session
                      "call"
                      (ring "/readout")

              Expect.isFalse output.Committed "the handler rolled back"
              Expect.equal (render session'.BaseTree) (render durableTree) "its edit is gone"

              match List.ofSeq recorded with
              | [ "touch-readout", [ { Invariant = "readout is idle" } ] ] -> ()
              | other -> failtestf "expected the handler's breach by its name, got %A" other

              let none = ResizeArray<string * InvariantBreach list>()

              let checkedStep =
                  ServerSession.dispatchWith
                      (Durable.armChecked [] none.Add (freshDurable ()) "ev" host)
                      session
                      "call"
                      (ring "/readout")

              let plainStep =
                  ServerSession.dispatchWith (Durable.arm (freshDurable ()) "ev" host) session "call" (ring "/readout")

              Expect.isEmpty none "nothing declared, nothing breached"
              sameStep "nothing declared" checkedStep plainStep
          }

          test "a replay of a COMPLETED run answers the declaration now in force: the breach, with no performer reached" {
              let performed = Log()
              let session = ServerSession.init (auditingServices performed) Map.empty durableTree
              let services = freshDurable ()

              // The run commits and completes with nothing declared: the host
              // call is performed once and the invocation is marked.
              let _, first = Durable.stepVia (overArm (ring "/audit")) services "ev" session
              Expect.isTrue first.Committed "the unchecked run committed"
              Expect.equal (List.ofSeq performed) [ "audit" ] "and performed the host call"

              let journal = recordsOf services "ev"
              Expect.isTrue (Journal.isComplete (services.Journal.Read "ev/0")) "the run is complete"

              // The same invocation, replayed under a declaration its plan breaches.
              let session', output, breaches =
                  Durable.stepViaChecked (overDispatch (ring "/audit")) readoutStaysIdle services "ev" session

              Expect.equal (breaches |> List.map fst) [ Some "audit-then-touch" ] "the replay answers the breach"
              Expect.isFalse output.Committed "and rolls the handler back"
              Expect.equal (render session'.BaseTree) (render durableTree) "the session's tree is as it opened"
              Expect.equal (List.ofSeq performed) [ "audit" ] "no performer was reached again"
              Expect.equal (recordsOf services "ev") journal "and nothing was appended: the record stands as written"
          }

          test "controls: a suspended session refuses first, and nothing is checked" {
              let session = openSession readoutStaysIdle Map.empty
              let controls = controlsWith [ suspendAll ]

              let step, breaches =
                  DurableControls.stepViaChecked
                      (overDispatch (ring "/readout"))
                      readoutStaysIdle
                      (freshDurable ())
                      controls
                      "ev"
                      session

              Expect.isSome step.Output.Rejected "the dispatch was refused at the gate"
              Expect.isEmpty breaches "no handler ran, so nothing breached"
              Expect.isTrue (obj.ReferenceEquals(step.Session, session)) "the session value is the caller's own"

              match step.Refusals with
              | [ ControlRefusal.Suspended _ ] -> ()
              | other -> failtestf "expected the suspension, got %A" other

              let plain =
                  DurableControls.stepVia (overArm (ring "/readout")) (freshDurable ()) controls "ev" session

              Expect.equal step.Refusals plain.Refusals "the same refusal as the unchecked step"
              Expect.equal step.Output.Rejected plain.Output.Rejected "and the same rejection"
          }

          test
              "controls: a withdrawn host performer refuses while planning, before the boundary; a breach comes before a withdrawn op stage" {
              let performed = Log()
              let opsPerformed = Log()

              let opPerformance =
                  OpPerformance.performedWithDetail (fun _ (Relabel(id, _)) ->
                      opsPerformed.Add id
                      Ok(JObj []))

              let services =
                  { auditingServices performed with
                      OpPerformance = opPerformance }

              let run invariants requests =
                  DurableControls.runWithChecked
                      guardedWitness
                      invariants
                      (freshDurable ())
                      (controlsWith requests)
                      "inv"
                      services.Effects
                      opPerformance
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      auditThenTouch
                      durableStore

              // The host performer withdrawn: the plan halts at the host call,
              // so the boundary is never reached and nothing is checked.
              let revoked, none = run readoutStaysIdle [ revokeAudit ]
              Expect.isEmpty none "no boundary, no breach"
              Expect.isFalse revoked.Durable.Outcome.Committed "the run halted"

              match revoked.Refusals with
              | [ ControlRefusal.Revoked("host:audit", _, _) ] -> ()
              | other -> failtestf "expected the host performer's withdrawal, got %A" other

              // The op performer withdrawn: the breach at the boundary comes
              // first, and the op stage is never reached, so no control
              // refusal is recorded.
              let withdrawnOps, breaches = run readoutStaysIdle [ revokeOps ]
              Expect.equal (breaches |> List.map _.Invariant) [ "readout is idle" ] "the boundary breached"
              Expect.isEmpty withdrawnOps.Refusals "the op stage was never reached"
              Expect.isEmpty performed "nothing was performed"
              Expect.isEmpty opsPerformed "no op was performed"

              // The same withdrawal with nothing declared: the stage IS reached
              // and refused, which is what the breach pre-empted.
              let unchecked, nothing = run [] [ revokeOps ]
              Expect.isEmpty nothing "nothing declared, nothing breached"

              match unchecked.Refusals with
              | [ ControlRefusal.Revoked(key, _, _) ] when key = OpPerformance.RegistrationKey -> ()
              | other -> failtestf "expected the op performer's withdrawal, got %A" other

              let plain =
                  DurableControls.runWith
                      guardedWitness
                      (freshDurable ())
                      (controlsWith [ revokeOps ])
                      "inv"
                      services.Effects
                      opPerformance
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      auditThenTouch
                      durableStore

              Expect.equal (projectionOf unchecked.Durable.Outcome) (projectionOf plain.Durable.Outcome) "is runWith"
              Expect.equal unchecked.Refusals plain.Refusals "refusal for refusal"
          }

          test "controls: the checked step and arm check each handler, and with nothing declared are the unchecked ones" {
              let performed = Log()

              let session =
                  match
                      ServerSession.initChecked readoutStaysIdle (auditingServices performed) Map.empty durableTree
                  with
                  | Ok session -> session
                  | Error breaches -> failtestf "the initial state breached: %A" breaches

              let controls = controlsWith [ revokeOps ]
              let services = freshDurable ()

              let step, breaches =
                  DurableControls.stepViaChecked
                      (overDispatch (ring "/audit"))
                      readoutStaysIdle
                      services
                      controls
                      "ev"
                      session

              Expect.isFalse step.Output.Committed "the handler rolled back"
              Expect.isEmpty performed "the host call was never performed"
              Expect.isEmpty (performRecords services "ev") "the journal holds no perform record"
              Expect.isEmpty step.Refusals "the breach came first: no control refusal beside it"

              match breaches with
              | [ Some "audit-then-touch", [ { Invariant = "readout is idle" } ] ] -> ()
              | other -> failtestf "expected the handler's breach by its name, got %A" other

              let refusals = ResizeArray<ControlRefusal>()
              let recorded = ResizeArray<string * InvariantBreach list>()

              let _, armOutput =
                  ServerSession.dispatchWith
                      (DurableControls.armChecked
                          readoutStaysIdle
                          (freshDurable ())
                          controls
                          "ev"
                          refusals.Add
                          recorded.Add
                          session.Services)
                      session
                      "call"
                      (ring "/audit")

              Expect.isFalse armOutput.Committed "the checked arm rolled the handler back"
              Expect.equal (List.ofSeq recorded |> List.map fst) [ "audit-then-touch" ] "and named it"
              Expect.isEmpty performed "performing nothing"

              // Nothing declared: the step and the arm are the unchecked ones.
              let checkedStep, none =
                  DurableControls.stepViaChecked
                      (overDispatch (ring "/audit"))
                      []
                      (freshDurable ())
                      controls
                      "ev"
                      session

              let plainStep =
                  DurableControls.stepVia (overArm (ring "/audit")) (freshDurable ()) controls "ev" session

              Expect.isEmpty none "nothing declared, nothing breached"

              sameStep
                  "the step, nothing declared"
                  (checkedStep.Session, checkedStep.Output)
                  (plainStep.Session, plainStep.Output)

              Expect.equal checkedStep.Refusals plainStep.Refusals "refusal for refusal"

              let unchecked = ResizeArray<string * InvariantBreach list>()

              let armStep =
                  ServerSession.dispatchWith
                      (DurableControls.armChecked
                          []
                          (freshDurable ())
                          controls
                          "ev"
                          ignore
                          unchecked.Add
                          session.Services)
                      session
                      "call"
                      (ring "/audit")

              let plainArm =
                  ServerSession.dispatchWith
                      (DurableControls.arm (freshDurable ()) controls "ev" ignore session.Services)
                      session
                      "call"
                      (ring "/audit")

              Expect.isEmpty unchecked "nothing declared, nothing recorded"
              sameStep "the arm, nothing declared" armStep plainArm
          }

          test
              "controls: the checked run is runWith where the declaration holds, and performs nothing where it breaches" {
              let performed = Log()
              let services = auditingServices performed

              let run invariants =
                  DurableControls.runWithChecked
                      guardedWitness
                      invariants
                      (freshDurable ())
                      (controlsWith [])
                      "inv"
                      services.Effects
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"

              let holding, none = run readoutStaysIdle touchRefresh durableStore

              let plain =
                  DurableControls.runWith
                      guardedWitness
                      (freshDurable ())
                      (controlsWith [])
                      "inv"
                      services.Effects
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      touchRefresh
                      durableStore

              Expect.isEmpty none "nothing breached"
              Expect.equal (projectionOf holding.Durable.Outcome) (projectionOf plain.Durable.Outcome) "is runWith"
              Expect.equal holding.Durable.Invoked plain.Durable.Invoked "the same invocations"

              let breached, breaches = run readoutStaysIdle auditThenTouch durableStore
              Expect.isNonEmpty breaches "the planned state breaches"
              Expect.isFalse breached.Durable.Outcome.Committed "the run rolled back"
              Expect.isEmpty breached.Durable.Invoked "no performer was invoked"
              Expect.isEmpty performed "the host call did not run"
          } ]

// ═══════════════════════════════════════════════════════════════════════════
//  Phase 3117 — the durable session forms as the SUBJECT, at the toy.
//
//  Above, `Durable.arm` / `stepVia` and `DurableControls.runWith` / `arm` /
//  `stepVia` are the unchecked side of an equivalence: each is the value a
//  checked form is held to, and nothing asserts what the unchecked form does.
//  These tests do. The durable step journals its performs and commits, a
//  second step of the same invocation replays and reaches no performer, and a
//  rejected event leaves the session as it arrived; the controls refuse a
//  suspended dispatch, honour a throttle and refuse a withdrawn performer with
//  no perform record left for it; and each arm, handed to
//  `ServerSession.dispatchWith`, is its step. A throttle's window is counted
//  per invocation, never timed, so nothing here waits on a clock.
// ═══════════════════════════════════════════════════════════════════════════

/// Two calls of the one host performer: the shape a per-invocation throttle
/// window of one admits once and refuses at the second attempt.
let private auditTwice: ToyHandler =
    { Name = "audit-twice"
      Stages =
        [ Effect(ServerEffect.HostCall("audit", JStr "first", None))
          Effect(ServerEffect.HostCall("audit", JStr "second", None)) ] }

let private throttleAudit (max: int) =
    Controls.throttle
        (ControlActor.operator "ops")
        "slow"
        ({ Capability = "host:audit"
           MaxPerInvocation = max }
        : ThrottleWindow)

/// The phases the journal holds for the host performer, in order.
let private auditRecords (entries: JournalEntry list) =
    entries
    |> List.filter (fun entry -> entry.Capability = "host:audit")
    |> List.map _.Phase

let private auditingSession (performed: Log) =
    ServerSession.init
        (auditingServices performed
         |> ServerServices.withHandler "/audit-twice" auditTwice)
        Map.empty
        durableTree

[<Tests>]
let durableSessionTests =
    testList
        "Phase 3117 - the durable session forms, tested as the subject, at the toy witness"
        [ test "Durable.stepVia journals an event's performs and commits" {
              let performed = Log()
              let session = auditingSession performed
              let services = freshDurable ()

              let session', output =
                  Durable.stepVia (overArm (ring "/audit")) services "ev" session

              Expect.isTrue output.Committed "the step committed"
              Expect.isNone output.Rejected "and was not rejected"
              Expect.equal (List.ofSeq performed) [ "audit" ] "the host call was performed once"

              Expect.stringContains
                  (render session'.BaseTree)
                  "readout-touched"
                  "the handler's edit is the session's tree"

              let entries = services.Journal.Read "ev/0"
              Expect.isTrue (Journal.isComplete entries) "the invocation is marked complete"

              Expect.equal
                  (auditRecords entries)
                  [ JournalPhase.Attempted; JournalPhase.Completed(JStr "noted") ]
                  "the perform is journaled: attempted, then completed with its answer"
          }

          test "a second step of the same invocation replays from the journal and reaches no performer" {
              let performed = Log()
              let session = auditingSession performed
              let services = freshDurable ()

              let first = Durable.stepVia (overArm (ring "/audit")) services "ev" session
              let journal = recordsOf services "ev"
              let second = Durable.stepVia (overArm (ring "/audit")) services "ev" session

              Expect.equal (List.ofSeq performed) [ "audit" ] "the replay reached no performer"
              Expect.equal (recordsOf services "ev") journal "and appended nothing"
              sameStep "the replay" second first

              // A fresh invocation is not a replay: it performs again.
              let _, fresh = Durable.stepVia (overArm (ring "/audit")) services "ev-2" session
              Expect.isTrue fresh.Committed "a fresh invocation commits"
              Expect.equal (List.ofSeq performed) [ "audit"; "audit" ] "and performs"
          }

          test "a rejected event leaves the session as it arrived, with nothing performed or journaled" {
              let performed = Log()
              let session = auditingSession performed

              let overBudget =
                  { session with
                      Services =
                          { session.Services with
                              Budget =
                                  { session.Services.Budget with
                                      MaxActions = 0 } } }

              let closed =
                  { session with
                      Services =
                          { session.Services with
                              CanDispatch = fun _ -> false } }

              for arrived, label in [ overBudget, "over the budget"; closed, "at the transport's gate" ] do
                  let services = freshDurable ()

                  let session', output =
                      Durable.stepVia (overArm (ring "/audit")) services "ev" arrived

                  Expect.isSome output.Rejected (label + ": the event was rejected")

                  Expect.isTrue
                      (obj.ReferenceEquals(session', arrived))
                      (label + ": the session is the one that arrived")

                  Expect.isEmpty (services.Journal.Read "ev/0") (label + ": nothing was journaled")

              Expect.isEmpty performed "no performer was reached"
          }

          test "DurableControls.stepVia: a suspended session refuses the dispatch and leaves the session untouched" {
              let performed = Log()
              let session = auditingSession performed
              let services = freshDurable ()

              let step =
                  DurableControls.stepVia (overArm (ring "/audit")) services (controlsWith [ suspendAll ]) "ev" session

              Expect.isSome step.Output.Rejected "the dispatch was refused"
              Expect.isTrue (obj.ReferenceEquals(step.Session, session)) "the session value is the caller's own"
              Expect.isSome step.Controls.Suspended "the state it was decided by is suspended"

              match step.Refusals with
              | [ ControlRefusal.Suspended(capability, _, "halt") ] when capability = ControlCode.DispatchCapability ->
                  ()
              | other -> failtestf "expected the dispatch's suspension, got %A" other

              Expect.isEmpty performed "no performer was reached"
              Expect.isEmpty (services.Journal.Read "ev/0") "nothing was journaled"

              // Resumed, the same value steps as an uninterrupted session would.
              let resumed =
                  DurableControls.stepVia
                      (overArm (ring "/audit"))
                      services
                      (controlsWith [ suspendAll; Controls.resume (ControlActor.operator "ops") "go" ])
                      "ev"
                      step.Session

              Expect.isTrue resumed.Output.Committed "the resumed step commits"
              Expect.isEmpty resumed.Refusals "with no refusal"
              Expect.equal (List.ofSeq performed) [ "audit" ] "and performs"
          }

          test "DurableControls.stepVia: a throttle admits its window and refuses past it, per invocation" {
              let performed = Log()
              let session = auditingSession performed

              let step max invocation =
                  let services = freshDurable ()

                  services,
                  DurableControls.stepVia
                      (overArm (ring "/audit-twice"))
                      services
                      (controlsWith [ throttleAudit max ])
                      invocation
                      session

              let within, admitted = step 2 "ev"
              Expect.isTrue admitted.Output.Committed "two calls in a window of two commit"
              Expect.isEmpty admitted.Refusals "with no refusal"
              Expect.equal (List.ofSeq performed) [ "audit"; "audit" ] "and both are performed"
              Expect.equal (auditRecords (within.Journal.Read "ev/0") |> List.length) 4 "and journaled"

              performed.Clear()
              let past, refused = step 1 "ev"
              Expect.isFalse refused.Output.Committed "the second call in a window of one halts the handler"

              match refused.Refusals with
              | [ ControlRefusal.Throttled("host:audit", { MaxPerInvocation = 1 }, 2) ] -> ()
              | other -> failtestf "expected the second attempt throttled, got %A" other

              Expect.isEmpty performed "the plan halted before any perform"
              Expect.isEmpty (auditRecords (past.Journal.Read "ev/0")) "and the journal holds no perform record"

              // The window is the invocation's: one call per step is admitted
              // on every step.
              let once =
                  DurableControls.stepVia
                      (overArm (ring "/audit"))
                      (freshDurable ())
                      (controlsWith [ throttleAudit 1 ])
                      "ev"
                      session

              Expect.isTrue once.Output.Committed "one call in a window of one commits"
              Expect.isEmpty once.Refusals "with no refusal"
              Expect.equal (List.ofSeq performed) [ "audit" ] "and is performed"
          }

          test "DurableControls.stepVia: a withdrawn performer is refused and leaves no perform record" {
              let performed = Log()
              let session = auditingSession performed
              let services = freshDurable ()

              let step =
                  DurableControls.stepVia (overArm (ring "/audit")) services (controlsWith [ revokeAudit ]) "ev" session

              Expect.isFalse step.Output.Committed "the handler halted"

              match step.Refusals with
              | [ ControlRefusal.Revoked("host:audit", _, "withdrawn") ] -> ()
              | other -> failtestf "expected the performer's withdrawal, got %A" other

              Expect.isEmpty performed "the withdrawn performer was not reached"
              Expect.isEmpty (auditRecords (services.Journal.Read "ev/0")) "the journal holds no perform record for it"
              Expect.equal (render step.Session.BaseTree) (render durableTree) "the session's tree is as it opened"
          }

          test "DurableControls.runWith: a suspension, a throttle and a withdrawal each refuse, with nothing performed" {
              let performed = Log()
              let effects = (auditingServices performed).Effects

              let run requests handler =
                  let services = freshDurable ()

                  services,
                  DurableControls.runWith
                      guardedWitness
                      services
                      (controlsWith requests)
                      "inv"
                      effects
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "call"
                      handler
                      durableStore

              let services, uncontrolled = run [] auditTwice
              Expect.isTrue uncontrolled.Durable.Outcome.Committed "with no control the run commits"
              Expect.isEmpty uncontrolled.Refusals "with no refusal"
              Expect.equal (List.ofSeq performed) [ "audit"; "audit" ] "and performs both calls"
              Expect.equal (auditRecords (services.Journal.Read "inv") |> List.length) 4 "journaled"
              performed.Clear()

              for requests, label in
                  [ [ suspendAll ], "suspended"
                    [ throttleAudit 1 ], "throttled"
                    [ revokeAudit ], "withdrawn" ] do
                  let services, controlled = run requests auditTwice

                  Expect.isFalse controlled.Durable.Outcome.Committed (label + ": the run halted")
                  Expect.isEmpty controlled.Durable.Invoked (label + ": no performer was invoked")
                  Expect.isEmpty (auditRecords (services.Journal.Read "inv")) (label + ": no perform record")

                  match label, controlled.Refusals with
                  | "suspended", [ ControlRefusal.Suspended("host:audit", _, "halt") ] -> ()
                  | "throttled", [ ControlRefusal.Throttled("host:audit", { MaxPerInvocation = 1 }, 2) ] -> ()
                  | "withdrawn", [ ControlRefusal.Revoked("host:audit", _, "withdrawn") ] -> ()
                  | _, other -> failtestf "%s: unexpected refusals %A" label other

              Expect.isEmpty performed "no control's run reached the performer"
          }

          test "Durable.arm handed to dispatchWith is Durable.stepVia: the same session, output and journal" {
              let performed = Log()
              let session = auditingSession performed

              for endpoint in [ "/audit"; "/audit-twice"; "/readout" ] do
                  let armServices = freshDurable ()
                  let stepServices = freshDurable ()

                  let armed =
                      ServerSession.dispatchWith
                          (Durable.arm armServices "ev" session.Services)
                          session
                          "call"
                          (ring endpoint)

                  let stepped = Durable.stepVia (overArm (ring endpoint)) stepServices "ev" session

                  sameStep endpoint armed stepped
                  Expect.equal (snd armed).Performed (snd stepped).Performed (endpoint + ": the same performs")

                  Expect.equal
                      (recordsOf armServices "ev")
                      (recordsOf stepServices "ev")
                      (endpoint + ": the same journal")
          }

          test
              "DurableControls.arm handed to dispatchWith is DurableControls.stepVia: the same session, output, journal and refusals" {
              let performed = Log()
              let session = auditingSession performed

              for requests, endpoint in
                  [ [], "/audit"
                    [ throttleAudit 1 ], "/audit-twice"
                    [ throttleAudit 2 ], "/audit-twice"
                    [ revokeAudit ], "/audit" ] do
                  let controls = controlsWith requests
                  let armServices = freshDurable ()
                  let stepServices = freshDurable ()
                  let refusals = ResizeArray<ControlRefusal>()

                  let armed =
                      ServerSession.dispatchWith
                          (DurableControls.arm armServices controls "ev" refusals.Add session.Services)
                          session
                          "call"
                          (ring endpoint)

                  let stepped =
                      DurableControls.stepVia (overArm (ring endpoint)) stepServices controls "ev" session

                  let label = sprintf "%s under %d control(s)" endpoint (List.length requests)
                  sameStep label armed (stepped.Session, stepped.Output)
                  Expect.equal (snd armed).Performed stepped.Output.Performed (label + ": the same performs")
                  Expect.equal (List.ofSeq refusals) stepped.Refusals (label + ": refusal for refusal")

                  Expect.equal (recordsOf armServices "ev") (recordsOf stepServices "ev") (label + ": the same journal")
          } ]

// ═══════════════════════════════════════════════════════════════════════════
//  A halt at the server session: which store the session holds afterwards.
//
//  Two units can halt during one event, and they settle differently, each as
//  its decision says. A HANDLER is the atomicity unit (D8): one that halts
//  rolls itself back to the store it was handed, and the fold carries on. The
//  event's own fold never rolls back (D19 §1): under `Continues` a guard halt
//  keeps the writes before it, and under `Halts` the run settles to the entry
//  store (D60). `dispatch` commits what the run returned; `dispatchChecked`
//  with nothing declared is the same step.
// ═══════════════════════════════════════════════════════════════════════════

let private haltingHandler: ToyHandler =
    { Name = "touch-then-halt"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ touch "readout" ])
          Compute(Seq [ Put("inside", Some(JStr "ran"), None); Need(Const(JBool false)) ]) ] }

[<Tests>]
let sessionHaltTests =
    testList
        "a halt at the server session"
        [ test "a halted handler rolls itself back; the event's writes around it stand" {
              let services =
                  ServerServices.createPermissive guardedWitness
                  |> ServerServices.withHandler "/halts" haltingHandler

              let session = ServerSession.init services Map.empty durableTree

              let event =
                  Seq
                      [ Put("before", Some(JStr "ran"), None)
                        ring "/halts"
                        Put("after", Some(JStr "ran"), None) ]

              let session', (output: ServerStepOutput<ToyNode, ToyOp, ToyEffect, string>) =
                  ServerSession.dispatch session "call" event

              Expect.equal
                  session'.Store
                  (Map.ofList [ "after", JStr "ran"; "before", JStr "ran" ])
                  "the handler's write is gone; the event's writes before and after it stand"

              Expect.equal (render session'.BaseTree) (render durableTree) "the handler's edit is gone"
              Expect.isFalse output.Committed "the event reports the handler that rolled back"

              let checkedSession, (checkedOutput: ServerStepOutput<ToyNode, ToyOp, ToyEffect, string>), breaches =
                  ServerSession.dispatchChecked [] session "call" event

              Expect.isEmpty breaches "nothing declared, nothing breached"
              Expect.equal checkedSession.Store session'.Store "the checked step holds the same store"
              Expect.equal checkedOutput.Committed output.Committed "and the same verdict"
          }

          test "an event whose own fold halts keeps its prefix under Continues and settles under Halts" {
              let event =
                  Seq
                      [ Put("before", Some(JStr "ran"), None)
                        Need(Const(JBool false))
                        Put("after", Some(JStr "ran"), None) ]

              let step witness =
                  let session =
                      ServerSession.init (ServerServices.createPermissive witness) Map.empty durableTree

                  let session', (output: ServerStepOutput<ToyNode, ToyOp, ToyEffect, string>) =
                      ServerSession.dispatch session "call" event

                  let checkedSession, (_: ServerStepOutput<ToyNode, ToyOp, ToyEffect, string>), breaches =
                      ServerSession.dispatchChecked [] session "call" event

                  Expect.isEmpty breaches "nothing declared, nothing breached"
                  Expect.equal checkedSession.Store session'.Store "the checked step holds the same store"
                  Expect.isTrue output.Committed "no handler was reached, so nothing rolled back"
                  session'.Store

              Expect.equal
                  (step ToyDomain.witness)
                  (Map.ofList [ "before", JStr "ran" ])
                  "Continues: the write before the guard stands, the one after never ran"

              Expect.equal (step ToyDomain.halting) Map.empty "Halts: the run settles to the entry store"
          } ]
