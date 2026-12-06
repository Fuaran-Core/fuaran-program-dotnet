/// Phase 2971: the static walk's verdict on every sample claim, and the
/// differential that holds a "proved" verdict to the REAL fold, through the
/// checked entry points Phase 2970 added (`BoundedActions.runChecked`,
/// `ServerSession.initChecked` / `dispatchChecked`), case for case.
///
/// The toy's expressions cannot state the claims (`StaticDischargeSamples`), so
/// the run-time half runs at the SPIKE WITNESS below: the toy's actions, fold,
/// store and effects unchanged, its expression type widened by the claim forms,
/// and its op channel by a guard spelling (`Relabel(id, "=a|b")` checks that the
/// node's label is one of the literals). That widening is what a domain pays to
/// make a structural claim declarable; the apparatus test pins that it moves
/// nothing the fold does.
module Fuaran.Program.Tests.StaticDischargeTests

open System
open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain
open Fuaran.Program.Tests.StaticDischargeSamples
open Fuaran.Program.Tests.StaticDischarge

// ─── the spike witness: the toy, with the claims declarable ──────────────────

/// The toy's expressions, or a structural claim.
type SpikeExpr =
    | Toy of ToyExpr
    | Claims of Claim

let private mapView (view: ActionView<ToyAction, ToyExpr>) : ActionView<ToyAction, SpikeExpr> =
    match view with
    | ActionView.Sequence members -> ActionView.Sequence members
    | ActionView.Assign(key, value, from) -> ActionView.Assign(key, value, from |> Option.map Toy)
    | ActionView.Call(endpoint, declaresTarget) -> ActionView.Call(endpoint, declaresTarget)
    | ActionView.Require condition -> ActionView.Require(Toy condition)
    | ActionView.Choose(entry, whenTrue, whenFalse, exit) ->
        ActionView.Choose(Toy entry, whenTrue, whenFalse, exit |> Option.map Toy)
    | ActionView.Repeat(Bound.Literal count, body) -> ActionView.Repeat(Bound.Literal count, body)
    | ActionView.Repeat(Bound.Parameter(count, lo, hi), body) ->
        ActionView.Repeat(Bound.Parameter(Toy count, lo, hi), body)
    | ActionView.Leaf declaration -> ActionView.Leaf declaration
    | ActionView.Each(Collection.Literal elements, placeholder, body) ->
        ActionView.Each(Collection.Literal elements, placeholder, body)
    | ActionView.Each(Collection.Stored(source, ceiling), placeholder, body) ->
        ActionView.Each(Collection.Stored(Toy source, ceiling), placeholder, body)

/// A relabel whose label starts `=` CHECKS the node's label against the `|`
/// separated literals after it, rather than writing it.
let private guardLabels (label: string) : string list option =
    if label.StartsWith("=", StringComparison.Ordinal) then
        Some(label.Substring 1 |> fun rest -> rest.Split '|' |> List.ofArray)
    else
        None

let rec private labelAt (id: string) (node: ToyNode) : string option =
    if node.Id = id then
        toyLabel node
    else
        node.Children |> List.tryPick (labelAt id)

let private storeLookup (store: ToyStore) (key: string) = Map.tryFind key store

let spikeWitness: FullWitness<ToyNode, ToyAction, SpikeExpr, ToyStore, ToyOp, ToyEffect> =
    let toy = ToyDomain.witness

    { State =
        { toy.State with
            View =
                fun op ->
                    match op with
                    | Relabel(_, label) when (guardLabels label).IsSome -> OpView.Require
                    | other -> toy.State.View other
            Stream =
                { toy.State.Stream with
                    Apply =
                        fun op tree ->
                            match op with
                            | Relabel(id, label) when (guardLabels label).IsSome ->
                                let admitted = (guardLabels label).Value

                                match labelAt id tree with
                                | Some l when List.contains l admitted -> Ok tree
                                | _ -> Error(sprintf "refused: the label of '%s' is not admitted" id)
                            | other -> toy.State.Stream.Apply other tree } }
      Walk = toy.Walk
      Dispatch =
        { Handlers = toy.Dispatch.Handlers
          Events = toy.Dispatch.Events
          Resolve = toy.Dispatch.Resolve
          Action =
            { View = view >> mapView
              Lower = toy.Dispatch.Action.Lower
              Describe = toy.Dispatch.Action.Describe
              Encode = toy.Dispatch.Action.Encode
              Decode = toy.Dispatch.Action.Decode
              Substitute = toy.Dispatch.Action.Substitute
              Placeholders = toy.Dispatch.Action.Placeholders
              Refusals = toy.Dispatch.Action.Refusals }
          Expr =
            { Resolve =
                fun store expr ->
                    match expr with
                    | Toy t -> toy.Dispatch.Expr.Resolve store t
                    | Claims claim ->
                        match holds claim (storeLookup store) (fun _ -> None) with
                        | Some b -> ExprResolution.Resolved(JBool b)
                        | None -> ExprResolution.Errored "the claim has no structural reading"
              Uses =
                fun expr ->
                    match expr with
                    | Toy t -> toy.Dispatch.Expr.Uses t
                    | Claims(Claim.IntWithin(key, _, _))
                    | Claims(Claim.OneOf(key, _)) -> [ BindingUse.State key ]
                    | Claims(Claim.WhenThen(key, _, other, _)) -> [ BindingUse.State key; BindingUse.State other ]
                    | Claims _ -> [] }
          Store = toy.Dispatch.Store
          Effect = toy.Dispatch.Effect } }

/// A claim as an invariant the spike witness checks; `None` for a claim the
/// structural forms cannot state.
let declare (c: DeclaredClaim) : Invariant<SpikeExpr, ToyOp> option =
    match c.Claim with
    | Claim.LabelOneOf(nodeId, labels) ->
        Some
            { Name = c.Name
              Condition = InvariantCondition.OverState(Relabel(nodeId, "=" + String.concat "|" labels)) }
    | Claim.Unstructured _ -> None
    | other ->
        Some
            { Name = c.Name
              Condition = InvariantCondition.OverStore(Claims other) }

// ─── the samples, walked ───────────────────────────────────────────────────────

let private seedOf (name: string) =
    ToySeeds.seeds |> List.find (fun s -> s.Name = name)

let private handlerLoop (seed: ToySeeds.ToySeed) =
    seed.Requires = ToyScenarios.HandlerLoop

/// The handlers a call can reach at the scenario's placement: none on the
/// bounded loop, `toy-relabel`'s on the handler loop.
let private reachable (seed: ToySeeds.ToySeed) =
    if handlerLoop seed then
        Some ToyServerPlacement.toyRelabel.Handlers
    else
        None

let private contextFor (seed: ToySeeds.ToySeed) : WalkContext<ToyAction, ToyExpr, ToyStore, ToyEffect, ToyOp> =
    { Fold = DispatchPosition.fold ToyDomain.witness.Dispatch
      Shape = toyShape
      OpWrite = toyOpWrite
      Handlers = reachable seed }

/// The walk's verdict on one claim of a toy scenario.
let verdictOf (seed: ToySeeds.ToySeed) (claim: Claim) : Verdict =
    discharge ToyDomain.witness (contextFor seed) toyLabel seed.Tree claim

/// Falsifiers: claims each sample's real fold BREAKS, one per placement and
/// form. They are not measured and are not a careful author's; they are what
/// the differential must catch when a walk wrongly proves them, and what a
/// sound walk must not prove.
let falsifiers: (string * DeclaredClaim) list =
    let probe sample name claim =
        sample,
        { Name = name
          Claim = claim
          Why = "a falsifier: the real fold breaks it" }

    [ probe "sequence-folds" "msg is only ever first" (Claim.OneOf("msg", [ JStr "first" ]))
      probe "choose-takes-an-arm" "true-arm means flag" (Claim.WhenThen("arm", JStr "true-arm", "flag", JBool true))
      probe "repeat-bounded" "n is at most one" (Claim.IntWithin("n", 0, 1))
      probe "handler-nested-call" "no status lands" (Claim.OneOf("status", []))
      probe "handler-op-channel" "the title stays Title" (Claim.LabelOneOf("title", [ "Title" ])) ]

// ─── the differential ──────────────────────────────────────────────────────────

/// What the real fold showed of one claim over the randomised runs: whether
/// the checked entry points ever named it as breached, and whether the
/// reference reading ever found it false on a state the fold reached.
type Observed =
    {
        CheckedBreached: bool
        /// Named at a server handler's phase boundary, where the check reads the
        /// PLANNED state, before the perform phase can still roll the plan back.
        AtHandlerBoundary: bool
        ReferenceBreached: bool
    }

[<Literal>]
let Runs = 300

[<Literal>]
let EventsPerRun = 12

/// Drive one sample's tree with random events, every run seeded, through the
/// client's checked run (bounded-loop samples) and the server session's checked
/// forms (every sample, under the handlers its placement reaches), and along
/// the UNCHECKED trajectory too, since a breach the checked run rolls back
/// would otherwise hide the next one. Answers what each declared claim showed.
let observe (seed: ToySeeds.ToySeed) (claims: DeclaredClaim list) : Map<string, Observed> =
    let declared = claims |> List.choose declare
    let names = declared |> List.map (fun i -> i.Name)

    let validation = Invariants.validate spikeWitness.State declared

    if not validation.IsEmpty then
        failwithf "%s: the declaration is refused: %A" seed.Name validation

    let events = handlersOf ToyDomain.witness seed.Tree
    let mutable checkedBreached = Set.empty<string>
    let mutable referenceBreached = Set.empty<string>
    let mutable boundaryBreached = Set.empty<string>

    let reference (store: ToyStore) (tree: ToyNode) =
        for c in claims do
            match holds c.Claim (storeLookup store) (fun id -> labelAt id tree) with
            | Some false -> referenceBreached <- referenceBreached.Add c.Name
            | _ -> ()

    let record (breaches: InvariantBreach list) =
        for b in breaches do
            checkedBreached <- checkedBreached.Add b.Invariant

    // The initial state, through the generic check both sessions start from.
    record (Invariants.breaches spikeWitness declared seed.Tree Map.empty)
    reference Map.empty seed.Tree

    let held = declared |> List.filter (fun i -> not (checkedBreached.Contains i.Name))

    let services =
        let permissive = ServerServices.createPermissive spikeWitness

        if handlerLoop seed then
            { permissive with
                Handlers = ToyServerPlacement.toyRelabel.Handlers
                Effects = ToyServerPlacement.toyRelabel.Effects }
        else
            permissive

    for run in 1..Runs do
        let rng = Random(2971 * 1000 + run)

        let script =
            if events.IsEmpty then
                []
            else
                List.init EventsPerRun (fun _ -> events[rng.Next events.Length])

        // The client: checked and unchecked trajectories.
        if not (handlerLoop seed) then
            script
            |> List.fold
                (fun (checkedStore: ToyStore, rawStore: ToyStore) (nodeId, _, action) ->
                    let checkedOutcome, (), breaches =
                        BoundedActions.runChecked spikeWitness held HandlerArm.inert nodeId action checkedStore ()

                    record breaches
                    reference checkedOutcome.Store seed.Tree

                    let raw, () =
                        BoundedActions.run spikeWitness HandlerArm.inert nodeId action rawStore ()

                    record (Invariants.storeBreaches (DispatchPosition.fold spikeWitness.Dispatch).Expr held raw.Store)
                    reference raw.Store seed.Tree
                    checkedOutcome.Store, raw.Store)
                (Map.empty, Map.empty)
            |> ignore

        // The server session: checked and unchecked trajectories.
        match ServerSession.initChecked held services Map.empty seed.Tree with
        | Error breaches -> failwithf "%s: initChecked refused claims the generic check held: %A" seed.Name breaches
        | Ok session ->
            script
            |> List.fold
                (fun
                    (checkedSession: ServerSession<_, _, _, _, _, _>, rawSession: ServerSession<_, _, _, _, _, _>)
                    (nodeId, _, action) ->
                    let nextChecked, (_: ServerStepOutput<ToyNode, ToyOp, ToyEffect, string>), byUnit =
                        ServerSession.dispatchChecked held checkedSession nodeId action

                    for unit, breaches in byUnit do
                        record breaches

                        if unit.IsSome then
                            for b in breaches do
                                boundaryBreached <- boundaryBreached.Add b.Invariant

                    reference nextChecked.Store nextChecked.BaseTree

                    let nextRaw, (_: ServerStepOutput<ToyNode, ToyOp, ToyEffect, string>) =
                        ServerSession.dispatch rawSession nodeId action

                    record (Invariants.breaches spikeWitness held nextRaw.BaseTree nextRaw.Store)
                    reference nextRaw.Store nextRaw.BaseTree
                    nextChecked, nextRaw)
                (session, session)
            |> ignore

    claims
    |> List.map (fun c ->
        c.Name,
        { CheckedBreached = checkedBreached.Contains c.Name
          AtHandlerBoundary = boundaryBreached.Contains c.Name
          ReferenceBreached = referenceBreached.Contains c.Name })
    |> Map.ofList
    |> fun observed ->
        // Declared names that are not this sample's claims would be a harness slip.
        if names |> List.exists (fun n -> not (observed.ContainsKey n)) then
            failwithf "%s: a declared name is not a claim" seed.Name

        observed

/// A claim the walk reports proved that the real fold breaks: the refutation
/// the differential exists to find.
let refutations
    (verdicts: (string * DeclaredClaim * Verdict) list)
    (observed: Map<string * string, Observed>)
    : (string * string) list =
    verdicts
    |> List.choose (fun (sample, c, verdict) ->
        match verdict, Map.tryFind (sample, c.Name) observed with
        | Verdict.Proved, Some o when o.CheckedBreached || o.ReferenceBreached -> Some(sample, c.Name)
        | _ -> None)

// ─── the result ────────────────────────────────────────────────────────────────

let private toySamples =
    samples
    |> List.choose (fun s ->
        match s.Source with
        | SampleSource.ToyScenario seed -> Some(s, seedOf seed)
        | SampleSource.SampleProgram _ -> None)

let private verdictToken (v: Verdict) =
    match v with
    | Verdict.Proved -> "proved"
    | Verdict.NotProved Defeat.InitialState -> "initial"
    | Verdict.NotProved(Defeat.Handler(nodeId, event, _)) -> sprintf "handler %s/%s" nodeId event
    | Verdict.NotProved(Defeat.OutsideFragment _) -> "outside"

/// Every sample claim's verdict, walked once (lazily, so a failing walk fails a
/// test rather than the module).
let private sampleVerdicts =
    lazy
        (toySamples
         |> List.collect (fun (sample, seed) ->
             sample.Claims |> List.map (fun c -> sample.Name, c, verdictOf seed c.Claim)))

let private falsifierVerdicts =
    lazy
        (falsifiers
         |> List.map (fun (sample, c) -> sample, c, verdictOf (seedOf sample) c.Claim))

/// What the real fold showed, for every sample claim and every falsifier.
let private observations =
    lazy
        (let bySample =
            (toySamples |> List.map (fun (s, seed) -> s.Name, seed, s.Claims))
            @ (falsifiers
               |> List.groupBy fst
               |> List.map (fun (name, group) -> name, seedOf name, List.map snd group))

         bySample
         |> List.collect (fun (name, seed, claims) ->
             observe seed claims
             |> Map.toList
             |> List.map (fun (claim, o) -> (name, claim), o))
         |> Map.ofList)

/// The verdicts the walk gives, pinned: a change to the walk or to a sample that
/// moves one is a change to the result document, and goes red here first.
let private expected: (string * string * string) list =
    [ "sequence-folds", "msg is one of the two messages", "proved"
      "sequence-folds", "an event leaves msg at the second message", "proved"
      "choose-takes-an-arm", "flag is a boolean", "proved"
      "choose-takes-an-arm", "arm names an arm", "proved"
      "repeat-bounded", "the stored count is within the repeat's declared range", "proved"
      "repeat-bounded", "seen only records yes", "proved"
      "each-over-literal", "last holds an element of the collection", "proved"
      "each-over-literal", "an event leaves last at the last element", "proved"
      "each-over-literal", "reached only records an element that passed its guard", "proved"
      "require-halts", "before only records ran", "proved"
      "require-halts", "after only records ran", "proved"
      "require-halts", "armed is only ever true", "proved"
      "require-halts", "after runs only once armed", "outside"
      "leaf-refusal-continues", "the reserved key is never written", "proved"
      "leaf-refusal-continues", "after only records ran", "proved"
      "leaf-refusal-continues", "muted is only ever true", "proved"
      "closure-free-call", "no call lands a status", "proved"
      "closure-free-call", "after only records ran", "proved"
      "refused-event", "hit only records yes", "proved"
      "fixed-base-reresolution", "msg is one of the two messages", "proved"
      "handler-op-channel", "status only records relabelled", "proved"
      "handler-op-channel", "the title is Title or Relabelled", "proved"
      "handler-op-channel", "the footer stays Footer", "proved"
      "handler-argument-policy", "a plan the policy refuses lands no status", "handler off-list/tap"
      "handler-argument-policy", "the footer stays Footer", "handler off-list/tap"
      "handler-staged-perform", "a declined perform lands no status", "handler declined/tap"
      "handler-staged-perform", "the title stays Title", "handler declined/tap"
      "handler-nested-call", "before only records ran", "proved"
      "handler-nested-call", "status only records relabelled", "proved"
      "handler-nested-call", "after copies the status the handler wrote", "handler nested/tap"
      "handler-nested-call", "the title is Title or Relabelled", "proved" ]

[<Tests>]
let tests =
    testList
        "static discharge spike (Phase 2971)"
        [ test "the spike witness moves nothing the fold does" {
              for _, seed in toySamples do
                  let events = handlersOf ToyDomain.witness seed.Tree

                  for run in 1..50 do
                      let rng = Random(run)

                      let script =
                          if events.IsEmpty then
                              []
                          else
                              List.init EventsPerRun (fun _ -> events[rng.Next events.Length])

                      script
                      |> List.fold
                          (fun (toyStore: ToyStore, spikeStore: ToyStore) (nodeId, _, action) ->
                              let a, () =
                                  BoundedActions.run ToyDomain.witness HandlerArm.inert nodeId action toyStore ()

                              let b, () =
                                  BoundedActions.run spikeWitness HandlerArm.inert nodeId action spikeStore ()

                              Expect.equal b.Store a.Store $"{seed.Name}: the store"
                              Expect.equal b.Effects a.Effects $"{seed.Name}: the effects"
                              Expect.equal b.Halted a.Halted $"{seed.Name}: the halt"
                              a.Store, b.Store)
                          (Map.empty, Map.empty)
                      |> ignore
          }

          test "every claim a structural form states is a valid declaration" {
              for sample in samples do
                  let declared = sample.Claims |> List.choose declare
                  Expect.isEmpty (Invariants.validate spikeWitness.State declared) sample.Name
          }

          test "the walk's verdicts are the pinned ones" {
              let actual =
                  sampleVerdicts.Value
                  |> List.map (fun (sample, c, v) -> sample, c.Name, verdictToken v)

              for row in actual do
                  printfn "verdict: %A" row

              Expect.equal actual expected "the verdict table"
          }

          test "differential: no claim the walk proves is breached by the real fold" {
              let found =
                  refutations (sampleVerdicts.Value @ falsifierVerdicts.Value) observations.Value

              Expect.equal found [] "a claim reported proved that the real fold breaks"
          }

          test "the walk proves no falsifier" {
              for sample, c, v in falsifierVerdicts.Value do
                  Expect.notEqual v Verdict.Proved $"{sample}: {c.Name}"
          }

          test "go-red: the differential catches a walk that proves every falsifier" {
              let lying =
                  falsifierVerdicts.Value
                  |> List.map (fun (sample, c, _) -> sample, c, Verdict.Proved)

              let found = refutations lying observations.Value

              Expect.equal
                  (List.sort found)
                  (falsifiers |> List.map (fun (sample, c) -> sample, c.Name) |> List.sort)
                  "every falsifier is caught when it is wrongly proved"
          }

          test "every breach the reference reading finds, the checked forms name too" {
              for KeyValue((sample, claim), o) in observations.Value do
                  if o.ReferenceBreached then
                      Expect.isTrue o.CheckedBreached $"{sample}: {claim}"
          }

          // The two readings differ in one place, and it is D85's: a server
          // handler is checked on its PLANNED state at the phase boundary, so a
          // plan that writes what a claim forbids is a breach there even when its
          // perform then fails and nothing it planned commits. A claim about
          // committed states only cannot be declared over such a handler.
          test "the checked forms are stricter only at a handler's boundary, on a plan that would not commit" {
              let stricter =
                  observations.Value
                  |> Map.toList
                  |> List.filter (fun (_, o) -> o.CheckedBreached && not o.ReferenceBreached)

              for (sample, claim), o in stricter do
                  Expect.isTrue o.AtHandlerBoundary $"{sample}: {claim} is named at a handler's boundary"

              Expect.equal
                  (stricter |> List.map fst |> List.sort)
                  [ "handler-staged-perform", "a declined perform lands no status"
                    "handler-staged-perform", "the title stays Title" ]
                  "the claims the boundary reads stricter than the committed state"
          }

          test "the result, counted" {
              let rows =
                  sampleVerdicts.Value
                  |> List.map (fun (sample, c, v) ->
                      let o = observations.Value[(sample, c.Name)]
                      sample, c.Name, verdictToken v, o.CheckedBreached || o.ReferenceBreached)

              for sample, claim, verdict, breached in rows do
                  printfn "result: %s | %s | %s | breached at run time: %b" sample claim verdict breached

              let sw = Diagnostics.Stopwatch.StartNew()

              for _ in 1..100 do
                  toySamples
                  |> List.iter (fun (s, seed) -> s.Claims |> List.iter (fun c -> verdictOf seed c.Claim |> ignore))

              sw.Stop()
              printfn "walk: %d claims x 100 in %d ms" (rows.Length) sw.ElapsedMilliseconds
              Expect.isNonEmpty rows "the samples have claims"
          } ]
