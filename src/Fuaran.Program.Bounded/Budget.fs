namespace Fuaran.Program.Bounded

// ============================================================================
//  Resource bounds — the other half of "safe to run untrusted".
//
//  Placement-neutral, like the interpreter and the re-resolution pass. The
//  no-closures invariant prevents arbitrary *code*; it does not prevent
//  arbitrary *cost*. A generated tree can still drive an enormous `Chain` or be
//  pathologically large, and a host that bounds one placement but not the other
//  has not bounded anything — so both placements price the same way, with the
//  same functions, and a budget breach means the same thing on a server session
//  and in a browser.
//
//  Deterministic on purpose: the budget is step/size based, not wall-clock (no
//  `Stopwatch` / `Date.now`), so the same tree + event sequence bounds
//  identically at every placement and is unit-testable headlessly.
// ============================================================================

/// Per-interaction resource caps for host-executed generated apps. Bounded
/// language (the interpreter) ⇒ no arbitrary code; bounded cost (this) ⇒ no
/// arbitrary cost. Both are required before running untrusted generated apps on
/// shared infrastructure.
type InteractionBudget =
    {
        /// Max leaf-action count of one bounded-action cascade (a `Chain`
        /// flattens; each non-Chain action costs 1). Caps a pathological deep /
        /// wide `Chain`.
        MaxActions: int
        /// Max render COST of the driven tree — the per-interaction
        /// re-resolve + render cost (and a proxy for the memory ceiling, since
        /// the resolved tree and any op list scale with it).
        ///
        /// Cost is the node count with data-bearing nodes weighted by the data
        /// they carry: a `Chart` costs one per (point × series), a `DataGrid`
        /// one per (row × column). For a tree with no data-bearing node this is
        /// exactly the node count.
        MaxNodes: int
    }

module InteractionBudget =
    /// No caps — the single-tenant / trusted-author case (the generated app is
    /// your own). `MaxActions` / `MaxNodes` at `Int32.MaxValue`.
    let unlimited: InteractionBudget =
        { MaxActions = System.Int32.MaxValue
          MaxNodes = System.Int32.MaxValue }

    /// Conservative defaults for the multi-tenant "platform runs your app" case.
    let defaults: InteractionBudget = { MaxActions = 64; MaxNodes = 10_000 }

/// One stage of a CALLED handler, as the quantity walk reads it (Phase 2438,
/// D58). A call action runs the handler its endpoint names once per execution,
/// so the walk prices a call by INLINING that handler's stages: a compute stage
/// is walked as the action it is, with its own calls inert (one hop — a stage's
/// call runs against the inert arm); an effect stage spends what the host
/// declared one performance of its capability spends. The handler type is the
/// server placement's; this is the whole of what the walk needs from it.
[<RequireQualifiedAccess>]
type CalledStage<'Action> =
    /// A compute stage's action, walked with its calls inert.
    | Walked of action: 'Action
    /// An effect stage's declared amount of the quantity being priced.
    | Spent of amount: int

module Budget =

    /// Saturating, NON-NEGATIVE `int` arithmetic — a cost is a budget
    /// comparand, and an overflow that wrapped NEGATIVE would read as "cheap"
    /// and admit the very tree the budget exists to refuse. A cost is a count,
    /// so a negative operand is read as nothing (Phase 3032, D104): before it,
    /// a negative `Walk.Cost` priced its node below nothing and paid for its
    /// neighbours, and a product below `Int32.MinValue` truncated. Public so a
    /// witness's `Walk.Cost` composes its weights with the same arithmetic.
    let satAdd (a: int) (b: int) : int =
        let sum = int64 (max a 0) + int64 (max b 0)

        if sum > int64 System.Int32.MaxValue then
            System.Int32.MaxValue
        else
            int sum

    let satMul (a: int) (b: int) : int =
        let product = int64 (max a 0) * int64 (max b 0)

        if product > int64 System.Int32.MaxValue then
            System.Int32.MaxValue
        else
            int product

    /// The ceiling on an action's LOWERED size (Phase 3032, D104): the most
    /// nodes a walk that lowers every `Each` over a literal collection may
    /// build. §2.11 bounds the DECLARED form — 1 024 actions, an `Each` over
    /// 1 024 elements, 32 deep — and lowering multiplies: four nested `Each`es
    /// in a 2 KB document lower to 10^9 bodies. A walk that needs the lowered
    /// form (a quantity whose amount reads the element, the replay and outline
    /// classifications) is therefore asked `loweredSize` FIRST, and the decoder
    /// refuses a document past this as `limit-exceeded` (`loweredActions`), a
    /// host-declared limit in the specification's sense. 65 536 is one
    /// full-extent iteration (1 024) over a body of 64 nodes — the default
    /// `MaxActions` — and no more.
    [<Literal>]
    let maxLoweredActions = 65_536

    let internal limitExceededClass = "limit-exceeded"

    let internal loweredActionsLimit = "loweredActions"

    let internal loweredActionsDetail (at: string) : string =
        "limit "
        + loweredActionsLimit
        + " of "
        + string maxLoweredActions
        + " exceeded at "
        + at

    let internal loweredActionsRefusal (at: string) : string =
        limitExceededClass + ": " + loweredActionsDetail at

    /// The node count of an action's LOWERED form, computed from the DECLARED
    /// form without building it, in saturating arithmetic: every node is one;
    /// a sequence is one plus its members; a selection one plus BOTH arms (a
    /// walk visits both); a repeat one plus its body (a repeat is not
    /// unrolled); an `Each` over a literal collection is its lowered form — a
    /// sequence of one substituted body per element, and substitution preserves
    /// shape (the witness's obligation) — so one plus the elements times the
    /// body; over a stored collection, one plus its body, which no static walk
    /// lowers. O(declared size), and it allocates nothing it does not walk.
    ///
    /// Reads the action view and nothing else.
    let loweredSize (action: ActionWitness<'Action, 'Expr, 'Store, 'Effect>) (a: 'Action) : int =
        let rec size (a: 'Action) : int =
            match action.View a with
            | ActionView.Sequence xs -> xs |> List.fold (fun acc x -> satAdd acc (size x)) 1
            | ActionView.Choose(_, whenTrue, whenFalse, _) -> satAdd 1 (satAdd (size whenTrue) (size whenFalse))
            | ActionView.Repeat(_, body) -> satAdd 1 (size body)
            | ActionView.Each(Collection.Literal elements, _, body) ->
                satAdd 1 (satMul (List.length elements) (size body))
            | ActionView.Each(Collection.Stored _, _, body) -> satAdd 1 (size body)
            | ActionView.Assign _
            | ActionView.Call _
            | ActionView.Require _
            | ActionView.Leaf _ -> 1

        size a

    /// The step count of one bounded-action cascade — the price the budget
    /// compares against `MaxActions` BEFORE the run. Every node costs at least
    /// one step (Phase 3032, D104). A `Sequence` sums its members and is never
    /// below one: an empty one still takes its step, so a repeat or an
    /// iteration over nothing is charged per pass rather than priced free; a
    /// `Choose` is one step (its condition) plus the MORE EXPENSIVE arm,
    /// because the price must bound the run whichever arm it takes; a `Repeat`
    /// is one step (its bound) plus its body times the bound, a parameter
    /// bound priced at the TOP of its range so the price needs no store; an
    /// `Each` is its LOWERED form — a sequence of the body once per element of
    /// its literal collection, with no step for a bound because a literal
    /// collection is not read (Phase 1990), priced as the elements times the
    /// body WITHOUT building the lowered form, since substitution preserves
    /// the shape this price reads — or, over a collection the STORE holds
    /// (Phase 1991), one step for the read plus the body at its declared
    /// CEILING, the parameter bound's rule — so an `Each` whose lowered size
    /// exceeds the ceiling is refused by the driver's gate before its first
    /// element, exactly as an over-bound repeat is; every other shape costs 1.
    /// Read through the witness's view, so what counts as composition is the
    /// fold's own notion of it, and in saturating arithmetic. O(declared
    /// size): nothing is lowered to price it. `fold_steps_within_cost` in
    /// `proofs/BoundedFold.fst` is the statement that a run never takes more
    /// steps than the view's cost (Phase 1976; over the lowered elements, Phase
    /// 1990), which this price is never below, and `cascade_saturates_exact` in
    /// `proofs/Budget.fst` is the statement that THIS figure is the exact
    /// price clipped at the saturation bound — never below it — over every
    /// shape above, with one law per flow shape in a caller's terms beside it
    /// (Phase 2018; an empty composition at one step, Phase 3032).
    ///
    /// Reads the DISPATCH axis (the action view) and nothing else.
    let actionCascadeCost
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (a: 'Action)
        : int =
        let fold = DispatchPosition.fold witness.Dispatch

        let rec cost (a: 'Action) : int =
            match fold.Action.View a with
            | ActionView.Sequence xs -> max 1 (xs |> List.fold (fun acc x -> satAdd acc (cost x)) 0)
            | ActionView.Choose(_, whenTrue, whenFalse, _) -> satAdd 1 (max (cost whenTrue) (cost whenFalse))
            | ActionView.Repeat(Bound.Literal count, body) -> satAdd 1 (satMul (max count 0) (cost body))
            | ActionView.Repeat(Bound.Parameter(_, _, hi), body) -> satAdd 1 (satMul (max hi 0) (cost body))
            // The LOWERED form's price, without lowering it (Phase 3032,
            // D104): the lowered form is a sequence of one substituted body
            // per element, substitution preserves shape, and this price reads
            // the shape alone — so every element prices as the body does, and
            // the figure is the elements times the body, never below the one
            // step an empty sequence takes. O(declared size), so a nested
            // `Each` is priced (and saturates) without one body being built.
            | ActionView.Each(Collection.Literal elements, _, body) -> max 1 (satMul (List.length elements) (cost body))
            // A collection the store holds (Phase 1991, D36) is priced at its
            // CEILING without the store: one step for the read, plus the body
            // at the ceiling — the parameter-bound repeat's rule at the top of
            // its range (D35), which is the law the budget oracle maps it to.
            | ActionView.Each(Collection.Stored(_, ceiling), _, body) -> satAdd 1 (satMul (max ceiling 0) (cost body))
            | ActionView.Assign _
            | ActionView.Call _
            | ActionView.Require _
            | ActionView.Leaf _ -> 1

        cost a

    // ─── Declared quantities ─────────────────────────────────────────────────
    //
    // A step is the one quantity every domain spends; a device spends
    // heater-minutes and a server spends money or egress bytes (Phase 2261,
    // D54). A leaf DECLARES what it spends of a named quantity
    // (`LeafDeclaration.Quantities`), and the same walk prices it with D35's
    // rules and WITHOUT the step: a quantity is what the leaves spend, so a
    // selection's condition, a repeat's bound and a stored collection's read
    // spend none of it. `quantity_saturates_exact` in `proofs/Budget.fst` is
    // the statement that this figure is the exact price clipped at the bound,
    // `quantity_monotone` that a leaf declaring more never prices cheaper, and
    // `quantity_gate_exact` that the ceiling check decides on the exact
    // figure — the demanded document carries it and `Demanded.checkProjection`
    // refuses an over-ceiling program before its first stage.

    /// `quantityCost` with every CALL priced through the handler it reaches
    /// (Phase 2438, D58). `called endpoint` is that handler's stages as the
    /// walk reads them, and a call is priced as the SEQUENCE of them: a compute
    /// stage walked with its own calls inert, an effect stage at its declared
    /// amount. So a repeat over a call multiplies the handler's whole spend by
    /// the top of its bound, by D35's rules unchanged. A call that declares a
    /// result target is refused by the fold and runs nothing, so it spends
    /// nothing; an endpoint naming no handler answers `[]` and spends nothing,
    /// as the inert arm does. One walk: the priced event is an action tree with
    /// each call replaced by its handler's stages, a shape `proofs/Budget.fst`'s
    /// quantity laws already cover.
    ///
    /// Reads the DISPATCH axis (the action view) and nothing else.
    let quantityCostThrough
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (called: string -> CalledStage<'Action> list)
        (name: string)
        (unit: Fuaran.Core.UnitOfMeasure)
        (a: 'Action)
        : int =
        let fold = DispatchPosition.fold witness.Dispatch

        // A quantity reads the element, so its walk needs the lowered form —
        // but never past `maxLoweredActions` (Phase 3032, D104): an action
        // (the event's, or a called handler's compute stage) lowering past it
        // is priced at the bound, which every ceiling refuses, without one
        // body being built. Asked once per walked action, so siblings each
        // under the ceiling cannot sum past it.
        let rec priced (through: bool) (a: 'Action) : int =
            if loweredSize fold.Action a > maxLoweredActions then
                System.Int32.MaxValue
            else
                cost through a

        // `through` is false inside a called handler's compute stage: its
        // calls run against the inert arm, so they reach no handler.
        and cost (through: bool) (a: 'Action) : int =
            match fold.Action.View a with
            | ActionView.Sequence xs -> xs |> List.fold (fun acc x -> satAdd acc (cost through x)) 0
            | ActionView.Choose(_, whenTrue, whenFalse, _) -> max (cost through whenTrue) (cost through whenFalse)
            | ActionView.Repeat(Bound.Literal count, body) -> satMul (max count 0) (cost through body)
            | ActionView.Repeat(Bound.Parameter(_, _, hi), body) -> satMul (max hi 0) (cost through body)
            | ActionView.Each(Collection.Literal elements, placeholder, body) ->
                ActionWitness.lowered fold.Action elements placeholder body
                |> List.fold (fun acc x -> satAdd acc (cost through x)) 0
            | ActionView.Each(Collection.Stored(_, ceiling), _, body) -> satMul (max ceiling 0) (cost through body)
            | ActionView.Leaf declaration ->
                declaration.Quantities
                |> List.fold
                    (fun acc q ->
                        if q.Name = name && q.Unit = unit then
                            satAdd acc (max q.Amount 0)
                        else
                            acc)
                    0
            | ActionView.Call(endpoint, false) when through ->
                called endpoint
                |> List.fold
                    (fun acc stage ->
                        match stage with
                        | CalledStage.Walked action -> satAdd acc (priced false action)
                        | CalledStage.Spent amount -> satAdd acc (max amount 0))
                    0
            | ActionView.Assign _
            | ActionView.Call _
            | ActionView.Require _ -> 0

        priced true a

    /// The worst case of ONE named quantity over an action — the price a host's
    /// ceiling is compared against BEFORE the run. A `Sequence` sums its
    /// members; a `Choose` is its DEARER arm; a `Repeat` is its body times the
    /// TOP of its bound; an `Each` over a literal collection is its lowered
    /// elements summed and over a stored collection its body at the ceiling;
    /// a `Leaf` is the amount it declares under the name, in the given unit,
    /// or nothing; the assignment, the call and the guard spend nothing. An
    /// action lowering past `maxLoweredActions` is the bound, with nothing
    /// lowered (Phase 3032). No
    /// step anywhere: that is `actionCascadeCost`'s quantity, not this one.
    /// Saturating, through the witness's view, exactly as the cascade cost is.
    /// `quantityCostThrough` with no handler behind any call.
    ///
    /// Reads the DISPATCH axis (the action view) and nothing else.
    let quantityCost
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (name: string)
        (unit: Fuaran.Core.UnitOfMeasure)
        (a: 'Action)
        : int =
        quantityCostThrough witness (fun _ -> []) name unit a

    /// Every (name, unit) pair some leaf of the action declares, distinct, in
    /// the order the walk first meets them. A pair here is a quantity the
    /// action can spend; its worst case is `quantityCost`. Read through the
    /// LOWERED form of an `Each`, exactly as the price is, so an element
    /// substituted into a leaf's arguments reaches the declaration that reads
    /// it. An `Each` lowering past `maxLoweredActions` is read off its declared
    /// body instead (Phase 3032), whose pairs `quantityCost` prices at the
    /// bound; the decoder refuses such a document before either walk sees it.
    let declaredQuantities
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (a: 'Action)
        : (string * Fuaran.Core.UnitOfMeasure) list =
        let fold = DispatchPosition.fold witness.Dispatch

        // `lower` is false for an action lowering past `maxLoweredActions`
        // (Phase 3032, D104): its pairs are read off the DECLARED form, no
        // `Each` lowered, and `quantityCost` prices each at the bound.
        let rec declared (lower: bool) (a: 'Action) : (string * Fuaran.Core.UnitOfMeasure) list =
            match fold.Action.View a with
            | ActionView.Sequence xs -> xs |> List.collect (declared lower)
            | ActionView.Choose(_, whenTrue, whenFalse, _) -> declared lower whenTrue @ declared lower whenFalse
            | ActionView.Repeat(_, body) -> declared lower body
            | ActionView.Each(Collection.Literal elements, placeholder, body) when lower ->
                ActionWitness.lowered fold.Action elements placeholder body
                |> List.collect (declared lower)
            | ActionView.Each(_, _, body) -> declared lower body
            | ActionView.Leaf declaration -> declaration.Quantities |> List.map (fun q -> q.Name, q.Unit)
            | ActionView.Assign _
            | ActionView.Call _
            | ActionView.Require _ -> []

        declared (loweredSize fold.Action a <= maxLoweredActions) a |> List.distinct

    // ─── Per-node render cost ────────────────────────────────────────────────
    //
    // Most nodes cost 1: one node's worth of re-resolve and render. A
    // DATA-BEARING node is different — its render cost scales with data it
    // carries INSIDE one node, which a node count cannot see. A chart is a
    // single node whose render emits geometry per (point × series); a grid is
    // a single node whose render emits a cell per (row × column). Counting
    // those as 1 is what lets a single node carry unbounded work behind a
    // bounded-looking tree, and weighting them is what stops the shape
    // reappearing on the next data-bearing kind.
    //
    // Which kinds are data-bearing, and by what they are weighted, is the
    // domain's: the walk axis's `Cost` answers a node's OWN data cost, and
    // the walk below adds the node itself. The arithmetic and the walk are
    // this module's, and they are what proofs/Budget.fst proves.

    /// Ceiling on rows counted for cost. Reading a possibly-lazy payload to
    /// exhaustion just to price it would itself be the unbounded work; a count
    /// this far past any sane budget is already "refuse", so the exact figure
    /// past it carries no decision. Public so a witness pricing its own
    /// payloads applies the same cap.
    [<Literal>]
    let maxCountedRows = 100_000

    /// The render cost of ONE node, excluding its children: the node itself,
    /// plus whatever data it carries.
    let private nodeCost (walk: WalkWitness<'Node>) (node: 'Node) : int = satAdd 1 (walk.Cost node)

    /// The tree's total render cost — the node count, with data-bearing nodes
    /// weighted by the data they carry. For every non-data-bearing tree this is
    /// exactly the node count. Walked over the STRUCTURAL child surface
    /// (the WALK axis's `Nodes`), in the order it enumerates. Reads the walk
    /// axis and nothing else.
    ///
    /// ITERATIVE, with an explicit stack, and it STOPS as soon as the cost
    /// passes `ceiling`. Both properties matter:
    ///
    ///  - Recursive, it would be bounded by the caller's stack rather than by
    ///    the budget, so the function whose whole job is to bound a tree's cost
    ///    would itself be the thing an over-deep tree could kill.
    ///  - Unconditional, it would walk the ENTIRE tree before anyone compared
    ///    the result against `MaxNodes` — charging the budget only after the
    ///    work it exists to refuse had been done. The ceiling makes the check
    ///    happen DURING the walk: a tree ten thousand times over budget costs
    ///    the same as one marginally over.
    ///
    /// The returned value is exact when it is at or below `ceiling`, and is
    /// "greater than `ceiling`" otherwise — all a budget comparand needs, since
    /// every use of it past that point is a refusal.
    let treeCost
        (witness: ProgramWitness<'Node, 'Op, WalkWitness<'Node>, 'Dispatch>)
        (ceiling: int)
        (node: 'Node)
        : int =
        let pending = System.Collections.Generic.Stack<'Node>()
        pending.Push node
        let mutable total = 0

        while pending.Count > 0 && total <= ceiling do
            let current = pending.Pop()
            total <- satAdd total (nodeCost witness.Walk current)

            for kid in witness.Walk.Nodes.Children current do
                pending.Push kid

        total
