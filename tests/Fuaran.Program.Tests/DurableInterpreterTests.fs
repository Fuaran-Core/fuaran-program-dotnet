/// The durable interpreter at the TOY witness — what Phase 2165 (D39) added to
/// it, pinned against production:
///
///   * **the plan's entry read** (F-ENTRY): a plan that reads the world through
///     the run's `EntryReader` is journaled at its ordinal under `ReadEntry`,
///     and a re-entry of the same invocation is SERVED what the dead run's
///     entry saw — so a run killed after the op that MOVED what it read, and
///     before the stage after it, resumes against the record, stages the same
///     calls, serves the op and performs only the rest. The first case is the
///     reproduction the phase asked for first: the same interruption under a
///     witness that reads LIVE re-plans against the moved world and is refused
///     by the domain before any stage, with the stage after the op never
///     reached — the finding as it was reported on 0.7.1. A resume whose plan
///     would read another subject at that ordinal, or reach a stage where the
///     record holds a read, is refused under `durable-entry-read-diverged`
///     naming the read, never as the domain's own "nothing matched".
///   * **a plan-phase act** (Phase 2222, D63): a plan that ACTS without reading
///     — a wait between two peeks, a fold-first merge an entry read then reads
///     — through the run's `PlanActor` is journaled at its ordinal under
///     `PlanAct`, and a resume is served its answer and does not act again; a
///     resume that would act differently is refused under
///     `durable-plan-act-diverged` naming the act, and a live placement acts
///     every time it plans.
///   * **the run's prefix at the performer and the contract** (F-RECEIPTS): the
///     pre-op state and the receipts of the earlier op stages, in perform
///     order — a served stage's recorded receipt among them on a resume.
///   * **an idempotency facet per effect kind** (F-FACET): the kinds an op's
///     reach names, met per op, so a crash inside a write closes its window by
///     re-invoking while one inside a push is refused, under one declaration.
///   * **contracts composed by Program** (F-CONTRACTS): a list, checked in
///     order, the first that rejects naming the refusal.
///   * **a reconciled step** (Phase 2904, D76): a run that died inside a
///     performer stops refused and resumable; the host records whether the
///     effect committed, and the resume serves the answer or performs the step
///     once; a reconciliation of a step that is not undecided, or of one
///     already reconciled, is refused and appends nothing.
module Fuaran.Program.Tests.DurableInterpreterTests

open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Runtime
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain
open Fuaran.Program.Tests.ToyDurableReplayTests

// ─── fixtures ────────────────────────────────────────────────────────────────
//
// The process killer, the base tree and store, the registry and the journals
// are `ToyDurableReplayTests`'s, shared rather than copied.


let private labelOf (id: string) (root: ToyNode) : string option =
    let rec go (n: ToyNode) =
        if n.Id = id then
            match n.Label with
            | Const(JStr label) -> Some label
            | _ -> None
        else
            n.Children |> List.tryPick go

    go root

let private relabel (id: string) (label: string) (root: ToyNode) : ToyNode =
    let rec go (n: ToyNode) =
        if n.Id = id then
            { n with Label = Const(JStr label) }
        else
            { n with
                Children = n.Children |> List.map go }

    go root

let private counting (count: int ref) (answer: string) =
    fun (_: JVal) ->
        count.Value <- count.Value + 1
        Ok(JStr answer)

let private run
    (witnessOf: EntryReader -> FullWitness<ToyNode, ToyAction, ToyExpr, ToyStore, ToyOp, ToyEffect>)
    (services: DurableServices)
    (invocation: string)
    (registry: ServerEffectRegistry)
    (performance: OpPerformance<ToyNode, ToyOp>)
    (handler: Handler<ToyAction, ToyOp>)
    =
    Durable.runReading
        witnessOf
        services
        invocation
        registry
        performance
        Fuaran.Compute.DataFrame.noResolve
        "node"
        handler
        emptyStore

// ─── the world a plan reads ──────────────────────────────────────────────────

/// A world the plan reads and the op performer moves: keyed slots.
type private World() =
    let slots = System.Collections.Generic.Dictionary<string, string>()
    member _.Set(key: string, value: string) = slots[key] <- value
    member _.Remove(key: string) = slots.Remove key |> ignore
    member _.Holds(key: string) = slots.ContainsKey key

    /// The live read, as the host encodes it for the journal: the slot's value,
    /// or the empty object for a slot the world no longer holds.
    member _.Read(key: string) : Result<JVal, string> =
        match slots.TryGetValue key with
        | true, value -> Ok(JStr value)
        | _ -> Ok(JObj [])

/// The marker a label carries to say "read this slot of the world at plan
/// time": `Relabel(id, "@world:<slot>")` relabels `id` with what the world
/// holds under `<slot>`, and is refused by the domain — as the domain's own
/// `no-match` — when the world no longer holds it. That is the shape the
/// finding described: a plan that reads a value its own op will move.
let private readingMarker = "@world:"

let private slotOf (label: string) : string option =
    if label.StartsWith readingMarker then
        Some(label.Substring readingMarker.Length)
    else
        None

/// The toy witness whose `Apply` reads the world through `reader` — the host's
/// part of the entry read: the subject is the slot's name, the live read is
/// the world's, and the served value is decoded by the same `Apply`.
let private readingWitness (world: World) (reader: EntryReader) =
    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) ->
                                    match slotOf label with
                                    | None -> Ok(relabel id label tree)
                                    | Some slot ->
                                        match reader slot (fun () -> world.Read slot) with
                                        | Error reason -> Error reason
                                        | Ok(JStr value) -> Ok(relabel id value tree)
                                        | Ok _ -> Error("no-match: the world holds no " + slot) } } }

/// The witness that reads LIVE whatever interpreter runs it — a host that has
/// not adopted `runReading`, which is every host before this phase.
let private liveReadingWitness (world: World) =
    fun (_: EntryReader) -> readingWitness world EntryReader.live

/// The handler the finding describes: ONE op whose plan reads the slot and
/// whose performance retires it, then a host call — so the stage after the op
/// is what an interruption between the two leaves undone.
let private readThenRetireThenAudit: Handler<ToyAction, ToyOp> =
    { Name = "retire"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", readingMarker + "bundle") ])
          Effect(ServerEffect.HostCall("audit", JStr "retired", None)) ] }

/// The same handler reading ANOTHER slot — the resume that would plan
/// differently.
let private readOtherThenAudit: Handler<ToyAction, ToyOp> =
    { Name = "retire-other"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", readingMarker + "other") ])
          Effect(ServerEffect.HostCall("audit", JStr "retired", None)) ] }

/// A handler that reads nothing at its first call — an op stage where the
/// record holds the read.
let private noReadThenAudit: Handler<ToyAction, ToyOp> =
    { Name = "no-read"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", "Edited") ])
          Effect(ServerEffect.HostCall("audit", JStr "retired", None)) ] }

/// The op performer the finding describes: performing the op MOVES what the
/// plan read — the slot is retired from the world — and answers the label it
/// landed as its receipt.
let private retiring (world: World) (performed: int ref) : OpPerformance<ToyNode, ToyOp> =
    OpPerformance.performedWithDetail (fun state op ->
        performed.Value <- performed.Value + 1

        match op with
        | Relabel(id, _) ->
            world.Remove "bundle"
            Ok(JStr(labelOf id state |> Option.defaultValue "")))

/// The whole interruption: the world holds the bundle, the run reads it, the
/// op retires it and is journaled, and the process dies at the host call's
/// attempt. Answers the journal the death left and what the dead run's plan
/// read.
let private interruptedOver (journal: EffectJournal) =
    let world = World()
    world.Set("bundle", "Live")
    let audits = ref 0
    let performed = ref 0

    let died =
        crashing (fun () ->
            run
                (readingWitness world)
                (DurableServices.create
                 |> DurableServices.withJournal (dyingBeforeAttempting 2 journal))
                "inv"
                (registryOf [ "audit", counting audits "recorded" ])
                (retiring world performed)
                readThenRetireThenAudit)

    Expect.isTrue died "the fixture's process died at the host call's attempt"
    Expect.equal performed.Value 1 "the op performed before the death"
    Expect.equal audits.Value 0 "the host call never reached the world"
    Expect.isFalse (world.Holds "bundle") "the op MOVED what the plan read"
    world

/// The interruption over a fresh in-memory journal, answering both.
let private interrupted () =
    let journal = freshJournal ()
    interruptedOver journal, journal

// ─── F-ENTRY ─────────────────────────────────────────────────────────────────

let private entryRead =
    testList
        "the plan's entry read (F-ENTRY)"
        [ test
              "premise: under a live-reading witness the resume re-plans against the moved world and is refused before any stage — the finding as reported" {
              let world, journal = interrupted ()
              let audits = ref 0
              let performed = ref 0

              let resumed =
                  run
                      (liveReadingWitness world)
                      (DurableServices.create |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [ "audit", counting audits "recorded" ])
                      (retiring world performed)
                      readThenRetireThenAudit

              Expect.isFalse resumed.Outcome.Committed "the resume did not commit"

              Expect.equal
                  resumed.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", "no-match: the world holds no bundle") ]
                  "the domain's own refusal, from the plan phase, naming nothing about the resume"

              Expect.equal performed.Value 0 "the journaled op stage was never reached"
              Expect.equal audits.Value 0 "the stage after it stays undone: the host call never ran"
              Expect.isEmpty resumed.Replayed "nothing was served"
          }

          test
              "the entry read is journaled at its ordinal: ReadEntry, the slot as subject, what the world answered as its value" {
              let world = World()
              world.Set("bundle", "Live")
              let journal = freshJournal ()

              let outcome =
                  run
                      (readingWitness world)
                      (DurableServices.create |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [ "audit", fun _ -> Ok(JStr "recorded") ])
                      (retiring world (ref 0))
                      readThenRetireThenAudit

              Expect.isTrue outcome.Outcome.Committed "the run committed"
              Expect.equal outcome.Invoked [ 0; 1; 2 ] "the read, the op stage and the host call, in one sequence"

              let entries = journal.Read "inv" |> List.filter (fun e -> e.Step = 0)

              Expect.equal
                  entries
                  [ { Invocation = "inv"
                      Step = 0
                      Capability = Durable.EntryReadCapability
                      Subject = Some "bundle"
                      Phase = JournalPhase.Attempted }
                    { Invocation = "inv"
                      Step = 0
                      Capability = Durable.EntryReadCapability
                      Subject = Some "bundle"
                      Phase = JournalPhase.Completed(JStr "Live") } ]
                  "attempted, then completed with the value the world answered"

              Expect.equal
                  (labelOf "title" outcome.Outcome.Store.Tree)
                  (Some "Live")
                  "the plan relabelled with what it read"
          }

          test
              "killed between the op and the host call, a FRESH file store serves the dead run's entry read and its op stage (Phase 2589)" {
              withDirectory (fun directory ->
                  let world = interruptedOver (JournalStore.file directory).Journal
                  let store = JournalStore.file directory
                  let audits = ref 0
                  let performed = ref 0

                  let resumed =
                      run
                          (readingWitness world)
                          (DurableServices.create |> DurableServices.withStore store)
                          "inv"
                          (registryOf [ "audit", counting audits "recorded" ])
                          (retiring world performed)
                          readThenRetireThenAudit

                  Expect.isTrue resumed.Outcome.Committed "the resumed run committed"
                  Expect.equal resumed.Replayed [ 0; 1 ] "the entry read and the op stage were served from disk"
                  Expect.equal performed.Value 0 "the op was not performed a second time"
                  Expect.equal audits.Value 1 "the host call reached the world exactly once"

                  Expect.equal
                      (labelOf "title" resumed.Outcome.Store.Tree)
                      (Some "Live")
                      "the resumed plan relabelled with what the DEAD process read"

                  Expect.equal (store.Close "inv") (Ok()) "the completed run closes")
          }

          test
              "resumed under runReading, the plan observes the journaled entry: the op is served, only the host call reaches the world, and the run commits" {
              let world, journal = interrupted ()
              let audits = ref 0
              let performed = ref 0

              let resumed =
                  run
                      (readingWitness world)
                      (DurableServices.create |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [ "audit", counting audits "recorded" ])
                      (retiring world performed)
                      readThenRetireThenAudit

              Expect.isTrue resumed.Outcome.Committed "the resumed run committed"
              Expect.equal resumed.Replayed [ 0; 1 ] "the entry read and the op stage were served"
              Expect.equal resumed.Invoked [ 2 ] "only the host call was invoked"
              Expect.isEmpty resumed.Indeterminate "nothing was undecided"
              Expect.equal performed.Value 0 "the op was not performed a second time"
              Expect.equal audits.Value 1 "the host call reached the world exactly once"

              Expect.equal
                  (labelOf "title" resumed.Outcome.Store.Tree)
                  (Some "Live")
                  "the resumed plan relabelled with what the DEAD run read, not with the moved world"

              Expect.equal
                  resumed.Outcome.Performed
                  [ "ApplyOps"; "host:audit" ]
                  "the audit trail is the uninterrupted run's: the op stage once, then the host call"

              let attempts =
                  journal.Read "inv"
                  |> List.filter (fun e -> e.Phase = JournalPhase.Attempted)
                  |> List.countBy _.Step

              Expect.all attempts (fun (_, n) -> n = 1) "no step was attempted twice"
          }

          test
              "a fresh invocation against the moved world reads live and is refused by the domain: the record is the invocation's, never the world's" {
              let world, _ = interrupted ()

              let fresh =
                  run
                      (readingWitness world)
                      (DurableServices.create |> DurableServices.withJournal (freshJournal ()))
                      "another"
                      (registryOf [ "audit", fun _ -> Ok(JStr "recorded") ])
                      (retiring world (ref 0))
                      readThenRetireThenAudit

              Expect.isFalse fresh.Outcome.Committed "a new invocation sees the world as it is"

              Expect.equal
                  fresh.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", "no-match: the world holds no bundle") ]
                  "and is refused by the domain"
          }

          test
              "a resume whose plan reads ANOTHER subject at the read's ordinal is refused naming the read, before any stage" {
              let world, journal = interrupted ()
              let audits = ref 0
              let performed = ref 0

              let resumed =
                  run
                      (readingWitness world)
                      (DurableServices.create |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [ "audit", counting audits "recorded" ])
                      (retiring world performed)
                      readOtherThenAudit

              Expect.isFalse resumed.Outcome.Committed "refused"

              Expect.equal
                  resumed.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", DurableCode.entryReadDiverged "other") ]
                  "the typed refusal names the read the resumed plan would make"

              Expect.equal performed.Value 0 "no stage was reached"
              Expect.equal audits.Value 0 "no stage was reached"
          }

          test
              "a resume whose plan reaches an op stage where the record holds the read is refused naming the recorded read" {
              let world, journal = interrupted ()
              let audits = ref 0
              let performed = ref 0

              let resumed =
                  run
                      (readingWitness world)
                      (DurableServices.create |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [ "audit", counting audits "recorded" ])
                      (retiring world performed)
                      noReadThenAudit

              Expect.isFalse resumed.Outcome.Committed "refused"

              Expect.equal
                  resumed.Outcome.Diagnostics
                  [ ServerDiagnostic.PerformFailed("ApplyOps", DurableCode.entryReadDiverged "bundle") ]
                  "the refusal names the read the dead run made where this plan performs"

              Expect.equal performed.Value 0 "the op was not performed"
              Expect.equal audits.Value 0 "the host call was not reached"
          }

          test
              "runWith is runReading over a witness that ignores the reader: a plan that reads nothing journals no read" {
              let journal = freshJournal ()

              let outcome =
                  Durable.runWith
                      witness
                      (DurableServices.create |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [ "audit", fun _ -> Ok(JStr "recorded") ])
                      (OpPerformance.performedWithoutReceipt (fun _ _ -> Ok()))
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      noReadThenAudit
                      emptyStore

              Expect.isTrue outcome.Outcome.Committed "committed"

              Expect.isFalse
                  (journal.Read "inv"
                   |> List.exists (fun e -> e.Capability = Durable.EntryReadCapability))
                  "no ReadEntry step"

              Expect.equal outcome.Invoked [ 0; 1 ] "the op stage and the host call, from ordinal zero"
          } ]

// ─── a plan-phase ACT (Phase 2222, D63) ──────────────────────────────────────
//
// The plane probe's two instances of one missing arm: a wait that peeks a
// queue, SLEEPS and peeks again, and a fold-first merge an entry read then
// reads. The toy's stand-ins: the marker `@act:<name>` performs the named act
// through the run's `PlanActor` and relabels with what the act answered (a
// non-string answer leaves the tree as it was); `@world:<slot>` reads as
// above.

let private actingMarker = "@act:"

let private actOf (label: string) : string option =
    if label.StartsWith actingMarker then
        Some(label.Substring actingMarker.Length)
    else
        None

/// The toy witness whose `Apply` reads the world through the plan's reader and
/// performs acts through the plan's actor — `acts` is the host's own table of
/// what each act does.
let private actingWitness (world: World) (plan: PlanRecorders) (acts: Map<string, unit -> Result<JVal, string>>) =
    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) ->
                                    match slotOf label, actOf label with
                                    | Some slot, _ ->
                                        match plan.Read slot (fun () -> world.Read slot) with
                                        | Error reason -> Error reason
                                        | Ok(JStr value) -> Ok(relabel id value tree)
                                        | Ok _ -> Error("no-match: the world holds no " + slot)
                                    | None, Some name ->
                                        match Map.tryFind name acts with
                                        | None -> Error("no-act: " + name)
                                        | Some act ->
                                            match plan.Act name act with
                                            | Error reason -> Error reason
                                            | Ok(JStr answer) -> Ok(relabel id answer tree)
                                            | Ok _ -> Ok tree
                                    | None, None -> Ok(relabel id label tree) } } }

let private runPlanning
    (witnessOf: PlanRecorders -> FullWitness<ToyNode, ToyAction, ToyExpr, ToyStore, ToyOp, ToyEffect>)
    (services: DurableServices)
    (registry: ServerEffectRegistry)
    (handler: Handler<ToyAction, ToyOp>)
    =
    Durable.runPlanning
        witnessOf
        services
        "inv"
        registry
        OpPerformance.InMemory
        Fuaran.Compute.DataFrame.noResolve
        "node"
        handler
        emptyStore

/// One ApplyOps stage of three relabels, then the host call.
let private threeThenAudit (name: string) (title: string) (footer: string) (again: string) =
    { Name = name
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", title); Relabel("footer", footer); Relabel("title", again) ])
          Effect(ServerEffect.HostCall("audit", JStr "waited", None)) ] }

/// The gate wait: peek the gate, pause, peek again, then the host call.
let private peekPausePeek: Handler<ToyAction, ToyOp> =
    threeThenAudit "wait" (readingMarker + "gate") (actingMarker + "pause") (readingMarker + "gate")

/// The same wait performing ANOTHER act where the recorded run paused.
let private peekFetchPeek: Handler<ToyAction, ToyOp> =
    threeThenAudit "wait-fetch" (readingMarker + "gate") (actingMarker + "fetch") (readingMarker + "gate")

/// The same wait READING where the recorded run paused.
let private peekPeekPeek: Handler<ToyAction, ToyOp> =
    threeThenAudit "wait-read" (readingMarker + "gate") (readingMarker + "gate") (readingMarker + "gate")

/// Fold-first: merge, then read what the merge left, then the host call.
let private mergeThenRead: Handler<ToyAction, ToyOp> =
    { Name = "fold-first"
      Stages =
        [ Effect(
              ServerEffect.ApplyOps
                  [ Relabel("footer", actingMarker + "merge")
                    Relabel("title", readingMarker + "gate") ]
          )
          Effect(ServerEffect.HostCall("audit", JStr "merged", None)) ] }

/// The acts the toy host performs, each counted: `pause` is the sleep's
/// stand-in, `fetch` a different act, `merge` the fold-first stand-in that
/// WRITES what the read after it reads.
let private actsOf (world: World) (pauses: int ref) (fetches: int ref) (merges: int ref) =
    Map.ofList
        [ "pause",
          fun () ->
              pauses.Value <- pauses.Value + 1
              Ok(JStr "paused")
          "fetch",
          fun () ->
              fetches.Value <- fetches.Value + 1
              Ok(JStr "fetched")
          "merge",
          fun () ->
              merges.Value <- merges.Value + 1
              world.Set("gate", "Merged")
              Ok(JObj []) ]

let private bound (world: World) (pauses: int ref) (plan: PlanRecorders) =
    actingWitness world plan (actsOf world pauses (ref 0) (ref 0))

/// The act routed ROUND the run's actor: it reads through the bound reader and
/// performs its act live — the falsifier for the first case.
let private routedRound (world: World) (pauses: int ref) (plan: PlanRecorders) =
    actingWitness world { plan with Act = PlanActor.live } (actsOf world pauses (ref 0) (ref 0))

let private auditing (audits: int ref) =
    registryOf [ "audit", counting audits "recorded" ]

/// The gate wait killed AFTER its pause, at the second peek's attempt, with
/// the plan built by `witnessOf`. Answers the world, the journal and the
/// pause count the dead run left.
let private waitKilledAfterPause (witnessOf: World -> int ref -> PlanRecorders -> _) =
    let world = World()
    world.Set("gate", "Busy")
    let journal = freshJournal ()
    let pauses = ref 0

    let died =
        crashing (fun () ->
            runPlanning
                (witnessOf world pauses)
                (DurableServices.create
                 |> DurableServices.withJournal (dyingBeforeAttempting 2 journal))
                (auditing (ref 0))
                peekPausePeek)

    Expect.isTrue died "the fixture's process died at the second peek"
    Expect.equal pauses.Value 1 "the pause was performed before the death"
    // The gate moves while the process is down: the resumed second peek, which
    // the dead run never journaled, reads it live.
    world.Set("gate", "Free")
    world, journal, pauses

let private resumed (journal: EffectJournal) (audits: int ref) handler witnessOf =
    runPlanning witnessOf (DurableServices.create |> DurableServices.withJournal journal) (auditing audits) handler

let private planAct =
    testList
        "a plan-phase act (Phase 2222)"
        [ test "killed after the act and resumed, the wait pauses zero more times and plans the same calls" {
              let world, journal, pauses = waitKilledAfterPause bound
              let audits = ref 0
              let outcome = resumed journal audits peekPausePeek (bound world pauses)

              Expect.isTrue outcome.Outcome.Committed "the resumed run committed"
              Expect.equal pauses.Value 1 "the pause was SERVED, not performed again"
              Expect.equal outcome.Replayed [ 0; 1 ] "the first peek and the pause were served"
              Expect.equal outcome.Invoked [ 2; 3 ] "the second peek and the host call ran"
              Expect.equal audits.Value 1 "the host call reached the world once"

              let uninterrupted =
                  let fresh = World()
                  fresh.Set("gate", "Free")
                  resumed (freshJournal ()) (ref 0) peekPausePeek (bound fresh (ref 0))

              Expect.equal
                  outcome.Outcome.Performed
                  uninterrupted.Outcome.Performed
                  "the resumed plan staged the calls an uninterrupted wait stages"

              Expect.equal
                  (labelOf "footer" outcome.Outcome.Store.Tree)
                  (Some "paused")
                  "the plan saw the act's recorded answer"

              Expect.equal
                  (labelOf "title" outcome.Outcome.Store.Tree)
                  (Some "Free")
                  "the second peek, never journaled, read the gate as it is now"

              Expect.equal
                  (journal.Read "inv" |> List.filter (fun e -> e.Step = 1))
                  [ { Invocation = "inv"
                      Step = 1
                      Capability = Durable.PlanActCapability
                      Subject = Some "pause"
                      Phase = JournalPhase.Attempted }
                    { Invocation = "inv"
                      Step = 1
                      Capability = Durable.PlanActCapability
                      Subject = Some "pause"
                      Phase = JournalPhase.Completed(JStr "paused") } ]
                  "journaled as an ACT under PlanAct, the act's name its subject and its answer the value"
          }

          test "GO RED: with the act routed round the run's actor, the same resume pauses a second time" {
              let world, journal, pauses = waitKilledAfterPause routedRound
              let outcome = resumed journal (ref 0) peekPausePeek (routedRound world pauses)

              // Routed round the actor the act takes no ordinal: the dead run
              // journaled peek, peek, and the resume performs the act again.
              Expect.equal pauses.Value 2 "the act ran again: the first case's assertion fails"
              Expect.isTrue outcome.Outcome.Committed "and nothing refused it, which is the hazard"
          }

          test
              "a resume whose plan would perform a DIFFERENT act at that ordinal is refused naming the act, before it is performed" {
              let world, journal, pauses = waitKilledAfterPause bound
              let fetches = ref 0
              let audits = ref 0

              let outcome =
                  resumed journal audits peekFetchPeek (fun plan ->
                      actingWitness world plan (actsOf world pauses fetches (ref 0)))

              Expect.isFalse outcome.Outcome.Committed "refused"

              Expect.equal
                  outcome.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", DurableCode.planActDiverged "fetch") ]
                  "the refusal names the act the resumed plan would perform, as an act"

              Expect.equal fetches.Value 0 "the other act was not performed"
              Expect.equal pauses.Value 1 "nor the recorded one again"
              Expect.equal audits.Value 0 "no stage was reached"
          }

          test "a resume whose plan would READ where the record holds an act is refused naming the recorded act" {
              let world, journal, pauses = waitKilledAfterPause bound
              let outcome = resumed journal (ref 0) peekPeekPeek (bound world pauses)

              Expect.equal
                  outcome.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", DurableCode.planActDiverged "pause") ]
                  "an act skipped is an act diverged, never a read"
          }

          test "a live (non-durable) placement performs the act every time it plans" {
              let world = World()
              world.Set("gate", "Busy")
              let pauses = ref 0
              let live (_: PlanRecorders) = bound world pauses PlanRecorders.live

              for _ in 1..2 do
                  let outcome = resumed (freshJournal ()) (ref 0) peekPausePeek live
                  Expect.isTrue outcome.Outcome.Committed "each run committed"

              Expect.equal pauses.Value 2 "two plans, two pauses: nothing journaled, nothing served"

              let journal = freshJournal ()

              let died =
                  crashing (fun () ->
                      runPlanning
                          live
                          (DurableServices.create
                           |> DurableServices.withJournal (dyingBeforeAttempting 0 journal))
                          (auditing (ref 0))
                          peekPausePeek)

              Expect.isTrue died "killed at the host call"
              resumed journal (ref 0) peekPausePeek live |> ignore
              Expect.equal pauses.Value 4 "and a resumed live plan pauses again"
          }

          test
              "an act that WRITES, killed after the act and resumed, is performed zero more times and the read after it sees what it left" {
              let world = World()
              let merges = ref 0
              let journal = freshJournal ()
              let audits = ref 0

              let witnessOf plan =
                  actingWitness world plan (actsOf world (ref 0) (ref 0) merges)

              let died =
                  crashing (fun () ->
                      runPlanning
                          witnessOf
                          (DurableServices.create
                           |> DurableServices.withJournal (dyingBeforeAttempting 1 journal))
                          (auditing audits)
                          mergeThenRead)

              Expect.isTrue died "the process died after the merge, at the read's attempt"
              Expect.equal merges.Value 1 "the merge was performed"

              let outcome = resumed journal audits mergeThenRead witnessOf

              Expect.isTrue outcome.Outcome.Committed "the resumed run committed"
              Expect.equal merges.Value 1 "the merge was served, not performed again"
              Expect.equal outcome.Replayed [ 0 ] "the act was served"
              Expect.equal outcome.Invoked [ 1; 2 ] "the read and the host call ran"

              Expect.equal
                  (labelOf "title" outcome.Outcome.Store.Tree)
                  (Some "Merged")
                  "the entry read after the act read the value the act left"

              Expect.equal audits.Value 1 "the host call reached the world once"
          }

          test
              "a process that died INSIDE an act is refused as indeterminate, unless the host declared that act safe to repeat" {
              let world = World()
              world.Set("gate", "Busy")
              let pauses = ref 0
              let journal = freshJournal ()

              let dyingPause () =
                  pauses.Value <- pauses.Value + 1

                  if pauses.Value = 1 then
                      raise (ProcessDied "inside the pause")

                  Ok(JStr "paused")

              let witnessOf plan =
                  actingWitness world plan (Map.ofList [ "pause", dyingPause ])

              let died = crashing (fun () -> resumed journal (ref 0) peekPausePeek witnessOf)

              Expect.isTrue died "the process died inside the pause"

              let refused = resumed journal (ref 0) peekPausePeek witnessOf

              Expect.equal
                  refused.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", DurableCode.IndeterminateStep) ]
                  "an undeclared act is NonIdempotent: the window is refused"

              Expect.equal pauses.Value 1 "and not performed again"

              let declared =
                  runPlanning
                      witnessOf
                      (DurableServices.create
                       |> DurableServices.withJournal journal
                       |> DurableServices.declaringPlanAct "pause" IdempotencyFacet.Idempotent)
                      (auditing (ref 0))
                      peekPausePeek

              Expect.isTrue declared.Outcome.Committed "a declared-idempotent act closes its window by acting again"
              Expect.equal pauses.Value 2 "performed once more"
              Expect.isEmpty declared.Overrides "with no override to record"
          } ]

// ─── F-RECEIPTS ──────────────────────────────────────────────────────────────

let private twoEdits: Handler<ToyAction, ToyOp> =
    { Name = "two-edits"
      Stages = [ Effect(ServerEffect.ApplyOps [ Relabel("title", "One"); Relabel("footer", "Two") ]) ] }

/// A performer that records the prefix it was handed per op and answers the
/// label it landed.
let private recordingPrefix (seen: System.Collections.Generic.List<string * string option * OpReceipt list>) =
    OpPerformance.performedWithPrefix (fun prefix state op ->
        match op with
        | Relabel(id, label) ->
            seen.Add(id, labelOf id prefix.Before, prefix.Receipts)
            Ok(OpReceipt.ofDetail (JStr label)))

let private prefix =
    testList
        "the run's prefix at the performer and the contract (F-RECEIPTS)"
        [ test
              "each op stage is handed the state it was applied TO and the receipts of the stages before it, in perform order" {
              let seen = System.Collections.Generic.List<_>()

              let outcome =
                  Handler.runWith
                      witness
                      (registryOf [])
                      (recordingPrefix seen)
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      twoEdits
                      emptyStore

              Expect.isTrue outcome.Committed "committed"

              Expect.equal
                  (List.ofSeq seen)
                  [ "title", Some "Draft", []
                    "footer", Some "Plain", [ OpReceipt.ofDetail (JStr "One") ] ]
                  "the first op saw the entry state and no receipts; the second saw the first's receipt"
          }

          test "a contract can state what an op OWED and be checked: the first op owed nothing, the second one receipt" {
              let owed (n: int) : OpContract<ToyNode, ToyOp> =
                  { Name = sprintf "owed-%d" n
                    Holds = fun prefix _ _ _ -> List.length prefix.Receipts = n }

              let honest =
                  Handler.runWith
                      witness
                      (registryOf [])
                      (OpPerformance.performedChecked
                          [ { Name = "owed-its-position"
                              Holds =
                                fun prefix _ op _ ->
                                    match op with
                                    | Relabel("title", _) -> prefix.Receipts = []
                                    | Relabel _ -> prefix.Receipts = [ OpReceipt.ofDetail (JStr "One") ] } ]
                          (fun _ _ op ->
                              match op with
                              | Relabel(_, label) -> Ok(OpReceipt.ofDetail (JStr label))))
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      twoEdits
                      emptyStore

              Expect.isTrue honest.Committed "a contract over the prefix holds where the prefix is what it says"

              let lying =
                  Handler.runWith
                      witness
                      (registryOf [])
                      (OpPerformance.performedChecked [ owed 2 ] (fun _ _ op ->
                          match op with
                          | Relabel(_, label) -> Ok(OpReceipt.ofDetail (JStr label))))
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      twoEdits
                      emptyStore

              Expect.isFalse lying.Committed "refused"

              Expect.equal
                  lying.Diagnostics
                  [ ServerDiagnostic.PerformFailed("ApplyOps", "return-contract:owed-2") ]
                  "the contract that refused, named, at the first op"

              Expect.equal lying.Performed [] "nothing was reported performed"
          }

          test "on a resume the served stage's RECORDED receipt is in the prefix the next performer is handed" {
              let journal = freshJournal ()
              let seen = System.Collections.Generic.List<_>()

              let died =
                  crashing (fun () ->
                      Durable.runWith
                          witness
                          (DurableServices.create
                           |> DurableServices.withJournal (dyingBeforeAttempting 1 journal))
                          "inv"
                          (registryOf [])
                          (recordingPrefix seen)
                          Fuaran.Compute.DataFrame.noResolve
                          "node"
                          twoEdits
                          emptyStore)

              Expect.isTrue died "died between the two op stages"
              Expect.equal (List.ofSeq seen |> List.map (fun (id, _, _) -> id)) [ "title" ] "the first op performed"
              seen.Clear()

              let resumed =
                  Durable.runWith
                      witness
                      (DurableServices.create |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [])
                      (recordingPrefix seen)
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      twoEdits
                      emptyStore

              Expect.isTrue resumed.Outcome.Committed "committed"
              Expect.equal resumed.Replayed [ 0 ] "the first op was served"

              Expect.equal
                  (List.ofSeq seen)
                  [ "footer", Some "Plain", [ OpReceipt.ofDetail (JStr "One") ] ]
                  "the second op's performer was handed the served receipt as its prefix"
          } ]

// ─── F-FACET ─────────────────────────────────────────────────────────────────

/// The toy witness with a reach that names an effect KIND per op: the title's
/// relabel is a `write`, the footer's a `push`.
let private kindedWitness =
    { witness with
        State =
            { witness.State with
                Reach =
                    fun op ->
                        match op with
                        | Relabel(id, _) ->
                            { Arguments = [ (if id = "title" then "write" else "push"), id ]
                              Destination = EffectDestination.Absent } } }

/// An op performer that performs the relabel of `victim` and then dies — the
/// crash inside the indeterminate window.
let private dyingInside (victim: string) (performed: int ref) : OpPerformance<ToyNode, ToyOp> =
    OpPerformance.performedWithoutReceipt (fun _ op ->
        performed.Value <- performed.Value + 1

        match op with
        | Relabel(id, _) when id = victim -> raise (ProcessDied "inside the op")
        | _ -> Ok())

let private oneEdit (id: string) : Handler<ToyAction, ToyOp> =
    { Name = "edit-" + id
      Stages = [ Effect(ServerEffect.ApplyOps [ Relabel(id, "Edited") ]) ] }

let private perKind =
    DurableServices.create
    |> DurableServices.declaringOpKind "write" IdempotencyFacet.Idempotent
    |> DurableServices.declaringOpKind "push" IdempotencyFacet.NonIdempotent

let private crashInside (id: string) =
    let journal = freshJournal ()
    let performed = ref 0

    let died =
        crashing (fun () ->
            Durable.runWith
                kindedWitness
                (perKind |> DurableServices.withJournal journal)
                "inv"
                (registryOf [])
                (dyingInside id performed)
                Fuaran.Compute.DataFrame.noResolve
                "node"
                (oneEdit id)
                emptyStore)

    Expect.isTrue died "the fixture died inside the op"
    Expect.equal performed.Value 1 "the op was attempted once"
    journal

let private facet =
    testList
        "an idempotency facet per effect kind (F-FACET)"
        [ test
              "the facet of an op is the meet over the kinds its reach names; an undeclared kind reads as the whole-performer declaration" {
              let facets = perKind.Performers

              Expect.equal (PerformerFacets.opFacetOf [ "write" ] facets) IdempotencyFacet.Idempotent "a write"
              Expect.equal (PerformerFacets.opFacetOf [ "push" ] facets) IdempotencyFacet.NonIdempotent "a push"

              Expect.equal
                  (PerformerFacets.opFacetOf [ "write"; "push" ] facets)
                  IdempotencyFacet.NonIdempotent
                  "an op that both writes and pushes repeats as a push does"

              Expect.equal
                  (PerformerFacets.opFacetOf [ "commit" ] facets)
                  IdempotencyFacet.NonIdempotent
                  "a kind nobody declared, with no whole-performer declaration, is non-idempotent"

              Expect.equal
                  (PerformerFacets.opFacetOf
                      [ "commit" ]
                      (PerformerFacets.declareOpPerformer IdempotencyFacet.IdempotentWithStore facets))
                  IdempotencyFacet.IdempotentWithStore
                  "a kind nobody declared reads as the whole-performer declaration where one was made"

              Expect.equal
                  (PerformerFacets.opFacetOf [] facets)
                  IdempotencyFacet.NonIdempotent
                  "an op naming no kind reads as the whole-performer declaration"

              Expect.equal
                  (PerformerFacets.opPerformerFacet facets)
                  IdempotencyFacet.NonIdempotent
                  "the arm as a whole, with a push declared, is non-idempotent: the static reading is the meet"

              Expect.equal
                  (PerformerFacets.opPerformerFacet (
                      PerformerFacets.none
                      |> PerformerFacets.declareOpKind "write" IdempotencyFacet.Idempotent
                  ))
                  IdempotencyFacet.Idempotent
                  "an arm whose every declared kind is idempotent is idempotent"

              Expect.isTrue (PerformerFacets.isOpPerformerDeclared facets) "declaring a kind declares the performer"

              Expect.equal
                  (Durable.opKinds kindedWitness.State (Relabel("title", "x")))
                  [ "write" ]
                  "the kinds of an op are the argument names its reach declares"

              Expect.equal
                  (Durable.opKinds witness.State (Relabel("title", "x")))
                  [ "target" ]
                  "and at the plain toy witness, its one reach argument"
          }

          test
              "a crash inside a WRITE closes its window by re-invoking: the kind is declared idempotent, no override is recorded" {
              let journal = crashInside "title"
              let performed = ref 0

              let resumed =
                  Durable.runWith
                      kindedWitness
                      (perKind |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [])
                      (OpPerformance.performedWithoutReceipt (fun _ _ ->
                          performed.Value <- performed.Value + 1
                          Ok()))
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      (oneEdit "title")
                      emptyStore

              Expect.isTrue resumed.Outcome.Committed "committed"
              Expect.equal resumed.Invoked [ 0 ] "re-invoked"
              Expect.isEmpty resumed.Overrides "no override: the kind's own shape closed the window"
              Expect.isEmpty resumed.Indeterminate "nothing undecided"
              Expect.equal performed.Value 1 "performed once on the resume"
          }

          test "a crash inside a PUSH is refused as indeterminate under the same declaration" {
              let journal = crashInside "footer"
              let performed = ref 0

              let resumed =
                  Durable.runWith
                      kindedWitness
                      (perKind |> DurableServices.withJournal journal)
                      "inv"
                      (registryOf [])
                      (OpPerformance.performedWithoutReceipt (fun _ _ ->
                          performed.Value <- performed.Value + 1
                          Ok()))
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      (oneEdit "footer")
                      emptyStore

              Expect.isFalse resumed.Outcome.Committed "refused"
              Expect.equal resumed.Indeterminate [ 0 ] "the push's ordinal is undecided"
              Expect.equal performed.Value 0 "not re-invoked"

              Expect.equal
                  resumed.Outcome.Diagnostics
                  [ ServerDiagnostic.PerformFailed("ApplyOps", DurableCode.IndeterminateStep) ]
                  "under durable-indeterminate-step"
          } ]

// ─── F-CONTRACTS ─────────────────────────────────────────────────────────────

let private contracts =
    testList
        "contracts composed by Program (F-CONTRACTS)"
        [ test "a list of contracts is checked in order, and the FIRST that rejects names the refusal" {
              let named (name: string) (holds: bool) : OpContract<ToyNode, ToyOp> =
                  OpContract.at name (fun _ _ _ -> holds)

              let under (contracts: OpContract<ToyNode, ToyOp> list) =
                  Handler.runWith
                      witness
                      (registryOf [])
                      (OpPerformance.performedChecked contracts (fun _ _ _ -> Ok(OpReceipt.ofDetail (JStr "receipt"))))
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      (oneEdit "title")
                      emptyStore

              let refusal (outcome: HandlerOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>) =
                  outcome.Diagnostics
                  |> List.tryPick (fun d ->
                      match d with
                      | ServerDiagnostic.PerformFailed("ApplyOps", reason) -> Some reason
                      | _ -> None)

              Expect.isTrue (under []).Committed "no contract: the performer unchecked"
              Expect.isTrue (under [ named "a" true; named "b" true ]).Committed "every contract holds"

              Expect.equal
                  (refusal (under [ named "a" false; named "b" false ]))
                  (Some "return-contract:a")
                  "the first in declaration order names the refusal"

              Expect.equal
                  (refusal (under [ named "b" false; named "a" false ]))
                  (Some "return-contract:b")
                  "and the order is the host's"

              Expect.equal
                  (refusal (under [ named "a" true; named "b" false ]))
                  (Some "return-contract:b")
                  "a holding contract is passed through to the next"
          }

          test "checkAll is the nesting of check, so a host that composed by hand reads the same refusal" {
              let a = OpContract.at "a" (fun _ _ _ -> false)
              let b = OpContract.at "b" (fun _ _ _ -> false)
              let perform (_: OpPrefix<ToyNode>) (_: ToyNode) (_: ToyOp) = Ok(OpReceipt.ofDetail (JStr "receipt"))
              let prefix = OpPrefix.atEntry baseTree

              Expect.equal
                  (OpContract.checkAll [ a; b ] perform prefix baseTree (Relabel("title", "x")))
                  (OpContract.check b (OpContract.check a perform) prefix baseTree (Relabel("title", "x")))
                  "the list is the nesting, the first declared innermost — so it is asked first"

              Expect.equal
                  (OpContract.checkAll [] perform prefix baseTree (Relabel("title", "x")))
                  (Ok(OpReceipt.ofDetail (JStr "receipt")))
                  "the empty list is the performer"
          } ]

// ─── a retryable refusal (Phase 2792, D69) ───────────────────────────────────

let private entry (step: int) (capability: string) (subject: string option) (phase: JournalPhase) : JournalEntry =
    { Invocation = "inv"
      Step = step
      Capability = capability
      Subject = subject
      Phase = phase }

/// An op stage, then a land: the op is the step whose performer fails part-way.
let private oneEditThenLand: Handler<ToyAction, ToyOp> =
    { Name = "edit-then-land"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", "Edited") ])
          Effect(ServerEffect.HostCall("land", JStr "main", None)) ] }

/// A land, then a push: the push is the step whose refusal may pass. `land` is
/// what a retry must never perform again.
let private landThenPush: Handler<ToyAction, ToyOp> =
    { Name = "land"
      Stages =
        [ Effect(ServerEffect.HostCall("land", JStr "main", None))
          Effect(ServerEffect.HostCall("push", JStr "store", None)) ] }

/// A push that refuses with each reason in `refusals`, in turn, and then
/// succeeds — counting every performance.
let private pushing (count: int ref) (refusals: string list) =
    let pending = ref refusals

    fun (_: JVal) ->
        count.Value <- count.Value + 1

        match pending.Value with
        | reason :: rest ->
            pending.Value <- rest
            Error reason
        | [] -> Ok(JStr "pushed")

/// The host's classifier: a push the remote moved under can pass.
let private remoteMoved (refusal: StepRefusal) =
    refusal.Capability = "host:push" && refusal.Reason = "remote-moved"

let private retrying (journal: EffectJournal) =
    DurableServices.create
    |> DurableServices.withJournal journal
    |> DurableServices.classingRetryable remoteMoved

let private runLand
    (services: DurableServices)
    (lands: int ref)
    (push: JVal -> Result<JVal, string>)
    (performance: OpPerformance<ToyNode, ToyOp>)
    (handler: Handler<ToyAction, ToyOp>)
    =
    Durable.runWith
        witness
        services
        "inv"
        (registryOf [ "land", counting lands "landed"; "push", push ])
        performance
        Fuaran.Compute.DataFrame.noResolve
        "node"
        handler
        emptyStore

let private retry =
    testList
        "a refused step can be declared retryable, so a resume performs it again (Phase 2792, D69)"
        [ test "a step refused as retryable is performed again on resume, and its success completes the run" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              let push = pushing pushes [ "remote-moved" ]

              let first =
                  runLand (retrying journal) lands push OpPerformance.InMemory landThenPush

              Expect.isFalse first.Outcome.Committed "the first run stops on the push"
              Expect.equal first.Retryable [ 1 ] "and says a resume will perform the push again"
              Expect.isFalse (Journal.isComplete (journal.Read "inv")) "no invocation marker: the run is resumable"
              Expect.equal (Journal.retryable (journal.Read "inv")) [ 1 ] "the store alone says so too"

              Expect.contains
                  (Journal.describe (journal.Read "inv"))
                  "1 host:push refused-retryable"
                  "the record carries the class"

              let resumed =
                  runLand (retrying journal) lands push OpPerformance.InMemory landThenPush

              Expect.isTrue resumed.Outcome.Committed "the retried push succeeds and the run commits"
              Expect.equal lands.Value 1 "the land is served, never performed again"
              Expect.equal pushes.Value 2 "the push is performed once more"
              Expect.equal resumed.Replayed [ 0 ] "the step before it is served as today"
              Expect.equal resumed.Retried [ 1 ] "the push is reported as retried"
              Expect.equal resumed.Invoked [ 1 ] "and as the one performance"
              Expect.isEmpty resumed.Retryable "nothing is left to retry"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "the marker is written once the run completes"
              Expect.equal (Journal.attemptsOf (journal.Read "inv") 1) 2 "the journal keeps both attempts"

              let replay =
                  runLand (retrying journal) lands push OpPerformance.InMemory landThenPush

              Expect.equal (lands.Value, pushes.Value) (1, 2) "a complete run's replay performs nothing"
              Expect.equal replay.Replayed [ 0; 1 ] "and serves both steps"
          }

          test "a step refused without the class is served its refusal, unchanged" {
              let refusedUnder (services: EffectJournal -> DurableServices) =
                  let journal = freshJournal ()
                  let lands = ref 0
                  let pushes = ref 0
                  let push = pushing pushes [ "not-authorised"; "not-authorised" ]

                  let first =
                      runLand (services journal) lands push OpPerformance.InMemory landThenPush

                  let resumed =
                      runLand (services journal) lands push OpPerformance.InMemory landThenPush

                  first, resumed, pushes.Value, journal.Read "inv" |> List.map Journal.render

              let first, resumed, pushes, rendered = refusedUnder retrying

              let _, _, _, unclassed =
                  refusedUnder (fun journal -> DurableServices.create |> DurableServices.withJournal journal)

              Expect.isEmpty first.Retryable "an unclassed refusal is final"
              Expect.equal pushes 1 "the resume does not push again"
              Expect.equal resumed.Replayed [ 0; 1 ] "it is served the refusal"
              Expect.isEmpty resumed.Retried "and retries nothing"
              Expect.isFalse resumed.Outcome.Committed "so the run stays refused"
              Expect.equal rendered unclassed "and the journal is byte-identical to one with no classifier at all"
          }

          test "a retryable refusal that recurs leaves the run resumable, and reports so" {
              let store = JournalStore.inMemory ()
              let services = retrying store.Journal
              let lands = ref 0
              let pushes = ref 0
              let push = pushing pushes [ "remote-moved"; "remote-moved" ]

              runLand services lands push OpPerformance.InMemory landThenPush |> ignore
              let again = runLand services lands push OpPerformance.InMemory landThenPush

              Expect.isFalse again.Outcome.Committed "the push refused again"
              Expect.equal again.Retried [ 1 ] "after being performed again"
              Expect.equal again.Retryable [ 1 ] "and the run is still resumable"
              Expect.equal (Journal.attemptsOf (store.Journal.Read "inv") 1) 2 "with both attempts kept"

              Expect.equal
                  (store.Close "inv")
                  (Error JournalStore.RunIncomplete)
                  "the store keeps a resumable run rather than retiring it"

              let last = runLand services lands push OpPerformance.InMemory landThenPush
              Expect.isTrue last.Outcome.Committed "a third resume passes"
              Expect.equal lands.Value 1 "and the land ran once across all three"
              Expect.equal (store.Close "inv") (Ok()) "the completed run is retired"
          }

          test "a complete run's replay serves a retryable record and reaches no performer" {
              let journal = freshJournal ()

              [ entry 0 "host:land" None JournalPhase.Attempted
                entry 0 "host:land" None (JournalPhase.Completed(JStr "landed"))
                entry 1 "host:push" None JournalPhase.Attempted
                entry 1 "host:push" None (JournalPhase.RefusedRetryable("remote-moved", None))
                entry
                    Journal.InvocationStep
                    Journal.InvocationCapability
                    None
                    (JournalPhase.Completed(JStr "uncommitted")) ]
              |> List.iter journal.Append

              let lands = ref 0
              let pushes = ref 0

              let replay =
                  runLand (retrying journal) lands (pushing pushes []) OpPerformance.InMemory landThenPush

              Expect.equal (lands.Value, pushes.Value) (0, 0) "nothing is performed"
              Expect.equal replay.Replayed [ 0; 1 ] "both steps are served"
              Expect.isEmpty replay.Retryable "and nothing is left to retry"
              Expect.isEmpty (Journal.retryable (journal.Read "inv")) "a complete run retries nothing"
          }

          test "a refusal that performed part of its effects is retryable only where the step repeats freely" {
              let partly =
                  OpPerformance.performedWithFailure (fun _ _ _ ->
                      Error(OpFailure.partial "remote-moved" (OpReceipt.ofDetail (JStr "half"))))

              let classedUnder (services: DurableServices) =
                  let journal = freshJournal ()

                  let outcome =
                      runLand
                          (services
                           |> DurableServices.withJournal journal
                           |> DurableServices.classingRetryable (fun r -> r.Reason = "remote-moved"))
                          (ref 0)
                          (fun _ -> Ok(JStr "pushed"))
                          partly
                          oneEditThenLand

                  outcome.Retryable, journal.Read "inv" |> Journal.describe

              let undeclared, undeclaredRecord = classedUnder DurableServices.create

              let idempotent, idempotentRecord =
                  classedUnder (
                      DurableServices.create
                      |> DurableServices.declaringOpPerformer IdempotencyFacet.Idempotent
                  )

              Expect.isEmpty undeclared "a partial of a step not declared idempotent is final"
              Expect.isTrue (undeclaredRecord |> List.exists (fun l -> l.EndsWith " refused")) "and recorded so"
              Expect.equal idempotent [ 0 ] "a partial of an idempotent step is retryable"

              Expect.isTrue
                  (idempotentRecord |> List.exists (fun l -> l.EndsWith " refused-retryable"))
                  "and recorded so"
          }

          test "the retryable record round-trips its stored form, and a final one is written as before" {
              let retryable =
                  entry 3 "host:push" None (JournalPhase.RefusedRetryable("remote-moved", Some(JStr "half")))

              let final = entry 3 "host:push" None (JournalPhase.Refused("remote-moved", None))

              Expect.equal
                  (Journal.render retryable
                   |> ProgramWire.parseDocument
                   |> Result.bind Journal.decode)
                  (Ok retryable)
                  "decoded as written"

              Expect.stringContains (Journal.render retryable) "\"$type\":\"RefusedRetryable\"" "its own arm"

              Expect.equal
                  (Journal.render final)
                  "{\"$type\":\"Refused\",\"capability\":\"host:push\",\"invocation\":\"inv\",\"reason\":\"remote-moved\",\"step\":3}"
                  "a final refusal keeps its stored form"
          } ]

// ─── an indeterminate step reconciled by the host (Phase 2904, D76) ──────────

/// A land, then a push whose answer the handler binds — so a served answer is
/// visible on the outcome's store.
let private landThenPushInto: Handler<ToyAction, ToyOp> =
    { Name = "land"
      Stages =
        [ Effect(ServerEffect.HostCall("land", JStr "main", None))
          Effect(ServerEffect.HostCall("push", JStr "store", Some "pushed")) ] }

/// The interruption the phase is about: the land performs and is recorded, the
/// push is attempted and performed, and the process dies before the push's
/// result is recorded. The journal holds the push attempted with no result.
let private diedInsidePush (journal: EffectJournal) (lands: int ref) (pushes: int ref) =
    let died =
        crashing (fun () ->
            runLand
                (DurableServices.create |> DurableServices.withJournal journal)
                lands
                (fun _ ->
                    pushes.Value <- pushes.Value + 1
                    raise (ProcessDied "inside the push"))
                OpPerformance.InMemory
                landThenPushInto)

    Expect.isTrue died "the fixture's process died inside the push"
    Expect.equal (lands.Value, pushes.Value) (1, 1) "the land and the push both reached the world"

/// A resume under the default policy, with a push that answers.
let private resumeLand (journal: EffectJournal) (lands: int ref) (pushes: int ref) =
    runLand
        (DurableServices.create |> DurableServices.withJournal journal)
        lands
        (pushing pushes [])
        OpPerformance.InMemory
        landThenPushInto

let private rendered (journal: EffectJournal) =
    journal.Read "inv" |> List.map Journal.render

let private reconciliation =
    testList
        "an indeterminate step can be reconciled by the host (Phase 2904, D76)"
        [ test "the premise: a run that dies inside a performer resumes refused naming the step, and stays resumable" {
              let store = JournalStore.inMemory ()
              let lands = ref 0
              let pushes = ref 0
              diedInsidePush store.Journal lands pushes

              let resumed = resumeLand store.Journal lands pushes

              Expect.isFalse resumed.Outcome.Committed "the resume is refused"
              Expect.equal resumed.Indeterminate [ 1 ] "naming the push's ordinal"
              Expect.equal pushes.Value 1 "and the push is not performed again"

              Expect.isTrue
                  (resumed.Outcome.Diagnostics
                   |> List.exists (function
                       | ServerDiagnostic.PerformFailed(_, code) -> code = DurableCode.IndeterminateStep
                       | _ -> false))
                  "under durable-indeterminate-step"

              Expect.isFalse (Journal.isComplete (store.Journal.Read "inv")) "no invocation marker is written"
              Expect.equal (Journal.indeterminate (store.Journal.Read "inv")) [ 1 ] "the store alone names the step"

              Expect.equal
                  (store.Close "inv")
                  (Error JournalStore.RunIncomplete)
                  "so the store keeps the run for its reconciliation"

              let again = resumeLand store.Journal lands pushes
              Expect.equal again.Indeterminate [ 1 ] "a second resume, unreconciled, refuses the same step"
              Expect.equal pushes.Value 1 "and performs nothing"
          }

          test "reconciled as COMMITTED, the resume serves the recorded answer and reaches no performer" {
              let store = JournalStore.inMemory ()
              let lands = ref 0
              let pushes = ref 0
              diedInsidePush store.Journal lands pushes
              resumeLand store.Journal lands pushes |> ignore

              Expect.equal
                  (Journal.reconcile store.Journal "inv" 1 "operator:ana" (Reconciliation.Committed(JStr "pushed:abc")))
                  (Ok())
                  "the host records what the remote says"

              let resumed = resumeLand store.Journal lands pushes

              Expect.isTrue resumed.Outcome.Committed "the run commits"
              Expect.equal (lands.Value, pushes.Value) (1, 1) "neither the land nor the push is performed again"
              Expect.equal resumed.Replayed [ 0; 1 ] "both steps are served"
              Expect.isEmpty resumed.Invoked "no performer is reached"
              Expect.isEmpty resumed.Indeterminate "nothing is undecided"

              Expect.equal
                  (Map.tryFind "pushed" resumed.Outcome.Store.Bindings)
                  (Some(JStr "pushed:abc"))
                  "the push's answer is the reconciled one"

              Expect.isTrue
                  (Journal.isComplete (store.Journal.Read "inv"))
                  "the marker is written once the run completes"

              let replay = resumeLand store.Journal lands pushes
              Expect.equal (lands.Value, pushes.Value) (1, 1) "a complete run's replay performs nothing"
              Expect.equal replay.Replayed [ 0; 1 ] "and serves the reconciled answer again"
              Expect.equal (store.Close "inv") (Ok()) "the completed run is retired"
          }

          test "reconciled as NOT COMMITTED, the resume performs the step once at its ordinal" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              diedInsidePush journal lands pushes
              resumeLand journal lands pushes |> ignore

              Expect.equal
                  (Journal.reconcile journal "inv" 1 "reconciler" Reconciliation.NotCommitted)
                  (Ok())
                  "the host records that the push never landed"

              Expect.isEmpty (Journal.indeterminate (journal.Read "inv")) "nothing is undecided now"

              let resumed = resumeLand journal lands pushes

              Expect.isTrue resumed.Outcome.Committed "the run commits"
              Expect.equal lands.Value 1 "the land is served, never performed again"
              Expect.equal pushes.Value 2 "the push is performed once more, once"
              Expect.equal resumed.Replayed [ 0 ] "the land is served"
              Expect.equal resumed.Invoked [ 1 ] "the push is performed at its own ordinal"
              Expect.isEmpty resumed.Overrides "and it is no override"

              Expect.equal
                  (Map.tryFind "pushed" resumed.Outcome.Store.Bindings)
                  (Some(JStr "pushed"))
                  "its answer is the performance's"

              Expect.equal (Journal.attemptsOf (journal.Read "inv") 1) 2 "the journal keeps both attempts"
          }

          test "a step reconciled as not committed and attempted again since is undecided again, and may be reconciled" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              diedInsidePush journal lands pushes

              Journal.reconcile journal "inv" 1 "reconciler" Reconciliation.NotCommitted
              |> Result.defaultWith failwith

              let diedAgain =
                  crashing (fun () ->
                      runLand
                          (DurableServices.create |> DurableServices.withJournal journal)
                          lands
                          (fun _ ->
                              pushes.Value <- pushes.Value + 1
                              raise (ProcessDied "inside the push, again"))
                          OpPerformance.InMemory
                          landThenPushInto)

              Expect.isTrue diedAgain "the re-performance died inside the push too"
              Expect.equal (Journal.indeterminate (journal.Read "inv")) [ 1 ] "the new attempt is undecided"

              Expect.equal
                  (Journal.reconcile journal "inv" 1 "reconciler" (Reconciliation.Committed(JStr "pushed:def")))
                  (Ok())
                  "and the new attempt is reconciled in its own right"

              let resumed = resumeLand journal lands pushes
              Expect.isTrue resumed.Outcome.Committed "the run commits on the second reconciliation"
              Expect.equal pushes.Value 2 "with no third push"
          }

          test "the reconciliation is its own record, naming who decided, apart from a completion and an override" {
              let reconciled = freshJournal ()
              diedInsidePush reconciled (ref 0) (ref 0)

              Journal.reconcile reconciled "inv" 1 "operator:ana" (Reconciliation.Committed(JStr "pushed:abc"))
              |> Result.defaultWith failwith

              let overridden = freshJournal ()
              let pushes = ref 0
              diedInsidePush overridden (ref 0) pushes

              runLand
                  (DurableServices.create
                   |> DurableServices.withJournal overridden
                   |> DurableServices.acceptingIndeterminateReplay)
                  (ref 0)
                  (pushing pushes [])
                  OpPerformance.InMemory
                  landThenPushInto
              |> ignore

              let completed = freshJournal ()
              resumeLand completed (ref 0) (ref 0) |> ignore

              let pushRecords (journal: EffectJournal) =
                  Journal.describe (journal.Read "inv")
                  |> List.filter (fun line -> line.StartsWith "1 ")

              Expect.equal
                  (pushRecords reconciled)
                  [ "1 host:push attempted"; "1 host:push reconciled-committed" ]
                  "a reconciliation reads as one"

              Expect.equal
                  (pushRecords overridden)
                  [ "1 host:push attempted"; "1 host:push attempted"; "1 host:push completed" ]
                  "an override is a second attempt and the performer's answer"

              Expect.equal
                  (pushRecords completed)
                  [ "1 host:push attempted"; "1 host:push completed" ]
                  "a completion is the performer's answer"

              Expect.contains
                  (reconciled.Read "inv" |> List.map _.Phase)
                  (JournalPhase.Reconciled("operator:ana", Reconciliation.Committed(JStr "pushed:abc")))
                  "the record names the actor and carries the answer"
          }

          test "a reconciliation is stored as its own document, both arms, and read back whole" {
              let committed =
                  entry 1 "host:push" None (JournalPhase.Reconciled("operator:ana", Reconciliation.Committed(JStr "x")))

              let notCommitted =
                  entry 1 "host:push" None (JournalPhase.Reconciled("operator:ana", Reconciliation.NotCommitted))

              for record in [ committed; notCommitted ] do
                  Expect.equal (Journal.decode (Journal.encode record)) (Ok record) "round-trips"

              Expect.stringContains (Journal.render committed) "\"$type\":\"ReconciledCommitted\"" "committed arm"
              Expect.stringContains (Journal.render notCommitted) "\"$type\":\"ReconciledNotCommitted\"" "other arm"

              let blank =
                  entry 1 "host:push" None (JournalPhase.Reconciled("", Reconciliation.NotCommitted))

              Expect.isError (Journal.decode (Journal.encode blank)) "a stored reconciliation naming nobody is refused"
          }

          test "reconciling a step that is not indeterminate is refused, and the journal is unchanged" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              diedInsidePush journal lands pushes
              let before = rendered journal

              let refused step actor code =
                  Expect.equal
                      (Journal.reconcile journal "inv" step actor (Reconciliation.Committed(JStr "x")))
                      (Error code)
                      (sprintf "step %d by '%s' is refused %s" step actor code)

                  Expect.equal (rendered journal) before "and nothing is appended"

              refused 0 "operator:ana" Reconciliation.NotIndeterminate
              refused 2 "operator:ana" Reconciliation.NotIndeterminate
              refused Journal.InvocationStep "operator:ana" Reconciliation.NotIndeterminate
              refused 1 "" Reconciliation.NoActor
              refused 1 "   " Reconciliation.NoActor

              Expect.equal
                  (Journal.reconcile journal "other" 1 "operator:ana" Reconciliation.NotCommitted)
                  (Error Reconciliation.NotIndeterminate)
                  "a run the journal does not hold has nothing to reconcile"

              let complete = freshJournal ()
              resumeLand complete (ref 0) (ref 0) |> ignore
              let completeBefore = rendered complete

              Expect.equal
                  (Journal.reconcile complete "inv" 1 "operator:ana" Reconciliation.NotCommitted)
                  (Error Reconciliation.RunComplete)
                  "a completed run is refused"

              Expect.equal (rendered complete) completeBefore "and left as it was"
          }

          test "a step reconciled twice is refused, and the journal is unchanged" {
              for first in [ Reconciliation.Committed(JStr "pushed:abc"); Reconciliation.NotCommitted ] do
                  let journal = freshJournal ()
                  diedInsidePush journal (ref 0) (ref 0)

                  Journal.reconcile journal "inv" 1 "operator:ana" first
                  |> Result.defaultWith failwith

                  let before = rendered journal

                  for second in [ Reconciliation.Committed(JStr "other"); Reconciliation.NotCommitted ] do
                      Expect.equal
                          (Journal.reconcile journal "inv" 1 "operator:bo" second)
                          (Error Reconciliation.AlreadyReconciled)
                          (sprintf "%A after %A is refused" second first)

                  Expect.equal (rendered journal) before "and nothing is appended"
          }

          test "a reconciled step reads to the model as the decided step the staging theorems cover" {
              let journal = freshJournal ()
              diedInsidePush journal (ref 0) (ref 0)
              let undecided = journal.Read "inv"

              let committed =
                  undecided
                  @ [ entry 1 "host:push" None (JournalPhase.Reconciled("a", Reconciliation.Committed(JStr "x"))) ]

              let notCommitted =
                  undecided
                  @ [ entry 1 "host:push" None (JournalPhase.Reconciled("a", Reconciliation.NotCommitted)) ]

              let attemptedAgain =
                  notCommitted @ [ entry 1 "host:push" None JournalPhase.Attempted ]

              let modelStep entries =
                  (ToyStagingOracleTests.keyedJournal entries).j_step (bigint 1)

              Expect.equal (modelStep undecided) Staging.JIndeterminate "undecided: indeterminate_refused_by_default"
              Expect.equal (modelStep committed) (Staging.JValue(JStr "x")) "committed: replay_serves_completed"
              Expect.equal (modelStep notCommitted) Staging.JUnrun "not committed: replay_unrun_is_perform"
              Expect.equal (modelStep attemptedAgain) Staging.JIndeterminate "attempted again: undecided again"
          } ]

// ─── a served answer checked against the present world (Phase 2793, D70) ─────

/// The world the worked case runs in: the target branch's head, the tree the
/// work holds, and what each act and the push did — every count survives the
/// process, as the world does.
type private Remote() =
    member val Base = "b1" with get, set
    member val Tree = "" with get, set
    member val Merges = 0 with get, set
    member val Verifications = 0 with get, set
    member val Notes = 0 with get, set
    member val Pushes = ref 0
    member val Pushed: string list = [] with get, set
    member val Asked: string list = [] with get, set

/// The worked case: merge the target branch into the work, verify the merged
/// tree (the expensive check), then push. The merge and the verification are
/// plan-phase acts at ordinals 0 and 1; the push is a host call at 2.
let private mergeVerifyPush: Handler<ToyAction, ToyOp> =
    { Name = "land"
      Stages =
        [ Effect(
              ServerEffect.ApplyOps
                  [ Relabel("title", actingMarker + "merge")
                    Relabel("footer", actingMarker + "verify") ]
          )
          Effect(ServerEffect.HostCall("push", JStr "main", None)) ] }

/// The same, with an act between the two that carries no condition — a note
/// the run posts, which a re-plan would post again.
let private mergeNoteVerifyPush: Handler<ToyAction, ToyOp> =
    { Name = "land-noting"
      Stages =
        [ Effect(
              ServerEffect.ApplyOps
                  [ Relabel("title", actingMarker + "merge")
                    Relabel("title", actingMarker + "note")
                    Relabel("footer", actingMarker + "verify") ]
          )
          Effect(ServerEffect.HostCall("push", JStr "main", None)) ] }

let private landingActs (remote: Remote) =
    Map.ofList
        [ "merge",
          fun () ->
              remote.Merges <- remote.Merges + 1
              remote.Tree <- "work+" + remote.Base
              Ok(JStr remote.Tree)
          "verify",
          fun () ->
              remote.Verifications <- remote.Verifications + 1
              Ok(JStr("verified:" + remote.Tree))
          "note",
          fun () ->
              remote.Notes <- remote.Notes + 1
              Ok(JStr "noted") ]

/// `pushing`, publishing the tree the work holds whenever it succeeds.
let private pushOf (remote: Remote) (refusals: string list) =
    let push = pushing remote.Pushes refusals

    fun (args: JVal) ->
        push args
        |> Result.map (fun pushed ->
            remote.Pushed <- remote.Pushed @ [ remote.Tree ]
            pushed)

/// The consumer's two conditions: the merge stands while it is a merge onto the
/// PRESENT base; the verification stands while it verified the PRESENT tree —
/// which is the merge's answer, so the second depends on the first.
let private mergeOnPresentBase (remote: Remote) =
    { Name = "merge-on-present-base"
      Stands =
        fun answer ->
            remote.Asked <- remote.Asked @ [ "merge" ]
            answer = JStr("work+" + remote.Base) }

let private verifiedPresentTree (remote: Remote) =
    { Name = "verified-present-tree"
      Stands =
        fun answer ->
            remote.Asked <- remote.Asked @ [ "verify" ]
            answer = JStr("verified:" + remote.Tree) }

let private standing (remote: Remote) (journal: EffectJournal) =
    DurableServices.create
    |> DurableServices.withJournal journal
    |> DurableServices.standingAct "merge" (mergeOnPresentBase remote)
    |> DurableServices.standingAct "verify" (verifiedPresentTree remote)

let private runLanding
    (services: DurableServices)
    (remote: Remote)
    (push: JVal -> Result<JVal, string>)
    (handler: Handler<ToyAction, ToyOp>)
    =
    runPlanning
        (fun plan -> actingWitness (World()) plan (landingActs remote))
        services
        (registryOf [ "push", push ])
        handler

/// A journal the process dies in front of AFTER every step: the invocation
/// marker's record kills it, so the push has been performed and recorded.
let private dyingAtTheMarker (inner: EffectJournal) : EffectJournal =
    { inner with
        Append =
            fun entry ->
                if entry.Step = Journal.InvocationStep then
                    raise (ProcessDied "after the push")
                else
                    inner.Append entry }

/// The run dies between the verification and the push, and the target branch
/// moves (or not) while it is down. Answers the remote and the journal.
let private diedBeforePush (services: Remote -> EffectJournal -> DurableServices) (baseMovesTo: string option) =
    let remote = Remote()
    let journal = freshJournal ()

    let died =
        crashing (fun () ->
            runLanding (services remote (dyingBeforeAttempting 2 journal)) remote (pushOf remote []) mergeVerifyPush)

    Expect.isTrue died "the process died between the verification and the push"
    Expect.equal (remote.Merges, remote.Verifications, remote.Pushes.Value) (1, 1, 0) "merged and verified, not pushed"
    baseMovesTo |> Option.iter (fun moved -> remote.Base <- moved)
    remote, journal

let private standingTests =
    testList
        "a served answer can be checked against the present world on resume (Phase 2793, D70)"
        [ test "an answer whose condition holds is served, and the check is journaled" {
              let remote, journal = diedBeforePush standing None

              let resumed =
                  runLanding (standing remote journal) remote (pushOf remote []) mergeVerifyPush

              Expect.isTrue resumed.Outcome.Committed "the resumed run committed"
              Expect.equal remote.Asked [ "merge"; "verify" ] "both conditions were asked, in plan order"
              Expect.equal (remote.Merges, remote.Verifications) (1, 1) "neither act was performed again"
              Expect.equal resumed.Replayed [ 0; 1 ] "both answers were served"
              Expect.equal resumed.Invoked [ 2 ] "only the push ran"
              Expect.isEmpty resumed.Remade "nothing was re-made"
              Expect.equal remote.Pushed [ "work+b1" ] "the tree verified is the tree pushed"

              let described = Journal.describe (journal.Read "inv")
              Expect.contains described "0 PlanAct merge checked-stands" "the merge's check is journaled"
              Expect.contains described "1 PlanAct verify checked-stands" "and the verification's"
          }

          test
              "the merge's condition fails before the push: merge and verification are re-made, the run completes on the new answer" {
              let remote, journal = diedBeforePush standing (Some "b2")

              let resumed =
                  runLanding (standing remote journal) remote (pushOf remote []) mergeVerifyPush

              Expect.isTrue resumed.Outcome.Committed "the resumed run committed"
              Expect.equal remote.Asked [ "merge" ] "the verification, planned on the fallen merge, was never asked"

              Expect.equal
                  (remote.Merges, remote.Verifications, remote.Pushes.Value)
                  (2, 2, 1)
                  "re-merged, re-verified, pushed once"

              Expect.equal remote.Pushed [ "work+b2" ] "the push published the tree verified against the PRESENT base"
              Expect.equal resumed.Remade [ 0 ] "the merge is reported as re-made"
              Expect.equal resumed.Invoked [ 0; 1; 2 ] "everything from the merge on was performed"
              Expect.isEmpty resumed.Replayed "nothing of the dead run was served"

              Expect.equal
                  (labelOf "title" resumed.Outcome.Store.Tree, labelOf "footer" resumed.Outcome.Store.Tree)
                  (Some "work+b2", Some "verified:work+b2")
                  "the plan ran on the new answers"

              let entries = journal.Read "inv"
              Expect.contains (Journal.describe entries) "0 PlanAct merge checked-fell" "the fall is journaled"
              Expect.equal (Journal.stepOf entries 0) (JournaledStep.Value(JStr "work+b2")) "the re-made merge stands"

              Expect.equal
                  (Journal.stepOf entries 1)
                  (JournaledStep.Value(JStr "verified:work+b2"))
                  "the dead run's verification is voided, not served"

              Expect.equal (Journal.attemptsOf entries 0) 2 "the journal keeps both merges"
          }

          test "the verification's condition fails alone: only it is re-made" {
              let remote, journal = diedBeforePush standing None
              // The work's tree moved under the verification while the run was down.
              remote.Tree <- "work+b1+fixup"

              let resumed =
                  runLanding (standing remote journal) remote (pushOf remote []) mergeVerifyPush

              Expect.isTrue resumed.Outcome.Committed "the resumed run committed"
              Expect.equal remote.Asked [ "merge"; "verify" ] "the merge stood, the verification was asked"
              Expect.equal (remote.Merges, remote.Verifications) (1, 2) "the merge was served, the verification re-made"
              Expect.equal resumed.Replayed [ 0 ] "the merge was served"
              Expect.equal resumed.Remade [ 1 ] "the verification is reported as re-made"
              Expect.equal remote.Pushed [ "work+b1+fixup" ] "the tree pushed is the tree verified"
          }

          test "after the push nothing is re-made: the answers are pinned, served unasked, and the run completes" {
              let remote = Remote()
              let journal = freshJournal ()

              let died =
                  crashing (fun () ->
                      runLanding (standing remote (dyingAtTheMarker journal)) remote (pushOf remote []) mergeVerifyPush)

              Expect.isTrue died "the process died after the push, before the run completed"
              Expect.equal remote.Pushed [ "work+b1" ] "the push was performed"
              remote.Base <- "b2"

              let resumed =
                  runLanding (standing remote journal) remote (pushOf remote []) mergeVerifyPush

              Expect.isTrue resumed.Outcome.Committed "the run completes as the dead one would have"
              Expect.isEmpty remote.Asked "no condition was asked: the push was performed on the answers"

              Expect.equal
                  (remote.Merges, remote.Verifications, remote.Pushes.Value)
                  (1, 1, 1)
                  "nothing was performed again"

              Expect.equal resumed.Replayed [ 0; 1; 2 ] "every step was served"
              Expect.isEmpty resumed.Remade "nothing was re-made"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "and the run is complete"
          }

          test "a death inside the push pins the answers too: the push is indeterminate, never re-planned" {
              let remote = Remote()
              let journal = freshJournal ()

              let died =
                  crashing (fun () ->
                      runLanding
                          (standing remote journal)
                          remote
                          (fun _ -> raise (ProcessDied "inside the push"))
                          mergeVerifyPush)

              Expect.isTrue died "the process died inside the push"
              remote.Base <- "b2"

              let resumed =
                  runLanding (standing remote journal) remote (pushOf remote []) mergeVerifyPush

              Expect.isEmpty remote.Asked "an attempted push may have landed, so nothing is asked"
              Expect.equal (remote.Merges, remote.Pushes.Value) (1, 0) "nothing re-made, the push not performed again"
              Expect.equal resumed.Indeterminate [ 2 ] "the push is refused as indeterminate, as before"
          }

          test "a later act with no condition pins an earlier answer: a re-plan would perform it again" {
              let remote = Remote()
              let journal = freshJournal ()

              crashing (fun () ->
                  runLanding
                      (standing remote (dyingBeforeAttempting 3 journal))
                      remote
                      (pushOf remote [])
                      mergeNoteVerifyPush)
              |> ignore

              remote.Base <- "b2"

              let resumed =
                  runLanding (standing remote journal) remote (pushOf remote []) mergeNoteVerifyPush

              Expect.equal remote.Asked [ "verify" ] "the merge is pinned by the note after it; the verification is not"
              Expect.equal (remote.Merges, remote.Notes) (1, 1) "the merge and the note were served"
              Expect.equal resumed.Replayed [ 0; 1; 2 ] "every answer stood or was pinned"
              Expect.isEmpty resumed.Remade "nothing was re-made"
          }

          test
              "a second resume replays the first resume's decision: the voided answers stay void, the re-made one is checked again" {
              let remote, journal = diedBeforePush standing (Some "b2")

              // The first resume re-makes the merge, then dies at the verification's attempt.
              let died =
                  crashing (fun () ->
                      runLanding
                          (standing remote (dyingBeforeAttempting 1 journal))
                          remote
                          (pushOf remote [])
                          mergeVerifyPush)

              Expect.isTrue died "the first resume died after re-making the merge"

              Expect.equal
                  (remote.Merges, remote.Verifications)
                  (2, 1)
                  "the merge was re-made, the verification not yet"

              remote.Asked <- []

              let second =
                  runLanding (standing remote journal) remote (pushOf remote []) mergeVerifyPush

              Expect.isTrue second.Outcome.Committed "the second resume committed"
              Expect.equal remote.Asked [ "merge" ] "the RE-MADE merge was checked; the voided verification never"

              Expect.equal
                  (remote.Merges, remote.Verifications, remote.Pushes.Value)
                  (2, 2, 1)
                  "merged twice in all, never a third time"

              Expect.equal second.Replayed [ 0 ] "the re-made merge was served"
              Expect.isEmpty second.Remade "the first resume's fall is not re-decided"
              Expect.equal second.Invoked [ 1; 2 ] "the verification, voided by the fall, was performed fresh"
              Expect.equal remote.Pushed [ "work+b2" ] "and the right tree was pushed"
          }

          test
              "a push refused retryably does not pin the merge: on resume it is checked, re-made, and the push is fresh" {
              let remote = Remote()
              let journal = freshJournal ()
              let push = pushOf remote [ "remote-moved" ]

              let services (journal: EffectJournal) =
                  standing remote journal
                  |> DurableServices.classingRetryable (fun refusal ->
                      refusal.Capability = "host:push" && refusal.Reason = "remote-moved")

              let first = runLanding (services journal) remote push mergeVerifyPush
              Expect.equal first.Retryable [ 2 ] "the run stopped resumable on the push"
              remote.Base <- "b2"
              let resumed = runLanding (services journal) remote push mergeVerifyPush

              Expect.isTrue resumed.Outcome.Committed "the resumed run committed"
              Expect.equal remote.Asked [ "merge" ] "a refusal that performed nothing pins nothing"
              Expect.equal resumed.Remade [ 0 ] "the merge was re-made"
              Expect.isEmpty resumed.Retried "the push was a fresh performance on the new plan, not a retry"
              Expect.equal remote.Pushed [ "work+b2" ] "and published the tree verified against the present base"
          }

          test "a re-made act that refuses retryably leaves the run resumable, and the next resume performs it again" {
              let remote, journal = diedBeforePush standing (Some "b2")
              let mutable locked = true

              let acts =
                  landingActs remote
                  |> Map.add "merge" (fun () ->
                      if locked then
                          Error "lock-held"
                      else
                          (landingActs remote |> Map.find "merge") ())

              let services =
                  standing remote journal
                  |> DurableServices.classingRetryable (fun refusal -> refusal.Reason = "lock-held")

              let runWith () =
                  runPlanning
                      (fun plan -> actingWitness (World()) plan acts)
                      services
                      (registryOf [ "push", pushOf remote [] ])
                      mergeVerifyPush

              let first = runWith ()
              Expect.equal first.Remade [ 0 ] "the merge fell and was re-made"
              Expect.equal first.Retryable [ 0 ] "and its re-make refused retryably: the run is resumable"
              Expect.isFalse (Journal.isComplete (journal.Read "inv")) "no marker"
              locked <- false
              remote.Asked <- []
              let second = runWith ()

              Expect.isTrue second.Outcome.Committed "the next resume completed"
              Expect.isEmpty remote.Asked "a refusal has no answer to check"
              Expect.equal second.Retried [ 0 ] "the merge was performed again on the retry path"
              Expect.equal remote.Pushed [ "work+b2" ] "on the present base"
          }

          test
              "a program with no condition replays as before: the stale answers are served, journal and outcome unchanged" {
              let unconditioned (_: Remote) (journal: EffectJournal) =
                  DurableServices.create |> DurableServices.withJournal journal

              let resumeUnder (services: Remote -> EffectJournal -> DurableServices) =
                  let remote, journal = diedBeforePush unconditioned (Some "b2")

                  let resumed =
                      runLanding (services remote journal) remote (pushOf remote []) mergeVerifyPush

                  remote, resumed, journal.Read "inv" |> List.map Journal.render

              let remote, resumed, rendered = resumeUnder unconditioned
              Expect.equal remote.Pushed [ "work+b1" ] "without a condition the stale merge is served and pushed"
              Expect.isEmpty resumed.Remade "nothing is re-made"

              let elsewhere (remote: Remote) (journal: EffectJournal) =
                  unconditioned remote journal
                  |> DurableServices.standingAct "another act" (mergeOnPresentBase remote)

              let _, resumedElsewhere, renderedElsewhere = resumeUnder elsewhere

              Expect.equal
                  renderedElsewhere
                  rendered
                  "a condition on a step the program never takes moves no journal byte"

              let shape (o: DurableOutcome<_, _, _, _>) =
                  o.Outcome.Committed,
                  o.Outcome.Performed,
                  labelOf "title" o.Outcome.Store.Tree,
                  labelOf "footer" o.Outcome.Store.Tree,
                  o.Replayed,
                  o.Invoked,
                  o.Remade

              Expect.equal (shape resumedElsewhere) (shape resumed) "nor the outcome"
              Expect.isFalse (rendered |> List.exists (fun line -> line.Contains "Checked")) "and no check is recorded"
          } ]

// ─── the model beside production ─────────────────────────────────────────────

/// What production's reader answered the plan, observed through the
/// witness: the read's answer is what `Apply` relabels with, or the refusal
/// the plan halts on.
let private productionReadUnder
    (services: EffectJournal -> DurableServices)
    (entries: JournalEntry list)
    (live: string)
    : Result<JVal, string> * JournalEntry list =
    let journal = freshJournal ()
    entries |> List.iter journal.Append
    let world = World()
    world.Set("bundle", live)
    let answered = ref None

    let observing (reader: EntryReader) =
        readingWitness world (fun subject read ->
            let r = reader subject read
            answered.Value <- Some r
            r)

    run
        (observing)
        (services journal)
        "inv"
        (registryOf [ "audit", fun _ -> Ok(JStr "recorded") ])
        (OpPerformance.performedWithoutReceipt (fun _ _ -> Ok()))
        readThenRetireThenAudit
    |> ignore

    answered.Value |> Option.defaultWith (fun () -> failtest "the plan never read"), journal.Read "inv"

let private productionRead (entries: JournalEntry list) (live: string) : Result<JVal, string> =
    productionReadUnder (fun journal -> DurableServices.create |> DurableServices.withJournal journal) entries live
    |> fst

let private modelRead (entries: JournalEntry list) (live: string) : Result<JVal, string> =
    match
        Staging.entry_read (ToyStagingOracleTests.keyedJournal entries) (bigint 0) "bundle" (Staging.ROk(JStr live))
    with
    | Staging.ROk v -> Ok v
    | Staging.RErr r -> Error r

let private readShapes: (string * JournalEntry list) list =
    [ "nothing recorded", []
      "the read completed",
      [ entry 0 Durable.EntryReadCapability (Some "bundle") JournalPhase.Attempted
        entry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.Completed(JStr "Recorded")) ]
      "the read refused",
      [ entry 0 Durable.EntryReadCapability (Some "bundle") JournalPhase.Attempted
        entry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.Refused("the host could not read", None)) ]
      "the read refused as retryable (Phase 2792)",
      [ entry 0 Durable.EntryReadCapability (Some "bundle") JournalPhase.Attempted
        entry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.RefusedRetryable("briefly unreachable", None)) ]
      "the read completed, and a resume's check found it standing (Phase 2793)",
      [ entry 0 Durable.EntryReadCapability (Some "bundle") JournalPhase.Attempted
        entry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.Completed(JStr "Recorded"))
        entry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.Checked("bundle-unmoved", true)) ]
      "the read completed, and a resume's check found it fallen (Phase 2793)",
      [ entry 0 Durable.EntryReadCapability (Some "bundle") JournalPhase.Attempted
        entry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.Completed(JStr "Recorded"))
        entry 0 Durable.EntryReadCapability (Some "bundle") (JournalPhase.Checked("bundle-unmoved", false)) ]
      "the read attempted and undecided", [ entry 0 Durable.EntryReadCapability (Some "bundle") JournalPhase.Attempted ]
      "another read recorded at the ordinal",
      [ entry 0 Durable.EntryReadCapability (Some "other") JournalPhase.Attempted
        entry 0 Durable.EntryReadCapability (Some "other") (JournalPhase.Completed(JStr "Recorded")) ]
      "an op stage recorded at the ordinal",
      [ entry 0 Durable.OpStageCapability (Some "sha256:0") JournalPhase.Attempted
        entry 0 Durable.OpStageCapability (Some "sha256:0") (JournalPhase.Completed(JObj [])) ] ]

let private oracle =
    testList
        "the proved entry read as oracle"
        [ for label, entries in readShapes do
              test (sprintf "%s: the extracted entry_read and production's reader agree" label) {
                  Expect.equal (productionRead entries "Live") (modelRead entries "Live") label
              }
          test
              "under a declared condition that falls, production reads live and the model agrees over the journal it left" {
              let unmoved =
                  { Name = "bundle-unmoved"
                    Stands = fun answer -> answer = JStr "Live" }

              let answered, left =
                  productionReadUnder
                      (fun journal ->
                          DurableServices.create
                          |> DurableServices.withJournal journal
                          |> DurableServices.standingRead "bundle" unmoved)
                      (snd readShapes[1])
                      "Live"

              Expect.equal answered (Ok(JStr "Live")) "the recorded read fell, so the plan read the world again"

              Expect.equal
                  (modelRead left "Elsewhere")
                  answered
                  "the model, over the journal production left, serves the re-made read"

              Expect.notEqual
                  (modelRead (snd readShapes[1]) "Live")
                  answered
                  "over the journal before the check it would not"
          }
          test "GO RED: a model fed another subject disagrees with production, so the comparison can lose" {
              let entries = snd readShapes[1]

              let model =
                  match
                      Staging.entry_read
                          (ToyStagingOracleTests.keyedJournal entries)
                          (bigint 0)
                          "other"
                          (Staging.ROk(JStr "Live"))
                  with
                  | Staging.ROk v -> Ok v
                  | Staging.RErr r -> Error r

              Expect.notEqual (productionRead entries "Live") model "the model refuses the read production serves"
          } ]

// ─── a compensation performed on every exit (Phase 2852, D87) ───────────────
//
// The host's case: a run takes a CLAIM under a plan-phase act (a bounded
// wait, D63's act), a later step refuses, and the claim is still taken.

/// The toy claim queue: `claim` takes the claim and answers its ticket.
let private claiming (world: World) (claims: int ref) =
    Map.ofList
        [ "claim",
          fun () ->
              claims.Value <- claims.Value + 1
              world.Set("claim", "held")
              Ok(JStr "ticket-1") ]

/// Take the claim, then verify under it, then release it — the releasing
/// step on the run's own path.
let private claimVerifyRelease: Handler<ToyAction, ToyOp> =
    { Name = "gate"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", actingMarker + "claim") ])
          Effect(ServerEffect.HostCall("verify", JStr "tree", None))
          Effect(ServerEffect.HostCall("release", JStr "ticket-1", None)) ] }

/// The gate's registry: `verify` as the case needs it, and the planned
/// `release`, which gives the claim back.
let private gateRegistry (world: World) (verify: JVal -> Result<JVal, string>) =
    registryOf
        [ "verify", verify
          "release",
          fun _ ->
              world.Remove "claim"
              Ok(JStr "released") ]

let private refusingVerify (world: World) (verifies: int ref) =
    gateRegistry world (fun _ ->
        verifies.Value <- verifies.Value + 1
        Error "verify-red")

/// The plan of a host that has adopted Phase 2852: once an act that takes
/// something answers, it declares what gives it back — the act's own ticket
/// as the argument, the planned `release` as the discharge.
let private declaring (plan: PlanRecorders) (gives: Map<string, string>) =
    { plan with
        Act =
            fun name act ->
                plan.Act name act
                |> Result.bind (fun answer ->
                    match Map.tryFind name gives with
                    | None -> Ok answer
                    | Some compensator ->
                        plan.Compensate
                            { Name = compensator
                              Argument = answer
                              Until = Discharge.hostCall "release" }
                        |> Result.map (fun () -> answer)) }

let private claimingWitness (world: World) (claims: int ref) (plan: PlanRecorders) =
    actingWitness world (declaring plan (Map.ofList [ "claim", "release-claim" ])) (claiming world claims)

/// What the toy host registers to give a claim back, logging the argument it
/// was handed.
let private releasing (world: World) (released: ResizeArray<string>) (answer: Result<JVal, string>) =
    fun (argument: JVal) ->
        released.Add(
            match argument with
            | JStr ticket -> ticket
            | _ -> "?"
        )

        if answer |> Result.isOk then
            world.Remove "claim"

        answer

let private compensatingOver (journal: EffectJournal) (world: World) (released: ResizeArray<string>) =
    DurableServices.create
    |> DurableServices.withJournal journal
    |> DurableServices.compensating
        "release-claim"
        IdempotencyFacet.NonIdempotent
        (releasing world released (Ok(JStr "released")))

/// A process that DIES inside a performer: once `Kill` has run, nothing it
/// appends lands — the death the contract leaves outside, modelled as the
/// journal it can no longer write.
type private Mortal(inner: EffectJournal) =
    let mutable alive = true

    member _.Kill() : JVal =
        alive <- false
        raise (ProcessDied "inside the performer")

    member _.Journal: EffectJournal =
        { inner with
            Append =
                fun entry ->
                    if alive then
                        inner.Append entry
                    else
                        raise (ProcessDied "the process is dead") }

/// The gate run killed inside its verify, over `journal`: the claim taken,
/// its compensation declared, the verify attempted with no answer and nothing
/// given back.
let private killedInsideVerifyOver (journal: EffectJournal) =
    let world = World()
    let mortal = Mortal journal
    let released = ResizeArray<string>()

    let died =
        crashing (fun () ->
            runPlanning
                (claimingWitness world (ref 0))
                (compensatingOver mortal.Journal world released)
                (gateRegistry world (fun _ -> Ok(mortal.Kill())))
                claimVerifyRelease)

    Expect.isTrue died "the fixture's process died inside the verify"
    Expect.isEmpty released "a dead process gives nothing back"
    Expect.isTrue (world.Holds "claim") "the claim is left to its holder's ageing"
    world, journal

let private killedInsideVerify () =
    killedInsideVerifyOver (freshJournal ())

let private compensation =
    testList
        "a compensation performed on every exit (Phase 2852)"
        [ test
              "premise: a run that takes a claim and halts on a later refusal leaves it taken, and nothing in the journal says so" {
              let world = World()
              let claims = ref 0
              let journal = freshJournal ()

              let outcome =
                  runPlanning
                      (fun plan -> actingWitness world plan (claiming world claims))
                      (DurableServices.create |> DurableServices.withJournal journal)
                      (refusingVerify world (ref 0))
                      claimVerifyRelease

              Expect.isFalse outcome.Outcome.Committed "the verify refused, so the run did not commit"
              Expect.equal claims.Value 1 "the claim was taken"
              Expect.isTrue (world.Holds "claim") "and it is still taken after the run halted"

              Expect.equal
                  (Journal.describe (journal.Read "inv"))
                  [ "0 PlanAct claim attempted"
                    "0 PlanAct claim completed"
                    "1 host:verify attempted"
                    "1 host:verify refused"
                    "-1 Invocation completed" ]
                  "the journal records the take and the refusal, and nothing about giving the claim back"
          }
          test
              "a refused step: the exit performs the declared compensation once, journaled, and the outcome is the halt's" {
              let world = World()
              let journal = freshJournal ()
              let released = ResizeArray<string>()

              let outcome =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver journal world released)
                      (refusingVerify world (ref 0))
                      claimVerifyRelease

              Expect.isFalse outcome.Outcome.Committed "the outcome is the refusal's, unchanged"
              Expect.equal (List.ofSeq released) [ "ticket-1" ] "given back once, handed the act's ticket"
              Expect.isFalse (world.Holds "claim") "the claim is released"
              Expect.equal outcome.Compensated [ 3 ] "the compensation ran at the ordinal past every step"
              Expect.isEmpty outcome.Retryable "nothing for a resume to perform"

              Expect.equal
                  (Journal.describe (journal.Read "inv"))
                  [ "0 PlanAct claim attempted"
                    "0 PlanAct claim completed"
                    "1 Compensates release-claim attempted"
                    "1 Compensates release-claim completed"
                    "2 host:verify attempted"
                    "2 host:verify refused"
                    "3 Compensate release-claim@1 attempted"
                    "3 Compensate release-claim@1 completed"
                    "-1 Invocation completed" ]
                  "the declaration beside the act, the compensation after the halt, then the marker"

              Expect.equal
                  (Durable.tally journal "inv")
                  { Reads = 0
                    Refreshes = 0
                    Effects = 3 }
                  "the take, the verify and the compensation are effects; the declaration is none"
          }
          test "a run that reaches its discharge performs no compensation" {
              let world = World()
              let journal = freshJournal ()
              let released = ResizeArray<string>()

              let outcome =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver journal world released)
                      (gateRegistry world (fun _ -> Ok(JStr "green")))
                      claimVerifyRelease

              Expect.isTrue outcome.Outcome.Committed "the run committed"
              Expect.isEmpty released "the planned release gave the claim back; nothing else did"
              Expect.isEmpty outcome.Compensated "nothing owed"
              Expect.isFalse (world.Holds "claim") "released by the run's own step"
          }
          test "an exception out of a performer: the exit compensates, completes the run, and the exception goes on" {
              let world = World()
              let journal = freshJournal ()
              let released = ResizeArray<string>()
              let verifies = ref 0

              let crashingVerify =
                  gateRegistry world (fun _ ->
                      verifies.Value <- verifies.Value + 1
                      failwith "verify crashed")

              Expect.throws
                  (fun () ->
                      runPlanning
                          (claimingWitness world (ref 0))
                          (compensatingOver journal world released)
                          crashingVerify
                          claimVerifyRelease
                      |> ignore)
                  "the exception is the run's, unchanged"

              Expect.equal (List.ofSeq released) [ "ticket-1" ] "given back on the way out"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "every compensation ran: the run is complete"

              // A resume of the compensated run performs nothing it planned —
              // even a verify its host declares safe to repeat.
              let resumed =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver journal world released
                       |> DurableServices.declaringPerformer "verify" IdempotencyFacet.Idempotent)
                      crashingVerify
                      claimVerifyRelease

              Expect.equal verifies.Value 1 "the verify is not performed again"
              Expect.equal (List.ofSeq released) [ "ticket-1" ] "the compensation is served, not repeated"
              Expect.equal resumed.Compensated [ 3 ] "and says it ran"
              Expect.isFalse resumed.Outcome.Committed "the resume does not commit"
          }
          test "an indeterminate step on a resume: the refused resume compensates and the run is complete" {
              let world, journal = killedInsideVerify ()
              let released = ResizeArray<string>()

              let outcome =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver journal world released)
                      (gateRegistry world (fun _ -> Ok(JStr "green")))
                      claimVerifyRelease

              Expect.equal outcome.Indeterminate [ 2 ] "the verify is undecided and refused by the default policy"
              Expect.equal (List.ofSeq released) [ "ticket-1" ] "the claim the dead run took is given back"
              Expect.equal outcome.Compensated [ 3 ] "the compensation ran"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "and the run is complete"

              Expect.equal
                  (Journal.reconcile journal "inv" 2 "operator" Reconciliation.NotCommitted)
                  (Error Reconciliation.RunComplete)
                  "a run that gave back what it took is not reconciled and resumed"
          }
          test "a resume refused BEFORE its plan reaches the declaration still compensates, from the journal" {
              let world, journal = killedInsideVerify ()
              let released = ResizeArray<string>()

              // The resumed plan performs another act where the dead run
              // claimed: refused as a diverged act at ordinal 0.
              let fetchFirst =
                  { claimVerifyRelease with
                      Stages =
                          Effect(ServerEffect.ApplyOps [ Relabel("title", actingMarker + "fetch") ])
                          :: List.tail claimVerifyRelease.Stages }

              let outcome =
                  runPlanning
                      (fun plan -> actingWitness world plan (Map.ofList [ "fetch", (fun () -> Ok(JStr "fetched")) ]))
                      (compensatingOver journal world released)
                      (gateRegistry world (fun _ -> Ok(JStr "green")))
                      fetchFirst

              Expect.isFalse outcome.Outcome.Committed "the resume is refused"
              Expect.equal (List.ofSeq released) [ "ticket-1" ] "what the dead run declared is given back"
              Expect.isFalse (world.Holds "claim") "the claim is released"
          }
          test "last declared first, and a compensation's own refusal is recorded without changing the outcome" {
              let world = World()
              let journal = freshJournal ()
              let order = ResizeArray<string>()

              let acts =
                  Map.ofList
                      [ "claim", (fun () -> Ok(JStr "ticket-1"))
                        "hold", (fun () -> Ok(JStr "hold-1")) ]

              let twoTakes =
                  { claimVerifyRelease with
                      Stages =
                          Effect(
                              ServerEffect.ApplyOps
                                  [ Relabel("title", actingMarker + "claim")
                                    Relabel("footer", actingMarker + "hold") ]
                          )
                          :: List.tail claimVerifyRelease.Stages }

              let services =
                  DurableServices.create
                  |> DurableServices.withJournal journal
                  |> DurableServices.compensating "release-claim" IdempotencyFacet.NonIdempotent (fun _ ->
                      order.Add "release-claim"
                      Error "queue-gone")
                  |> DurableServices.compensating "drop-hold" IdempotencyFacet.NonIdempotent (fun _ ->
                      order.Add "drop-hold"
                      Ok(JStr "dropped"))

              let outcome =
                  runPlanning
                      (fun plan ->
                          actingWitness
                              world
                              (declaring plan (Map.ofList [ "claim", "release-claim"; "hold", "drop-hold" ]))
                              acts)
                      services
                      (refusingVerify world (ref 0))
                      twoTakes

              Expect.equal (List.ofSeq order) [ "drop-hold"; "release-claim" ] "last declared first"
              Expect.equal outcome.Compensated [ 5 ] "only the succeeded compensation is marked compensated (D95)"

              Expect.equal
                  outcome.Uncompensated
                  [ "release-claim" ]
                  "the permanently refused compensation is preserved as uncompensated (D95)"

              Expect.isFalse outcome.Outcome.Committed "the outcome is the verify's refusal"

              Expect.contains
                  (Journal.describe (journal.Read "inv"))
                  "6 Compensate release-claim@1 refused"
                  "the compensation's refusal is recorded"

              Expect.isFalse
                  (Journal.isComplete (journal.Read "inv"))
                  "a permanently refused compensation leaves the run open (D95)"
          }
          test "a compensation left undecided refuses the resume, naming it, until the host reconciles it" {
              let world = World()
              let journal = freshJournal ()
              let mortal = Mortal journal

              let dying =
                  DurableServices.create
                  |> DurableServices.withJournal mortal.Journal
                  |> DurableServices.compensating "release-claim" IdempotencyFacet.NonIdempotent (fun _ ->
                      Ok(mortal.Kill()))

              Expect.isTrue
                  (crashing (fun () ->
                      runPlanning
                          (claimingWitness world (ref 0))
                          dying
                          (refusingVerify world (ref 0))
                          claimVerifyRelease))
                  "the process died inside the compensation"

              let released = ResizeArray<string>()

              let refused =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver journal world released)
                      (refusingVerify world (ref 0))
                      claimVerifyRelease

              Expect.equal refused.Indeterminate [ 3 ] "the compensation's ordinal is undecided and refused"
              Expect.isEmpty released "it is not performed again under the default policy"
              Expect.isEmpty refused.Compensated "and it has not run"
              Expect.isFalse (Journal.isComplete (journal.Read "inv")) "so the run stays open"

              Expect.equal
                  (Journal.indeterminate (journal.Read "inv"))
                  [ 3 ]
                  "and the store names the compensation as what to reconcile"

              Expect.equal
                  (Journal.reconcile journal "inv" 3 "operator" Reconciliation.NotCommitted)
                  (Ok())
                  "the host learns it did not release and records so"

              let resumed =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver journal world released)
                      (refusingVerify world (ref 0))
                      claimVerifyRelease

              Expect.equal (List.ofSeq released) [ "ticket-1" ] "the resume performs it once"
              Expect.equal resumed.Compensated [ 3 ] "at its own ordinal"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "and the run is complete"
          }
          test "a compensation that refuses retryably is performed again on a resume, and nothing the run planned is" {
              let world = World()
              let journal = freshJournal ()
              let attempts = ref 0
              let verifies = ref 0

              let services =
                  DurableServices.create
                  |> DurableServices.withJournal journal
                  |> DurableServices.classingRetryable (fun _ -> true)
                  |> DurableServices.compensating "release-claim" IdempotencyFacet.NonIdempotent (fun _ ->
                      attempts.Value <- attempts.Value + 1

                      if attempts.Value = 1 then
                          Error "queue-unreachable"
                      else
                          world.Remove "claim"
                          Ok(JStr "released"))

              let first =
                  runPlanning
                      (claimingWitness world (ref 0))
                      services
                      (refusingVerify world verifies)
                      claimVerifyRelease

              Expect.equal first.Retryable [ 3 ] "only the compensation is named for a resume"

              Expect.equal
                  (Journal.retryable (journal.Read "inv"))
                  [ 3 ]
                  "and the store reads the same: the verify's retryable refusal is not a resume's to perform"

              Expect.isTrue (world.Holds "claim") "not yet given back"

              let second =
                  runPlanning
                      (claimingWitness world (ref 0))
                      services
                      (refusingVerify world verifies)
                      claimVerifyRelease

              Expect.equal verifies.Value 1 "the verify, refused retryably too, is not performed again"
              Expect.equal attempts.Value 2 "the compensation is"
              Expect.equal second.Compensated [ 3 ] "and has run"
              Expect.isFalse (world.Holds "claim") "the claim is released"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "the run is complete"
          }
          test "a plan cannot declare a compensation its host has not registered" {
              let world = World()
              let journal = freshJournal ()

              let outcome =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (DurableServices.create |> DurableServices.withJournal journal)
                      (refusingVerify world (ref 0))
                      claimVerifyRelease

              Expect.isFalse outcome.Outcome.Committed "the plan is refused"

              Expect.isFalse
                  (Journal.describe (journal.Read "inv")
                   |> List.exists (fun line -> line.Contains "Compensat"))
                  "nothing is declared and nothing performed"

              Expect.isTrue
                  (outcome.Outcome.Diagnostics
                   |> List.exists (fun d -> (sprintf "%A" d).Contains "durable-compensation-unregistered:release-claim"))
                  "the refusal names the compensator"
          } ]

// ─── a retry that dies inside its performer (Phase 2924) ─────────────────────

/// The history the phase is about, made by the interpreter: the push is refused
/// retryably, the resume's retry journals its attempt and reaches the world,
/// and the process dies inside the push before its answer is recorded.
let private retryDiedInsidePush (journal: EffectJournal) (lands: int ref) (pushes: int ref) =
    let first =
        runLand (retrying journal) lands (pushing pushes [ "remote-moved" ]) OpPerformance.InMemory landThenPushInto

    Expect.equal first.Retryable [ 1 ] "the push was refused retryably"

    let died =
        crashing (fun () ->
            runLand
                (retrying journal)
                lands
                (fun _ ->
                    pushes.Value <- pushes.Value + 1
                    raise (ProcessDied "inside the retried push"))
                OpPerformance.InMemory
                landThenPushInto)

    Expect.isTrue died "the retry died inside the push"
    Expect.equal (lands.Value, pushes.Value) (1, 2) "the land once, the push twice: the retry reached the world"

/// The push's records, as `describe` renders them.
let private pushLines (journal: EffectJournal) =
    Journal.describe (journal.Read "inv")
    |> List.filter (fun line -> line.StartsWith "1 ")

let private retryDied =
    testList
        "a retry that dies inside its performer reads as undecided (Phase 2924)"
        [ test "the premise: the next resume does not perform the push a third time" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              retryDiedInsidePush journal lands pushes

              Expect.equal
                  (pushLines journal)
                  [ "1 host:push attempted"
                    "1 host:push refused-retryable"
                    "1 host:push attempted" ]
                  "the three-record history"

              let resumed =
                  runLand (retrying journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

              Expect.equal pushes.Value 2 "the push is not performed a third time"
              Expect.isFalse resumed.Outcome.Committed "the resume is refused"
              Expect.equal resumed.Indeterminate [ 1 ] "naming the push"
          }

          test "the reading: an attempt after a retryable refusal, with no result since, is undecided" {
              let journal = freshJournal ()
              retryDiedInsidePush journal (ref 0) (ref 0)
              let entries = journal.Read "inv"

              Expect.equal (Journal.stepOf entries 1) (JournaledStep.Indeterminate "host:push") "naming the retry"
              Expect.equal (Journal.indeterminate entries) [ 1 ] "listed as undecided"
              Expect.isEmpty (Journal.retryable entries) "and not as retryable: exactly one of the two"
              Expect.isFalse (Journal.isComplete entries) "no invocation marker: the run is resumable"

              Expect.equal
                  (Controls.midStageWindows journal [ "inv" ])
                  [ { Invocation = "inv"
                      Step = 1
                      Capability = "host:push" } ]
                  "a mid-stage suspend sees the open window"

              // The same three records, as a process before this change wrote them:
              // no record form moved, so an older journal reads the same way.
              let older =
                  [ entry 0 "host:land" None JournalPhase.Attempted
                    entry 0 "host:land" None (JournalPhase.Completed(JStr "landed"))
                    entry 1 "host:push" None JournalPhase.Attempted
                    entry 1 "host:push" None (JournalPhase.RefusedRetryable("remote-moved", None))
                    entry 1 "host:push" None JournalPhase.Attempted ]

              Expect.equal (older |> List.map Journal.render) (entries |> List.map Journal.render) "byte for byte"
              Expect.equal (Journal.stepOf older 1) (JournaledStep.Indeterminate "host:push") "and read alike"

              Expect.equal
                  (Journal.stepOf (List.take 4 older) 1)
                  (JournaledStep.Retryable("remote-moved", None))
                  "a retryable refusal with no later attempt is still retryable"

              Expect.equal
                  (Journal.stepOf (older @ [ entry 1 "host:push" None (JournalPhase.Completed(JStr "pushed")) ]) 1)
                  (JournaledStep.Value(JStr "pushed"))
                  "and a retry that answered is decided by its answer"

              Expect.equal
                  (Journal.stepOf
                      (older
                       @ [ entry 1 "host:push" None (JournalPhase.RefusedRetryable("remote-moved", None)) ])
                      1)
                  (JournaledStep.Retryable("remote-moved", None))
                  "as is one refused retryably again"
          }

          test "under the default policy the resume refuses the step by its code and reaches no performer" {
              let store = JournalStore.inMemory ()
              let lands = ref 0
              let pushes = ref 0
              retryDiedInsidePush store.Journal lands pushes

              let resumed =
                  runLand (retrying store.Journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

              Expect.equal (lands.Value, pushes.Value) (1, 2) "neither the land nor the push is performed"
              Expect.equal resumed.Replayed [ 0 ] "the land is served"
              Expect.isEmpty resumed.Invoked "no performer is reached"
              Expect.isEmpty resumed.Retried "nothing is retried"
              Expect.isEmpty resumed.Retryable "and nothing is left to retry"
              Expect.equal resumed.Indeterminate [ 1 ] "the push is named undecided"

              Expect.isTrue
                  (resumed.Outcome.Diagnostics
                   |> List.exists (function
                       | ServerDiagnostic.PerformFailed(_, code) -> code = DurableCode.IndeterminateStep
                       | _ -> false))
                  "under durable-indeterminate-step"

              Expect.isFalse (Journal.isComplete (store.Journal.Read "inv")) "the run stays resumable"
              Expect.equal (store.Close "inv") (Error JournalStore.RunIncomplete) "and the store keeps it"
          }

          test "a push declared idempotent is re-invoked, with no override to record" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              retryDiedInsidePush journal lands pushes

              let resumed =
                  runLand
                      (retrying journal
                       |> DurableServices.declaringPerformer "push" IdempotencyFacet.Idempotent)
                      lands
                      (pushing pushes [])
                      OpPerformance.InMemory
                      landThenPushInto

              Expect.isTrue resumed.Outcome.Committed "the run commits"
              Expect.equal (lands.Value, pushes.Value) (1, 3) "the push is performed once more"
              Expect.equal resumed.Invoked [ 1 ] "at its own ordinal"
              Expect.isEmpty resumed.Overrides "and it is no override"
              Expect.isEmpty resumed.Retried "nor a retry"
          }

          test "under the override the push is re-invoked and the override is recorded" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              retryDiedInsidePush journal lands pushes

              let resumed =
                  runLand
                      (retrying journal |> DurableServices.acceptingIndeterminateReplay)
                      lands
                      (pushing pushes [])
                      OpPerformance.InMemory
                      landThenPushInto

              Expect.isTrue resumed.Outcome.Committed "the run commits"
              Expect.equal (lands.Value, pushes.Value) (1, 3) "the push is performed once more"

              Expect.equal
                  (resumed.Overrides |> List.map (fun o -> o.Step, o.Capability))
                  [ 1, "host:push" ]
                  "and the re-invocation is recorded as an override"
          }

          test "reconciled as COMMITTED, the resume serves the answer and reaches no performer" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              retryDiedInsidePush journal lands pushes

              Expect.equal
                  (Journal.reconcile journal "inv" 1 "operator:ana" (Reconciliation.Committed(JStr "pushed:abc")))
                  (Ok())
                  "the step is accepted for reconciliation"

              Expect.equal
                  (pushLines journal)
                  [ "1 host:push attempted"
                    "1 host:push refused-retryable"
                    "1 host:push attempted"
                    "1 host:push reconciled-committed" ]
                  "the reconciliation decides the retry's attempt"

              let resumed =
                  runLand (retrying journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

              Expect.isTrue resumed.Outcome.Committed "the run commits"
              Expect.equal (lands.Value, pushes.Value) (1, 2) "nothing is performed again"
              Expect.equal resumed.Replayed [ 0; 1 ] "both steps are served"

              Expect.equal
                  (Map.tryFind "pushed" resumed.Outcome.Store.Bindings)
                  (Some(JStr "pushed:abc"))
                  "the push's answer is the reconciled one"
          }

          test "reconciled as NOT COMMITTED, the resume performs the push once" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0
              retryDiedInsidePush journal lands pushes

              Journal.reconcile journal "inv" 1 "reconciler" Reconciliation.NotCommitted
              |> Result.defaultWith failwith

              let resumed =
                  runLand (retrying journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

              Expect.isTrue resumed.Outcome.Committed "the run commits"
              Expect.equal (lands.Value, pushes.Value) (1, 3) "the push is performed once"
              Expect.equal resumed.Invoked [ 1 ] "at its own ordinal"
              Expect.isEmpty resumed.Overrides "and it is no override"
          }

          test "a step refused as retryable with no later attempt is still performed again" {
              let journal = freshJournal ()
              let lands = ref 0
              let pushes = ref 0

              runLand
                  (retrying journal)
                  lands
                  (pushing pushes [ "remote-moved" ])
                  OpPerformance.InMemory
                  landThenPushInto
              |> ignore

              Expect.equal
                  (pushLines journal)
                  [ "1 host:push attempted"; "1 host:push refused-retryable" ]
                  "two records"

              let resumed =
                  runLand (retrying journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

              Expect.isTrue resumed.Outcome.Committed "the retry commits"
              Expect.equal (lands.Value, pushes.Value) (1, 2) "the push is performed again, once"
              Expect.equal resumed.Retried [ 1 ] "as a retry"
          }

          test "a compensation refused retryably and dead inside its retry reads the same way" {
              let world = World()
              let journal = freshJournal ()
              let attempts = ref 0

              let services =
                  DurableServices.create
                  |> DurableServices.withJournal journal
                  |> DurableServices.classingRetryable (fun _ -> true)
                  |> DurableServices.compensating "release-claim" IdempotencyFacet.NonIdempotent (fun _ ->
                      attempts.Value <- attempts.Value + 1

                      match attempts.Value with
                      | 1 -> Error "queue-unreachable"
                      | 2 -> raise (ProcessDied "inside the retried release")
                      | _ ->
                          world.Remove "claim"
                          Ok(JStr "released"))

              let runGate () =
                  runPlanning (claimingWitness world (ref 0)) services (refusingVerify world (ref 0)) claimVerifyRelease

              Expect.equal (runGate ()).Retryable [ 3 ] "the compensation was refused retryably"
              Expect.isTrue (crashing runGate) "its retry died inside the compensator"
              Expect.equal attempts.Value 2 "having reached it"

              let entries = journal.Read "inv"
              Expect.equal (Journal.indeterminate entries) [ 3 ] "the compensation is undecided"
              Expect.isEmpty (Journal.retryable entries) "not retryable"

              let refused = runGate ()
              Expect.equal attempts.Value 2 "the resume does not release a third time"
              Expect.equal refused.Indeterminate [ 3 ] "it names the compensation"
              Expect.isEmpty refused.Compensated "which has not run"
              Expect.isFalse (Journal.isComplete (journal.Read "inv")) "so the run stays open"

              Expect.equal
                  (Journal.reconcile journal "inv" 3 "operator" Reconciliation.NotCommitted)
                  (Ok())
                  "the host learns the retry did not release"

              let resumed = runGate ()
              Expect.equal attempts.Value 3 "the resume releases once"
              Expect.equal resumed.Compensated [ 3 ] "at its own ordinal"
              Expect.isFalse (world.Holds "claim") "the claim is given back"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "and the run is complete"
          }

          test "the history reads to the model as the undecided step the staging theorems cover" {
              let journal = freshJournal ()
              retryDiedInsidePush journal (ref 0) (ref 0)
              let died = journal.Read "inv"

              let modelStep entries =
                  (ToyStagingOracleTests.keyedJournal entries).j_step (bigint 1)

              Expect.equal (modelStep died) Staging.JIndeterminate "indeterminate_refused_by_default governs it"

              Expect.equal
                  (modelStep (List.take 4 died))
                  Staging.JUnrun
                  "a retryable refusal alone is still unrun to the model"
          } ]

// ─── a completed run holding an undecided step (D93) ────────────────────────

/// A sealed run whose push was attempted and never answered: the land is
/// recorded, the push has only its `Attempted` record, and the invocation
/// marker is written.
let private sealedUndecided () =
    let journal = freshJournal ()

    for e in
        [ entry 0 "host:land" None JournalPhase.Attempted
          entry 0 "host:land" None (JournalPhase.Completed(JStr "landed"))
          entry 1 "host:push" None JournalPhase.Attempted
          entry Journal.InvocationStep Journal.InvocationCapability None (JournalPhase.Completed(JStr "uncommitted")) ] do
        journal.Append e

    Expect.isTrue (Journal.isComplete (journal.Read "inv")) "the run is sealed"

    Expect.equal
        (Journal.stepOf (journal.Read "inv") 1)
        (JournaledStep.Indeterminate "host:push")
        "holding the push undecided"

    journal

let private sealedReplay =
    let replays (services: EffectJournal -> DurableServices) (what: string) =
        test $"a replay of a completed run refuses an undecided step and reaches no performer: {what}" {
            let journal = sealedUndecided ()
            let before = journal.Read "inv" |> List.map Journal.render
            let lands = ref 0
            let pushes = ref 0

            let replayed =
                runLand (services journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

            Expect.equal (lands.Value, pushes.Value) (0, 0) "no performer is reached"
            Expect.isEmpty replayed.Invoked "nothing is invoked"
            Expect.isEmpty replayed.Overrides "no override is recorded"
            Expect.equal replayed.Replayed [ 0 ] "the land is served"
            Expect.equal replayed.Indeterminate [ 1 ] "the push is listed as undecided"
            Expect.isFalse replayed.Outcome.Committed "the replay is refused"

            Expect.isTrue
                (replayed.Outcome.Diagnostics
                 |> List.exists (function
                     | ServerDiagnostic.PerformFailed(_, code) -> code = DurableCode.IndeterminateStep
                     | _ -> false))
                "under durable-indeterminate-step"

            Expect.equal (journal.Read "inv" |> List.map Journal.render) before "the journal is not written"
        }

    testList
        "a replay of a completed run answers an undecided step with the default refusal (D93)"
        [ replays retrying "by default"
          replays
              (fun journal ->
                  retrying journal
                  |> DurableServices.declaringPerformer "push" IdempotencyFacet.Idempotent)
              "a performer declared idempotent"
          replays (retrying >> DurableServices.acceptingIndeterminateReplay) "under the replay override"
          replays
              (fun journal ->
                  retrying journal
                  |> DurableServices.declaringPerformer "push" IdempotencyFacet.Idempotent
                  |> DurableServices.acceptingIndeterminateReplay)
              "both" ]

// ─── a completed run replayed to a step it holds no record for (D94) ─────────

/// A land, then two pushes: the second is a step AFTER the one refused.
let private landThenTwoPushes: Handler<ToyAction, ToyOp> =
    { Name = "land"
      Stages =
        [ Effect(ServerEffect.HostCall("land", JStr "main", None))
          Effect(ServerEffect.HostCall("push", JStr "store", None))
          Effect(ServerEffect.HostCall("push", JStr "mirror", None)) ] }

/// The land answered and nothing after it, with the invocation marker
/// written, or (`sealed` false) without it.
let private landOnly (sealed: bool) =
    let journal = freshJournal ()

    for e in
        [ entry 0 "host:land" None JournalPhase.Attempted
          entry 0 "host:land" None (JournalPhase.Completed(JStr "landed")) ]
        @ (if sealed then
               [ entry
                     Journal.InvocationStep
                     Journal.InvocationCapability
                     None
                     (JournalPhase.Completed(JStr "committed")) ]
           else
               []) do
        journal.Append e

    journal

let private refusedUnder (code: string) (outcome: DurableOutcome<_, _, _, _>) =
    outcome.Outcome.Diagnostics
    |> List.exists (function
        | ServerDiagnostic.PerformFailed(_, refused) -> refused = code
        | _ -> false)

let private rendering (journal: EffectJournal) =
    journal.Read "inv" |> List.map Journal.render

let private sealedUnrun =
    testList
        "a replay of a completed run refuses a step the journal holds no record for (D94)"
        [ test "the step is refused as a divergence, reaches no performer and appends nothing" {
              let journal = landOnly true
              let before = rendering journal
              let lands = ref 0
              let pushes = ref 0

              let replayed =
                  runLand (retrying journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

              Expect.equal (lands.Value, pushes.Value) (0, 0) "no performer is reached"
              Expect.isEmpty replayed.Invoked "nothing is invoked"
              Expect.equal replayed.Replayed [ 0 ] "the land is served"
              Expect.isEmpty replayed.Indeterminate "never attempted, so nothing is listed undecided"
              Expect.isEmpty replayed.Retryable "and nothing is left to retry"
              Expect.isFalse replayed.Outcome.Committed "the replay is refused"
              Expect.isTrue (refusedUnder DurableCode.ReplayDivergence replayed) "under durable-replay-divergence"
              Expect.equal (rendering journal) before "the sealed journal is byte-identical"
          }

          test "steps after the refused one reach no performer either" {
              let journal = landOnly true
              let before = rendering journal
              let lands = ref 0
              let pushes = ref 0

              let replayed =
                  runLand
                      (retrying journal
                       |> DurableServices.declaringPerformer "push" IdempotencyFacet.Idempotent
                       |> DurableServices.acceptingIndeterminateReplay)
                      lands
                      (pushing pushes [])
                      OpPerformance.InMemory
                      landThenTwoPushes

              Expect.equal (lands.Value, pushes.Value) (0, 0) "neither push is performed"
              Expect.isEmpty replayed.Invoked "nothing is invoked"
              Expect.isTrue (refusedUnder DurableCode.ReplayDivergence replayed) "under durable-replay-divergence"
              Expect.equal (rendering journal) before "the sealed journal is byte-identical"
          }

          test "a run that has not completed performs the unrun step, as before" {
              let journal = landOnly false
              let lands = ref 0
              let pushes = ref 0

              let resumed =
                  runLand (retrying journal) lands (pushing pushes []) OpPerformance.InMemory landThenPushInto

              Expect.equal (lands.Value, pushes.Value) (0, 1) "the land is served and the push performed once"
              Expect.equal resumed.Invoked [ 1 ] "the push is invoked"
              Expect.isTrue resumed.Outcome.Committed "the run commits"
              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "and is marked complete"
          }

          test "a compensating replay of a completed run answers an unrun planned step as it did" {
              // A gate run whose verify answered and whose compensation ran,
              // the compensation recorded past an ordinal the run never
              // reached: the planned release at 3 is unrun.
              let world = World()
              let made = freshJournal ()
              let released = ResizeArray<string>()

              runPlanning
                  (claimingWitness world (ref 0))
                  (compensatingOver made world released)
                  (refusingVerify world (ref 0))
                  claimVerifyRelease
              |> ignore

              let journal = freshJournal ()

              for e in made.Read "inv" do
                  journal.Append(
                      match e.Step, e.Phase with
                      | 2, JournalPhase.Refused _ ->
                          { e with
                              Phase = JournalPhase.Completed(JStr "green") }
                      | 3, _ -> { e with Step = 5 }
                      | _ -> e
                  )

              Expect.isTrue (Journal.isComplete (journal.Read "inv")) "the run is sealed"
              Expect.isTrue (Journal.compensating (journal.Read "inv")) "and has compensated"
              let before = rendering journal
              let releases = ResizeArray<string>()
              world.Set("claim", "held")

              let replayed =
                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver journal world releases)
                      (gateRegistry world (fun _ -> Ok(JStr "green")))
                      claimVerifyRelease

              Expect.isTrue (world.Holds "claim") "the planned release is not performed"
              Expect.isEmpty releases "the compensation is served, not repeated"
              Expect.isEmpty replayed.Invoked "nothing is invoked"

              Expect.isTrue
                  (refusedUnder DurableCode.RunCompensated replayed)
                  "under durable-run-compensated, as before"

              Expect.equal (rendering journal) before "the sealed journal is byte-identical"
          } ]

// ─── a release of the hold on an incomplete run (Phase 2853, D88) ───────────
//
// The host's case: an invocation is disposed with its run incomplete, and the
// process will not go on with it here. A release is a store act: it records
// itself and gives the hold up, and it performs, declares and discharges
// nothing, so whatever the run declared stands as it stood.

/// The line a release adds to a run's description.
[<Literal>]
let private ReleaseLine = "-2 Release completed"

/// The refusal an append raises, if it raises one.
let private appendRefusal (journal: EffectJournal) (entry: JournalEntry) : string option =
    try
        journal.Append entry
        None
    with :? JournalStoreRefusedException as e ->
        Some e.Refusal

/// The journals left under `directory`.
let private journals (directory: string) : string list =
    if System.IO.Directory.Exists directory then
        System.IO.Directory.GetFiles(directory, "*.journal") |> List.ofArray
    else
        []

let private release =
    testList
        "a release of the hold on an incomplete run (Phase 2853)"
        [ test "a released run resumes as an unreleased one, and a compensation it owes is performed on the resume" {
              withDirectory (fun directory ->
                  let store = JournalStore.file directory
                  let world, _ = killedInsideVerifyOver store.Journal
                  let before = Journal.describe (store.Journal.Read "inv")

                  Expect.equal (store.Release "inv") (Ok()) "the process gives the run up"

                  Expect.equal
                      (appendRefusal
                          store.Journal
                          { Invocation = "inv"
                            Step = 2
                            Capability = "host:verify"
                            Subject = None
                            Phase = JournalPhase.Completed(JStr "green") })
                      (Some JournalStore.RunReleased)
                      "an append on what the process read before the release is refused"

                  Expect.equal
                      (Journal.describe ((JournalStore.file directory).Journal.Read "inv"))
                      (before @ [ ReleaseLine ])
                      "the release is recorded and nothing else moves: the declared compensation is owed, untouched"

                  let released = ResizeArray<string>()

                  let outcome =
                      runPlanning
                          (claimingWitness world (ref 0))
                          (compensatingOver (JournalStore.file directory).Journal world released)
                          (gateRegistry world (fun _ -> Ok(JStr "green")))
                          claimVerifyRelease

                  Expect.equal outcome.Indeterminate [ 2 ] "the verify is undecided, as it was before the release"
                  Expect.equal (List.ofSeq released) [ "ticket-1" ] "the owed compensation is performed, once"
                  Expect.equal outcome.Compensated [ 3 ] "past every step, the release passed by"
                  Expect.isTrue (Journal.isComplete (store.Journal.Read "inv")) "the run is complete"
                  Expect.equal (store.Close "inv") (Ok()) "so the host retires it"
                  Expect.isEmpty (journals directory) "and its journal is gone")
          }
          test "a compensation refused retryably stays owed across a release, and the resume performs it again" {
              withDirectory (fun directory ->
                  let world = World()
                  let attempts = ref 0

                  let services (journal: EffectJournal) =
                      DurableServices.create
                      |> DurableServices.withJournal journal
                      |> DurableServices.classingRetryable (fun _ -> true)
                      |> DurableServices.compensating "release-claim" IdempotencyFacet.NonIdempotent (fun _ ->
                          attempts.Value <- attempts.Value + 1

                          if attempts.Value = 1 then
                              Error "queue-unreachable"
                          else
                              world.Remove "claim"
                              Ok(JStr "released"))

                  let store = JournalStore.file directory

                  let first =
                      runPlanning
                          (claimingWitness world (ref 0))
                          (services store.Journal)
                          (refusingVerify world (ref 0))
                          claimVerifyRelease

                  Expect.equal first.Retryable [ 3 ] "the compensation is owed again"
                  Expect.equal (store.Release "inv") (Ok()) "the process gives the run up"

                  Expect.equal
                      (Journal.retryable ((JournalStore.file directory).Journal.Read "inv"))
                      [ 3 ]
                      "the store names the same compensation after the release"

                  let second =
                      runPlanning
                          (claimingWitness world (ref 0))
                          (services (JournalStore.file directory).Journal)
                          (refusingVerify world (ref 0))
                          claimVerifyRelease

                  Expect.equal attempts.Value 2 "the resume performs it again, once"
                  Expect.equal second.Compensated [ 3 ] "and it has run"
                  Expect.isFalse (world.Holds "claim") "the claim is given back"
                  Expect.isTrue (Journal.isComplete (store.Journal.Read "inv")) "the run is complete")
          }
          test "a run whose compensations ran is complete: a release records nothing, and the host retires it" {
              withDirectory (fun directory ->
                  let world = World()
                  let store = JournalStore.file directory
                  let released = ResizeArray<string>()

                  runPlanning
                      (claimingWitness world (ref 0))
                      (compensatingOver store.Journal world released)
                      (refusingVerify world (ref 0))
                      claimVerifyRelease
                  |> ignore

                  let before = store.Journal.Read "inv"
                  Expect.isTrue (Journal.isComplete before) "the exit compensated, so the run is complete"
                  Expect.equal (store.Release "inv") (Ok()) "a release of it is answered"
                  Expect.equal ((JournalStore.file directory).Journal.Read "inv") before "and records nothing"
                  Expect.equal (List.ofSeq released) [ "ticket-1" ] "nothing is given back twice"
                  Expect.equal (store.Close "inv") (Ok()) "the host retires it"
                  Expect.isEmpty (journals directory) "its journal is gone")
          }
          test "a close of a released incomplete run is refused, and the run stays released until a read" {
              withDirectory (fun directory ->
                  let store = JournalStore.file directory

                  let step =
                      { Invocation = "run"
                        Step = 0
                        Capability = "host:a"
                        Subject = None
                        Phase = JournalPhase.Attempted }

                  store.Journal.Append step
                  Expect.equal (store.Release "run") (Ok()) "released"
                  Expect.equal (store.Close "run") (Error JournalStore.RunIncomplete) "the run is a resume's"

                  Expect.equal
                      (appendRefusal store.Journal { step with Step = 1 })
                      (Some JournalStore.RunReleased)
                      "the close answered, and read nothing back into the process"

                  Expect.equal
                      (Journal.describe (store.Journal.Read "run"))
                      [ "0 host:a attempted"; ReleaseLine ]
                      "a read re-enters the run"

                  store.Journal.Append { step with Step = 1 }
                  Expect.equal (List.length (store.Journal.Read "run")) 3 "and an append follows it"
                  Expect.equal (store.Release "elsewhere") (Ok()) "a run this process never held is answered"
                  Expect.equal (journals directory) [ JournalStore.fileOf directory "run" ] "and touched nothing")
          }
          test "the in-memory store records a release as the file store does, and holds nothing to give up" {
              let store = JournalStore.inMemory ()

              store.Journal.Append
                  { Invocation = "run"
                    Step = 0
                    Capability = "host:a"
                    Subject = None
                    Phase = JournalPhase.Attempted }

              Expect.equal (store.Release "run") (Ok()) "released"

              Expect.equal
                  (Journal.describe (store.Journal.Read "run"))
                  [ "0 host:a attempted"; ReleaseLine ]
                  "recorded"

              Expect.equal (store.Release "none") (Ok()) "a run with no record"
              Expect.isEmpty (store.Journal.Read "none") "records nothing"
              Expect.equal (store.Close "run") (Error JournalStore.RunIncomplete) "the released run is a resume's"
          }

          test "a mid-stage suspend passes every negative ordinal by: the release, and any record held at one" {
              let store = JournalStore.inMemory ()
              store.Journal.Append(entry 0 "host:push" None JournalPhase.Attempted)
              Expect.equal (store.Release "inv") (Ok()) "released"

              let window: MidStageWindow =
                  { Invocation = "inv"
                    Step = 0
                    Capability = "host:push" }

              Expect.equal
                  (Controls.midStageWindows store.Journal [ "inv" ])
                  [ window ]
                  "the push's window, and nothing at the release"

              // A record at a negative ordinal that reads undecided is still no
              // step's, the release ordinal's included: it opens no window.
              let journal = freshJournal ()
              journal.Append(entry 0 "host:push" None JournalPhase.Attempted)
              journal.Append(entry Journal.ReleaseStep Journal.ReleaseCapability None JournalPhase.Attempted)
              journal.Append(entry -3 "host:other" None JournalPhase.Attempted)

              Expect.equal (Controls.midStageWindows journal [ "inv" ]) [ window ] "only the step's window"
          } ]

[<Tests>]
let tests =
    testList
        "Phase 2165 - the durable tier at the toy witness: the entry read, the prefix, per-kind facets and composed contracts"
        [ entryRead
          planAct
          prefix
          facet
          contracts
          retry
          reconciliation
          retryDied
          sealedReplay
          sealedUnrun
          standingTests
          oracle
          compensation
          release ]
