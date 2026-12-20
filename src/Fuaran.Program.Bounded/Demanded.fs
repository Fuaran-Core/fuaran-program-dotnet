namespace Fuaran.Program.Bounded

open Fuaran.Core

// ============================================================================
//  The demanded-effect projection, and the host-coverage validator over it.
//
//  The interpreter beside this file refuses a capability the host does not
//  offer AT DISPATCH TIME, one effect at a time, once the program is already
//  running. That is the right place for the refusal and the wrong place for the
//  QUESTION: by then the answer arrives as a denial in a log, per event, on
//  whichever paths a session happened to take. This file asks it once, up
//  front, of the whole tree — "what can this program EVER ask for" — and
//  answers as data.
//
//  ── Why a static walk can answer that exactly ───────────────────────────────
//  Because the vocabulary is closed and the tree carries no code. The action
//  set is a closed DU; the effect set is a closed DU; and the wire cannot carry
//  a closure, so a decoded tree's handler slots hold inert placeholders. There
//  is nothing to infer and no fixpoint to reach: the walk enumerates, it does
//  not analyse. That is a property of the design decisions (DECISIONS.md D2
//  totality, D3 closed vocabularies, D4 no foreign code), not a limitation
//  worked around here.
//
//  ── What the walk reads, and what it deliberately does not ──────────────────
//  A wire-decoded tree holds exactly THREE action slots the wire preserves —
//  `Button.OnClick`, `Form.OnSubmit`, `Modal.OnDismiss`. Every other handler
//  (a `Select.OnChange`, a form field's, a tab's) is a closure slot, and the
//  decoder substitutes an inert placeholder for it. So on a DECODED tree those
//  three slots are the complete reachable action surface and this projection is
//  EXACT.
//
//  On a HAND-AUTHORED tree they are not: a real closure there may carry
//  anything, and no walk can see inside it. That case is not silently
//  mis-reported — `OpaqueHandlers` names every node that accepts events but
//  whose actions are closure-held, so a reader can tell an exact projection
//  from a lower bound. It is data rather than a finding on purpose: on the
//  decoded trees this loop exists to run, those slots are inert, so raising
//  them as coverage failures would fire on every tree carrying a `Select` and
//  the whole check would learn to be ignored.
//
//  FORWARD-COUPLING: a new wire-survivable action slot, a new `Action` arm
//  reaching a host, or a new `ClientEffect` arm extends `wireSurvivableActions`
//  / `demandsOfAction` here. The compiler catches the second and third (both
//  matches are over closed DUs with the catch-all carrying a stated reason);
//  the first is a slot addition the compiler cannot see, and is the one to
//  remember.
//
//  ── Two placements, one document ────────────────────────────────────────────
//  A tree is only half of what a session can ask for. At the SERVER placement a
//  tree's call action reaches a host-registered handler, and that handler's
//  stage list names effects, host functions and channels of its own — an
//  envelope this walk cannot see, because a handler is not in the tree.
//
//  So the document carries a second, OPTIONAL tier. The tier's SHAPES live
//  here, beside the client tier's, because a projection is a wire document and
//  a document with half its vocabulary in another package is not one. The WALK
//  that fills it does not: it reads a placement's own handler and effect
//  vocabulary, so it lives with that placement, and reaches this file only
//  through `ofAction` / `union` / `withServer`. That split is why this package
//  still knows nothing about handlers while the document describes them.
// ============================================================================

/// A host's ceiling on one named quantity (Phase 2261, D54): the most of it,
/// in the given unit, a program may spend in one run. Compared in the SAME
/// unit only — the gate converts nothing — so a ceiling in a unit the program
/// did not declare the quantity in is reported, never scaled.
type QuantityCeiling =
    { Name: string
      Unit: UnitOfMeasure
      Ceiling: int }

/// What a host offers, against which a projection is checked.
///
/// `Effects` and `Gate` mirror the two independent facts a host effect registry
/// already separates: registration is the VOCABULARY, the gate is POLICY. An
/// unregistered effect cannot run however permissive the policy, which is why
/// the two produce different findings below rather than one.
///
/// `HostCalls` and `StateNamespaces` are OPTIONAL declarations (`None` =
/// unconstrained, the default). The four host-call arms are documented no-ops
/// on the bounded path — they never reach a host at all — so refusing a tree
/// for naming one would refuse most trees for a capability nothing was going to
/// perform. A host that genuinely brokers those calls declares its surface and
/// gets the check; one that does not is not nagged about it.
/// What a SERVER host offers, against which a projection's server tier is
/// checked. The same two-fact split as `HostCoverage` above, because the server
/// placement's registry draws the same line: a performer is registered under a
/// function name (the VOCABULARY), and a gate decides per capability (the
/// POLICY). The four arms that need no performer are always available and only
/// ever meet the gate.
///
/// `Channels` is an OPTIONAL declaration (`None` = unconstrained), for the
/// reason the client tier's `HostCalls` is: a host brokering notifications and
/// named data sources through opaque functions cannot enumerate them, and
/// refusing a handler for naming one against a host that never claimed a surface
/// would be a finding nobody can act on.
///
/// `Withdrawn` (Phase 1993, D37) is the registration fact for the arms that
/// need no host function: the gate-facing capabilities whose performer this
/// host has WITHDRAWN. It is empty by default, and empty means what it meant
/// before the member existed — every such arm meets the gate alone. A
/// withdrawal is an absence, not a policy: a capability named here is reported
/// as `ServerCapabilityWithdrawn` before the gate is asked about it, however
/// the gate is written.
type ServerCoverage =
    { HostFunctions: Set<string>
      Gate: string -> bool
      Channels: Set<string> option
      Withdrawn: Set<string> }

type HostCoverage =
    {
        Effects: Set<string>
        Gate: string -> bool
        HostCalls: Set<string> option
        StateNamespaces: Set<string> option
        /// The SERVER tier's offer. `None` — the default — means this host made no
        /// server-side declaration, and NO server finding is ever produced against
        /// it. That is deliberately "unconstrained" rather than "covers nothing":
        /// most hosts have no server placement at all, and a client host checked
        /// against a document carrying a server tier should not be told it fails
        /// to offer capabilities it was never asked to have. A server host builds
        /// from `ServerCoverage.nothing`, which IS default-deny.
        Server: ServerCoverage option
        /// The OPAQUE-LEAF reason classes this host accepts running (Phase
        /// 2130, D40). Empty by default, and empty REFUSES: every opaque leaf a
        /// tree reaches is reported as `UnacceptedOpaqueLeaf` until the host
        /// names its reason class here. Default-deny on the effects' terms
        /// rather than unconstrained on the host calls', because an opaque leaf
        /// is not a call that goes nowhere on the bounded path — it is
        /// behaviour the host performs and nothing in the tree describes, and
        /// accepting that is a statement the host makes, not one it is spared.
        Opaque: Set<string>
        /// The ceilings this host holds on named quantities (Phase 2261, D54).
        /// A quantity with no ceiling here is unconstrained — a bound nobody
        /// declared is not an empty one, on the policy clauses' terms — and a
        /// ceiling on a quantity the program never spends is silent. Empty by
        /// default.
        QuantityCeilings: QuantityCeiling list
    }

/// Why a host cannot cover a program tree. Each names the demanded thing; none
/// carries a payload value.
[<RequireQualifiedAccess>]
type CoverageFinding =
    /// The tree can cause this effect and the host registered no performer for
    /// it. The capability is absent: no policy makes it reachable.
    | UnregisteredEffect of kind: string
    /// The host has a performer for this effect and its policy gate refuses it.
    /// Distinct from `UnregisteredEffect` for the same reason the runtime
    /// denial DU distinguishes them: "this host has no such capability" and
    /// "this host has it and refused this use of it" are different facts, and
    /// only the second can be resolved by changing policy.
    | GateRefusesEffect of kind: string
    /// The tree names a host call outside the host's DECLARED call surface.
    /// Only ever produced when the host declared one.
    | UncoveredHostCall of channel: string * name: string
    /// The tree touches a state namespace outside the host's DECLARED set.
    /// Only ever produced when the host declared one.
    | UncoveredStateNamespace of ns: string
    /// The tree reaches a leaf that declares itself opaque, for a reason class
    /// this host has not accepted (`HostCoverage.Opaque`, Phase 2130). Not a
    /// policy refusal and not an absent capability: the host is being told
    /// that something it would run cannot be analysed, and is asked to say
    /// whether it runs such things at all.
    | UnacceptedOpaqueLeaf of reason: string * name: string
    /// A reachable handler names a host function this host registered no
    /// performer for. The server-tier counterpart of `UnregisteredEffect`, and a
    /// separate arm from it because `Notify` exists in BOTH vocabularies — a
    /// finding that named only the string would leave a host guessing which
    /// placement it had failed to serve.
    | UnregisteredServerFunction of fn: string
    /// A reachable handler can emit an arm whose capability this host has
    /// WITHDRAWN the performer of (`ServerCoverage.Withdrawn`, Phase 1993) —
    /// an arm that needs no host function, such as the op stage. The
    /// capability is absent: no policy makes it reachable. A separate arm from
    /// `UnregisteredServerFunction` because the handler names no host function
    /// here, and a finding that said it did would send a host looking for a
    /// registration it was never asked to make.
    | ServerCapabilityWithdrawn of capability: string
    /// A reachable handler names a capability this host's server policy gate
    /// refuses. Separate from `UnregisteredServerFunction` for the reason the
    /// runtime denial DU keeps its two arms apart: only this one is resolved by
    /// changing policy.
    | ServerGateRefusesCapability of capability: string
    /// A reachable handler names a channel outside the host's DECLARED server
    /// channel surface. Only ever produced when the host declared one.
    | UncoveredServerChannel of channel: string * name: string
    /// The program's worst case of a named quantity, priced before the run,
    /// exceeds the ceiling this host holds on it (Phase 2261, D54). The unit is
    /// carried as `Unit.render` writes it. Nothing has run: this is the
    /// refusal before the first stage, and the figure beside the ceiling is
    /// the EXACT worst case (`quantity_gate_exact`), so a host reading it
    /// knows by how much.
    | QuantityOverCeiling of name: string * unit: string * worstCase: int * ceiling: int
    /// This host declared a ceiling on a named quantity in one unit and the
    /// program declares the quantity in another (Phase 2261). The gate
    /// converts nothing, so the ceiling cannot be applied; reported rather
    /// than ignored, because a bound a host wrote that silently bound nothing
    /// is the misreading this document exists to prevent. Both units are
    /// carried as `Unit.render` writes them.
    | QuantityUnitMismatch of name: string * demanded: string * declared: string

module ServerCoverage =

    /// Covers nothing: no registered host function, a gate that refuses every
    /// capability, and no declared channel surface. The DEFAULT to build from,
    /// matching the server placement's own registry default.
    let nothing: ServerCoverage =
        { HostFunctions = Set.empty
          Gate = fun _ -> false
          Channels = None
          Withdrawn = Set.empty }

    /// Declare the host functions the server registered. Registering does not
    /// permit — the gate still decides, exactly as at dispatch time.
    let withFunctions (names: string seq) (coverage: ServerCoverage) : ServerCoverage =
        { coverage with
            HostFunctions = Set.ofSeq names }

    /// Replace the policy gate.
    let withGate (gate: string -> bool) (coverage: ServerCoverage) : ServerCoverage = { coverage with Gate = gate }

    /// Allow every capability. Named, not default — and it still cannot reach an
    /// unregistered host function, because that half of the vocabulary is closed
    /// by registration rather than by policy.
    let permissive (coverage: ServerCoverage) : ServerCoverage = withGate (fun _ -> true) coverage

    /// Declare the gate-facing capabilities whose performer this host has
    /// withdrawn. Each reads as `ServerCapabilityWithdrawn` wherever a handler
    /// demands it, before the gate is consulted — a withdrawal is not a policy
    /// a gate can relax.
    let withWithdrawn (capabilities: string seq) (coverage: ServerCoverage) : ServerCoverage =
        { coverage with
            Withdrawn = Set.ofSeq capabilities }

    /// Declare the server channel surface. Until this is called the surface is
    /// unconstrained and no channel finding is ever produced.
    let withChannels (names: string seq) (coverage: ServerCoverage) : ServerCoverage =
        { coverage with
            Channels = Some(Set.ofSeq names) }

module HostCoverage =

    /// Covers nothing: no effect performer, a gate that refuses everything, and
    /// no declared call / namespace surface.
    ///
    /// This is the DEFAULT to build from, matching the default-deny posture
    /// every other seam in the bounded stack takes. A host that declares
    /// nothing covers nothing, and the strict construction paths say so before
    /// the program runs rather than after.
    let nothing: HostCoverage =
        { Effects = Set.empty
          Gate = fun _ -> false
          HostCalls = None
          StateNamespaces = None
          Server = None
          Opaque = Set.empty
          QuantityCeilings = [] }

    /// Declare the effect performers the host registered. Registering does not
    /// permit — the gate still decides, exactly as at dispatch time.
    let withEffects (names: string seq) (coverage: HostCoverage) : HostCoverage =
        { coverage with
            Effects = Set.ofSeq names }

    /// Replace the policy gate.
    let withGate (gate: string -> bool) (coverage: HostCoverage) : HostCoverage = { coverage with Gate = gate }

    /// Allow every REGISTERED effect. Named, not default: reaching permissive
    /// is a deliberate act, and it still cannot reach an unregistered effect,
    /// because the vocabulary is closed by registration rather than by policy.
    let permissive (coverage: HostCoverage) : HostCoverage = withGate (fun _ -> true) coverage

    /// Declare the host-call surface. Until this is called the surface is
    /// unconstrained and no host-call finding is ever produced.
    let withHostCalls (names: string seq) (coverage: HostCoverage) : HostCoverage =
        { coverage with
            HostCalls = Some(Set.ofSeq names) }

    /// Declare the state namespaces the host owns. Until this is called the set
    /// is unconstrained and no namespace finding is ever produced.
    let withStateNamespaces (names: string seq) (coverage: HostCoverage) : HostCoverage =
        { coverage with
            StateNamespaces = Some(Set.ofSeq names) }

    /// Attach a server-tier offer. Until this is called no server finding is
    /// ever produced — see the field's note for why that is unconstrained
    /// rather than default-deny.
    let withServer (server: ServerCoverage) (coverage: HostCoverage) : HostCoverage =
        { coverage with Server = Some server }

    /// Accept running opaque leaves of these reason classes. Until this is
    /// called every opaque leaf a tree reaches is a finding — see the field's
    /// note for why that is default-deny.
    let acceptingOpaque (reasons: string seq) (coverage: HostCoverage) : HostCoverage =
        { coverage with
            Opaque = Set.ofSeq reasons }

    /// Declare the ceilings this host holds on named quantities (Phase 2261,
    /// D54). Each is compared against the demanded worst case of the quantity
    /// of the same name and unit; a quantity the program spends under no
    /// ceiling here is unconstrained. Replaces any earlier declaration.
    let withQuantityCeilings (ceilings: QuantityCeiling seq) (coverage: HostCoverage) : HostCoverage =
        { coverage with
            QuantityCeilings = List.ofSeq ceilings }

/// Why a demanded document was refused, as a CLASS rather than a message.

module Demanded =

    // ─── the projection ──────────────────────────────────────────────────────

    /// The channel a call action's endpoint is recorded under.
    ///
    /// Public, and the one channel name that is: at the server placement a call
    /// action is what REACHES a handler, so the walk over handler stages has to
    /// tell an endpoint apart from every other host call — and it must do so
    /// without spelling the string a second time.
    [<Literal>]
    let CallChannel = "Call"

    /// The namespace a state key belongs to: the segment before its first `.`,
    /// or the whole key when it carries none.
    ///
    /// Public because the SERVER placement writes into the same store through a
    /// channel this file cannot see — a handler's landing slot — and a second
    /// spelling of this rule would put two answers to "which namespace is this"
    /// into one document.
    let namespaceOf (key: string) : string =
        let i = key.IndexOf '.'
        if i < 0 then key else key.Substring(0, i)

    /// What ONE action demands, read through the witness's view: the effect
    /// kinds, the host calls and the state-namespace touches (namespace,
    /// written).
    ///
    /// TOTAL over the four view shapes, with no wildcard. The vocabulary's own
    /// arms reach this function as `Leaf` declarations — the effect kinds and
    /// host channels each one names — so the enumeration of which arm demands
    /// what lives in the witness's `View`, where the closed union is matched
    /// exhaustively and a new arm cannot be added silently. What remains here
    /// is the control structure every domain shares:
    ///
    ///   - `Sequence` demands the union of its members, in order;
    ///   - `Assign` writes its key's namespace, and its `from` expression reads
    ///     what the witness's `Expr.Uses` says it reads — a state key is a
    ///     namespace read, a query slot a `Query` host call;
    ///   - `Call` names its endpoint on the call channel, whether or not it
    ///     declares a target (a declared target is refused at dispatch, and a
    ///     host that cannot serve the endpoint is still worth telling);
    ///   - `Leaf` demands exactly what it declares, and an opaque leaf is
    ///     named among the opaque leaves (Phase 2130).
    let rec private demandsOfAction
        (lower: bool)
        (fold: DispatchFold<'Action, 'Expr, 'Store, 'Effect>)
        (action: 'Action)
        : string list * HostCallDemand list * (string * bool) list * IterationDemand list * OpaqueLeaf list =
        match fold.Action.View action with
        | ActionView.Sequence actions ->
            actions
            |> List.fold
                (fun (accE, accH, accN, accI, accO) a ->
                    let e, h, n, i, o = demandsOfAction lower fold a
                    accE @ e, accH @ h, accN @ n, accI @ i, accO @ o)
                ([], [], [], [], [])

        | ActionView.Assign(key, _, from) ->
            let uses =
                match from with
                | Some expr -> fold.Expr.Uses expr
                | None -> []

            let reads =
                uses
                |> List.choose (fun u ->
                    match u with
                    | BindingUse.State stateKey -> Some(namespaceOf stateKey, false)
                    | BindingUse.Query _ -> None)

            let calls =
                uses
                |> List.choose (fun u ->
                    match u with
                    | BindingUse.Query name -> Some { Channel = "Query"; Name = name }
                    | BindingUse.State _ -> None)

            [], calls, (namespaceOf key, true) :: reads, [], []

        | ActionView.Call(endpoint, _) ->
            [],
            [ { Channel = CallChannel
                Name = endpoint } ],
            [],
            [],
            []

        // A guard READS what its condition reads, exactly as an assignment's
        // `from` does, and writes nothing (Phase 1967).
        | ActionView.Require condition ->
            let calls, reads = usesOf fold condition
            [], calls, reads, [], []

        // A branch demands the UNION of its parts (Phase 1976): what its entry
        // condition reads, what BOTH arms demand — an untaken arm's reach is
        // still reach, and which arm runs is decided at dispatch against a
        // store this projection cannot see — and what its exit assertion
        // reads. In order: entry, true arm, false arm, exit.
        | ActionView.Choose(entry, whenTrue, whenFalse, exit) ->
            let entryCalls, entryReads = usesOf fold entry
            let tE, tH, tN, tI, tO = demandsOfAction lower fold whenTrue
            let fE, fH, fN, fI, fO = demandsOfAction lower fold whenFalse

            let exitCalls, exitReads =
                match exit with
                | Some assertion -> usesOf fold assertion
                | None -> [], []

            tE @ fE, entryCalls @ tH @ fH @ exitCalls, entryReads @ tN @ fN @ exitReads, tI @ fI, tO @ fO

        // A repeat demands what its bound reads — a parameter bound is an
        // expression resolved at dispatch, a literal reads nothing — and what
        // its body demands, ONCE: a demand is a name, and the body's names do
        // not change with the count (the budget prices the count).
        | ActionView.Repeat(bound, body) ->
            let boundCalls, boundReads =
                match bound with
                | Bound.Parameter(count, _, _) -> usesOf fold count
                | Bound.Literal _ -> [], []

            let bE, bH, bN, bI, bO = demandsOfAction lower fold body
            bE, boundCalls @ bH, boundReads @ bN, bI, bO

        // An `Each` demands what its LOWERED form demands (Phase 1990): the
        // union, in collection order, over its body with each element
        // substituted — read exactly as a sequence of those bodies is, so a
        // name an element's substitution makes reachable is reached. A literal
        // collection reads nothing of its own; an empty one demands nothing.
        // An action lowering past `Budget.maxLoweredActions` is walked on its
        // declared body without lowering and marked `limit-exceeded` /
        // `loweredActions` at the root action (D106).
        | ActionView.Each(Collection.Literal elements, placeholder, body) when lower ->
            ActionWitness.lowered fold.Action elements placeholder body
            |> List.fold
                (fun (accE, accH, accN, accI, accO) a ->
                    let e, h, n, i, o = demandsOfAction lower fold a
                    accE @ e, accH @ h, accN @ n, accI @ i, accO @ o)
                ([], [], [], [], [])

        | ActionView.Each(Collection.Literal _, _, body) -> demandsOfAction false fold body

        // A store-bound `Each` (Phase 1991, D36) demands what its SOURCE reads
        // — an expression resolved at entry, as a parameter bound is — what
        // its body demands ONCE, with the placeholder standing (its elements
        // are not in the tree), and the ITERATION itself: the collection by
        // the name the source's binding keys give it, and the ceiling.
        | ActionView.Each(Collection.Stored(source, ceiling), _, body) ->
            let sourceCalls, sourceReads = usesOf fold source
            let bE, bH, bN, bI, bO = demandsOfAction lower fold body

            bE,
            sourceCalls @ bH,
            sourceReads @ bN,
            { Collection = ExprWitness.collectionName fold.Expr source
              Ceiling = ceiling }
            :: bI,
            bO

        // A leaf demands what it declares, and an opaque one is NAMED as such
        // (Phase 2130, D40): the escape is reported, never folded into a leaf
        // that reads as demanding nothing.
        | ActionView.Leaf declaration ->
            declaration.EffectKinds, declaration.HostCalls, [], [], Option.toList declaration.Opaque

    and private demandsOfTopAction
        (fold: DispatchFold<'Action, 'Expr, 'Store, 'Effect>)
        (action: 'Action)
        : string list * HostCallDemand list * (string * bool) list * IterationDemand list * OpaqueLeaf list =
        let withinCap = Budget.loweredSize fold.Action action <= Budget.maxLoweredActions

        let effects, hostCalls, namespaces, iterations, opaqueLeaves =
            demandsOfAction withinCap fold action

        let overCap =
            if withinCap then
                []
            else
                [ { Reason = Budget.limitExceededClass
                    Name = Budget.loweredActionsLimit } ]

        effects, hostCalls, namespaces, iterations, overCap @ opaqueLeaves

    /// What an expression demands, through the witness's `Expr.Uses`: a state
    /// key is a namespace read, a query slot a `Query` host call.
    and private usesOf
        (fold: DispatchFold<'Action, 'Expr, 'Store, 'Effect>)
        (expr: 'Expr)
        : HostCallDemand list * (string * bool) list =
        let uses = fold.Expr.Uses expr

        let reads =
            uses
            |> List.choose (fun u ->
                match u with
                | BindingUse.State stateKey -> Some(namespaceOf stateKey, false)
                | BindingUse.Query _ -> None)

        let calls =
            uses
            |> List.choose (fun u ->
                match u with
                | BindingUse.Query name -> Some { Channel = "Query"; Name = name }
                | BindingUse.State _ -> None)

        calls, reads

    /// A node that accepts an event but carries no wire-surviving action for it
    /// — a hand-authored handler the decoder replaced with an inert
    /// placeholder, reported rather than assumed away. Which events a node
    /// accepts, and which of its actions survive the wire, are the witness's
    /// (the dispatch axis's `Events` and `Handlers`).
    let private opaqueHandler (dispatch: DispatchWitness<'Node, 'Action, 'Expr, 'Store, 'Effect>) (node: 'Node) : bool =
        not (List.isEmpty (dispatch.Events node))
        && List.isEmpty (dispatch.Handlers node)

    /// Merge namespace touches into one entry per namespace, its two flags OR'd
    /// across every touch.
    let private mergeNamespaces (touches: StateNamespaceDemand list) : StateNamespaceDemand list =
        touches
        |> List.fold
            (fun acc t ->
                let w, r = Map.tryFind t.Namespace acc |> Option.defaultValue (false, false)
                Map.add t.Namespace ((w || t.Written), (r || t.Read)) acc)
            Map.empty
        |> Map.toList
        |> List.map (fun (ns, (w, r)) ->
            { Namespace = ns
              Written = w
              Read = r })
        |> List.sortBy _.Namespace

    /// The canonical position of one policy clause within a capability's list.
    ///
    /// Sorted by CLAUSE KIND first and by the argument within the allow-lists,
    /// not by the declaration order a host happened to write: two hosts with the
    /// same policy must encode to the same bytes, which is the property the
    /// whole document rests on. The ordinal is the clause's position in the DU's
    /// own declaration, so adding a clause extends this match rather than
    /// renumbering it, and the compiler says so.
    let private clauseOrder (clause: ServerConstraintClause) : int * string =
        match clause with
        | ServerConstraintClause.AllowList(argument, _) -> 0, argument
        | ServerConstraintClause.Ceiling _ -> 1, ""
        | ServerConstraintClause.Label _ -> 2, ""
        | ServerConstraintClause.DenyList(argument, _) -> 3, argument
        | ServerConstraintClause.AtMost(argument, _) -> 4, argument
        | ServerConstraintClause.PerWindow _ -> 5, ""
        | ServerConstraintClause.QuantityPerWindow(argument, _, _) -> 6, argument
        | ServerConstraintClause.Dwell _ -> 7, ""
        | ServerConstraintClause.AtLeast(argument, _) -> 8, argument
        | ServerConstraintClause.Required argument -> 9, argument
        | ServerConstraintClause.AllowPrefix(argument, _) -> 10, argument

    /// One entry per (name, unit), the worst cases of the same quantity SUMMED
    /// in saturating arithmetic, sorted by name then unit (Phase 2261). The sum
    /// is the one merge that is a bound whatever was joined: projections meet
    /// here either because they run TOGETHER (a handler's stages, which spend
    /// their quantities one after another) or because a caller joined
    /// alternatives, and a sum over alternatives is above the dearest of them.
    /// `ofTree` takes the MAX over a tree's handlers itself, before this runs,
    /// because one event reaches one handler and it knows that; this function
    /// cannot, and does not guess.
    let private mergeQuantities (quantities: QuantityDemand list) : QuantityDemand list =
        quantities
        |> List.groupBy (fun q -> q.Name, q.Unit)
        |> List.map (fun ((name, unit), group) ->
            { Name = name
              Unit = unit
              WorstCase = group |> List.fold (fun acc q -> Budget.satAdd acc (max q.WorstCase 0)) 0 })
        |> List.sortBy (fun q -> q.Name, Unit.render q.Unit)

    /// Put a projection's every list into the canonical form the document
    /// promises: distinct, sorted, one entry per namespace. The single place
    /// that ordering is decided, so `ofTree`, `ofAction` and `union` cannot
    /// disagree about what "deterministic" means.
    let private normalise (projection: DemandedProjection) : DemandedProjection =
        { Effects = projection.Effects |> List.distinct |> List.sort
          HostCalls =
            projection.HostCalls
            |> List.distinct
            |> List.sortBy (fun c -> c.Channel, c.Name)
          StateNamespaces = mergeNamespaces projection.StateNamespaces
          OpaqueHandlers = projection.OpaqueHandlers |> List.distinct |> List.sort
          Iterations =
            projection.Iterations
            |> List.distinct
            |> List.sortBy (fun i -> i.Collection, i.Ceiling)
          OpaqueLeaves =
            projection.OpaqueLeaves
            |> List.distinct
            |> List.sortBy (fun o -> o.Reason, o.Name)
          Values =
            projection.Values
            |> List.map (fun v ->
                { v with
                    Targets = v.Targets |> List.distinct |> List.sort })
            |> List.distinct
            |> List.sortBy (fun v -> v.Value, v.Targets)
          Quantities = mergeQuantities projection.Quantities
          Server =
            projection.Server
            |> Option.map (fun s ->
                { Effects = s.Effects |> List.distinct |> List.sort
                  Capabilities = s.Capabilities |> List.distinct |> List.sort
                  Functions = s.Functions |> List.distinct |> List.sortBy (fun f -> f.Function, f.Capability)
                  Channels = s.Channels |> List.distinct |> List.sortBy (fun c -> c.Channel, c.Name)
                  Reach =
                    s.Reach
                    |> List.distinct
                    |> List.sortBy (fun r -> r.Capability, r.Argument, r.Name)
                  // Sorted by NAME only, and the reasons within a posture are
                  // left in stage order: they are a sequence through one
                  // handler, not a set, and sorting them would destroy the one
                  // thing that makes a stage ordinal useful.
                  Replay = s.Replay |> List.distinct |> List.sortBy _.Handler
                  // The undo postures, on the replay postures' terms: by name,
                  // the reasons within one left in stage order.
                  Undo = s.Undo |> List.distinct |> List.sortBy _.Handler
                  // Sorted by CAPABILITY, and the permitted values within a
                  // clause sorted too: a permitted set is a set, unlike a
                  // posture's reasons, so leaving it in declaration order would
                  // make two hosts with the same policy encode to different
                  // bytes.
                  Constraints =
                    s.Constraints
                    |> List.map (fun c ->
                        { c with
                            Clauses =
                                c.Clauses
                                |> List.map (fun clause ->
                                    match clause with
                                    | ServerConstraintClause.AllowList(argument, permitted) ->
                                        ServerConstraintClause.AllowList(
                                            argument,
                                            permitted |> List.distinct |> List.sort
                                        )
                                    | ServerConstraintClause.DenyList(argument, refused) ->
                                        ServerConstraintClause.DenyList(
                                            argument,
                                            refused |> List.distinct |> List.sort
                                        )
                                    | ServerConstraintClause.AllowPrefix(argument, prefixes) ->
                                        ServerConstraintClause.AllowPrefix(
                                            argument,
                                            prefixes |> List.distinct |> List.sort
                                        )
                                    | other -> other)
                                |> List.distinct
                                |> List.sortBy clauseOrder })
                    |> List.distinct
                    |> List.sortBy _.Capability }) }

    /// The projection that demands nothing. The identity of `union`, and what a
    /// tree with no reachable handler slot projects.
    let empty: DemandedProjection =
        { Effects = []
          HostCalls = []
          StateNamespaces = []
          OpaqueHandlers = []
          Iterations = []
          OpaqueLeaves = []
          Values = []
          Quantities = []
          Server = None }

    /// The quantities one action can spend, each at its worst case (Phase
    /// 2261): every (name, unit) some leaf declares, priced by
    /// `Budget.quantityCost` over the whole action.
    let private quantitiesOfAction
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (action: 'Action)
        : QuantityDemand list =
        Budget.declaredQuantities witness action
        |> List.map (fun (name, unit) ->
            { Name = name
              Unit = unit
              WorstCase = Budget.quantityCost witness name unit action })

    /// What ONE action can ever ask for, as a projection — the client tier only,
    /// since an action carries no handler.
    ///
    /// Exposed for a placement that interprets actions somewhere OTHER than a
    /// tree slot: the server placement's handler stages hold actions the shared
    /// fold runs, and they demand exactly what the same action demands anywhere
    /// else. That parity is the point — it is the one algebra claim, read at the
    /// projection rather than at the interpreter — and it is why the walk over
    /// stages calls this rather than matching an `Action` a second time.
    ///
    /// Reads the DISPATCH axis (the action view and the expressions' uses)
    /// and nothing else.
    let ofAction
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (action: 'Action)
        : DemandedProjection =
        let effects, hostCalls, namespaces, iterations, opaqueLeaves =
            demandsOfTopAction (DispatchPosition.fold witness.Dispatch) action

        normalise
            { empty with
                Effects = effects
                HostCalls = hostCalls
                StateNamespaces =
                    namespaces
                    |> List.map (fun (ns, written) ->
                        { Namespace = ns
                          Written = written
                          Read = not written })
                Iterations = iterations
                OpaqueLeaves = opaqueLeaves
                Quantities = quantitiesOfAction witness action }

    /// Combine projections into one, re-normalised. Order-independent and
    /// idempotent: `union` of the same documents in any order is the same
    /// document, which is what lets a walk accumulate without deciding anything
    /// about ordering.
    ///
    /// A server tier survives if ANY input carried one — `None` means "not
    /// asked", so a document that WAS asked cannot be silenced by union with one
    /// that was not.
    let union (projections: DemandedProjection list) : DemandedProjection =
        let server =
            if projections |> List.exists (fun p -> Option.isSome p.Server) then
                Some
                    { Effects =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Effects |> Option.defaultValue [])
                      Capabilities =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Capabilities |> Option.defaultValue [])
                      Functions =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Functions |> Option.defaultValue [])
                      Channels =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Channels |> Option.defaultValue [])
                      Reach =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Reach |> Option.defaultValue [])
                      Replay =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Replay |> Option.defaultValue [])
                      Undo =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Undo |> Option.defaultValue [])
                      Constraints =
                        projections
                        |> List.collect (fun p -> p.Server |> Option.map _.Constraints |> Option.defaultValue []) }
            else
                None

        normalise
            { Effects = projections |> List.collect _.Effects
              HostCalls = projections |> List.collect _.HostCalls
              StateNamespaces = projections |> List.collect _.StateNamespaces
              OpaqueHandlers = projections |> List.collect _.OpaqueHandlers
              Iterations = projections |> List.collect _.Iterations
              OpaqueLeaves = projections |> List.collect _.OpaqueLeaves
              Values = projections |> List.collect _.Values
              // Summed by `normalise`: what is joined is a bound on what
              // runs, see `mergeQuantities`.
              Quantities = projections |> List.collect _.Quantities
              Server = server }

    /// Attach (or replace) the server tier, re-normalised.
    let withServer (server: ServerDemand) (projection: DemandedProjection) : DemandedProjection =
        normalise { projection with Server = Some server }

    /// The endpoints a projection's tree names through a call action.
    ///
    /// The one place a channel is filtered by name, and it reads the same
    /// constant the producer writes — so the two cannot drift. A server
    /// placement uses it to decide which registered handlers a given tree can
    /// actually reach.
    let calledEndpoints (projection: DemandedProjection) : string list =
        projection.HostCalls
        |> List.filter (fun c -> c.Channel = CallChannel)
        |> List.map _.Name
        |> List.distinct
        |> List.sort

    /// Compute a program tree's complete demanded-effect set.
    ///
    /// Total: every tree has a projection, and no input is refused. The walk
    /// covers the whole traversal surface (the witness's `Tree.Traverse` — the
    /// structural children AND every other position a node holds, such as a
    /// state-behaviour branch), so a demand parked in a loading state is not
    /// missed.
    ///
    /// The server tier is `None`: this walk sees a tree, and a handler is not in
    /// the tree. A placement that HAS a handler registration projects it and
    /// attaches the result with `withServer`.
    ///
    /// Reads the WALK axis (the traversal) and the DISPATCH axis (the
    /// handlers and events on each node), so it takes a composition that
    /// fills both.
    let ofTree (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>) (root: 'Node) : DemandedProjection =
        let fold = DispatchPosition.fold witness.Dispatch

        let rec walk (node: 'Node) =
            let actions = witness.Dispatch.Handlers node |> List.map snd

            let own =
                actions
                |> List.fold
                    (fun (accE, accH, accN, accI, accL) a ->
                        let e, h, n, i, l = demandsOfTopAction fold a
                        accE @ e, accH @ h, accN @ n, accI @ i, accL @ l)
                    ([], [], [], [], [])

            let ownE, ownH, ownN, ownI, ownL = own

            let ownO =
                if opaqueHandler witness.Dispatch node then
                    [ witness.Walk.Nodes.Id node ]
                else
                    []

            // A tree's quantities are the DEAREST interaction's (Phase 2261):
            // one event reaches one handler, so the worst case of a quantity
            // over the tree is the max, per (name, unit), over every handler
            // action the tree holds — not the sum `normalise` would take of
            // things that run together.
            let ownQ = actions |> List.collect (quantitiesOfAction witness)

            witness.Walk.Traverse node
            |> List.fold
                (fun (accE, accH, accN, accO, accI, accL, accQ) child ->
                    let e, h, n, o, i, l, qs = walk child
                    accE @ e, accH @ h, accN @ n, accO @ o, accI @ i, accL @ l, accQ @ qs)
                (ownE, ownH, ownN, ownO, ownI, ownL, ownQ)

        let effects, hostCalls, namespaces, opaque, iterations, opaqueLeaves, quantities =
            walk root

        let dearest =
            quantities
            |> List.groupBy (fun q -> q.Name, q.Unit)
            |> List.map (fun ((name, unit), group) ->
                { Name = name
                  Unit = unit
                  WorstCase = group |> List.map _.WorstCase |> List.max })

        normalise
            { Effects = effects
              HostCalls = hostCalls
              StateNamespaces =
                namespaces
                |> List.map (fun (ns, written) ->
                    { Namespace = ns
                      Written = written
                      Read = not written })
              OpaqueHandlers = opaque
              Iterations = iterations
              OpaqueLeaves = opaqueLeaves
              Values = []
              Quantities = dearest
              Server = None }


    // ─── the projection as a wire document (delegated to DemandedParser) ────

    [<Literal>]
    let Kind = DemandedParser.Kind

    [<Literal>]
    let Version = DemandedParser.Version

    [<Literal>]
    let ClauseAllowList = DemandedParser.ClauseAllowList

    [<Literal>]
    let ClauseCeiling = DemandedParser.ClauseCeiling

    [<Literal>]
    let ClauseLabel = DemandedParser.ClauseLabel

    [<Literal>]
    let ClauseDenyList = DemandedParser.ClauseDenyList

    [<Literal>]
    let ClauseAtMost = DemandedParser.ClauseAtMost

    [<Literal>]
    let ClausePerWindow = DemandedParser.ClausePerWindow

    [<Literal>]
    let ClauseQuantityPerWindow = DemandedParser.ClauseQuantityPerWindow

    [<Literal>]
    let ClauseDwell = DemandedParser.ClauseDwell

    [<Literal>]
    let ClauseAtLeast = DemandedParser.ClauseAtLeast

    [<Literal>]
    let ClauseRequired = DemandedParser.ClauseRequired

    [<Literal>]
    let ClauseAllowPrefix = DemandedParser.ClauseAllowPrefix

    let internal esc (s: string) : string = DemandedParser.esc s

    let internal q (s: string) : string = DemandedParser.q s

    let encode (projection: DemandedProjection) : string = DemandedParser.encode projection

    let decodableVersions: int list = DemandedParser.decodableVersions

    let internal failWith defect version field detail =
        DemandedParser.failWith defect version field detail

    let internal parseDocument (json: string) = DemandedParser.parseDocument json

    let internal requireString version path name value =
        DemandedParser.requireString version path name value

    let internal requireInt version path name value =
        DemandedParser.requireInt version path name value

    let internal declaredOnly version path allowed value =
        DemandedParser.declaredOnly version path allowed value

    let decode (json: string) : Result<DemandedProjection, DemandedDecodeFailure> = DemandedParser.decode normalise json

    // ─── the coverage validator ──────────────────────────────────────────────

    /// Human-readable, log-safe description of a finding.
    let describe (finding: CoverageFinding) : string =
        match finding with
        | CoverageFinding.UnregisteredEffect kind ->
            $"the program can cause effect '%s{kind}', for which this host registered no performer"
        | CoverageFinding.GateRefusesEffect kind ->
            $"the program can cause effect '%s{kind}', which this host's policy gate refuses"
        | CoverageFinding.UncoveredHostCall(channel, name) ->
            $"the program names %s{channel} '%s{name}', which is outside this host's declared call surface"
        | CoverageFinding.UncoveredStateNamespace ns ->
            $"the program touches state namespace '%s{ns}', which is outside this host's declared namespaces"
        | CoverageFinding.UnacceptedOpaqueLeaf(reason, name) ->
            $"the program reaches '%s{name}', which declares itself opaque (%s{reason}) — no walk can see what it does, and this host has not accepted running %s{reason} leaves"
        | CoverageFinding.UnregisteredServerFunction fn ->
            $"a handler this program can reach calls host function '%s{fn}', for which this host registered no performer"
        | CoverageFinding.ServerCapabilityWithdrawn capability ->
            $"a handler this program can reach needs server capability '%s{capability}', whose performer this host has withdrawn"
        | CoverageFinding.ServerGateRefusesCapability capability ->
            $"a handler this program can reach needs server capability '%s{capability}', which this host's policy gate refuses"
        | CoverageFinding.UncoveredServerChannel(channel, name) ->
            $"a handler this program can reach names %s{channel} '%s{name}', which is outside this host's declared server channels"
        | CoverageFinding.QuantityOverCeiling(name, unit, worstCase, ceiling) ->
            $"the program can spend %d{worstCase} %s{unit} of '%s{name}' in one run, over this host's ceiling of %d{ceiling} %s{unit} — refused before the first stage"
        | CoverageFinding.QuantityUnitMismatch(name, demanded, declared) ->
            $"the program declares '%s{name}' in %s{demanded} and this host's ceiling on it is in %s{declared}; the gate converts nothing, so the ceiling cannot be applied"

    /// Check an already-computed projection against a host's coverage.
    ///
    /// Split from `check` so a projection emitted elsewhere — stored, shipped,
    /// consumed by a capability manifest — can be validated against a host
    /// without that host ever holding the tree.
    ///
    /// Findings are ordered as declared on `CoverageFinding` and then by name,
    /// so a refusal message reads the same way on every run.
    let checkProjection (coverage: HostCoverage) (projection: DemandedProjection) : CoverageFinding list =
        let effectFindings =
            projection.Effects
            |> List.choose (fun kind ->
                if not (coverage.Effects.Contains kind) then
                    Some(CoverageFinding.UnregisteredEffect kind)
                elif not (coverage.Gate kind) then
                    Some(CoverageFinding.GateRefusesEffect kind)
                else
                    None)

        let callFindings =
            match coverage.HostCalls with
            | None -> []
            | Some declared ->
                projection.HostCalls
                |> List.choose (fun c ->
                    if declared.Contains c.Name then
                        None
                    else
                        Some(CoverageFinding.UncoveredHostCall(c.Channel, c.Name)))

        let namespaceFindings =
            match coverage.StateNamespaces with
            | None -> []
            | Some declared ->
                projection.StateNamespaces
                |> List.choose (fun n ->
                    if declared.Contains n.Namespace then
                        None
                    else
                        Some(CoverageFinding.UncoveredStateNamespace n.Namespace))

        // An opaque leaf is refused unless the host accepted its reason class
        // (Phase 2130, D40) — default-deny, so a host that never considered
        // the question is told about every escape rather than spared them.
        let opaqueFindings =
            projection.OpaqueLeaves
            |> List.choose (fun o ->
                if coverage.Opaque.Contains o.Reason then
                    None
                else
                    Some(CoverageFinding.UnacceptedOpaqueLeaf(o.Reason, o.Name)))

        // The server tier is checked only where BOTH sides exist: a document
        // that was never asked about a server placement, or a host that never
        // declared one, produces nothing here. Neither absence is evidence of a
        // failure, and reporting one as such would make the check fire on every
        // client host that ever met a two-tier document.
        let serverFindings =
            match projection.Server, coverage.Server with
            | Some demand, Some offer ->
                // Registration before policy, which is the OPPOSITE of the
                // order the interpreter uses — and deliberately so. At dispatch
                // the gate runs first so that no lookup of any kind precedes the
                // policy decision; that is an ordering of SIDE EFFECTS, and this
                // check has none. What a coverage report owes its reader is the
                // fact policy cannot fix, first: an unregistered performer is
                // absent however the gate is written.
                let functionFindings =
                    demand.Functions
                    |> List.collect (fun f ->
                        if not (offer.HostFunctions.Contains f.Function) then
                            [ CoverageFinding.UnregisteredServerFunction f.Function ]
                        elif not (offer.Gate f.Capability) then
                            [ CoverageFinding.ServerGateRefusesCapability f.Capability ]
                        else
                            [])

                // The same order for the arms that need no host function: a
                // withdrawn performer (Phase 1993, D37) is the absence, and is
                // reported before the gate is asked — a withdrawal no policy
                // can lift must not read as one a policy change resolves.
                let capabilityFindings =
                    demand.Capabilities
                    |> List.choose (fun c ->
                        if offer.Withdrawn.Contains c then
                            Some(CoverageFinding.ServerCapabilityWithdrawn c)
                        elif offer.Gate c then
                            None
                        else
                            Some(CoverageFinding.ServerGateRefusesCapability c))

                let channelFindings =
                    match offer.Channels with
                    | None -> []
                    | Some declared ->
                        demand.Channels
                        |> List.choose (fun c ->
                            if declared.Contains c.Name then
                                None
                            else
                                Some(CoverageFinding.UncoveredServerChannel(c.Channel, c.Name)))

                functionFindings @ capabilityFindings @ channelFindings
            | _ -> []

        // A quantity's worst case against the host's ceiling on it (Phase 2261,
        // D54): priced from the document alone, so the refusal is decided with
        // nothing run. Per ceiling, in declaration order; a ceiling whose
        // quantity the program never spends is silent, and one whose unit the
        // program does not declare the quantity in cannot be applied and is
        // reported as that.
        let quantityFindings =
            coverage.QuantityCeilings
            |> List.collect (fun ceiling ->
                let demanded = projection.Quantities |> List.filter (fun d -> d.Name = ceiling.Name)

                if demanded.IsEmpty then
                    []
                else
                    demanded
                    |> List.choose (fun d ->
                        if d.Unit <> ceiling.Unit then
                            Some(
                                CoverageFinding.QuantityUnitMismatch(
                                    d.Name,
                                    Unit.render d.Unit,
                                    Unit.render ceiling.Unit
                                )
                            )
                        elif d.WorstCase > ceiling.Ceiling then
                            Some(
                                CoverageFinding.QuantityOverCeiling(
                                    d.Name,
                                    Unit.render d.Unit,
                                    d.WorstCase,
                                    ceiling.Ceiling
                                )
                            )
                        else
                            None))

        effectFindings
        @ callFindings
        @ namespaceFindings
        @ opaqueFindings
        @ serverFindings
        @ quantityFindings

    /// Answer, for one tree and one host, every demand the host cannot cover —
    /// BEFORE any event runs. An empty list means the host can serve everything
    /// this program is able to ask for.
    let check
        (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (coverage: HostCoverage)
        (tree: 'Node)
        : CoverageFinding list =
        ofTree witness tree |> checkProjection coverage
