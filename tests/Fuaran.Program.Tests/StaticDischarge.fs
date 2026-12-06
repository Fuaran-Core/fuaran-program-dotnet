/// Phase 2971's static walk: can a declared invariant be shown, before a
/// program runs, to hold on the initial state and after every handler? A SPIKE,
/// in the test project on purpose; nothing under `src/` changes.
///
/// The walk is GENERIC over the core's action view, the way `Demanded.ofTree`
/// is (the shape is copied, no helper is shared): it reaches every handler of the
/// tree through the walk axis and the dispatch axis, and reads each action level
/// through `ActionWitness.View`, a literal write's value off `ActionView.Assign`,
/// the reserved namespace off `StoreWitness.IsReserved` and a literal `Each`
/// through `ActionWitness.lowered`. It needs TWO things the generic tier does
/// not have, and each is a function the caller hands in: a structural view of
/// an expression (`ExprShape`: a literal, a read of one key, a placeholder, or
/// opaque), because `ExprWitness` only resolves against a concrete store and
/// names what an expression reads; and, for the state axis, what literal an op
/// writes where. At the toy witness both are a few lines (`toyShape`,
/// `toyOpWrite`).
///
/// The check is INDUCTIVE and per claim, so it has no fixpoint: the claim is
/// read on the concrete initial state, then each handler is walked from an
/// abstract state in which the claim's key holds "something the claim admits"
/// and every other key holds anything, and the claim is read on what the
/// handler can leave. Proved means: holds initially, and no handler can break
/// it from any state that satisfies it. Not proved names what defeated it.
module Fuaran.Program.Tests.StaticDischarge

open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.StaticDischargeSamples

// ─── what the walk needs a witness to show it ─────────────────────────────────

/// The structural view of an expression: what the walk needs of an `'Expr`
/// and the generic tier cannot give it.
[<RequireQualifiedAccess>]
type ExprShape =
    /// A literal value.
    | Literal of JVal
    /// The value one store key holds; unresolved when the key is absent.
    | ReadOf of key: string
    /// A placeholder an `Each` binds (substituted away by a literal `Each`).
    | Placeholder of name: string
    /// Resolves to nothing, or errors, on every store.
    | Unresolvable
    /// Anything else: the walk assumes it may resolve to any value or to none.
    | Opaque

/// Where an abstract store key comes from: the binding store, or a node's
/// label on the state axis.
[<RequireQualifiedAccess>]
type Slot =
    | Binding of key: string
    | Label of nodeId: string

/// What the walk is handed: the dispatch fold, the two structural views, and
/// the handler registry a call can reach. `None` for the client run, where a
/// call reaches nothing; at the server placement an endpoint the registry does
/// not hold reaches nothing either.
type WalkContext<'Action, 'Expr, 'Store, 'Effect, 'Op> =
    { Fold: DispatchFold<'Action, 'Expr, 'Store, 'Effect>
      Shape: 'Expr -> ExprShape
      OpWrite: 'Op -> (string * JVal) option
      Handlers: Map<string, Handler<'Action, 'Op>> option }

// ─── the abstract state ────────────────────────────────────────────────────────

/// What one slot may hold. `Values` are the concrete possibilities (`None` is
/// absent); `Pre` is "whatever it held before, which the claim admits"; `Any`
/// is no knowledge. `Writers` names the actions whose writes reached it.
type AbsVal =
    { Values: Set<JVal option>
      Pre: bool
      Any: bool
      Writers: Set<string> }

module AbsVal =
    let bottom =
        { Values = Set.empty
          Pre = false
          Any = false
          Writers = Set.empty }

    let any = { bottom with Any = true }
    let pre = { bottom with Pre = true }

    let absent =
        { bottom with
            Values = Set.singleton None }

    let join (a: AbsVal) (b: AbsVal) =
        { Values = Set.union a.Values b.Values
          Pre = a.Pre || b.Pre
          Any = a.Any || b.Any
          Writers = Set.union a.Writers b.Writers }

/// An abstract store: the slots the walk has a fact about, and what every
/// other slot holds.
type AbsStore =
    { Slots: Map<Slot, AbsVal>
      Default: AbsVal }

module AbsStore =
    let read (slot: Slot) (s: AbsStore) =
        Map.tryFind slot s.Slots |> Option.defaultValue s.Default

    let write (slot: Slot) (v: AbsVal) (s: AbsStore) =
        { s with
            Slots = Map.add slot v s.Slots }

    let join (a: AbsStore) (b: AbsStore) =
        let slots =
            Set.union (a.Slots |> Map.keys |> Set.ofSeq) (b.Slots |> Map.keys |> Set.ofSeq)

        { Slots = slots |> Seq.map (fun k -> k, AbsVal.join (read k a) (read k b)) |> Map.ofSeq
          Default = AbsVal.join a.Default b.Default }

    let joinOpt (a: AbsStore option) (b: AbsStore option) =
        match a, b with
        | Some x, Some y -> Some(join x y)
        | Some x, None
        | None, Some x -> Some x
        | None, None -> None

    /// Knowing nothing: what a walk that cannot follow a structure answers.
    let top =
        { Slots = Map.empty
          Default = AbsVal.any }

/// What an action can leave: the store it passes on to the next member
/// (`Normal`), and every store an EVENT may end on before reaching the end
/// (`Final`): a halt, and the store right after an answered call, which is
/// where a checked session rolls an event back to.
type Flow =
    { Normal: AbsStore option
      Final: AbsStore option }

module Flow =
    let normal s = { Normal = Some s; Final = None }
    let halted s = { Normal = None; Final = Some s }

    let join (a: Flow) (b: Flow) =
        { Normal = AbsStore.joinOpt a.Normal b.Normal
          Final = AbsStore.joinOpt a.Final b.Final }

    let empty = { Normal = None; Final = None }

/// How an expression may resolve. `Values`: the values it may resolve to;
/// `Unresolved`: it may resolve to none or error; `Any`: no knowledge; `PreOf`:
/// it reads the key whose prior value the claim admits.
type AbsRes =
    { Values: Set<JVal>
      Unresolved: bool
      Any: bool
      PreOf: string option
      Writers: Set<string> }

let private resolve
    (ctx: WalkContext<'Action, 'Expr, 'Store, 'Effect, 'Op>)
    (env: Map<string, AbsVal>)
    (s: AbsStore)
    (expr: 'Expr)
    : AbsRes =
    let ofVal (key: string option) (v: AbsVal) =
        { Values = v.Values |> Set.toSeq |> Seq.choose id |> Set.ofSeq
          Unresolved = v.Values.Contains None
          Any = v.Any || (v.Pre && Option.isNone key)
          PreOf = (if v.Pre then key else None)
          Writers = v.Writers }

    match ctx.Shape expr with
    | ExprShape.Literal value ->
        { Values = Set.singleton value
          Unresolved = false
          Any = false
          PreOf = None
          Writers = Set.empty }
    | ExprShape.ReadOf key -> ofVal (Some key) (AbsStore.read (Slot.Binding key) s)
    | ExprShape.Placeholder name ->
        match Map.tryFind name env with
        | Some v -> ofVal None v
        | None ->
            { Values = Set.empty
              Unresolved = true
              Any = false
              PreOf = None
              Writers = Set.empty }
    | ExprShape.Unresolvable ->
        { Values = Set.empty
          Unresolved = true
          Any = false
          PreOf = None
          Writers = Set.empty }
    | ExprShape.Opaque ->
        { Values = Set.empty
          Unresolved = true
          Any = true
          PreOf = None
          Writers = Set.empty }

/// Whether a resolution may read as the boolean true, and whether it may read
/// as anything else (a value that is not true, or none at all). A read of the
/// key whose prior value the claim admits may be either.
let private mayBeTrue (r: AbsRes) =
    r.Any || r.PreOf.IsSome || r.Values.Contains(JBool true)

let private mayBeOther (r: AbsRes) =
    r.Any
    || r.PreOf.IsSome
    || r.Unresolved
    || r.Values |> Set.exists (fun v -> v <> JBool true)

/// The longest run of iterations the walk unrolls before giving up on a loop
/// whose abstract state has not settled. Past it the walk answers `top`, which
/// is sound and proves nothing.
[<Literal>]
let UnrollCeiling = 256

/// Run `body` from `s` up to `most` times, and join the states it is in after
/// exactly each count `admits` accepts; every halt inside the body is a final
/// store. Stops early once an iteration leaves the state unchanged.
let private iterate (most: int) (admits: int -> bool) (step: AbsStore -> Flow) (s: AbsStore) : Flow =
    let rec go (i: int) (cur: AbsStore) (acc: Flow) =
        let acc = if admits i then Flow.join acc (Flow.normal cur) else acc

        if i >= most then
            acc
        elif i >= UnrollCeiling then
            Flow.join acc (Flow.normal AbsStore.top) |> Flow.join (Flow.halted AbsStore.top)
        else
            let r = step cur

            let acc =
                { acc with
                    Final = AbsStore.joinOpt acc.Final r.Final }

            match r.Normal with
            | None -> acc
            | Some next when next = cur ->
                // Settled: every later count leaves this same state.
                if Seq.exists admits (seq { i + 1 .. most }) then
                    Flow.join acc (Flow.normal cur)
                else
                    acc
            | Some next -> go (i + 1) next acc

    go 0 s Flow.empty

/// One handler of the server placement, as the walk reads it: its compute
/// stages walked as actions, an op it plans writing the slot it relabels, a
/// result landing in its named slot (after the boundary, so `Any`). Answers
/// the store a COMMITTED run leaves; the caller joins the rolled-back one.
let rec private walkHandler
    (ctx: WalkContext<'Action, 'Expr, 'Store, 'Effect, 'Op>)
    (visiting: Set<string>)
    (endpoint: string)
    (handler: Handler<'Action, 'Op>)
    (s: AbsStore)
    : AbsStore option =
    let writer = "handler " + handler.Name

    handler.Stages
    |> List.fold
        (fun (cur: AbsStore option) stage ->
            match cur with
            | None -> None
            | Some st ->
                match stage with
                | HandlerStage.Compute action ->
                    (walkAction ctx (Set.add endpoint visiting) Map.empty action st).Normal
                | HandlerStage.Effect(ServerEffect.ApplyOps ops) ->
                    ops
                    |> List.fold
                        (fun (acc: AbsStore) op ->
                            match ctx.OpWrite op with
                            | Some(nodeId, value) ->
                                AbsStore.write
                                    (Slot.Label nodeId)
                                    { AbsVal.bottom with
                                        Values = Set.singleton (Some value)
                                        Writers = Set.singleton (writer + " ApplyOps") }
                                    acc
                            | None -> { acc with Default = AbsVal.any })
                        st
                    |> Some
                | HandlerStage.Effect(ServerEffect.HostCall(fn, _, Some slot)) ->
                    Some(
                        AbsStore.write
                            (Slot.Binding slot)
                            { AbsVal.any with
                                Writers = Set.singleton (writer + " HostCall " + fn) }
                            st
                    )
                | HandlerStage.Effect(ServerEffect.RunQuery(name, _, _)) ->
                    Some(
                        AbsStore.write
                            (Slot.Binding name)
                            { AbsVal.any with
                                Writers = Set.singleton (writer + " RunQuery") }
                            st
                    )
                | HandlerStage.Effect _ -> Some st)
        (Some s)

/// One action, from one abstract store, under a placeholder environment.
and walkAction
    (ctx: WalkContext<'Action, 'Expr, 'Store, 'Effect, 'Op>)
    (visiting: Set<string>)
    (env: Map<string, AbsVal>)
    (action: 'Action)
    (s: AbsStore)
    : Flow =
    let fold = ctx.Fold
    let recur = walkAction ctx visiting env
    let describe = fold.Action.Describe action

    let sequence (members: 'Action list) (from: AbsStore) =
        members
        |> List.fold
            (fun (acc: Flow) m ->
                match acc.Normal with
                | None -> acc
                | Some cur ->
                    let r = recur m cur

                    { Normal = r.Normal
                      Final = AbsStore.joinOpt acc.Final r.Final })
            (Flow.normal from)

    match fold.Action.View action with
    | ActionView.Sequence members -> sequence members s

    | ActionView.Assign(key, value, from) ->
        if fold.Store.IsReserved key then
            // Refused by the fold: no write, and the sequence carries on.
            Flow.normal s
        else
            let slot = Slot.Binding key
            let writers = Set.singleton describe

            match value, from with
            | _, Some expr ->
                let r = resolve ctx env s expr

                let written =
                    { Values = r.Values |> Set.map Some
                      Pre = (r.PreOf = Some key)
                      Any = r.Any || (r.PreOf.IsSome && r.PreOf <> Some key)
                      Writers = Set.union writers r.Writers }

                let next =
                    if r.Unresolved then
                        AbsVal.join written (AbsStore.read slot s)
                    else
                        written

                Flow.normal (AbsStore.write slot next s)
            | Some literal, None ->
                Flow.normal (
                    AbsStore.write
                        slot
                        { AbsVal.bottom with
                            Values = Set.singleton (Some literal)
                            Writers = writers }
                        s
                )
            | None, None -> Flow.normal s

    | ActionView.Call(endpoint, declaresTarget) ->
        if declaresTarget then
            Flow.normal s
        else
            match ctx.Handlers |> Option.bind (Map.tryFind endpoint) with
            | None -> Flow.normal s
            | Some _ when visiting.Contains endpoint -> Flow.join (Flow.normal AbsStore.top) (Flow.halted AbsStore.top)
            | Some handler ->
                // A handler is its own unit: it commits or rolls itself back,
                // and an answered call never halts. The committed store is
                // also a final one: a checked session rolls an event back to it.
                match walkHandler ctx visiting endpoint handler s with
                | None -> Flow.normal s
                | Some committed ->
                    { Normal = Some(AbsStore.join s committed)
                      Final = Some committed }

    | ActionView.Require condition ->
        let r = resolve ctx env s condition

        { Normal = (if mayBeTrue r then Some s else None)
          Final = (if mayBeOther r then Some s else None) }

    | ActionView.Choose(entry, whenTrue, whenFalse, exit) ->
        let r = resolve ctx env s entry

        let arm (taken: bool) (a: 'Action) =
            if taken then
                let f = recur a s

                match exit with
                | None -> f
                | Some _ ->
                    // The exit assertion may halt after the arm, keeping it.
                    { f with
                        Final = AbsStore.joinOpt f.Final f.Normal }
            else
                Flow.empty

        let halt =
            if r.Any || r.PreOf.IsSome || r.Unresolved then
                Flow.halted s
            else
                Flow.empty

        arm (mayBeTrue r) whenTrue
        |> Flow.join (arm (r.Any || r.PreOf.IsSome || r.Values |> Set.exists (fun v -> v <> JBool true)) whenFalse)
        |> Flow.join halt

    | ActionView.Repeat(bound, body) ->
        match bound with
        | Bound.Literal count when count < 0 -> Flow.halted s
        | Bound.Literal count -> iterate count (fun i -> i = count) (recur body) s
        | Bound.Parameter(expr, lo, hi) ->
            let r = resolve ctx env s expr
            let unknown = r.Any || r.PreOf.IsSome

            let counts =
                r.Values
                |> Set.toList
                |> List.choose (fun v ->
                    match v with
                    | JInt c when c >= 0 && lo <= c && c <= hi -> Some c
                    | _ -> None)
                |> Set.ofList

            let halts =
                unknown
                || r.Unresolved
                || r.Values
                   |> Set.exists (fun v ->
                       match v with
                       | JInt c -> not (c >= 0 && lo <= c && c <= hi)
                       | _ -> true)

            let admits i =
                counts.Contains i || (unknown && i >= max lo 0 && i <= hi)

            let most =
                if unknown then hi
                elif counts.IsEmpty then -1
                else Set.maxElement counts

            let ran =
                if most < 0 then
                    Flow.empty
                else
                    iterate most admits (recur body) s

            if halts then Flow.join ran (Flow.halted s) else ran

    | ActionView.Leaf _ ->
        // A leaf never writes the store (K3). Under the reading that halts, a
        // refused leaf ends the event where it stands.
        match fold.Action.Refusals with
        | RefusalReading.Continues -> Flow.normal s
        | RefusalReading.Halts -> { Normal = Some s; Final = Some s }

    | ActionView.Each(Collection.Literal elements, placeholder, body) ->
        sequence (ActionWitness.lowered fold.Action elements placeholder body) s

    | ActionView.Each(Collection.Stored(source, ceiling), placeholder, body) ->
        if ceiling < 0 then
            Flow.halted s
        else
            let r = resolve ctx env s source

            let known =
                r.Values
                |> Set.toList
                |> List.choose (fun v ->
                    match v with
                    | JArr extent when List.length extent <= ceiling ->
                        Some(sequence (ActionWitness.lowered fold.Action extent placeholder body) s)
                    | _ -> None)
                |> List.fold Flow.join Flow.empty

            let unknown =
                if r.Any || r.PreOf.IsSome then
                    // Elements the walk cannot see: the body with the
                    // placeholder bound to anything, up to the ceiling.
                    iterate
                        ceiling
                        (fun _ -> true)
                        (walkAction ctx visiting (Map.add placeholder AbsVal.any env) body)
                        s
                else
                    Flow.empty

            let halts =
                r.Any
                || r.PreOf.IsSome
                || r.Unresolved
                || r.Values
                   |> Set.exists (fun v ->
                       match v with
                       | JArr extent -> List.length extent > ceiling
                       | _ -> true)

            Flow.join known unknown
            |> Flow.join (if halts then Flow.halted s else Flow.empty)

// ─── the claims, read concretely and abstractly ───────────────────────────────

/// A claim read on a CONCRETE state: the store's lookup and a node's label.
/// The reference reading the differential holds the real fold to, and the one
/// the spike witness's run-time check evaluates. `None` for a claim the
/// structural forms cannot state.
let holds (claim: Claim) (lookup: string -> JVal option) (label: string -> string option) : bool option =
    match claim with
    | Claim.IntWithin(key, lo, hi) ->
        Some(
            match lookup key with
            | None -> true
            | Some(JInt i) -> lo <= i && i <= hi
            | Some _ -> false
        )
    | Claim.OneOf(key, values) ->
        Some(
            match lookup key with
            | None -> true
            | Some v -> List.contains v values
        )
    | Claim.LabelOneOf(nodeId, labels) ->
        Some(
            match label nodeId with
            | Some l -> List.contains l labels
            | None -> false
        )
    | Claim.WhenThen(key, value, other, otherValue) ->
        Some((lookup key <> Some value) || (lookup other = Some otherValue))
    | Claim.Unstructured _ -> None

/// The one slot a per-slot claim is about.
let private slotOf (claim: Claim) : Slot option =
    match claim with
    | Claim.IntWithin(key, _, _)
    | Claim.OneOf(key, _) -> Some(Slot.Binding key)
    | Claim.LabelOneOf(nodeId, _) -> Some(Slot.Label nodeId)
    | Claim.WhenThen _
    | Claim.Unstructured _ -> None

/// Whether one concrete possibility of a slot satisfies a per-slot claim.
let private admitsValue (claim: Claim) (value: JVal option) =
    match claim, value with
    | Claim.LabelOneOf(_, labels), Some(JStr l) -> List.contains l labels
    | Claim.LabelOneOf _, _ -> false
    | _, None -> true
    | Claim.IntWithin(_, lo, hi), Some(JInt i) -> lo <= i && i <= hi
    | Claim.IntWithin _, Some _ -> false
    | Claim.OneOf(_, values), Some v -> List.contains v values
    | _ -> false

// ─── the verdict ───────────────────────────────────────────────────────────────

/// What defeated a claim the walk did not prove.
[<RequireQualifiedAccess>]
type Defeat =
    /// It does not hold on the initial state.
    | InitialState
    /// A handler can leave a state that breaks it: the node and event that
    /// reach the handler, and the actions whose writes reached the slot.
    | Handler of nodeId: string * event: string * writers: string list
    /// The claim is not of a form the walk reads.
    | OutsideFragment of reason: string

[<RequireQualifiedAccess>]
type Verdict =
    | Proved
    | NotProved of Defeat

/// Every handler of the tree, by node and event, over the whole traversal
/// surface — the shape `Demanded.ofTree` walks.
let handlersOf (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>) (root: 'Node) =
    let rec go (node: 'Node) =
        let own =
            witness.Dispatch.Handlers node
            |> List.map (fun (event, action) -> witness.Walk.Nodes.Id node, event, action)

        own @ (witness.Walk.Traverse node |> List.collect go)

    go root

/// The node labels the initial state holds, by node, as the state axis's
/// literal labels: a store-bound label is not a literal and has none.
let private initialLabels
    (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
    (label: 'Node -> string option)
    (root: 'Node)
    : Map<string, string> =
    let rec go (node: 'Node) =
        let own =
            match label node with
            | Some l -> [ witness.Walk.Nodes.Id node, l ]
            | None -> []

        own @ (witness.Walk.Traverse node |> List.collect go)

    go root |> Map.ofList

/// The walk's verdict on one claim: read on the concrete initial state (the
/// empty store and the tree's literal labels), then each handler walked from
/// a state where the claim's slot holds something the claim admits and every
/// other slot holds anything.
let discharge
    (witness: FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
    (ctx: WalkContext<'Action, 'Expr, 'Store, 'Effect, 'Op>)
    (label: 'Node -> string option)
    (root: 'Node)
    (claim: Claim)
    : Verdict =
    let labels = initialLabels witness label root

    match holds claim (fun _ -> None) (fun id -> Map.tryFind id labels) with
    | None -> Verdict.NotProved(Defeat.OutsideFragment "the structural forms cannot state it")
    | Some false -> Verdict.NotProved Defeat.InitialState
    | Some true ->
        match claim with
        | Claim.WhenThen(key, value, _, _) ->
            // Relational: the walk keeps each slot apart, so the one relation it
            // can show is the vacuous one, that `key` never comes to hold
            // `value` from a state where it does not.
            let pre =
                { Slots = Map.ofList [ Slot.Binding key, AbsVal.pre ]
                  Default = AbsVal.any }

            let defeated =
                handlersOf witness root
                |> List.tryPick (fun (nodeId, event, action) ->
                    let f = walkAction ctx Set.empty Map.empty action pre

                    match AbsStore.joinOpt f.Normal f.Final with
                    | Some post ->
                        let v = AbsStore.read (Slot.Binding key) post

                        if v.Any || v.Values.Contains(Some value) then
                            Some(nodeId, event)
                        else
                            None
                    | None -> None)

            match defeated with
            | None -> Verdict.Proved
            | Some _ ->
                Verdict.NotProved(
                    Defeat.OutsideFragment
                        "relational: the walk keeps each slot apart, and the first key can be written"
                )
        | _ ->
            match slotOf claim with
            | None -> Verdict.NotProved(Defeat.OutsideFragment "the structural forms cannot state it")
            | Some slot ->
                let pre =
                    { Slots = Map.ofList [ slot, AbsVal.pre ]
                      Default = AbsVal.any }

                let defeated =
                    handlersOf witness root
                    |> List.tryPick (fun (nodeId, event, action) ->
                        let f = walkAction ctx Set.empty Map.empty action pre

                        match AbsStore.joinOpt f.Normal f.Final with
                        | Some post ->
                            let v = AbsStore.read slot post

                            if v.Any || not (v.Values |> Set.forall (admitsValue claim)) then
                                Some(Defeat.Handler(nodeId, event, Set.toList v.Writers))
                            else
                                None
                        | None -> None)

                match defeated with
                | None -> Verdict.Proved
                | Some defeat -> Verdict.NotProved defeat

// ─── the toy's two structural views ───────────────────────────────────────────

/// The toy's expressions, structurally: the whole of what the walk asks of it.
let toyShape (expr: ToyDomain.ToyExpr) : ExprShape =
    match expr with
    | ToyDomain.Const value -> ExprShape.Literal value
    | ToyDomain.Read key -> ExprShape.ReadOf key
    | ToyDomain.Hole name -> ExprShape.Placeholder name
    | ToyDomain.Fail _
    | ToyDomain.Missing -> ExprShape.Unresolvable

/// The toy's one op, structurally: a relabel writes a literal label.
let toyOpWrite (op: ToyDomain.ToyOp) : (string * JVal) option =
    match op with
    | ToyDomain.Relabel(id, label) -> Some(id, JStr label)

/// A toy node's literal label, if it holds one.
let toyLabel (node: ToyDomain.ToyNode) : string option =
    match node.Label with
    | ToyDomain.Const(JStr l) -> Some l
    | _ -> None
