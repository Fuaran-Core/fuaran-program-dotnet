namespace Fuaran.Program.Server

open Fuaran.Program.Bounded

// ============================================================================
//  The demanded projection's SERVER tier — what a handler registration can ever
//  ask of this host, answered once, before any event runs.
//
//  The client tier beside this (`Demanded.ofTree`) answers the same question of
//  a program tree, and it is exact there because a decoded tree carries no code.
//  It is exact HERE for a different and stronger reason: a handler is
//  host-registered data whose stage list is fixed before any untrusted tree
//  arrives, so the walk is not inferring a capability envelope — it is reading
//  one the host already wrote down.
//
//  ── What contributes, and what deliberately does not ────────────────────────
//  A handler's stages are of two kinds and each contributes to the tier it
//  belongs to:
//
//    Effect e    the SERVER tier. Its discriminator, the capability the gate
//                will be asked about, the host function it names, the channels
//                it reaches, and the state namespace a landing slot writes.
//
//    Compute a   the CLIENT tier, unchanged. The shared fold runs it and its
//                closure-free effects travel out to the connected client, so
//                what it demands is what the same action demands at any
//                placement — read through `Demanded.ofAction` rather than by
//                matching an action here, which is what keeps this package free
//                of a second evaluator (DECISIONS.md D1/D7, and a test greps
//                for it).
//
//  Two things a reader might expect are absent, and both for the reason
//  DECISIONS.md D9 gives for dropping the tree-declared result target — a demand
//  no host will ever be asked to cover is a false demand, and reporting it makes
//  the whole check less believable:
//
//    A CALL ACTION INSIDE A COMPUTE STAGE. It runs against the inert arm and is
//    the documented no-op (D7's one deliberate boundary), so it reaches no host
//    and names no endpoint anyone must serve. Its channel is stripped.
//
//    A QUERY'S LANDING SLOT. A query lands its table in the session's own query
//    results, which is state this placement already owns — not something asked
//    of anyone. The SOURCE it reads is the demand, and that is projected.
//
//  ── Quantities are priced per event, through the calls ──────────────────────
//  An effect stage spends what the REGISTRY declares one performance of its
//  capability spends (Phase 2438, D58), and a compute stage what its leaves
//  declare (D54). The document's quantities are priced per EVENT: one event
//  runs one action, and each call in it runs the handler it names once per
//  execution, so `Budget.quantityCostThrough` prices a call as that handler's
//  stages and a repeat over the call multiplies them.
//
//  ── Reachability is one hop, and that is structural ─────────────────────────
//  Only handlers a tree can actually name contribute. Resolution stops there:
//  a stage's call action is inert, so no handler can reach another, and the walk
//  needs no cycle guard because there is no cycle to guard against — the same
//  fact that keeps the domain total (D2).
//
//  An endpoint with NO registered handler contributes nothing and produces no
//  finding. At dispatch that case is `ServerDiagnostic.HandlerUnregistered`,
//  which deliberately does not repeat the endpoint back: it is the one string in
//  this subsystem that comes off the wire. A pre-execution finding naming it
//  would put exactly that string into a host's logs, which is the leak the whole
//  projection is shaped to avoid — so the silence here is the same rule, not an
//  omission.
//
//  FORWARD-COUPLING: a new `ServerEffect` arm extends the match below, and the
//  compiler says so. Which tables a pipeline step reads besides its input is
//  the evaluator package's reading (`Transform.sourcesOf`, total over its steps
//  with no catch-all), which `ServerArgumentPolicy.refsOfTransform` reads and
//  this file reads through it rather than duplicating, so a new source-bearing
//  step is reported the day the package admits it (fuaran#2878).
// ============================================================================

module ServerDemanded =

    /// A server tier demanding nothing.
    let private noDemand: ServerDemand =
        { Effects = []
          Capabilities = []
          Functions = []
          Channels = []
          Reach = []
          // The replay posture is joined AFTER this walk, by the placement's
          // replay module, and every projection this file produces therefore
          // carries an empty one. The derivation it needs sits above the wire
          // codec in compile order and the walk sits below it, which is a real
          // constraint rather than an inconvenience: it keeps this file's job
          // "what does this ask of a host" and leaves "may this be re-run"
          // where the enforcement is.
          Replay = []
          // The undo posture (Phase 1977) is joined after this walk on exactly
          // the replay posture's terms, by `Undo.withPostures`.
          Undo = []
          // The declared argument policy is joined AFTER this walk too, and for
          // a different reason from the replay posture's: it is not a fact about
          // the handlers at all. It is what the HOST wrote down, so it enters
          // the document from the registry rather than from the registration —
          // see `withConstraints`.
          Constraints = [] }

    /// The projection a server walk starts from: nothing demanded, but a server
    /// tier PRESENT. Seeding with it is what makes "a walk ran and found
    /// nothing" a different document from "no walk ran" — see the field's note
    /// on `DemandedProjection.Server`.
    let private seed: DemandedProjection =
        { Demanded.empty with
            Server = Some noDemand }

    /// A projection carrying only this server tier.
    let private tier (demand: ServerDemand) : DemandedProjection = { seed with Server = Some demand }

    /// The by-reference source names a query reads — the source itself and every
    /// pipeline stage that takes a second one.
    ///
    /// Read through the ARGUMENT POLICY's own extraction rather than a second
    /// walk beside it. The two questions are the same question: a name that
    /// reaches the host's source resolver is what this projection reports and
    /// what an allow-list bounds, so a demanded source and a checked one cannot
    /// be two enumerations of one vocabulary. The no-wildcard forward coupling
    /// this file used to carry moved with the function; its note is there.
    let private refsOfQuery (source: Fuaran.Core.DataSource) (pipeline: Fuaran.Compute.Transform list) : string list =
        ServerArgumentPolicy.refsOfSource source
        @ (pipeline |> List.collect ServerArgumentPolicy.refsOfTransform)

    /// What one server effect demands.
    ///
    /// Every NAME here is read off the effect value itself, through the same two
    /// functions the interpreter and the gate use — `ServerEffect.kind` for the
    /// discriminator, `ServerEffect.capability` for what the gate is asked. Not
    /// one string literal, which is the 892 discipline applied to a second
    /// vocabulary: a demanded capability and a gated one cannot be two spellings
    /// of an intention, because they are one call to one function.
    let private ofEffect (state: StateWitness<'Node, 'Op>) (effect: ServerEffect<'Op>) : DemandedProjection =
        let kind = ServerEffect.kind effect
        let capability = ServerEffect.capability effect

        match effect with
        | ServerEffect.HostCall(fn, _, into) ->
            // The one arm needing a PERFORMER as well as a permission, so the
            // one whose demand is a registration key paired with a capability.
            // Its landing slot is a write into the shared binding store, so it
            // lands in the CLIENT tier's namespaces beside the fold's own
            // writes — the same store, therefore the same list.
            { tier
                  { noDemand with
                      Effects = [ kind ]
                      Functions =
                          [ { Function = fn
                              Capability = capability } ] } with
                StateNamespaces =
                    into
                    |> Option.toList
                    |> List.map (fun key ->
                        { Namespace = Demanded.namespaceOf key
                          Written = true
                          Read = false }) }

        | ServerEffect.RunQuery(_, source, pipeline) ->
            // The demand is every by-reference source the query reads — the
            // names the host's source resolver will be handed. Its landing slot
            // is not one; see the header.
            tier
                { noDemand with
                    Effects = [ kind ]
                    Capabilities = [ capability ]
                    Channels =
                        refsOfQuery source pipeline
                        |> List.map (fun name -> { Channel = kind; Name = name }) }

        | ServerEffect.Notify(channel, _) ->
            tier
                { noDemand with
                    Effects = [ kind ]
                    Capabilities = [ capability ]
                    Channels = [ { Channel = kind; Name = channel } ] }

        // A finding (Phase 2195, D45) demands the capability and its two
        // TOKENS, as reach: the code and the severity the handler can report,
        // read through the argument policy's own extraction — the pairs an
        // allow-list on `Report` binds — so "this handler reports findings,
        // with these codes" is in the document, and the host's declared
        // vocabulary joins it as the capability's constraints
        // (`withConstraints`). The message is payload and is not demanded.
        | ServerEffect.Report _ ->
            tier
                { noDemand with
                    Effects = [ kind ]
                    Capabilities = [ capability ]
                    Reach =
                        ServerArgumentPolicy.arguments state effect
                        |> List.map (fun (argument, name) ->
                            { Capability = capability
                              Argument = argument
                              Name = name }) }

        // The two op-carrying arms demand the capability AND what their ops
        // REACH (Phase 1967): every named argument of every op, read through
        // the argument policy's own extraction — the same `(argument, name)`
        // pairs an allow-list on this capability binds — so the document and
        // the enforcement cannot be two enumerations of one reach. Before the
        // op witness could say, this arm reported the discriminator and
        // nothing else, and a handler that wrote files and pushed a branch
        // projected as the word `ApplyOps`. An op-channel GUARD (Phase 1974)
        // contributes its reach here exactly as an edit does — the names it
        // reads (a pack, a source) — because the policy binds it on the same
        // terms: a guard is an op the handler carries, and an allow-list on
        // the arm decides which guards a handler may name as surely as which
        // edits.
        // A store-bound `Each` beneath them (Phase 1991, D36) demands the
        // ITERATION as well: the state collection it reads at run time, by
        // name, and its ceiling — the operator's fourth condition, so the
        // signed envelope reads "iterates this collection, at most N".
        | ServerEffect.ApplyOps ops
        | ServerEffect.EmitPatch ops ->
            { tier
                  { noDemand with
                      Effects = [ kind ]
                      Capabilities = [ capability ]
                      Reach =
                          ops
                          |> List.collect (ServerArgumentPolicy.reachOfOp state)
                          |> List.map (fun (argument, name) ->
                              { Capability = capability
                                Argument = argument
                                Name = name }) } with
                Iterations = StateWitness.iterations state ops
                // A `Let` beneath them (Phase 2186, D42) demands the VALUE as
                // well: the state value it resolves at run time, by name, and
                // the targets its body writes with the value standing.
                Values = StateWitness.values state ops }

    /// What one performance of an effect spends, as the host declared it for
    /// the effect's capability (Phase 2438, D58): each declaration at its
    /// amount, a negative one as nothing (D54). `spends` answers a capability's
    /// declarations — the registry's, or nothing where no registry was asked.
    let private quantitiesOfEffect
        (spends: string -> QuantityDeclaration list)
        (effect: ServerEffect<'Op>)
        : QuantityDemand list =
        spends (ServerEffect.capability effect)
        |> List.map (fun q ->
            { Name = q.Name
              Unit = q.Unit
              WorstCase = max q.Amount 0 })

    /// What one stage demands. An effect stage spends what its capability
    /// declares one performance spends (Phase 2438, D58); a compute stage
    /// spends what its action's leaves declare (D54). A handler's stages run
    /// one after another, so `ofHandler`'s union SUMS them.
    let private ofStage
        (spends: string -> QuantityDeclaration list)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (stage: HandlerStage<'Action, 'Op>)
        : DemandedProjection =
        match stage with
        | Effect effect ->
            { ofEffect witness.State effect with
                Quantities = quantitiesOfEffect spends effect }
        | Compute action ->
            let projection = Demanded.ofAction witness action

            { projection with
                // The inert call channel, stripped — see the header.
                HostCalls = projection.HostCalls |> List.filter (fun c -> c.Channel <> Demanded.CallChannel)
                Server = Some noDemand }

    /// `ofHandler`, with each effect stage spending what `spends` declares for
    /// its capability.
    let private ofHandlerSpending
        (spends: string -> QuantityDeclaration list)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : DemandedProjection =
        Demanded.union (seed :: (handler.Stages |> List.map (ofStage spends witness)))

    /// No capability's declarations: the walks below that take no registry.
    let private spendsNothing (_: string) : QuantityDeclaration list = []

    /// What one handler can ever ask for, across both tiers. Runs under every
    /// composition (Phase 1974): an effect stage reads the STATE axis (an op's
    /// reach), and only a compute stage — which a composition with no dispatch
    /// axis cannot hold — reads the dispatch axis. Its effect stages spend no
    /// quantity here: what a performance spends is the registry's declaration
    /// (D58), and this walk takes none.
    let ofHandler
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handler: Handler<'Action, 'Op>)
        : DemandedProjection =
        ofHandlerSpending spendsNothing witness handler

    /// What a set of handlers can ever ask for, as one document.
    let ofHandlers
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (handlers: Handler<'Action, 'Op> seq)
        : DemandedProjection =
        Demanded.union (seed :: (handlers |> Seq.map (ofHandler witness) |> List.ofSeq))

    /// The registered handlers a tree can actually NAME.
    ///
    /// One hop, and structurally so — see the header. Exposed because the replay
    /// posture is joined onto this document by a later module and must be joined
    /// for exactly the same handler set: two reachability rules would be two
    /// answers to "which handlers is this document about", and the projection
    /// would then describe a set nobody computed.
    let reachable
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        : Handler<'Action, 'Op> list =
        Demanded.calledEndpoints (Demanded.ofTree witness root)
        |> List.choose (fun endpoint -> Map.tryFind endpoint handlers)

    /// A handler's stages as the quantity walk reads them, for one (name, unit):
    /// a compute stage is walked; an effect stage spends what its capability
    /// declares under the pair (`Budget.CalledStage`, D58). An endpoint naming
    /// no handler has no stages, so a call to it spends nothing, as the inert
    /// arm runs nothing.
    let private calledStages
        (spends: string -> QuantityDeclaration list)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (name: string)
        (unit: Fuaran.Core.UnitOfMeasure)
        (endpoint: string)
        : CalledStage<'Action> list =
        match Map.tryFind endpoint handlers with
        | None -> []
        | Some handler ->
            handler.Stages
            |> List.map (fun stage ->
                match stage with
                | Compute action -> CalledStage.Walked action
                | Effect effect ->
                    quantitiesOfEffect spends effect
                    |> List.filter (fun q -> q.Name = name && q.Unit = unit)
                    |> List.fold (fun acc q -> Budget.satAdd acc q.WorstCase) 0
                    |> CalledStage.Spent)

    /// Every handler action a tree holds, over the whole traversal surface —
    /// the actions `Demanded.ofTree` reads, one per event a node answers.
    let rec private actionsOf (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>) (node: 'Node) =
        (witness.Dispatch.Handlers node |> List.map snd)
        @ (witness.Walk.Traverse node |> List.collect (actionsOf witness))

    /// The tree and the handlers it names, as one document, every effect stage
    /// spending what `spends` declares.
    ///
    /// The QUANTITIES are priced per EVENT, with each call priced through the
    /// handler it reaches (Phase 2438, D58): one event runs one action, and a
    /// call in it runs the handler once per execution, so the worst case of a
    /// pair is the MAX over the tree's actions of `Budget.quantityCostThrough`.
    /// A repeat over a call multiplies the handler's spend; a handler no action
    /// calls spends nothing. Summing each reachable handler once, which the
    /// document did before, was not a bound for a tree that calls a handler
    /// inside a repeat.
    let private ofTreeAndHandlersSpending
        (spends: string -> QuantityDeclaration list)
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        : DemandedProjection =
        let tree = Demanded.ofTree witness root

        let reached =
            reachable witness handlers root |> List.map (ofHandlerSpending spends witness)

        let actions = actionsOf witness root

        let quantities =
            tree :: reached
            |> List.collect (fun p -> p.Quantities |> List.map (fun q -> q.Name, q.Unit))
            |> List.distinct
            |> List.map (fun (name, unit) ->
                { Name = name
                  Unit = unit
                  WorstCase =
                    actions
                    |> List.fold
                        (fun dearest action ->
                            max
                                dearest
                                (Budget.quantityCostThrough
                                    witness
                                    (calledStages spends handlers name unit)
                                    name
                                    unit
                                    action))
                        0 })

        let unpriced (projection: DemandedProjection) = { projection with Quantities = [] }

        Demanded.union (
            { Demanded.empty with
                Quantities = quantities }
            :: unpriced tree
            :: seed
            :: (reached |> List.map unpriced)
        )

    /// **The one call**: what a program tree and the handler registration behind
    /// it can ever ask for, across both placements, as a single document.
    ///
    /// The tree's own demands and the demands of every handler it can NAME,
    /// unioned — so the answer is about this program on this host, not about
    /// either in isolation. A registered handler no tree reaches contributes
    /// nothing: it is a capability the host holds, not one this program can
    /// exercise. Its effect stages spend no quantity here (the declaration is
    /// the registry's — `ofTreeHandlersAndRegistry`); its compute stages' do,
    /// priced per event through the calls that reach them.
    let ofTreeAndHandlers
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        : DemandedProjection =
        ofTreeAndHandlersSpending spendsNothing witness handlers root

    /// A server host's coverage, read off the effect registry it was wired with
    /// rather than declared a second time.
    ///
    /// The registry ALREADY is that declaration — registered performers are the
    /// vocabulary, its gate is the policy — so reading it removes the way the
    /// two could disagree, and a pre-execution verdict and a dispatch-time one
    /// are computed from exactly the same two facts.
    ///
    /// The channel surface stays UNDECLARED. A host's notification channels and
    /// data sources reach it through functions, not through an enumeration, so
    /// there is nothing here to read; asserting a surface the host never stated
    /// would be this function inventing a declaration. A host that can enumerate
    /// its channels says so with `ServerCoverage.withChannels`.
    let coverageOfRegistry (registry: ServerEffectRegistry) : ServerCoverage =
        ServerCoverage.nothing
        |> ServerCoverage.withFunctions (ServerEffectRegistry.registered registry)
        |> ServerCoverage.withGate registry.Gate

    // ─── the declared argument policy, joined onto the document ──────────────

    /// The capabilities a server tier demands, across both halves of the split:
    /// the arms whose capability IS their discriminator, and the host functions,
    /// whose capability is namespaced per function.
    ///
    /// Read off the tier rather than re-walked, so the policy joined on is the
    /// policy for exactly the capabilities this document reports — a clause for
    /// something these handlers cannot reach would be the host's whole registry
    /// leaking into a document about one program.
    ///
    /// Public because it is the ONE definition of "what this document claims the
    /// program may ask for", and a second consumer now reads it: the denial
    /// detector classifies a refusal as inside or outside the envelope against
    /// exactly this set. Two enumerations of that vocabulary would let a
    /// capability be demanded by the document and unknown to the detector, which
    /// is the disagreement the whole join above exists to rule out.
    let demandedCapabilities (server: ServerDemand) : string list =
        (server.Capabilities @ (server.Functions |> List.map _.Capability))
        |> List.distinct
        |> List.sort

    /// Join a registry's declared argument policy onto a projection's server
    /// tier — the clauses for the capabilities that tier demands, and no others.
    ///
    /// A projection with NO server tier is returned unchanged, on exactly the
    /// reasoning the replay join gives: `None` means no server walk was
    /// performed, and attaching a host's policy would turn "not asked" into
    /// "asked". Use `ofTreeHandlersAndRegistry` below, which walks and joins
    /// together and so cannot reach that state.
    ///
    /// A capability the registry does not constrain contributes NOTHING — not an
    /// empty clause list. The document then says "unconstrained" by silence,
    /// which is the same thing the registry says by absence, rather than by an
    /// empty record a reader would have to know how to interpret.
    ///
    /// Every clause is carried as the host declared it, whatever its kind: a
    /// deny-list beside an allow-list on one argument (Phase 1975) reaches the
    /// document as two clauses, so a deployer reads the lock and the writable
    /// set the gate enforces rather than one list computed from them.
    let withConstraints (registry: ServerEffectRegistry) (projection: DemandedProjection) : DemandedProjection =
        match projection.Server with
        | None -> projection
        | Some server ->
            let declared =
                demandedCapabilities server
                |> List.choose (fun capability ->
                    match ServerEffectRegistry.constraintsFor capability registry with
                    | [] -> None
                    | clauses ->
                        Some
                            { Capability = capability
                              Clauses = clauses })

            Demanded.withServer
                { server with
                    Constraints = server.Constraints @ declared }
                projection

    /// **The one call for a constrained host**: the two-tier document for a tree
    /// and the handler registration behind it, with the registry's declared
    /// argument policy joined on.
    ///
    /// Separate from `ofTreeAndHandlers` rather than replacing it, because the
    /// two answer different questions and a host that wired no policy should not
    /// have to pass a registry to ask the first. It composes on the outside,
    /// which is what lets the replay join compose with it in either order — both
    /// write disjoint members of the same tier.
    ///
    /// The registry's declared QUANTITIES price every effect stage here (Phase
    /// 2438, D58), so the document carries money, egress and heater-minutes
    /// spent through effects beside what the leaves spend, and a host's
    /// ceiling refuses an over-ceiling program before its first stage. This is
    /// the walk `ServerSession.initStrict` checks.
    let ofTreeHandlersAndRegistry
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (registry: ServerEffectRegistry)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        : DemandedProjection =
        ofTreeAndHandlersSpending
            (fun capability -> ServerEffectRegistry.quantitiesFor capability registry)
            witness
            handlers
            root
        |> withConstraints registry

    // ─── the signed envelope, at this placement ──────────────────────────────

    /// Sign a tree paired with the two-tier document — the tree's own demands
    /// and those of every handler it can name — through a host-supplied sink.
    /// `SignedEnvelope.sign` with THIS placement's walk, so the signed envelope
    /// carries a server tier and a verifier using the same walk recomputes it.
    /// `binding` is the audience and interval the signer vouches for, or `None`
    /// for an unbound pair (Phase 2905).
    let sign
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (sink: Fuaran.Core.IAttestationSink)
        (binding: EnvelopeBinding option)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        : Result<SignedEnvelope, SignRefusal> =
        SignedEnvelope.sign witness.State sink binding (ofTreeAndHandlers witness handlers) root

    /// Verify a signed two-tier pair by recomputation against THIS registration.
    ///
    /// The handler map is part of what is recomputed: a registration that has
    /// gained a stage since the envelope was signed presents as drift with the
    /// excess in the server tier, exactly as a tree that gained an effect
    /// presents in the client tier. And a tree that names no handler still walks
    /// an EMPTY tier here, so a record signed at this placement and verified
    /// through the client-tier walk alone reports that tier as shortfall — the
    /// `None`-versus-empty distinction survives, rather than collapsing.
    ///
    /// `check` is what this host asks of the binding — neither check, or the
    /// audience it is and its own clock reading (Phase 2905) — judged exactly
    /// as `SignedEnvelope.verify` judges it.
    let verify
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (crypto: ClaimVerifier<'Key>)
        (key: 'Key option)
        (check: BindingCheck)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        (signed: SignedEnvelope)
        : Async<Result<VerifiedEnvelope, VerifyRefusal>> =
        SignedEnvelope.verify witness.State crypto key check (ofTreeAndHandlers witness handlers) root signed

    /// Sign a tree paired with the two-tier document AND the host's declared
    /// argument policy. `sign` with `ofTreeHandlersAndRegistry` as its walk.
    ///
    /// What this buys over `sign` is the half the phase that added it exists
    /// for: the signed record says "HTTP to api.example.com, ≤ 64 KB" where the
    /// unconstrained one says "HTTP", so a deployer decides on the bound rather
    /// than on the capability's name.
    let signWithRegistry
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (sink: Fuaran.Core.IAttestationSink)
        (binding: EnvelopeBinding option)
        (registry: ServerEffectRegistry)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        : Result<SignedEnvelope, SignRefusal> =
        SignedEnvelope.sign witness.State sink binding (ofTreeHandlersAndRegistry witness registry handlers) root

    /// Verify a signed record by recomputation against THIS registration and
    /// THIS registry.
    ///
    /// **The policy is part of what is recomputed, which is the point.** A host
    /// that has RELAXED a bound since the record was signed — widened an
    /// allow-list, shortened a deny-list, raised a ceiling, dropped a clause —
    /// presents as drift with
    /// the signed policy and the recomputed one both enumerated, exactly as a
    /// registration that gained a stage does. Signing the demand without the
    /// policy would have left the bound attestable and unverifiable: a verifier
    /// could read what the host once claimed and could not tell whether it still
    /// held.
    ///
    /// Verifying a policy-bearing record through `verify` (no registry) reports
    /// the whole clause set as shortfall rather than silently ignoring it, on the
    /// same terms the `None`-versus-empty tier distinction survives — so the two
    /// calls cannot be confused for one another by accident.
    let verifyWithRegistry
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (crypto: ClaimVerifier<'Key>)
        (key: 'Key option)
        (check: BindingCheck)
        (registry: ServerEffectRegistry)
        (handlers: Map<string, Handler<'Action, 'Op>>)
        (root: 'Node)
        (signed: SignedEnvelope)
        : Async<Result<VerifiedEnvelope, VerifyRefusal>> =
        SignedEnvelope.verify
            witness.State
            crypto
            key
            check
            (ofTreeHandlersAndRegistry witness registry handlers)
            root
            signed
