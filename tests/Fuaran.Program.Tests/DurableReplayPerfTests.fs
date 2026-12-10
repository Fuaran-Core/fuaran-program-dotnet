/// O(E) durable replay equivalence and performance regression tests (Phase 3042, D96).
///
/// Pins both halves of the indexed replay refactor:
///   1. `Journal.JournalIndex` matches `Journal.stepOf`, `capabilityOf` and
///      `subjectOf` identically across every phase transition, including
///      multiple attempts, retryable refusals, reconciliations and fell-check
///      voiding.
///   2. Durable replay, `Journal.indeterminate`/`retryable`, standing-condition
///      pinning and exit compensation complete in O(E) time on large synthetic
///      journals (10,000+ events for replay and journal scans), catching any
///      re-introduction of O(E^2) or O(E^3) scans.
module Fuaran.Program.Tests.DurableReplayPerfTests

open System
open System.Diagnostics
open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

let private emptyStore: ServerStore<ToyNode, ToyStore> =
    { Tree =
        { Id = "root"
          Label = Const(JStr "root")
          Children = []
          Handlers = [] }
      Bindings = Map.empty }

let private buildHostCallHandler (steps: int) : Handler<ToyAction, ToyOp> =
    { Name = "perf-host-calls"
      Stages =
        [ for i in 0 .. steps - 1 ->
              HandlerStage.Effect(ServerEffect.HostCall("tick", JObj [ "i", JStr(string i) ], None)) ] }

let private timeMs (f: unit -> 'a) : float * 'a =
    let sw = Stopwatch.StartNew()
    let result = f ()
    sw.Stop()
    sw.Elapsed.TotalMilliseconds, result

[<Tests>]
let tests =
    testList
        "O(E) durable replay and journal indexing (Phase 3042, D96)"
        [ test "JournalIndex matches stepOf, capabilityOf and subjectOf across adversarial phase sequences" {
              let rng = Random 3042

              let randomPhase (i: int) =
                  match rng.Next 8 with
                  | 0 -> JournalPhase.Attempted
                  | 1 -> JournalPhase.Completed(JStr(sprintf "v%d" i))
                  | 2 -> JournalPhase.Refused(sprintf "err%d" i, None)
                  | 3 -> JournalPhase.Refused(sprintf "err%d" i, Some(JStr "p"))
                  | 4 -> JournalPhase.RefusedRetryable(sprintf "retry%d" i, None)
                  | 5 -> JournalPhase.Reconciled("op", Reconciliation.Committed(JStr(sprintf "rc%d" i)))
                  | 6 -> JournalPhase.Reconciled("op", Reconciliation.NotCommitted)
                  | _ -> JournalPhase.Checked("cond", rng.Next 2 = 0)

              for trial in 1..200 do
                  let stepCount = 1 + rng.Next 6
                  let len = 1 + rng.Next 35

                  let entries =
                      [ for i in 0 .. len - 1 ->
                            let step =
                                if rng.Next 20 = 0 then
                                    Journal.InvocationStep
                                else
                                    rng.Next stepCount

                            let cap = sprintf "cap-%d" (rng.Next 3)

                            let subj =
                                if rng.Next 2 = 0 then
                                    None
                                else
                                    Some(sprintf "s-%d" (rng.Next 3))

                            { Invocation = sprintf "inv-%d" trial
                              Step = step
                              Capability = cap
                              Subject = subj
                              Phase = randomPhase i } ]

                  let index = Journal.JournalIndex entries

                  Expect.equal
                      index.IsComplete
                      (Journal.isComplete entries)
                      $"trial {trial}: IsComplete must match Journal.isComplete"

                  for s in -1 .. stepCount do
                      Expect.equal
                          (index.StepOf s)
                          (Journal.stepOf entries s)
                          $"trial {trial}, step {s}: StepOf must match Journal.stepOf"

                      Expect.equal
                          (index.CapabilityOf s)
                          (Journal.capabilityOf entries s)
                          $"trial {trial}, step {s}: CapabilityOf must match Journal.capabilityOf"

                      Expect.equal
                          (index.SubjectOf s)
                          (Journal.subjectOf entries s)
                          $"trial {trial}, step {s}: SubjectOf must match Journal.subjectOf"

                  // Also verify RecordFellCheck matches appending Checked(_, false) to recorded.
                  let fellStep = rng.Next stepCount

                  let checkEntry =
                      { Invocation = sprintf "inv-%d" trial
                        Step = fellStep
                        Capability = "ReadEntry"
                        Subject = Some "k"
                        Phase = JournalPhase.Checked("fresh", false) }

                  let after = entries @ [ checkEntry ]
                  index.RecordFellCheck(fellStep, checkEntry.Capability, checkEntry.Subject)

                  for s in -1 .. stepCount do
                      Expect.equal
                          (index.StepOf s)
                          (Journal.stepOf after s)
                          $"trial {trial}, after fell check at {fellStep}, step {s}: StepOf"

                      Expect.equal
                          (index.CapabilityOf s)
                          (Journal.capabilityOf after s)
                          $"trial {trial}, after fell check at {fellStep}, step {s}: CapabilityOf"

                      Expect.equal
                          (index.SubjectOf s)
                          (Journal.subjectOf after s)
                          $"trial {trial}, after fell check at {fellStep}, step {s}: SubjectOf"
          }

          test "durable replay of 10,001 journal events completes in O(E) time without re-invoking performers" {
              // Warmup JIT on a tiny run so cold compilation does not skew the timing check.
              let runOnce (steps: int) =
                  let handler = buildHostCallHandler steps
                  let mutable calls = 0

                  let registry =
                      { ServerEffectRegistry.denyAll with
                          Gate = fun _ -> true }
                      |> ServerEffectRegistry.register "tick" (fun _ ->
                          calls <- calls + 1
                          Ok(JStr "ok"))

                  let journal = Journal.inMemory ()
                  let services = DurableServices.withJournal journal DurableServices.create

                  let first =
                      Durable.run
                          witness
                          services
                          "inv-perf"
                          registry
                          Fuaran.Compute.DataFrame.noResolve
                          "root"
                          handler
                          emptyStore

                  Expect.isTrue first.Outcome.Committed "first run commits"
                  Expect.equal calls steps "first run invokes every step once"
                  let eventCount = (journal.Read "inv-perf").Length
                  Expect.equal eventCount (2 * steps + 1) "journal holds Attempted+Completed per step plus marker"

                  let replayMs, replay =
                      timeMs (fun () ->
                          Durable.run
                              witness
                              services
                              "inv-perf"
                              registry
                              Fuaran.Compute.DataFrame.noResolve
                              "root"
                              handler
                              emptyStore)

                  Expect.isTrue replay.Outcome.Committed "replay commits"
                  Expect.equal calls steps "replay invokes zero performers"
                  Expect.equal replay.Replayed.Length steps "replay serves every recorded step"
                  Expect.isEmpty replay.Invoked "replay records zero invocations"
                  replayMs

              runOnce 20 |> ignore
              let replay5000Ms = runOnce 5000

              // Baseline O(E^2) on 5,000 steps (10,001 events) was ~1,542 ms; O(E) is ~20 ms.
              // 500 ms leaves >20x headroom for busy runners while catching quadratic regressions.
              Expect.isLessThan
                  replay5000Ms
                  500.0
                  $"10,001-event replay took {replay5000Ms:F1} ms (expected < 500 ms for O(E))"
          }

          test "Journal.indeterminate and Journal.retryable scan 10,000+ events in O(E) time" {
              let steps = 5000

              let entries =
                  [ for i in 0 .. steps - 1 do
                        yield
                            { Invocation = "inv-scan"
                              Step = i
                              Capability = "host:tick"
                              Subject = None
                              Phase = JournalPhase.Attempted }

                        if i = 2500 then
                            yield
                                { Invocation = "inv-scan"
                                  Step = i
                                  Capability = "host:tick"
                                  Subject = None
                                  Phase = JournalPhase.RefusedRetryable("transient", None) }
                        elif i < steps - 1 then
                            yield
                                { Invocation = "inv-scan"
                                  Step = i
                                  Capability = "host:tick"
                                  Subject = None
                                  Phase = JournalPhase.Completed(JStr "ok") } ]

              let indetMs, indet = timeMs (fun () -> Journal.indeterminate entries)
              let retryMs, retry = timeMs (fun () -> Journal.retryable entries)

              Expect.equal indet [ steps - 1 ] "identifies the single undecided step"
              Expect.equal retry [ 2500 ] "identifies the single retryable step"

              Expect.isLessThan
                  indetMs
                  250.0
                  $"Journal.indeterminate on {entries.Length} events took {indetMs:F1} ms (expected < 250 ms)"

              Expect.isLessThan
                  retryMs
                  250.0
                  $"Journal.retryable on {entries.Length} events took {retryMs:F1} ms (expected < 250 ms)"
          }

          test "standing-condition pinning check scales in O(E) across 2,000 entry reads" {
              let readCount = 2000
              let journal = Journal.inMemory ()

              // Pre-populate an incomplete journal of 2,000 entry reads followed by one pinning host call.
              for i in 0 .. readCount - 1 do
                  let subj = Some(sprintf "r-%d" i)

                  journal.Append
                      { Invocation = "inv-pin"
                        Step = i
                        Capability = EntryReader.Capability
                        Subject = subj
                        Phase = JournalPhase.Attempted }

                  journal.Append
                      { Invocation = "inv-pin"
                        Step = i
                        Capability = EntryReader.Capability
                        Subject = subj
                        Phase = JournalPhase.Completed(JStr "v") }

              journal.Append
                  { Invocation = "inv-pin"
                    Step = readCount
                    Capability = "host:act"
                    Subject = None
                    Phase = JournalPhase.Attempted }

              journal.Append
                  { Invocation = "inv-pin"
                    Step = readCount
                    Capability = "host:act"
                    Subject = None
                    Phase = JournalPhase.Completed(JStr "done") }

              let mutable standingChecks = 0

              let standing =
                  [ for i in 0 .. readCount - 1 ->
                        (EntryReader.Capability, sprintf "r-%d" i),
                        { Name = "fresh"
                          Stands =
                            fun _ ->
                                standingChecks <- standingChecks + 1
                                false } ]
                  |> Map.ofList

              let services =
                  { DurableServices.create with
                      Journal = journal
                      Standing = standing }

              // Witness whose plan reads all 2,000 entry slots during Apply.
              let readingWitness (reader: EntryReader) =
                  { witness with
                      State =
                          { witness.State with
                              Stream =
                                  { witness.State.Stream with
                                      Apply =
                                          fun op node ->
                                              let rec readAll i =
                                                  if i = readCount then
                                                      witness.State.Stream.Apply op node
                                                  else
                                                      match reader (sprintf "r-%d" i) (fun () -> Ok(JStr "live")) with
                                                      | Ok _ -> readAll (i + 1)
                                                      | Error e -> Error e

                                              readAll 0 } } }

              let handler: Handler<ToyAction, ToyOp> =
                  { Name = "pinned-reads"
                    Stages =
                      [ HandlerStage.Effect(ServerEffect.ApplyOps [ Relabel("root", "next") ])
                        HandlerStage.Effect(ServerEffect.HostCall("act", JObj [], None)) ] }

              let registry =
                  { ServerEffectRegistry.denyAll with
                      Gate = fun _ -> true }
                  |> ServerEffectRegistry.register "act" (fun _ -> Ok(JStr "done"))

              let ms, outcome =
                  timeMs (fun () ->
                      Durable.runReading
                          readingWitness
                          services
                          "inv-pin"
                          registry
                          OpPerformance.InMemory
                          Fuaran.Compute.DataFrame.noResolve
                          "root"
                          handler
                          emptyStore)

              Expect.isTrue outcome.Outcome.Committed "pinned resume commits"
              Expect.equal standingChecks 0 "all reads are pinned by the later host:act, so no standing check fires"
              Expect.equal outcome.Replayed.Length (readCount + 1) "all reads and the pinned act are replayed"

              Expect.isLessThan
                  ms
                  500.0
                  $"pinned standing replay over {readCount} reads took {ms:F1} ms (expected < 500 ms)"
          }

          test "exit compensation over 1,000 declarations runs in O(E) time in reverse order" {
              let declCount = 1000
              let journal = Journal.inMemory ()
              let mutable performed = ResizeArray<int>()

              let compensators =
                  Map.ofList
                      [ "undo",
                        { Idempotency = IdempotencyFacet.Idempotent
                          Perform =
                            fun arg ->
                                match arg with
                                | JStr s ->
                                    performed.Add(int s)
                                    Ok(JStr "ok")
                                | _ -> Error "bad-arg" } ]

              let services =
                  { DurableServices.create with
                      Journal = journal
                      Compensators = compensators }

              // Plan declares 1,000 compensations: even indices are discharged by host:release,
              // odd indices wait for host:never (which will not run because host:fail refuses).
              let planningWitness (recorders: PlanRecorders) =
                  { witness with
                      State =
                          { witness.State with
                              Stream =
                                  { witness.State.Stream with
                                      Apply =
                                          fun op node ->
                                              let rec declare i =
                                                  if i = declCount then
                                                      witness.State.Stream.Apply op node
                                                  else
                                                      let until =
                                                          if i % 2 = 0 then
                                                              Discharge.hostCall "release"
                                                          else
                                                              Discharge.hostCall "never"

                                                      match
                                                          recorders.Compensate
                                                              { Name = "undo"
                                                                Argument = JStr(string i)
                                                                Until = until }
                                                      with
                                                      | Ok() -> declare (i + 1)
                                                      | Error e -> Error e

                                              declare 0 } } }

              let handler: Handler<ToyAction, ToyOp> =
                  { Name = "many-compensations"
                    Stages =
                      [ HandlerStage.Effect(ServerEffect.ApplyOps [ Relabel("root", "next") ])
                        HandlerStage.Effect(ServerEffect.HostCall("release", JObj [], None))
                        HandlerStage.Effect(ServerEffect.HostCall("fail", JObj [], None)) ] }

              let registry =
                  { ServerEffectRegistry.denyAll with
                      Gate = fun _ -> true }
                  |> ServerEffectRegistry.register "release" (fun _ -> Ok(JStr "released"))
                  |> ServerEffectRegistry.register "fail" (fun _ -> Error "boom")

              let ms, outcome =
                  timeMs (fun () ->
                      Durable.runPlanning
                          planningWitness
                          services
                          "inv-comp"
                          registry
                          OpPerformance.InMemory
                          Fuaran.Compute.DataFrame.noResolve
                          "root"
                          handler
                          emptyStore)

              Expect.isFalse outcome.Outcome.Committed "failed run rolls back"
              Expect.equal performed.Count (declCount / 2) "only undischarged odd compensations run"

              Expect.equal
                  (List.ofSeq performed)
                  [ for i in declCount - 1 .. -2 .. 1 -> i ]
                  "owed compensations run in reverse declaration order"

              Expect.equal outcome.Compensated.Length (declCount / 2) "every owed compensation succeeded"
              Expect.isEmpty outcome.Uncompensated "no compensation left uncompensated"

              Expect.isLessThan
                  ms
                  500.0
                  $"exit compensation over {declCount} declarations took {ms:F1} ms (expected < 500 ms)"
          } ]
