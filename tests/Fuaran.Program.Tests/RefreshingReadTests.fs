/// A read that REFRESHES (Phase 2579, D86), at the toy witness: a plan that
/// reads through the run's refreshing reader names what the read moves first
/// — a remote-tracking ref brought up to date before the read of what it
/// tracks — and the durable run journals it as ONE read entry under
/// `ReadRefreshed`, carrying the refresh's target beside the answer.
///
///   * a run of one refreshing read journals that one entry and tallies
///     "1 read, 1 refresh, 0 effects";
///   * a resume from that journal is served the answer and performs NO refresh
///     (the falsifier: the same resume through the live reader refreshes);
///   * a read without the marker is journaled exactly as before;
///   * a refresh that fails is the READ's failure: the read's refusal, no
///     effect, the handler uncommitted;
///   * a resume that drops the refresh, or names another target, is refused as
///     the entry read that diverged, naming the read;
///   * a standing condition declared on the read stands on its refreshing form;
///   * typed reads refresh through `Reads.Refreshing`, and refuse it over an
///     entry reader alone.
module Fuaran.Program.Tests.RefreshingReadTests

open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain
open Fuaran.Program.Tests.ToyDurableReplayTests

// ─── the world: a remote, and the local ref a read is served from ────────────

/// A remote and the local tracking ref of each slot. A plain read reads the
/// local ref as it stands; a refresh copies the remote into it first.
type private World() =
    let remote = System.Collections.Generic.Dictionary<string, string>()
    let local = System.Collections.Generic.Dictionary<string, string>()
    member val Refreshes = 0 with get, set
    member val LocalReads = 0 with get, set
    member _.Push(slot: string, value: string) = remote[slot] <- value
    member _.Track(slot: string, value: string) = local[slot] <- value

    /// The fetch: the local ref moves to the remote's value.
    member this.Fetch(slot: string) : Result<unit, string> =
        this.Refreshes <- this.Refreshes + 1

        match remote.TryGetValue slot with
        | true, value ->
            local[slot] <- value
            Ok()
        | _ -> Error("fetch: the remote holds no " + slot)

    /// The read, of the local ref.
    member this.Raw(slot: string) : Result<string, string> =
        this.LocalReads <- this.LocalReads + 1

        match local.TryGetValue slot with
        | true, value -> Ok value
        | _ -> Error("no local ref " + slot)

    member this.Read(slot: string) : Result<JVal, string> = this.Raw slot |> Result.map JStr

    /// The refresh a read of `slot` declares.
    member this.RefreshOf(slot: string) : Refresh =
        { Target = "refs/remotes/origin/" + slot
          Perform = fun () -> this.Fetch slot }

let private relabel (id: string) (label: string) (root: ToyNode) : ToyNode =
    let rec go (n: ToyNode) =
        if n.Id = id then
            { n with Label = Const(JStr label) }
        else
            { n with
                Children = n.Children |> List.map go }

    go root

let private labelOf (id: string) (root: ToyNode) : string option =
    let rec go (n: ToyNode) =
        if n.Id = id then
            match n.Label with
            | Const(JStr label) -> Some label
            | _ -> None
        else
            n.Children |> List.tryPick go

    go root

/// `@fetch:<slot>` reads the slot through a refresh; `@read:<slot>` reads it
/// plainly; `@fetch-elsewhere:<slot>` refreshes another target before it.
let private fetching = "@fetch:"
let private plain = "@read:"
let private elsewhere = "@fetch-elsewhere:"

let private after (marker: string) (label: string) =
    if label.StartsWith marker then
        Some(label.Substring marker.Length)
    else
        None

/// The toy witness whose `Apply` reads the world through the plan's readers.
let private readingWitness (world: World) (plan: PlanRecorders) =
    let answered (id: string) (tree: ToyNode) (answer: Result<JVal, string>) =
        match answer with
        | Error reason -> Error reason
        | Ok(JStr value) -> Ok(relabel id value tree)
        | Ok _ -> Error "no-match"

    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) ->
                                    match after fetching label, after plain label, after elsewhere label with
                                    | Some slot, _, _ ->
                                        plan.Refresh slot (world.RefreshOf slot) (fun () -> world.Read slot)
                                        |> answered id tree
                                    | _, Some slot, _ -> plan.Read slot (fun () -> world.Read slot) |> answered id tree
                                    | _, _, Some slot ->
                                        plan.Refresh
                                            slot
                                            { world.RefreshOf slot with
                                                Target = "refs/remotes/upstream/" + slot }
                                            (fun () -> world.Read slot)
                                        |> answered id tree
                                    | None, None, None -> Ok(relabel id label tree) } } }

let private readThen (label: string) (audit: bool) : Handler<ToyAction, ToyOp> =
    { Name = "lanes"
      Stages =
        [ yield Effect(ServerEffect.ApplyOps [ Relabel("title", label) ])
          if audit then
              yield Effect(ServerEffect.HostCall("audit", JStr "read", None)) ] }

let private auditing (audits: int ref) =
    registryOf
        [ "audit",
          fun _ ->
              audits.Value <- audits.Value + 1
              Ok(JStr "recorded") ]

let private runOver (witnessOf: PlanRecorders -> _) (services: DurableServices) (registry) (handler) =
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

let private servicesOver (journal: EffectJournal) =
    DurableServices.create |> DurableServices.withJournal journal

/// A world whose local ref is stale and whose remote has moved.
let private staleWorld () =
    let world = World()
    world.Track("lanes", "stale")
    world.Push("lanes", "fresh")
    world

let private entry (step: int) (capability: string) (subject: string) (phase: JournalPhase) : JournalEntry =
    { Invocation = "inv"
      Step = step
      Capability = capability
      Subject = Some subject
      Phase = phase }

/// The refreshing read killed at the host call after it: the dead run
/// refreshed and read once, and the call never ran.
let private killedAfterTheRead () =
    let world = staleWorld ()
    let journal = freshJournal ()

    let died =
        crashing (fun () ->
            runOver
                (readingWitness world)
                (servicesOver (dyingBeforeAttempting 1 journal))
                (auditing (ref 0))
                (readThen (fetching + "lanes") true))

    Expect.isTrue died "the fixture's process died at the host call's attempt"
    Expect.equal world.Refreshes 1 "the dead run refreshed once"
    // The remote moves while the process is down.
    world.Push("lanes", "newer")
    world, journal

// ─── the shape, the journal and the tally ────────────────────────────────────

let private shape =
    testList
        "the refreshing read's journal and tally"
        [ test
              "a read declared with a refresh journals ONE read entry carrying the refresh, and tallies 1 read, 1 refresh, 0 effects" {
              let world = staleWorld ()
              let journal = freshJournal ()

              let outcome =
                  runOver
                      (readingWitness world)
                      (servicesOver journal)
                      (auditing (ref 0))
                      (readThen (fetching + "lanes") false)

              Expect.isTrue outcome.Outcome.Committed "the run committed"
              Expect.equal world.Refreshes 1 "the refresh was performed once"

              Expect.equal
                  (labelOf "title" outcome.Outcome.Store.Tree)
                  (Some "fresh")
                  "the read was served AFTER the refresh: it saw the remote's value, not the stale ref"

              Expect.equal
                  (journal.Read "inv" |> List.filter (fun e -> e.Step >= 0))
                  [ entry 0 Durable.RefreshReadCapability "lanes" JournalPhase.Attempted
                    entry
                        0
                        Durable.RefreshReadCapability
                        "lanes"
                        (JournalPhase.Completed(
                            JObj [ "refreshed", JStr "refs/remotes/origin/lanes"; "value", JStr "fresh" ]
                        )) ]
                  "one read, at one ordinal, its record naming what it refreshed beside what it read"

              Expect.equal
                  (Durable.tally journal "inv")
                  { Reads = 1
                    Refreshes = 1
                    Effects = 0 }
                  "1 read, 1 refresh, 0 effects"
          }

          test "a resume from that journal performs NO refresh: the journalled answer stands" {
              let world, journal = killedAfterTheRead ()
              let audits = ref 0

              let outcome =
                  runOver
                      (readingWitness world)
                      (servicesOver journal)
                      (auditing audits)
                      (readThen (fetching + "lanes") true)

              Expect.isTrue outcome.Outcome.Committed "the resume committed"
              Expect.equal world.Refreshes 1 "no refresh on the resume: still the dead run's one"
              Expect.equal world.LocalReads 1 "no read either: the answer was served"
              Expect.contains outcome.Replayed 0 "the read's ordinal was served"

              Expect.equal
                  (labelOf "title" outcome.Outcome.Store.Tree)
                  (Some "fresh")
                  "the resume planned on what the dead run read, not on the remote as it moved"

              Expect.equal audits.Value 1 "the call after the read ran once"

              Expect.equal
                  (Durable.tally journal "inv")
                  { Reads = 1
                    Refreshes = 1
                    Effects = 1 }
                  "across both processes: 1 read, 1 refresh, and the one host call"
          }

          test "falsifier: the same resume through the LIVE reader refreshes again and reads the moved remote" {
              let world, journal = killedAfterTheRead ()

              let outcome =
                  runOver
                      (fun plan ->
                          readingWitness
                              world
                              { plan with
                                  Refresh = RefreshingReader.live })
                      (servicesOver journal)
                      (auditing (ref 0))
                      (readThen (fetching + "lanes") true)

              Expect.equal world.Refreshes 2 "a reader routed round the journal refreshes on the resume"

              Expect.isFalse
                  outcome.Outcome.Committed
                  "and the resume, reaching the host call where the record holds the read, is refused"
          }

          test "a read WITHOUT the marker is unchanged: ReadEntry, the plain value, 1 read, 0 refreshes" {
              let world = staleWorld ()
              let journal = freshJournal ()

              let outcome =
                  runOver
                      (readingWitness world)
                      (servicesOver journal)
                      (auditing (ref 0))
                      (readThen (plain + "lanes") false)

              Expect.isTrue outcome.Outcome.Committed "the run committed"
              Expect.equal world.Refreshes 0 "nothing refreshed"

              Expect.equal
                  (labelOf "title" outcome.Outcome.Store.Tree)
                  (Some "stale")
                  "the plain read saw the ref as it stood"

              Expect.equal
                  (journal.Read "inv" |> List.filter (fun e -> e.Step >= 0))
                  [ entry 0 Durable.EntryReadCapability "lanes" JournalPhase.Attempted
                    entry 0 Durable.EntryReadCapability "lanes" (JournalPhase.Completed(JStr "stale")) ]
                  "the entry read's record, as Phase 2165 wrote it"

              Expect.equal
                  (Durable.tally journal "inv")
                  { Reads = 1
                    Refreshes = 0
                    Effects = 0 }
                  "1 read, 0 refreshes, 0 effects"
          }

          test "a refresh that FAILS is the read's failure, not an effect's: refused at the read, nothing performed" {
              let world = World()
              world.Track("lanes", "stale")
              let journal = freshJournal ()
              let audits = ref 0

              let outcome =
                  runOver
                      (readingWitness world)
                      (servicesOver journal)
                      (auditing audits)
                      (readThen (fetching + "lanes") true)

              Expect.isFalse outcome.Outcome.Committed "the handler did not commit"

              Expect.equal
                  outcome.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", "fetch: the remote holds no lanes") ]
                  "the refresh's own reason, from the plan phase"

              Expect.equal world.LocalReads 0 "the read was not attempted after its refresh failed"
              Expect.equal audits.Value 0 "no effect ran"

              Expect.equal
                  (journal.Read "inv" |> List.filter (fun e -> e.Step = 0) |> List.map _.Phase)
                  [ JournalPhase.Attempted
                    JournalPhase.Refused("fetch: the remote holds no lanes", None) ]
                  "journaled as the READ's refusal"

              Expect.isTrue
                  (journal.Read "inv"
                   |> List.filter (fun e -> e.Step = 0)
                   |> List.forall (fun e -> e.Capability = Durable.RefreshReadCapability))
                  "under the read's own capability"

              Expect.equal
                  (Durable.tally journal "inv")
                  { Reads = 1
                    Refreshes = 1
                    Effects = 0 }
                  "the read and its refresh were attempted; no effect was"
          } ]

// ─── a resume that reads differently ─────────────────────────────────────────

let private divergence =
    testList
        "a resume that refreshes differently"
        [ test "a resume that DROPS the refresh is refused as the entry read that diverged, naming the read" {
              let world, journal = killedAfterTheRead ()
              let audits = ref 0

              let outcome =
                  runOver
                      (readingWitness world)
                      (servicesOver journal)
                      (auditing audits)
                      (readThen (plain + "lanes") true)

              Expect.isFalse outcome.Outcome.Committed "the resume did not commit"

              Expect.equal
                  outcome.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", DurableCode.entryReadDiverged "lanes") ]
                  "refused naming the read"

              Expect.equal world.LocalReads 1 "the plain read was not performed"
              Expect.equal audits.Value 0 "nothing after it ran"
          }

          test "a resume that refreshes ANOTHER target for the same read is refused naming the read" {
              let world, journal = killedAfterTheRead ()

              let outcome =
                  runOver
                      (readingWitness world)
                      (servicesOver journal)
                      (auditing (ref 0))
                      (readThen (elsewhere + "lanes") true)

              Expect.isFalse outcome.Outcome.Committed "the resume did not commit"

              Expect.equal
                  outcome.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", DurableCode.entryReadDiverged "lanes") ]
                  "refused naming the read"

              Expect.equal world.Refreshes 1 "no refresh was performed"
          } ]

// ─── a standing condition on the read ────────────────────────────────────────

let private standing =
    testList
        "a standing condition on a refreshing read (Phase 2793's, read by its name)"
        [ test
              "a condition declared on the read is asked of the refreshing read's ANSWER, and where it fell the read is made again, its refresh first" {
              let world, journal = killedAfterTheRead ()
              let asked = ResizeArray<JVal>()

              let services =
                  servicesOver journal
                  |> DurableServices.standingRead
                      "lanes"
                      { Name = "ref-current"
                        Stands =
                          fun answer ->
                              asked.Add answer
                              false }

              let outcome =
                  runOver (readingWitness world) services (auditing (ref 0)) (readThen (fetching + "lanes") true)

              Expect.isTrue outcome.Outcome.Committed "the resume committed"
              Expect.equal (List.ofSeq asked) [ JStr "fresh" ] "asked of the answer, not of the refresh record"
              Expect.equal world.Refreshes 2 "the fallen read was made again, refreshing first"
              Expect.equal outcome.Remade [ 0 ] "the read's ordinal was re-made"

              Expect.equal
                  (labelOf "title" outcome.Outcome.Store.Tree)
                  (Some "newer")
                  "re-made on the remote as it now stands"

              Expect.contains
                  (journal.Read "inv")
                  (entry 0 Durable.RefreshReadCapability "lanes" (JournalPhase.Checked("ref-current", false)))
                  "the check journaled at the refreshing read"

              Expect.equal
                  (Durable.tally journal "inv")
                  { Reads = 2
                    Refreshes = 2
                    Effects = 1 }
                  "each performance counted: the read and its refresh twice, the call once"
          } ]

// ─── typed reads ─────────────────────────────────────────────────────────────

let private text: ReadCodec<string> =
    { Name = "text"
      Decode = fun content -> if content = "" then Error "empty" else Ok content }

/// The witness reading through typed reads built over the plan's two readers.
let private typedWitness (world: World) (plan: PlanRecorders) =
    let reads = Reads.Over(plan.Read, plan.Refresh)

    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) ->
                                    match after fetching label with
                                    | None -> Ok(relabel id label tree)
                                    | Some slot ->
                                        match
                                            reads.Refreshing(
                                                text,
                                                slot,
                                                world.RefreshOf slot,
                                                (fun () -> world.Raw slot)
                                            )
                                        with
                                        | Error reason -> Error reason
                                        | Ok(Read.Available value) -> Ok(relabel id value tree)
                                        | Ok(Read.Unavailable why) ->
                                            Error(ReadUnavailable.refusal [ why ] |> Option.defaultValue "") } } }

let private typed =
    testList
        "typed refreshing reads"
        [ test "Reads.Refreshing journals once under ReadRefreshed, the typed read's record beside the target" {
              let world = staleWorld ()
              let journal = freshJournal ()

              let outcome =
                  runOver
                      (typedWitness world)
                      (servicesOver journal)
                      (auditing (ref 0))
                      (readThen (fetching + "lanes") false)

              Expect.isTrue outcome.Outcome.Committed "the run committed"
              Expect.equal (labelOf "title" outcome.Outcome.Store.Tree) (Some "fresh") "decoded after the refresh"

              Expect.equal
                  (journal.Read "inv" |> List.filter (fun e -> e.Step = 0) |> List.map _.Phase)
                  [ JournalPhase.Attempted
                    JournalPhase.Completed(
                        JObj
                            [ "refreshed", JStr "refs/remotes/origin/lanes"
                              "value", ReadRecord.encode (Ok "fresh") ]
                    ) ]
                  "the target beside the ReadRecord"

              Expect.equal
                  (Durable.tally journal "inv")
                  { Reads = 1
                    Refreshes = 1
                    Effects = 0 }
                  "1 read, 1 refresh, 0 effects"
          }

          test
              "a typed refresh that fails answers the read UNAVAILABLE with the refresh's reason, journaled as the read's answer" {
              let world = World()
              world.Track("lanes", "stale")
              let reads = Reads.Over(EntryReader.live, RefreshingReader.live)

              let answer =
                  reads.Refreshing(text, "lanes", world.RefreshOf "lanes", (fun () -> world.Raw "lanes"))

              Expect.equal
                  answer
                  (Ok(
                      Read.Unavailable
                          { Subject = "lanes"
                            Cause = ReadCause.NotRead "fetch: the remote holds no lanes" }
                  ))
                  "the read's failure, not a halt"

              Expect.equal world.LocalReads 0 "the read was not attempted"
              Expect.equal reads.Degraded.Length 1 "enumerated among the run's unavailable reads"
          }

          test "typed reads over an entry reader ALONE refuse a refreshing read rather than hide its refresh" {
              let world = staleWorld ()
              let reads = Reads.Over EntryReader.live

              Expect.equal
                  (reads.Refreshing(text, "lanes", world.RefreshOf "lanes", (fun () -> world.Raw "lanes")))
                  (Error RefreshingReader.Unbound)
                  "the tier's refusal"

              Expect.equal world.Refreshes 0 "nothing refreshed"
              Expect.equal world.LocalReads 0 "nothing read"
          } ]

[<Tests>]
let tests =
    testList "a read that refreshes (Phase 2579, D86)" [ shape; divergence; standing; typed ]
