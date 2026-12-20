/// Phase 3039 (D95) — regression tests pinning fail-closed hardening across
/// WindowedLimits / WindowCounter, Demanded.parseDocument, ProgramWire.embedded,
/// Durable.compensateOwed, JournalStore.file, and DenialDetector.watching.
module Fuaran.Program.Tests.HardeningRegressionTests

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Expecto
open Fuaran.Core
open Fuaran.Policy
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

// ─── (a) Host-installed Fuaran.Policy windowed arithmetic overflows & negative counters ─

let private windowedLimitsTests =
    testList
        "Fuaran.Policy window overflow and CounterCodec negative rejection (Phase 3039; Phase 3080)"
        [ test "CounterCodec.decode rejects negative count and negative quantity" {
              let negativeCount =
                  JObj
                      [ "since", JStr "0"
                        "count", JInt -1
                        "quantitySince", JStr "0"
                        "quantity", JStr "0"
                        "last", JObj [] ]

              let negativeQuantity =
                  JObj
                      [ "since", JStr "0"
                        "count", JInt 0
                        "quantitySince", JStr "0"
                        "quantity", JStr "-5"
                        "last", JObj [] ]

              Expect.isError (PolicyHost.CounterCodec.decode negativeCount) "negative count must fail closed"
              Expect.isError (PolicyHost.CounterCodec.decode negativeQuantity) "negative quantity must fail closed"
          }

          test "Fuaran.Policy evaluateWithCounters refuses Int32.MaxValue count overflow instead of wrapping negative" {
              let limit: PolicyHost.FoldedWindow =
                  { Count = Some(Int32.MaxValue, 1000)
                    Quantity = None
                    Dwell = None }

              let full: Fuaran.Policy.WindowCounter =
                  { Since = 100L
                    Count = Int32.MaxValue
                    QuantitySince = 0L
                    Quantity = 0L
                    LastAt = Some 100L }

              Expect.equal
                  (PolicyHost.evaluateWindowThroughPolicy ServerGateContext.empty "host:audit" limit 0L 200L full)
                  (Error($"admissions-over-window:%d{Int32.MaxValue}/1000"))
                  "count + 1 at Int32.MaxValue must refuse OverWindow, never wrap to Int32.MinValue"
          }

          test
              "Fuaran.Policy evaluateWithCounters refuses Int64 quantity addition overflow instead of wrapping negative" {
              let limit: PolicyHost.FoldedWindow =
                  { Count = None
                    Quantity = Some("amount", 100L, 1000)
                    Dwell = None }

              let counter: Fuaran.Policy.WindowCounter =
                  { Since = 0L
                    Count = 0
                    QuantitySince = 100L
                    Quantity = 50L
                    LastAt = Some 100L }

              Expect.equal
                  (PolicyHost.evaluateWindowThroughPolicy
                      ServerGateContext.empty
                      "host:audit"
                      limit
                      Int64.MaxValue
                      200L
                      counter)
                  (Error "quantity-over-window:amount:100/1000")
                  "sum + Int64.MaxValue must refuse OverQuantity, never wrap negative"
          }

          test "Fuaran.Policy evaluateWithCounters handles extreme timestamp differences without int64 subtraction wrap" {
              // now = Int64.MinValue, last = 100L: mathematically now - last is huge negative (< dwell),
              // so dwell must refuse. Unchecked int64 subtraction wraps to positive and falsely admits!
              let dwellLimit: PolicyHost.FoldedWindow =
                  { Count = None
                    Quantity = None
                    Dwell = Some 500 }

              let counterWithLast =
                  { Fuaran.Policy.WindowCounter.empty with
                      LastAt = Some 100L }

              Expect.equal
                  (PolicyHost.evaluateWindowThroughPolicy
                      ServerGateContext.empty
                      "host:audit"
                      dwellLimit
                      0L
                      Int64.MinValue
                      counterWithLast)
                  (Error "within-dwell:500")
                  "clock far behind last must refuse WithinDwell, never wrap positive"

              // now = Int64.MinValue, since = 100L: mathematically now - since < window (still inside window),
              // so count cap must refuse. Unchecked int64 subtraction wraps to positive and falsely opens a fresh window!
              let countLimit: PolicyHost.FoldedWindow =
                  { Count = Some(1, 1000)
                    Quantity = None
                    Dwell = None }

              let fullCounter =
                  { Fuaran.Policy.WindowCounter.empty with
                      Since = 100L
                      Count = 1
                      LastAt = Some 100L }

              Expect.equal
                  (PolicyHost.evaluateWindowThroughPolicy
                      ServerGateContext.empty
                      "host:audit"
                      countLimit
                      0L
                      Int64.MinValue
                      fullCounter)
                  (Error "admissions-over-window:1/1000")
                  "now far behind since stays inside open window and refuses OverWindow"

              // now = Int64.MaxValue, since = Int64.MinValue: mathematically elapsed = 2^64 - 1 >= window,
              // so window rolled over and must admit. Unchecked int64 subtraction wraps to -1 (< window) and falsely refuses!
              let ancientCounter =
                  { Fuaran.Policy.WindowCounter.empty with
                      Since = Int64.MinValue
                      Count = 1
                      LastAt = Some Int64.MinValue }

              match
                  PolicyHost.evaluateWindowThroughPolicy
                      ServerGateContext.empty
                      "host:audit"
                      countLimit
                      0L
                      Int64.MaxValue
                      ancientCounter
              with
              | Ok next ->
                  Expect.equal next.Count 1 "rolled over to fresh window"
                  Expect.equal next.Since Int64.MaxValue "anchored at now"
              | Error defect -> failtestf "window elapsed by 2^64-1 should have rolled over, got %s" defect
          } ]

// ─── (b) Demanded.parseDocument strict JSON AST walk ─────────────────────────

let private baseDemandedFields =
    "\"kind\":\"demanded\",\"version\":17,\"effects\":[],\"hostCalls\":[],\"stateNamespaces\":[],\"opaqueHandlers\":[],\"iterations\":[],\"opaqueLeaves\":[],\"values\":[],\"quantities\":[],\"closure\":{\"inside\":0,\"exits\":0,\"shareBasisPoints\":10000}"

let private emptyServerObject =
    "{\"effects\":[],\"capabilities\":[],\"functions\":[],\"channels\":[],\"reach\":[],\"replay\":[],\"undo\":[],\"policies\":[],\"closure\":{\"inside\":0,\"exits\":0,\"shareBasisPoints\":10000}}"

let private demandedParserTests =
    testList
        "Demanded.parseDocument strict JSON AST walk (Phase 3039)"
        [ test "accepts JSON-escaped server key spelled null as absent server tier" {
              let doc = "{" + baseDemandedFields + ",\"\\u0073erver\":null}"

              match Demanded.decode doc with
              | Ok projection -> Expect.isNone projection.Server "escaped server key decoded as absent server tier"
              | Error failure -> failtestf "escaped server:null should decode cleanly, got %A" failure
          }

          test "refuses duplicate member when first occurrence is null" {
              let duplicateRaw =
                  "{"
                  + baseDemandedFields
                  + ",\"server\":null,\"server\":"
                  + emptyServerObject
                  + "}"

              let duplicateEscaped =
                  "{"
                  + baseDemandedFields
                  + ",\"\\u0073erver\":null,\"server\":"
                  + emptyServerObject
                  + "}"

              let duplicateField = "{" + baseDemandedFields + ",\"effects\":null,\"server\":null}"

              for label, json in
                  [ "raw duplicate server", duplicateRaw
                    "escaped duplicate server", duplicateEscaped
                    "duplicate effects with null", duplicateField ] do
                  match Demanded.decode json with
                  | Error failure ->
                      Expect.equal failure.Defect DemandedDefect.NotJson (label + " must fail as NotJson")
                  | Ok _ -> failtestf "%s bypassed DuplicateMember check" label
          }

          test "nested member named server spelled null does not spoof absent top-level server tier" {
              let doc =
                  "{\"kind\":\"demanded\",\"version\":17,\"effects\":[],\"hostCalls\":[],\"stateNamespaces\":[],\"opaqueHandlers\":[],\"iterations\":[],\"opaqueLeaves\":[],\"values\":[],\"quantities\":[],\"closure\":{\"inside\":0,\"exits\":0,\"shareBasisPoints\":10000,\"server\":null}}"

              match Demanded.decode doc with
              | Error failure ->
                  Expect.equal
                      failure.Defect
                      DemandedDefect.MissingMember
                      "top-level server is still missing when only nested closure.server is null"

                  Expect.equal failure.Field "server" "reports missing top-level server"
              | Ok _ -> failtest "nested closure.server:null spoofed top-level server:null"
          } ]

// ─── (c) ProgramWire.embedded enforces WireLimits ────────────────────────────

let private embeddedLimitsTests =
    testList
        "ProgramWire.embedded enforces WireLimits (Phase 3039)"
        [ test "refuses embedded string payload exceeding WireLimits.StringLength" {
              let codec = ProgramWire.embedded Codec.string
              let oversized = "\"" + String('a', WireLimits.StringLength + 1) + "\""

              match ProgramWire.decodeWith codec (JStr oversized) with
              | Error refusal ->
                  Expect.equal
                      refusal.Class
                      RefusalClass.LimitExceeded
                      "embedded string past StringLength must be refused as limit-exceeded"
              | Ok _ -> failtest "embedded payload bypassed WireLimits.StringLength"
          }

          test "refuses embedded array payload exceeding WireLimits.ArrayLength" {
              let codec = ProgramWire.embedded (Codec.list Codec.int)
              let items = Array.create (WireLimits.ArrayLength + 1) "0"
              let oversized = "[" + String.Join(",", items) + "]"

              match ProgramWire.decodeWith codec (JStr oversized) with
              | Error refusal ->
                  Expect.equal
                      refusal.Class
                      RefusalClass.LimitExceeded
                      "embedded array past ArrayLength must be refused as limit-exceeded"
              | Ok _ -> failtest "embedded payload bypassed WireLimits.ArrayLength"
          } ]

// ─── (d) Durable.compensateOwed preserves permanently-errored compensations ──

let private compensationFailClosedTests =
    testList
        "Durable.compensateOwed fail-closed permanent refusal (Phase 3039)"
        [ test
              "permanently-errored compensation is never marked compensated, stays uncompensated, and leaves run incomplete" {
              let journal = Journal.inMemory ()
              let compCalls = ref 0

              let store: ServerStore<ToyNode, ToyStore> =
                  { Tree =
                      { Id = "root"
                        Label = Const(JStr "root")
                        Handlers = []
                        Children =
                          [ { Id = "title"
                              Label = Const(JStr "Draft")
                              Handlers = []
                              Children = [] } ] }
                    Bindings = Map.empty }

              let handler: Handler<ToyAction, ToyOp> =
                  { Name = "claim-then-fail"
                    Stages =
                      [ Effect(ServerEffect.ApplyOps [ Relabel("title", "take") ])
                        Effect(ServerEffect.HostCall("verify", JObj [], None)) ] }

              let registry =
                  ServerEffectRegistry.denyAll
                  |> ServerEffectRegistry.register "verify" (fun _ -> Error "verify-failed")
                  |> ServerEffectRegistry.permissive

              let witnessOf (plan: PlanRecorders) =
                  { witness with
                      State =
                          { witness.State with
                              Stream =
                                  { witness.State.Stream with
                                      Apply =
                                          fun op tree ->
                                              match op with
                                              | Relabel(_, "take") ->
                                                  plan.Compensate
                                                      { Name = "release-claim"
                                                        Argument = JStr "ticket-1"
                                                        Until = Discharge.hostCall "verify" }
                                                  |> Result.bind (fun () -> witness.State.Stream.Apply op tree)
                                              | _ -> witness.State.Stream.Apply op tree } } }

              let services =
                  DurableServices.create
                  |> DurableServices.withJournal journal
                  |> DurableServices.compensating "release-claim" IdempotencyFacet.NonIdempotent (fun _ ->
                      compCalls.Value <- compCalls.Value + 1
                      Error "permanent-queue-failure")

              let first =
                  Durable.runPlanning
                      witnessOf
                      services
                      "inv"
                      registry
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "root"
                      handler
                      store

              Expect.isEmpty first.Compensated "permanently-errored compensation must NOT be in Compensated"

              Expect.equal
                  first.Uncompensated
                  [ "release-claim" ]
                  "permanently-errored compensation must be preserved in Uncompensated"

              Expect.isFalse
                  (Journal.isComplete (journal.Read "inv"))
                  "run with permanently-errored compensation must NOT be marked complete"

              // Replay serves the recorded refusal without re-invoking, and still keeps it Uncompensated / incomplete.
              let replayed =
                  Durable.runPlanning
                      witnessOf
                      services
                      "inv"
                      registry
                      OpPerformance.InMemory
                      Fuaran.Compute.DataFrame.noResolve
                      "root"
                      handler
                      store

              Expect.equal compCalls.Value 1 "permanent refusal is served on replay, not re-invoked"
              Expect.isEmpty replayed.Compensated "still NOT in Compensated on replay"
              Expect.equal replayed.Uncompensated [ "release-claim" ] "still preserved in Uncompensated on replay"
              Expect.isFalse (Journal.isComplete (journal.Read "inv")) "still incomplete on replay"
          } ]

// ─── (e) JournalStore.file integrity verification & cache bounds ─────────────

let private withTempDir (f: string -> unit) =
    let dir =
        Path.Combine(Path.GetTempPath(), "fuaran-3039-" + Guid.NewGuid().ToString("N"))

    Directory.CreateDirectory dir |> ignore

    try
        f dir
    finally
        try
            if Directory.Exists dir then
                Directory.Delete(dir, true)
        with _ ->
            ()

let private journalIntegrityTests =
    testList
        "JournalStore.file integrity verification (Phase 3039)"
        [ test "detects tampering with a recorded entry value in the journal file" {
              withTempDir (fun dir ->
                  let store = JournalStore.file dir

                  let e0: JournalEntry =
                      { Invocation = "run"
                        Step = 0
                        Capability = "host:pay"
                        Subject = None
                        Phase = JournalPhase.Attempted }

                  let e1: JournalEntry =
                      { Invocation = "run"
                        Step = 0
                        Capability = "host:pay"
                        Subject = None
                        Phase = JournalPhase.Completed(JStr "approved") }

                  store.Journal.Append e0
                  store.Journal.Append e1

                  let path = JournalStore.fileOf dir "run"
                  let raw = File.ReadAllText path
                  File.WriteAllText(path, raw.Replace("approved", "tampered"))

                  Expect.throwsT<InvalidDataException>
                      (fun () -> store.Journal.Read "run" |> ignore)
                      "mutated entry value must fail integrity check")
          }

          test "detects deleted or reordered entries in the journal file" {
              withTempDir (fun dir ->
                  let store = JournalStore.file dir

                  for step in 0..2 do
                      store.Journal.Append
                          { Invocation = "run"
                            Step = step
                            Capability = "host:step"
                            Subject = None
                            Phase = JournalPhase.Attempted }

                  let path = JournalStore.fileOf dir "run"
                  let lines = File.ReadAllLines path
                  Expect.equal lines.Length 3 "three entries written"

                  // Delete middle entry
                  File.WriteAllText(path, lines[0] + "\n" + lines[2] + "\n")

                  Expect.throwsT<InvalidDataException>
                      (fun () -> store.Journal.Read "run" |> ignore)
                      "deleted middle entry must break the integrity chain"

                  // Swap first two entries
                  File.WriteAllText(path, lines[1] + "\n" + lines[0] + "\n" + lines[2] + "\n")

                  Expect.throwsT<InvalidDataException>
                      (fun () -> store.Journal.Read "run" |> ignore)
                      "swapped entries must break the integrity chain")
          }

          test "rejects foreign-invocation entries instead of silently filtering them out" {
              withTempDir (fun dir ->
                  let store = JournalStore.file dir

                  store.Journal.Append
                      { Invocation = "run-a"
                        Step = 0
                        Capability = "host:a"
                        Subject = None
                        Phase = JournalPhase.Attempted }

                  // Copy run-a's valid journal onto run-b's path
                  let pathA = JournalStore.fileOf dir "run-a"
                  let pathB = JournalStore.fileOf dir "run-b"
                  File.Copy(pathA, pathB, true)

                  Expect.throwsT<InvalidDataException>
                      (fun () -> store.Journal.Read "run-b" |> ignore)
                      "journal copied from another run must fail closed, never read as empty")
          }

          test "rejects unhashed raw journal lines and refuses to append onto a tampered tail" {
              withTempDir (fun dir ->
                  let store = JournalStore.file dir

                  let rawEntry: JournalEntry =
                      { Invocation = "run"
                        Step = 0
                        Capability = "host:a"
                        Subject = None
                        Phase = JournalPhase.Attempted }

                  let path = JournalStore.fileOf dir "run"
                  File.WriteAllText(path, Journal.render rawEntry + "\n")

                  Expect.throwsT<InvalidDataException>
                      (fun () -> store.Journal.Read "run" |> ignore)
                      "unhashed raw JSON line must fail integrity verification"

                  Expect.throwsT<InvalidDataException>
                      (fun () ->
                          store.Journal.Append
                              { rawEntry with
                                  Phase = JournalPhase.Completed(JStr "ok") })
                      "append onto tampered/unhashed journal tail must fail closed")
          } ]

let private journalBoundsTests =
    testSequenced (
        testList
            "JournalStore.file bounded static caches (Phase 3039)"
            [ test "fails closed with HoldUnavailable when held cache reaches its bound and bounds released tombstones" {
                  withTempDir (fun dir ->
                      let heldBefore, releasedBefore = JournalStore.cacheCounts ()
                      let heldCap = heldBefore + 2
                      let releasedCap = max 2 (releasedBefore + 2)
                      let store = JournalStore.fileWithBounds heldCap releasedCap dir

                      let step run =
                          { Invocation = run
                            Step = 0
                            Capability = "host:b"
                            Subject = None
                            Phase = JournalPhase.Attempted }

                      try
                          store.Journal.Append(step "r1")
                          store.Journal.Append(step "r2")

                          let refused =
                              try
                                  store.Journal.Append(step "r3")
                                  None
                              with :? JournalStoreRefusedException as e ->
                                  Some e.Refusal

                          Expect.equal
                              refused
                              (Some JournalStore.HoldUnavailable)
                              "exceeding held cache cap must fail closed with HoldUnavailable"

                          // Releasing frees holds and keeps released tombstones bounded.
                          Expect.equal (store.Release "r1") (Ok()) "release r1"
                          Expect.equal (store.Release "r2") (Ok()) "release r2"

                          for i in 1..6 do
                              let name = sprintf "rot-%d" i
                              store.Journal.Append(step name)
                              Expect.equal (store.Release name) (Ok()) ("release " + name)

                          let heldAfter, releasedAfter = JournalStore.cacheCounts ()
                          Expect.equal heldAfter heldBefore "all test holds were released"

                          Expect.isLessThanOrEqual
                              releasedAfter
                              releasedCap
                              "released tombstone cache stayed within its cap"
                      finally
                          store.Release "r1" |> ignore
                          store.Release "r2" |> ignore)
              } ]
    )

// ─── (f) DenialDetector concurrent updates ───────────────────────────────────

let private denialDetectorConcurrencyTests =
    testList
        "DenialDetector concurrent synchronization (Phase 3039)"
        [ test "concurrent envelope-outside and ordinary denials lose no counts and fire exact pattern count" {
              let controls =
                  ControlServices.create "sess-concurrent"
                  |> ControlServices.withJournal (Controls.inMemory ())

              let patterns = System.Collections.Concurrent.ConcurrentBag<DenialPattern>()
              let threshold = 5
              let threads = 8
              let outsidePerThread = 250 // total = 2000 -> 400 exact breaches
              let ordinaryPerThread = 100 // total = 800

              let envelope: DemandedProjection =
                  { Effects = []
                    HostCalls = []
                    StateNamespaces = []
                    OpaqueHandlers = []
                    Iterations = []
                    OpaqueLeaves = []
                    Values = []
                    Quantities = []
                    Server =
                      Some
                          { Effects = []
                            Capabilities = [ "host:allowed" ]
                            Functions = []
                            Channels = []
                            Reach = []
                            Replay = []
                            Undo = []
                            Policies = [] } }

              let detector =
                  DenialDetector.create controls
                  |> DenialDetector.withEnvelope envelope
                  |> DenialDetector.withThreshold threshold
                  |> DenialDetector.onPattern patterns.Add

              let watched = DenialDetector.watching detector ServerEffectRegistry.denyAll

              use barrier = new Barrier(threads)

              let tasks =
                  [| for t in 0 .. threads - 1 ->
                         Task.Run(fun () ->
                             barrier.SignalAndWait()

                             for i in 0 .. outsidePerThread - 1 do
                                 watched.OnDenied(ServerEffectDenial.GateRefused $"host:probe-{t}")

                                 if i < ordinaryPerThread then
                                     watched.OnDenied(ServerEffectDenial.GateRefused "host:allowed")) |]

              Task.WaitAll tasks

              let observed = patterns.ToArray()
              let expectedBreaches = (threads * outsidePerThread) / threshold

              Expect.equal
                  observed.Length
                  expectedBreaches
                  "every threshold-sized batch of envelope-outside denials must fire exactly one breach"

              for p in observed do
                  Expect.equal p.EnvelopeOutside threshold "each reported breach must match threshold exactly"
                  Expect.isNonEmpty p.Capabilities "each reported breach must name at least one capability"
          } ]

[<Tests>]
let tests =
    testList
        "Phase 3039 fail-closed hardening regressions"
        [ windowedLimitsTests
          demandedParserTests
          embeddedLimitsTests
          compensationFailClosedTests
          journalIntegrityTests
          journalBoundsTests
          denialDetectorConcurrencyTests ]
