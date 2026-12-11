namespace Fuaran.Program.Server

open Fuaran.Program.Bounded

// ============================================================================
//  The SERVER-LOGIC placement of the bounded program loop — the vertical's
//  missing middle, as a spike.
//
//  Two placements already exist and share one interpreter: a server session
//  that diffs and lowers to patches, and a browser client that renders in
//  process. Both run the tree's own interactions. Neither can run SERVER LOGIC:
//  a generated tree that wants to read data, mutate durable state and respond
//  has, at both, exactly one option — an `Action.Call` that is a documented
//  no-op.
//
//  This placement is that arm implemented. The loop is the same one:
//
//    inbound event
//      → G1 validate            (the transport's — see below)
//      → G2 budget              (the SAME `Budget` functions)
//      → interpret              (the SAME `BoundedActions.run`)
//      → effects                (this placement's closed vocabulary, gated)
//      → re-resolve             (the SAME `Resolve.resolveTree`)
//      → respond
//
//  What is new is the fourth line, and only the fourth line. Everything else is
//  imported. That is the point of the spike rather than an economy: the claim
//  the whole vertical rests on is "one algebra, two placements", and a third
//  placement that had to reimplement the algebra to reach the server would have
//  disproved it.
//
//  ── Where the handler joins ─────────────────────────────────────────────────
//  At the shared fold's HANDLER-EFFECT ARM (DECISIONS.md D7), which this module
//  supplies as a `HandlerArm` and the fold consults wherever a call action
//  appears. When the endpoint names a registered handler, the handler runs;
//  otherwise the behaviour is the shared fold's, unchanged. So a tree that names
//  no handler behaves at this placement EXACTLY as it does at the other two — a
//  property the tier-parity family asserts over the whole fixture corpus rather
//  than taking on trust.
//
//  Recognition is UNIFORM, not top-level: a call nested inside a `Chain` reaches
//  the same arm as one sitting alone, in its place in the chain, seeing the
//  writes before it and seen by the writes after it. It reads that way because
//  the fold does the recognising — this module never matches on an `Action`,
//  which is what keeps D1's "no second evaluator" true while the arm exists at
//  all. The spike's top-level-only special case is retired.
//
//  ── No wire commitment ──────────────────────────────────────────────────────
//  A handler is host-registered data. The wire carries the endpoint NAME and
//  nothing else, so nothing here fixes a serialised form for a handler, a stage
//  or a server effect. That cut comes later, informed by this spike and by the
//  demand census — not by whatever shapes happened to be convenient here.
//
//  ── Where the transport stops (K8) ──────────────────────────────────────────
//  Since Phase 1896 this module is domain-generic (DECISIONS.md D18): it runs
//  over a domain's witness, held on `ServerServices`. An event is dispatched by
//  the TRANSPORT, not by the algebra — which event a node accepts, the gate that
//  admits it, and what the rejection says are the transport's vocabulary — so
//  this module begins where an action has already been chosen: `dispatchWith`.
//  A transport's own step validates its event, answers `inert` or `rejected`
//  itself when there is nothing to dispatch, and otherwise hands the chosen
//  action here.
// ============================================================================

/// The host-coupled seams the server-logic loop delegates to. The same posture
/// as the other placements: this core takes no transport, renderer, store or
/// data-access dependency; each arrives as an injected value.
type ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
    {
        /// G1 check (d): the dispatch policy gate.
        /// The domain this placement runs (DECISIONS.md D18).
        Witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
        CanDispatch: 'Action -> bool
        /// The closed handler registry, by the endpoint an `Action.Call` names.
        /// A tree can reach only what is in here.
        Handlers: Map<string, Handler<'Action, 'Op>>
        /// The effect gate + host-function performers.
        Effects: ServerEffectRegistry
        /// How this placement performs an op (Phase 1967): in memory — the
        /// apply is the effect, the UI tier's placement and the default — or
        /// through a registered performer, which makes `ApplyOps` a staged arm
        /// performed after the plan commits. A host act, like registering a
        /// performer; `create` leaves it in memory.
        OpPerformance: OpPerformance<'Node, 'Op>
        /// Resolves a named data source for `ServerEffect.RunQuery`. Defaults to
        /// refusing every name, so a host that wires no data serves no query.
        /// It is the bound environment a registered query evaluator receives
        /// beside the source and the pipeline (Phase 1905, D34).
        Sources: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>
        /// The SCHEMAS of those named sources, declared here beside the resolver
        /// that serves their rows. Read only by the pre-execution query-schema
        /// walk, never by the loop: a `Ref`'s rows are host-side by design, so
        /// its columns are whatever the host says they are, and an undeclared
        /// name degrades the walk to "unknown" rather than to a guess.
        SourceSchemas: SourceSchemas
        /// The ops applied this step, for the journal / telemetry sink — the
        /// same seam, by the same name, as the other placements.
        OnApply: 'Op list -> unit
        /// G2 — per-interaction resource caps, shared with both other
        /// placements so a breach means the same thing everywhere.
        Budget: InteractionBudget
    }

module ServerServices =

    /// Default services — **DENY all dispatch**, no handlers, no effects, no
    /// data sources, no sink, default budget.
    ///
    /// Every one of those defaults is closed, and for one reason: this loop
    /// exists to run emitted trees against durable state, which is the most
    /// consequential thing anything in this domain does. `createPermissive` is
    /// the named opt-in, and it opens the gates — it does not conjure handlers,
    /// performers or sources, because those are host acts.
    let create
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
        { Witness = witness
          CanDispatch = fun _ -> false
          Handlers = Map.empty
          Effects = ServerEffectRegistry.denyAll
          OpPerformance = OpPerformance.InMemory
          Sources = Fuaran.Compute.DataFrame.noResolve
          SourceSchemas = SourceSchemas.none
          OnApply = ignore
          Budget = InteractionBudget.defaults }

    /// **The named opt-in back to allow-everything gates** — both of them, the
    /// dispatch gate and the effect gate. Still no handlers and no performers.
    let createPermissive
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
        { create witness with
            CanDispatch = fun _ -> true
            Effects = ServerEffectRegistry.permissive ServerEffectRegistry.denyAll }

    /// Register a handler under the endpoint a tree's `Action.Call` will name.
    let withHandler
        (endpoint: string)
        (handler: Handler<'Action, 'Op>)
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
        { services with
            Handlers = Map.add endpoint handler services.Handlers }

    /// Register the host's query evaluator (Phase 1905, D34) on this
    /// placement's effect registry — `ServerEffectRegistry.withQueryEvaluator`.
    /// The schemas declared with `withSourceSchema` are what its answers are
    /// checked against when a handler runs, whichever order the two are
    /// declared in.
    let withQueryEvaluator
        (evaluator: QueryEvaluator)
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
        { services with
            Effects = ServerEffectRegistry.withQueryEvaluator evaluator services.Effects }

    /// The effect registry a handler runs against: the host's, with the
    /// static query-schema check composed onto its query evaluator against
    /// the source schemas declared here (`ServerEffectRegistry.checkingQueries`).
    /// Every interpreter behind this placement's call actions takes its
    /// registry from here, so a host answer whose schema the static walk
    /// refutes halts under each of them alike.
    let effects (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>) : ServerEffectRegistry =
        ServerEffectRegistry.checkingQueries services.SourceSchemas services.Effects

    /// Declare the schema a named `Ref` source resolves to.
    ///
    /// Separate from wiring the resolver, and deliberately: a host may serve
    /// rows it cannot describe statically (a foreign table, a projection built
    /// at request time), and forcing a schema alongside every resolver would
    /// make it invent one. Declaring is what buys the check; not declaring costs
    /// only the check, and says so on the report.
    let withSourceSchema
        (name: string)
        (schema: Fuaran.Core.Schema)
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
        { services with
            SourceSchemas = SourceSchemas.declare name schema services.SourceSchemas }

/// Why the server placement produced no change: a G1 gate rejection or a G2
/// budget breach — the same two refusal classes the other placements report, by
/// the same names.
type ServerReject<'Reject> =
    | Gate of 'Reject
    | BudgetExceeded of detail: string

/// Why a strict construction refused to build a session. Two vocabularies,
/// deliberately kept apart rather than merged into one finding type: one asks
/// whether this host can PERFORM what the tree can ask for, the other whether
/// the host's own queries can SATISFY what the tree reads. A host correcting the
/// first edits its registry; a host correcting the second edits a pipeline or a
/// grid, and collapsing them would make the list harder to act on, not shorter.
[<RequireQualifiedAccess>]
type ServerStrictFinding =
    /// The demanded-effect coverage check: the tree can ask for something this
    /// host does not offer or its policy refuses.
    | Coverage of CoverageFinding
    /// The pre-execution query-schema check: a pipeline cannot satisfy a reader,
    /// or cannot run at all against its own source.
    | QuerySchema of QuerySchemaFinding

module ServerStrictFinding =
    /// Human-readable, and detailed on the query side — see `QuerySchema.describe`
    /// for why that side can afford names where the runtime cannot.
    let describe (finding: ServerStrictFinding) : string =
        match finding with
        | ServerStrictFinding.Coverage f -> Demanded.describe f
        | ServerStrictFinding.QuerySchema f -> QuerySchema.describe f

/// One connection's server-logic state: the domain tree (which a handler's
/// `ApplyOps` may edit — unlike the other placements, where the base tree is
/// fixed), the binding store, the current resolved tree, the cached render cost
/// and the injected services.
type ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
    { BaseTree: 'Node
      Store: 'Store
      Resolved: 'Node
      NodeCount: int
      Services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> }

/// The observable result of stepping a server session with one inbound event.
type ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> =
    {
        /// The resolved tree after this step (unchanged on a refusal).
        Resolved: 'Node
        /// The re-resolve diff — what the host lowers, ships or journals. The
        /// response.
        Ops: 'Op list
        /// Ops a handler explicitly asked to be pushed to the client, distinct
        /// from anything durable.
        Patches: 'Op list
        /// Host-channel messages a handler asked for.
        Notifications: (string * Fuaran.Core.JVal) list
        /// The capabilities a handler performed, in order.
        Performed: string list
        /// Closure-free client effects, from the shared interpreter.
        ClientEffects: 'Effect list
        /// `false` when ANY handler this event reached halted and rolled back.
        /// Always `true` when the event reached no handler, since the shared
        /// fold has nothing to roll back.
        Committed: bool
        Rejected: ServerReject<'Reject> option
        Diagnostics: ServerDiagnostic list
    }

module ServerSession =

    /// Build a session from a decoded `WireTree` + its initial store. Budget
    /// ordering matches the other placements: price first, resolve only within
    /// budget, and return an over-budget session unresolved rather than refusing
    /// to construct one.
    let init
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (store: 'Store)
        (tree: 'Node)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
        let budget = services.Budget.MaxNodes
        let cost = Budget.treeCost services.Witness budget tree

        { BaseTree = tree
          Store = store
          Resolved =
            (if cost > budget then
                 tree
             else
                 Resolve.resolveTree services.Witness store tree)
          NodeCount = cost
          Services = services }

    /// Every query the registered handlers declare, with the handler and slot it
    /// belongs to.
    ///
    /// Every REGISTERED handler, not only the ones this tree names. The
    /// demanded-effect walk beside this one deliberately covers only the
    /// handlers a tree can NAME, because an unreachable capability is not a
    /// demand. Correctness is the other way round: a handler whose pipeline
    /// cannot run against its own source is a defect in the host's registration
    /// whether or not today's tree happens to call it — the tree decides which
    /// handlers RUN, never which are correct.
    let private declaredQueries
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : (QueryOrigin * Fuaran.Core.DataSource * Fuaran.Compute.Transform list) list =
        services.Handlers
        |> Map.toList
        |> List.collect (fun (_, handler) ->
            handler.Stages
            |> List.choose (fun stage ->
                match stage with
                | Effect(ServerEffect.RunQuery(slot, source, pipeline)) ->
                    Some({ Handler = handler.Name; Slot = slot }, source, pipeline)
                | _ -> None))

    /// What the static query-schema walk decided about this host's queries and
    /// this tree's readers — findings, plus the two kinds of thing it declined
    /// to decide.
    ///
    /// Exposed as DATA and not only as a refusal, for the reason
    /// `Demanded.ofTree` is: a host may want to see what could not be checked
    /// (an undeclared `Ref`, a pivot, a closure-projecting grid) without being
    /// stopped by it, and a host that reads the report and starts anyway is
    /// making a different, legitimate choice from one that never looked.
    let querySchemaReport
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (tree: 'Node)
        : QuerySchemaReport =
        let readers = QuerySchema.readersOfTree services.Witness tree

        declaredQueries services
        |> List.map (fun (origin, source, pipeline) ->
            QuerySchema.checkQuery services.SourceSchemas origin source pipeline readers)
        |> QuerySchemaReport.concat

    /// This host's coverage, with its SERVER tier read off the services it was
    /// wired with and its client tier taken from the caller.
    ///
    /// The asymmetry is the honest one: read what you have, be told what you do
    /// not. The effect registry here IS this host's server-side declaration, so
    /// reading it removes the way the two could disagree. Client effects are the
    /// other half — a `Compute` stage's closure-free effects leave this
    /// placement entirely and are performed by whatever client is connected, and
    /// this session holds no registry for them. Asserting either "covered" or
    /// "uncovered" on the caller's behalf would be a claim it cannot make, so it
    /// asks — the same reason the bounded driver's `initStrict` takes coverage
    /// as an argument rather than deriving it.
    let coverageOf
        (coverage: HostCoverage)
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HostCoverage =
        coverage
        |> HostCoverage.withServer (ServerDemanded.coverageOfRegistry services.Effects)

    /// Build a session ONLY if this host can cover everything the program is able
    /// to ask for ACROSS BOTH PLACEMENTS — the tree's own demands and those of
    /// every handler the tree can name — AND its own queries can satisfy what
    /// the tree reads. Both checked BEFORE any event runs.
    ///
    /// The two halves ask genuinely different questions, which is why they are
    /// two and why their findings stay apart. Coverage asks what the program can
    /// DEMAND and whether this host offers it; the schema check asks whether
    /// what the host will PRODUCE fits what the tree will READ — a question that
    /// had no pre-execution answer at all, only a deliberately thin runtime
    /// error after the fact.
    ///
    /// **Opt-in, and `init` remains the default**, for the reason the other two
    /// placements' strict paths record: the standing posture is that an
    /// uncoverable demand is refused where it is made and recorded there, which
    /// keeps a program that is mostly serviceable serviceable. A host that would
    /// rather not start at all reaches for this — and at THIS placement the
    /// argument for reaching is strongest, since a handler mutates durable state
    /// and the demand being refused is the host's own registration rather than
    /// anything the tree chose.
    ///
    /// `Error` carries EVERY finding from both halves, never the first: a host
    /// correcting its registration wants the whole list, and stopping early
    /// makes that an iterative guessing game.
    let initStrict
        (coverage: HostCoverage)
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (store: 'Store)
        (tree: 'Node)
        : Result<ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>, ServerStrictFinding list> =
        // With the registry, so an effect stage's declared quantities reach the
        // ceilings (Phase 2438, D58).
        let projection =
            ServerDemanded.ofTreeHandlersAndRegistry services.Witness services.Effects services.Handlers tree

        let findings =
            (Demanded.checkProjection (coverageOf coverage services) projection
             |> List.map ServerStrictFinding.Coverage)
            @ ((querySchemaReport services tree).Findings
               |> List.map ServerStrictFinding.QuerySchema)

        match findings with
        | [] -> Ok(init services store tree)
        | _ -> Error findings

    let inert
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> =
        { Resolved = session.Resolved
          Ops = []
          Patches = []
          Notifications = []
          Performed = []
          ClientEffects = []
          Committed = true
          Rejected = None
          Diagnostics = [] }

    let rejected
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (reject: ServerReject<'Reject>)
        : ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> =
        { inert session with
            Rejected = Some reject }

    /// Commit a completed interpretation: re-resolve the (possibly edited) base
    /// tree, diff against the previous resolved tree, hand the ops to the sink,
    /// and report.
    ///
    /// The cost is re-priced because `ApplyOps` can change the tree, and the
    /// over-budget case is handled exactly as `init` handles it — the session is
    /// carried unresolved and the NEXT event is refused, rather than a mutation
    /// that already succeeded being un-done by a budget check that ran too late.
    let private commit
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (tree: 'Node)
        (store: 'Store)
        (outcome: HandlerOutcome<'Node, 'Store, 'Op, 'Effect>)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> * ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> =
        let budget = session.Services.Budget.MaxNodes

        let cost =
            if LanguagePrimitives.PhysicalEquality tree session.BaseTree then
                session.NodeCount
            else
                Budget.treeCost session.Services.Witness budget tree

        let resolved =
            if cost > budget then
                tree
            else
                Resolve.resolveTree session.Services.Witness store tree

        let ops = session.Services.Witness.State.Diff session.Resolved resolved
        session.Services.OnApply ops

        { session with
            BaseTree = tree
            Store = store
            Resolved = resolved
            NodeCount = cost },
        { Resolved = resolved
          Ops = ops
          Patches = outcome.Patches
          Notifications = outcome.Notifications
          Performed = outcome.Performed
          ClientEffects = outcome.ClientEffects
          Committed = outcome.Committed
          Rejected = None
          Diagnostics = outcome.Diagnostics }

    /// This placement's answer to a call action the shared fold recognised
    /// (DECISIONS.md D7) — the whole of what makes the server-logic placement
    /// different from the other two, and the only thing it adds to the algebra.
    ///
    /// It always answers, never declines. Declining is what a placement with no
    /// registry does, and this one HAS a registry: an endpoint it does not hold
    /// is a fact about this host, reported as `HandlerUnregistered` rather than
    /// as the shared fold's "no form on this path", because those say different
    /// things to whoever is debugging an emission.
    ///
    /// **Public, and the seam a second interpreter plugs into.** The loop below
    /// takes the arm as an argument rather than building one, so an interpreter
    /// with a different discipline — deterministic replay over a journal, say —
    /// reaches the placement without reproducing the validate / budget / fold /
    /// re-resolve sequence beside it. A second copy of that sequence would be a
    /// second placement wearing this one's name, which is the thing the whole
    /// arrangement exists to avoid.
    let rec directArm
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        armWith
            (fun nodeId handler store ->
                Handler.runWith
                    services.Witness
                    (ServerServices.effects services)
                    services.OpPerformance
                    services.Sources
                    nodeId
                    handler
                    store)
            services

    /// `directArm` over the way a handler is run: the plain run, the run
    /// checked at its phase boundary (Phase 2970), or the durable
    /// interpreter's journalled run, checked or not (Phase 3018).
    and internal armWith
        (runHandler:
            string -> Handler<'Action, 'Op> -> ServerStore<'Node, 'Store> -> HandlerOutcome<'Node, 'Store, 'Op, 'Effect>)
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        { ReadExtent = ExtentReader.live
          Answer =
            fun nodeId endpoint bindings tally ->
                match Map.tryFind endpoint services.Handlers with
                | None ->
                    // Inert, and diagnosed. The endpoint itself is not repeated
                    // back: it is the one string in this subsystem that comes
                    // off the wire.
                    Some
                        { Store = bindings
                          Effects = []
                          Diagnostics = []
                          Placement =
                            { tally with
                                Diagnostics = tally.Diagnostics @ [ ServerDiagnostic.HandlerUnregistered ] } }
                | Some handler ->
                    let outcome =
                        runHandler
                            nodeId
                            handler
                            { Tree = tally.Tree
                              Bindings = bindings }

                    Some
                        { Store = outcome.Store.Bindings
                          Effects = outcome.ClientEffects
                          // The handler's diagnostics ride the tally rather than
                          // the fold's channel: they are `ServerDiagnostic`s,
                          // and a `Compute` stage's bounded ones are already
                          // wrapped among them in stage order.
                          Diagnostics = []
                          Placement =
                            { Tree = outcome.Store.Tree
                              // A handler is the atomicity unit, so one that
                              // halted rolled itself back and the fold carries
                              // on. What the EVENT reports is whether every
                              // handler it reached committed.
                              Committed = tally.Committed && outcome.Committed
                              Performed = tally.Performed @ outcome.Performed
                              Patches = tally.Patches @ outcome.Patches
                              Notifications = tally.Notifications @ outcome.Notifications
                              Flow = tally.Flow @ outcome.Flow
                              Receipts = tally.Receipts @ outcome.Receipts
                              Findings = tally.Findings @ outcome.Findings
                              Diagnostics = tally.Diagnostics @ outcome.Diagnostics } } }

    /// Run one ALREADY-CHOSEN action through this placement's loop, with a
    /// supplied handler-effect arm: the G2 budget, the shared fold, the
    /// handler's commit, re-resolution and the diff. Where the transport's own
    /// step hands over once its gate has admitted an event (K8).
    ///
    /// `directArm session.Services` is the plain arm; the durable placement
    /// supplies its own, journaled one. Everything else about the step is
    /// identical, and the difference lives in the arm rather than in a second
    /// copy of this function.
    let rec dispatchWith
        (arm: HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>>)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (nodeId: string)
        (action: 'Action)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> * ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> =
        let session', output, _ = dispatchAt (fun _ -> None) arm session nodeId action

        session', output

    /// `dispatchWith` with a check on the store the event's fold left, asked
    /// BEFORE the commit re-resolves, diffs and hands the ops to the sink
    /// (Phase 2970): `None` holds; `Some(store, breaches)` rolls the event's
    /// bindings back to `store` with no client effect, and the step reports
    /// itself uncommitted. `dispatchWith` asks nothing.
    and private dispatchAt
        (check: 'Store -> ('Store * InvariantBreach list) option)
        (arm: HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>>)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (nodeId: string)
        (action: 'Action)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
          ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> *
          InvariantBreach list
        =
        let budget = session.Services.Budget
        let cost = Budget.actionCascadeCost session.Services.Witness action

        if cost > budget.MaxActions then
            session,
            rejected
                session
                (BudgetExceeded(sprintf "action cascade cost %d exceeds MaxActions %d" cost budget.MaxActions)),
            []
        elif session.NodeCount > budget.MaxNodes then
            session,
            rejected
                session
                (BudgetExceeded(sprintf "tree cost %d exceeds MaxNodes %d" session.NodeCount budget.MaxNodes)),
            []
        else
            let run, tally =
                BoundedActions.run
                    session.Services.Witness
                    arm
                    nodeId
                    action
                    session.Store
                    (HandlerTally.start session.BaseTree)

            let bounded, breaches =
                match check run.Store with
                | None -> run, []
                | Some(lastChecked, breaches) ->
                    { run with
                        Store = lastChecked
                        Effects = [] },
                    breaches

            let outcome =
                { Store =
                    { Tree = tally.Tree
                      Bindings = bounded.Store }
                  Committed = tally.Committed && List.isEmpty breaches
                  Performed = tally.Performed
                  Patches = tally.Patches
                  Notifications = tally.Notifications
                  ClientEffects = bounded.Effects
                  Diagnostics = (bounded.Diagnostics |> List.map ServerDiagnostic.Bounded) @ tally.Diagnostics
                  Flow = tally.Flow
                  Receipts = tally.Receipts
                  Findings = tally.Findings }

            let session', output = commit session tally.Tree bounded.Store outcome
            session', output, breaches

    /// `dispatchWith` at the plain handler arm.
    let dispatch
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (nodeId: string)
        (action: 'Action)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> * ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> =
        dispatchWith (directArm session.Services) session nodeId action

    // ─── Declared invariants at the session (Phase 2970, DECISIONS.md D85, D90) ──

    /// `init`, refused when the program's declared invariants do not hold of
    /// the initial state (D85 §6): every invariant, both forms, against the
    /// tree and the store the session would start from. Nothing has run, so
    /// there is nothing to roll back; the refusal names every breach. The
    /// declaration itself is the host's to validate first
    /// (`Invariants.validate`).
    let initChecked
        (invariants: Invariant<'Expr, 'Op> list)
        (services: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (store: 'Store)
        (tree: 'Node)
        : Result<ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>, InvariantBreach list> =
        match Invariants.breaches services.Witness invariants tree store with
        | [] -> Ok(init services store tree)
        | breaches -> Error breaches

    /// `dispatch`, with the program's declared invariants checked at the
    /// boundary of every unit the event reaches (D85 §4, §6): each handler an
    /// answered call runs is checked at its own phase boundary
    /// (`Handler.runWithChecked`), so a handler that would breach performs
    /// nothing and rolls itself back while the fold carries on, as a halted
    /// handler does; and the store the event's fold leaves is checked, store
    /// form, before the commit. A breach there rolls the event back to the
    /// LAST CHECKED STATE: the entry store when no handler committed during the
    /// event, otherwise the bindings the last committed handler left, which its
    /// own check accepted — never past a handler that committed (D7, D8). The
    /// step then reports itself uncommitted and emits no client effect; what
    /// the committed handlers did stands.
    ///
    /// Beside the step, every breach, by unit, in the order they happened:
    /// `(Some handler, breaches)` for a handler, by its registered name, and
    /// `(None, breaches)` for the event's own run. `ServerStepOutput` does not
    /// move.
    let rec dispatchChecked
        (invariants: Invariant<'Expr, 'Op> list)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (nodeId: string)
        (action: 'Action)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
          ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> *
          (string option * InvariantBreach list) list
        =
        let services = session.Services

        dispatchCheckedVia
            (Handler.runWithChecked
                services.Witness
                invariants
                (ServerServices.effects services)
                services.OpPerformance
                services.Sources)
            invariants
            session
            nodeId
            action

    /// `dispatchChecked` over the way each handler is run and checked at its
    /// own phase boundary (Phase 3018): the plain checked handler run above,
    /// or the durable interpreter's (`Durable.stepViaChecked`). The event's
    /// own check, its rollback to the last checked state and the breach
    /// record are this function's, whichever run answers the handlers.
    and internal dispatchCheckedVia
        (runChecked:
            string
                -> Handler<'Action, 'Op>
                -> ServerStore<'Node, 'Store>
                -> HandlerOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list)
        (invariants: Invariant<'Expr, 'Op> list)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (nodeId: string)
        (action: 'Action)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
          ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> *
          (string option * InvariantBreach list) list
        =
        let services = session.Services
        // The last checked state, and the breaches by unit, as the event's
        // handlers move them. Local to this one step.
        let mutable lastChecked = session.Store
        let recorded = ResizeArray<string option * InvariantBreach list>()

        let arm =
            armWith
                (fun nodeId handler store ->
                    let outcome, breaches = runChecked nodeId handler store

                    if not (List.isEmpty breaches) then
                        recorded.Add(Some handler.Name, breaches)

                    if outcome.Committed then
                        lastChecked <- outcome.Store.Bindings

                    outcome)
                services

        let check (store: 'Store) =
            match Invariants.storeBreaches (DispatchPosition.fold services.Witness.Dispatch).Expr invariants store with
            | [] -> None
            | breaches -> Some(lastChecked, breaches)

        let session', output, breaches = dispatchAt check arm session nodeId action

        if not (List.isEmpty breaches) then
            recorded.Add(None, breaches)

        session', output, List.ofSeq recorded
