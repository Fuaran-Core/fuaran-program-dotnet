/// The proved durable replay as oracle, at the TOY witness (fuaran#2017).
///
/// `proofs/Staging.fst` models `Durable.runWith`'s perform phase — `decide`
/// and `replay` over a journal SNAPSHOT — and its extraction (`proofs/oracle`)
/// runs here beside production over every journal shape a crash can leave
/// behind: nothing recorded, interrupted between two op stages, a crash inside
/// the second op stage under each of the three policies, a host call refusing
/// on the resume, a recorded refusal served, and a recorded ordinal holding
/// another op. Phase 1980 first certified this through the UI tier only; a
/// claim about the generic durable interpreter that is evidenced at one
/// domain's types alone has not been shown of the generic interpreter, so the
/// same differential is hosted here, at the toy's own node, op and store.
///
/// The staged list is built by hand in the shape the plan phase stages for
/// `editsThenAudit`: two `Relabel` op stages carrying their subjects, one host
/// call. The snapshot is read from the production journal's own entries
/// through `stepOf`, `capabilityOf` and `subjectOf`, so the model and
/// production read the same bytes.
///
/// A comparison that has never been seen to lose is not evidence, so the
/// differential REPORTS its mismatches rather than asserting them, and the
/// GO RED cases at the foot of the list make production and the model
/// disagree — a model fed the wrong subject, a mis-stated journal, a
/// mis-stated policy — and require the differential to say so.
module Fuaran.Program.Tests.ToyDurableReplayTests

open Expecto
open Fuaran.Core
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

// ─── fixtures ────────────────────────────────────────────────────────────────

/// A counting host performer: the number of times the host actually ran it.
type private Counter() =
    let mutable count = 0
    member _.Count = count
    member _.Bump() = count <- count + 1

let private counting (counter: Counter) (answer: string) =
    fun (_: JVal) ->
        counter.Bump()
        Ok(JStr answer)

/// The process dying. Raised from inside a performer or a journal append, so
/// the run is cut exactly where a real crash would cut it.
exception internal ProcessDied of string

/// Run something that is expected to die, and report whether it did. A crash
/// the fixture did not observe would make every assertion after it a test of
/// some other journal shape.
let internal crashing (f: unit -> 'T) : bool =
    try
        f () |> ignore
        false
    with ProcessDied _ ->
        true

/// The tree the handler runs against: the two nodes the op stages relabel,
/// with literal labels, so each `Relabel` applies rather than addressing a
/// node that is not there.
let internal baseTree: ToyNode =
    let leaf id label =
        { Id = id
          Label = Const(JStr label)
          Handlers = []
          Children = [] }

    { Id = "root"
      Label = Const(JStr "root")
      Handlers = []
      Children = [ leaf "title" "Draft"; leaf "footer" "Plain" ] }

let internal emptyStore: ServerStore<ToyNode, ToyStore> =
    { Tree = baseTree
      Bindings = Map.empty }

let internal registryOf (performers: (string * (JVal -> Result<JVal, string>)) list) =
    performers
    |> List.fold (fun r (fn, p) -> ServerEffectRegistry.register fn p r) ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.permissive

let private relabelTitle = Relabel("title", "Edited")
let private relabelFooter = Relabel("footer", "Edited")

/// An op, as this suite compares it: its canonical form off the state axis.
let private enc (op: ToyOp) = witness.State.Stream.Encode op

/// The journal subject of an op — what production records for its stage.
let private subjectOf (op: ToyOp) = Durable.opSubject witness.State op

/// Two ops in one stage and a host call after them, so under a registered op
/// performer the staged list is op, op, host call — three ordinals in ONE
/// sequence, which is the shape the certification needs.
let private editsThenAudit: Handler<ToyAction, ToyOp> =
    { Name = "edits"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ relabelTitle; relabelFooter ])
          Effect(ServerEffect.HostCall("audit", JStr "edited", None)) ] }

/// The same ops in the other order: the same capability at every ordinal and
/// different subjects, which only the subject can tell apart.
let private editsSwapped: Handler<ToyAction, ToyOp> =
    { Name = "edits-swapped"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ relabelFooter; relabelTitle ])
          Effect(ServerEffect.HostCall("audit", JStr "edited", None)) ] }

/// What an op performer was handed, in order.
type private OpLog() =
    let performed = ResizeArray<string>()
    member _.Performed = List.ofSeq performed
    member _.Record(op: ToyOp) = performed.Add(enc op)

/// An op performer that records and succeeds.
let private performing (log: OpLog) : OpPerformance<ToyNode, ToyOp> =
    OpPerformance.performedWithoutReceipt (fun _ op ->
        log.Record op
        Ok())

/// An op performer that performs the relabel of `victim` and then the process
/// dies — the crash inside the indeterminate window, where the effect happened
/// and the record of it did not.
let private performingThenDyingAt (victim: string) (log: OpLog) : OpPerformance<ToyNode, ToyOp> =
    OpPerformance.performedWithoutReceipt (fun _ op ->
        log.Record op

        match op with
        | Relabel(id, _) when id = victim -> raise (ProcessDied "after the op")
        | _ -> Ok())

/// A journal the process dies in front of: the ATTEMPT record for `step` kills
/// the process before it lands — the interruption BETWEEN two steps, the one
/// before completed and recorded and the next never attempted.
let internal dyingBeforeAttempting (step: int) (inner: EffectJournal) : EffectJournal =
    { inner with
        Append =
            fun entry ->
                match entry.Phase with
                | JournalPhase.Attempted when entry.Step = step -> raise (ProcessDied "between steps")
                | _ -> inner.Append entry }

let private auditRegistry (audit: Counter) =
    registryOf [ "audit", counting audit "recorded" ]

let private runEdits
    (services: DurableServices)
    (registry: ServerEffectRegistry)
    (performance: OpPerformance<ToyNode, ToyOp>)
    (handler: Handler<ToyAction, ToyOp>)
    =
    Durable.runWith
        witness
        services
        "inv"
        registry
        performance
        Fuaran.Compute.DataFrame.noResolve
        "node"
        handler
        emptyStore

let internal freshJournal () =
    Journal.declaringDurable (Journal.inMemory ())

// ─── the model's side ────────────────────────────────────────────────────────

/// The model's performer token for this host: production's closure, with the
/// subject and the declaration the model's arrows read off it.
type private Token =
    { Subject: string option
      Idempotent: bool
      Invoke: JVal -> Result<JVal, string> }

let private modelOpt (value: 'T option) : Staging.opt<'T> =
    match value with
    | Some v -> Staging.OSome v
    | None -> Staging.ONone

let private modelRes (value: Result<'T, string>) : Staging.res<'T> =
    match value with
    | Ok v -> Staging.ROk v
    | Error e -> Staging.RErr e

/// Only `w_assign` is reachable — no staged call here lands a slot — and the
/// rest refuse loudly: the replay differential is about the perform phase and
/// stages no plan, so a model that reached one would be modelling something
/// else.
let private modelWitness: Staging.witness<ToyNode, ToyStore, JVal, ToyOp, obj, obj, obj, obj> =
    { w_compute = fun _ _ _ -> failwith "the replay differential plans nothing"
      w_undo_compute = fun _ _ _ -> failwith "the replay differential plans nothing"
      w_query = fun _ _ _ -> failwith "the replay differential plans nothing"
      w_apply = fun _ _ -> failwith "the replay differential plans nothing"
      w_op_view = fun _ -> failwith "the replay differential plans nothing"
      w_read_extent = fun _ _ -> failwith "the replay differential plans nothing"
      w_resolve = fun _ _ -> failwith "the replay differential plans nothing"
      w_assign = fun _ _ bindings -> bindings
      w_land_query = fun _ _ bindings -> bindings
      w_slot_refused = fun _ -> failwith "the replay differential plans nothing" }

let private modelRegistry: Staging.registry<ToyNode, JVal, ToyOp, obj, Token> =
    { r_gate = fun _ -> true
      r_policy = fun _ -> Staging.ONone
      r_lookup = fun _ -> Staging.ONone
      r_perf = fun token args -> token.Invoke args |> modelRes
      r_op_perform = Staging.ONone
      r_query_posture = Staging.PureRead
      r_query_stage = fun _ _ -> failwith "the replay differential plans nothing"
      r_record = fun _ -> failwith "the replay differential plans nothing" }

/// The staged list the plan phase stages for `editsThenAudit` under a
/// registered op performer, with the resume's performers as tokens. `ops` is
/// the two op stages' ops in plan order — a parameter so a GO RED case can
/// feed the model the wrong subjects.
let private modelStaged
    (ops: ToyOp list)
    (opDeclared: bool)
    (auditDeclared: bool)
    (audit: JVal -> Result<JVal, string>)
    : Staging.staged_call<JVal, Token> list =
    let opStage (op: ToyOp) : Staging.staged_call<JVal, Token> =
        { Staging.sc_capability = Durable.OpStageCapability
          Staging.sc_performer =
            { Subject = Some(subjectOf op)
              Idempotent = opDeclared
              Invoke = fun _ -> Ok(JObj []) }
          Staging.sc_args = JObj []
          Staging.sc_into = Staging.LNowhere }

    let hostCall: Staging.staged_call<JVal, Token> =
        { Staging.sc_capability = "host:audit"
          Staging.sc_performer =
            { Subject = None
              Idempotent = auditDeclared
              Invoke = audit }
          Staging.sc_args = JStr "edited"
          Staging.sc_into = Staging.LNowhere }

    (ops |> List.map opStage) @ [ hostCall ]

let private modelDiagnostic (diagnostic: Staging.diagnostic<obj>) : ServerDiagnostic =
    match diagnostic with
    | Staging.PerformFailed(capability, reason) -> ServerDiagnostic.PerformFailed(capability, reason)
    | Staging.Failed(capability, reason) -> ServerDiagnostic.Failed(capability, reason)
    | Staging.Denied(Staging.Unregistered capability) ->
        ServerDiagnostic.Denied(ServerEffectDenial.Unregistered capability)
    | Staging.Denied(Staging.GateRefused capability) ->
        ServerDiagnostic.Denied(ServerEffectDenial.GateRefused capability)
    | Staging.Bounded _ -> failwith "the replay differential plans nothing"

// ─── the differential ────────────────────────────────────────────────────────

/// How a GO RED case makes the model's side disagree with production's. The
/// honest differential uses `faithful`; every other value mis-states ONE
/// thing the model is handed, and the differential must notice.
type private Bend =
    { ModelOps: ToyOp list
      ModelEntries: JournalEntry list -> JournalEntry list
      ModelReinvoke: bool -> bool }

let private faithful: Bend =
    { ModelOps = [ relabelTitle; relabelFooter ]
      ModelEntries = id
      ModelReinvoke = id }

/// One comparison's result: production's outcome, what the resume's op
/// performer was handed, and the name of every compared thing on which the
/// model and production DISAGREED, with both sides printed.
type private Differential =
    { Production: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>
      ResumeLog: OpLog
      Mismatches: (string * string) list }

/// One differential: production's resume over `journal` under `services`,
/// against the model's `replay` over the same snapshot, the same staged shape
/// and the same performer verdicts. Seven things are compared: the four
/// ordinal lists, the verdict, the audit trail and the diagnostics.
let private replayDifferentialBent
    (bend: Bend)
    (services: DurableServices)
    (journal: EffectJournal)
    (auditAnswer: JVal -> Result<JVal, string>)
    : Differential =
    let snapshot = journal.Read "inv"
    let resumeLog = OpLog()

    let production =
        runEdits
            (services |> DurableServices.withJournal journal)
            (registryOf [ "audit", auditAnswer ])
            (performing resumeLog)
            editsThenAudit

    let dur: Staging.durable<JVal, Token> =
        { d_journal = ToyStagingOracleTests.keyedJournal (bend.ModelEntries snapshot)
          d_subject = fun call -> modelOpt call.sc_performer.Subject
          d_idempotent = fun call -> call.sc_performer.Idempotent
          d_reinvoke = bend.ModelReinvoke services.ReinvokeIndeterminate }

    let staged =
        modelStaged
            bend.ModelOps
            (PerformerFacets.opPerformerFacet services.Performers = IdempotencyFacet.Idempotent)
            (PerformerFacets.facetOf "audit" services.Performers = IdempotencyFacet.Idempotent)
            auditAnswer

    let model =
        Staging.replay
            modelWitness
            modelRegistry
            dur
            0I
            staged
            (Staging.start
                { st_tree = baseTree
                  st_bindings = Map.empty })

    let ordinals (xs: bigint list) = xs |> List.map int

    let compare name (productionSide: 'T) (modelSide: 'T) =
        if productionSide = modelSide then
            None
        else
            Some(name, sprintf "production %A, model %A" productionSide modelSide)

    let mismatches =
        [ compare "replayed" production.Replayed (ordinals model.rp_replayed)
          compare "invoked" production.Invoked (ordinals model.rp_invoked)
          compare "indeterminate" production.Indeterminate (ordinals model.rp_indeterminate)
          compare "overrides" (production.Overrides |> List.map _.Step) (ordinals model.rp_overrides)
          compare "verdict" production.Outcome.Committed (not model.rp_acc.ac_halted)
          // Served stages included, because the outcome is recomputed.
          compare "audit trail" production.Outcome.Performed (Staging.rev model.rp_acc.ac_externally)
          compare
              "diagnostics"
              production.Outcome.Diagnostics
              (Staging.rev model.rp_acc.ac_diagnostics |> List.map modelDiagnostic) ]
        |> List.choose id

    { Production = production
      ResumeLog = resumeLog
      Mismatches = mismatches }

/// The honest differential, asserted: the model and production agree on all
/// seven, and a disagreement names what diverged and both values.
let private replayDifferential services journal auditAnswer =
    let result = replayDifferentialBent faithful services journal auditAnswer

    Expect.isEmpty result.Mismatches (sprintf "the extracted replay and Durable.runWith disagree: %A" result.Mismatches)

    result

// ─── the journal shapes ──────────────────────────────────────────────────────

/// A first run's journal: nothing recorded.
let private nothingRecorded () = freshJournal ()

/// The process died between the first op stage's record and the second's
/// attempt.
let private interruptedBetweenOps () =
    let journal = freshJournal ()

    let died =
        crashing (fun () ->
            runEdits
                (DurableServices.create
                 |> DurableServices.withJournal (dyingBeforeAttempting 1 journal))
                (auditRegistry (Counter()))
                (performing (OpLog()))
                editsThenAudit)

    Expect.isTrue died "the fixture's process died between the two op stages"
    journal

/// A completed run whose host call refused: three decided steps, the last a
/// refusal.
let private recordedRefusal () =
    let journal = freshJournal ()

    runEdits
        (DurableServices.create |> DurableServices.withJournal journal)
        (registryOf [ "audit", (fun _ -> Error "refused") ])
        (performing (OpLog()))
        editsThenAudit
    |> ignore

    journal

/// The process died inside the second op performer, after its effect: one op
/// stage decided, one attempted.
let private crashedInsideSecondOp (services: DurableServices) () =
    let journal = freshJournal ()

    let died =
        crashing (fun () ->
            runEdits
                (services |> DurableServices.withJournal journal)
                (auditRegistry (Counter()))
                (performingThenDyingAt "footer" (OpLog()))
                editsThenAudit)

    Expect.isTrue died "the fixture's process died inside the second op performer"
    journal

/// A completed run of the SWAPPED handler: every ordinal recorded, ordinal 0
/// holding the footer's relabel where the resumed handler holds the title's.
let private recordedOtherOp () =
    let journal = freshJournal ()

    runEdits
        (DurableServices.create |> DurableServices.withJournal journal)
        (auditRegistry (Counter()))
        (performing (OpLog()))
        editsSwapped
    |> ignore

    journal

/// A completed run of the handler itself: every ordinal recorded as served.
let private completedRun () =
    let journal = freshJournal ()

    runEdits
        (DurableServices.create |> DurableServices.withJournal journal)
        (auditRegistry (Counter()))
        (performing (OpLog()))
        editsThenAudit
    |> ignore

    journal

let private recorded (_: JVal) = Ok(JStr "recorded")

let private policies =
    [ "strict", DurableServices.create
      "accepting", DurableServices.create |> DurableServices.acceptingIndeterminateReplay
      "declared idempotent",
      DurableServices.create
      |> DurableServices.declaringOpPerformer IdempotencyFacet.Idempotent ]

/// Every agreement case as data — name, services, journal, the resume's host
/// answer, and what production must have done for the case to be the shape it
/// names — so the shape test below can re-run them all and check the corpus
/// reaches every journal shape it claims to.
type private Case =
    { Name: string
      Services: DurableServices
      Journal: unit -> EffectJournal
      Audit: JVal -> Result<JVal, string>
      Shape: Differential -> unit }

let private cases: Case list =
    [ { Name = "a first run: nothing recorded, everything invoked"
        Services = DurableServices.create
        Journal = nothingRecorded
        Audit = recorded
        Shape =
          fun d ->
              Expect.equal d.Production.Invoked [ 0; 1; 2 ] "every ordinal invoked"
              Expect.equal d.ResumeLog.Performed [ enc relabelTitle; enc relabelFooter ] "both ops performed" }

      { Name = "interrupted between two op stages: the prefix served, the rest performed"
        Services = DurableServices.create
        Journal = interruptedBetweenOps
        Audit = recorded
        Shape =
          fun d ->
              Expect.equal d.Production.Replayed [ 0 ] "the differential ran the resume case"
              Expect.equal d.ResumeLog.Performed [ enc relabelFooter ] "only the op after the recorded prefix" }

      { Name = "interrupted, and the host call refuses on the resume"
        Services = DurableServices.create
        Journal = interruptedBetweenOps
        Audit = fun _ -> Error "refused"
        Shape =
          fun d ->
              Expect.isFalse d.Production.Outcome.Committed "the differential ran the refusal case"
              Expect.equal d.Production.Invoked [ 1; 2 ] "and the refused call counts as invoked" }

      { Name = "a recorded refusal is served, and halts where it halted"
        Services = DurableServices.create
        Journal = recordedRefusal
        Audit = recorded
        Shape =
          fun d ->
              Expect.equal d.Production.Replayed [ 0; 1; 2 ] "every step served, the refusal included"
              Expect.isFalse d.Production.Outcome.Committed "and the served refusal halts"
              Expect.equal d.ResumeLog.Performed [] "and no op performed" } ]
    @ [ for name, services in policies ->
            { Name = sprintf "a crash inside the second op stage, under each policy: %s" name
              Services = services
              Journal = crashedInsideSecondOp services
              Audit = recorded
              Shape =
                fun d ->
                    Expect.equal d.Production.Replayed [ 0 ] "the differential ran the indeterminate case"

                    // Which way the policy took the undecided step is the
                    // case's whole point: strict refuses it, the other two
                    // re-invoke it, and only the opt-in records an override.
                    if services.ReinvokeIndeterminate then
                        Expect.equal (d.Production.Overrides |> List.map _.Step) [ 1 ] "overridden and recorded"
                    elif name = "strict" then
                        Expect.equal d.Production.Indeterminate [ 1 ] "refused undecided"
                    else
                        Expect.equal d.Production.Invoked [ 1; 2 ] "re-invoked with no override"
                        Expect.equal d.Production.Overrides [] "the declared shape closes the window" } ]
    @ [ { Name = "a recorded ordinal holding another op: refused as divergence"
          Services = DurableServices.create
          Journal = recordedOtherOp
          Audit = recorded
          Shape =
            fun d ->
                Expect.equal
                    d.Production.Outcome.Diagnostics
                    [ ServerDiagnostic.PerformFailed(Durable.OpStageCapability, DurableCode.ReplayDivergence) ]
                    "the differential ran the divergence case" } ]

let private runCase (case: Case) =
    replayDifferential case.Services (case.Journal()) case.Audit

[<Tests>]
let tests =
    testList
        "Phase 1980 - the proved durable replay as oracle at the toy witness"
        [ yield!
              cases
              |> List.map (fun case ->
                  test case.Name {
                      let d = runCase case
                      case.Shape d
                  })

          test "the cases reach every journal shape the claim names, and no fewer cases than the UI host" {
              // The UI host runs eight; the toy re-hosts every one of them.
              Expect.isGreaterThanOrEqual (List.length cases) 8 "the case floor"

              let outcomes = cases |> List.map (fun c -> (runCase c).Production)

              let reached what (holds: DurableOutcome<_, _, _, _> -> bool) =
                  Expect.isTrue (outcomes |> List.exists holds) (sprintf "no case reaches %s" what)

              reached "a run with nothing served" (fun o -> o.Replayed = [] && o.Invoked = [ 0; 1; 2 ])
              reached "a served prefix" (fun o -> o.Replayed = [ 0 ] && o.Invoked <> [])
              reached "an indeterminate refusal" (fun o -> o.Indeterminate <> [])
              reached "a recorded override" (fun o -> o.Overrides <> [])
              reached "a served refusal" (fun o -> o.Replayed = [ 0; 1; 2 ] && not o.Outcome.Committed)

              reached "a host call refusing on the resume" (fun o ->
                  o.Outcome.Diagnostics = [ ServerDiagnostic.PerformFailed("host:audit", "refused") ]
                  && o.Invoked = [ 1; 2 ])

              reached "a divergence" (fun o ->
                  o.Outcome.Diagnostics
                  |> List.contains (
                      ServerDiagnostic.PerformFailed(Durable.OpStageCapability, DurableCode.ReplayDivergence)
                  ))
          }

          testList
              "GO RED - the differential loses when production and the model disagree"
              [ test "a model fed the wrong subject at a recorded ordinal" {
                    // The journal is a completed run of the handler itself, so
                    // production serves every step. The model is handed the
                    // two ops in the swapped order: its identity at ordinal 0
                    // is the footer's relabel, the journal's the title's.
                    let d =
                        replayDifferentialBent
                            { faithful with
                                ModelOps = [ relabelFooter; relabelTitle ] }
                            DurableServices.create
                            (completedRun ())
                            recorded

                    Expect.equal d.Production.Replayed [ 0; 1; 2 ] "production served every step"

                    let lost = d.Mismatches |> List.map fst
                    Expect.contains lost "replayed" "the differential saw the model refuse what production served"
                    Expect.contains lost "verdict" "and the verdicts part"
                    Expect.contains lost "diagnostics" "and the model's divergence diagnostic"
                }

                test "a mis-stated journal: the recorded completion withheld from the model" {
                    // Production reads the journal after an interruption
                    // between the op stages and serves ordinal 0. The model is
                    // handed the snapshot without ordinal 0's completion, so
                    // it reads the step as attempted and undecided.
                    let d =
                        replayDifferentialBent
                            { faithful with
                                ModelEntries =
                                    List.filter (fun e ->
                                        not (
                                            e.Step = 0
                                            && (match e.Phase with
                                                | JournalPhase.Completed _ -> true
                                                | _ -> false)
                                        )) }
                            DurableServices.create
                            (interruptedBetweenOps ())
                            recorded

                    let lost = d.Mismatches |> List.map fst
                    Expect.contains lost "replayed" "production served ordinal 0 and the model did not"
                    Expect.contains lost "indeterminate" "the model refused it undecided"
                    Expect.contains lost "verdict" "so the verdicts part"
                }

                test "a mis-stated policy: the model refuses what production was told to re-invoke" {
                    let accepting =
                        DurableServices.create |> DurableServices.acceptingIndeterminateReplay

                    let d =
                        replayDifferentialBent
                            { faithful with
                                ModelReinvoke = fun _ -> false }
                            accepting
                            (crashedInsideSecondOp accepting ())
                            recorded

                    let lost = d.Mismatches |> List.map fst
                    Expect.contains lost "overrides" "production recorded an override the model never took"
                    Expect.contains lost "indeterminate" "and the model refused the step production re-invoked"
                    Expect.contains lost "invoked" "so the invoked ordinals part"
                }

                test "the faithful differential over the same journals agrees — the bend is what lost" {
                    // The control for the three cases above: without the bend,
                    // the same journals agree, so each loss is the bend's.
                    for journal in [ completedRun (); interruptedBetweenOps () ] do
                        replayDifferential DurableServices.create journal recorded |> ignore

                    let accepting =
                        DurableServices.create |> DurableServices.acceptingIndeterminateReplay

                    replayDifferential accepting (crashedInsideSecondOp accepting ()) recorded
                    |> ignore
                } ] ]

// ─── the journal store, and the kill-and-resume family (Phase 2589) ─────────
//
// Everything above crashes and replays inside ONE process, over one journal
// value — which is all an in-memory journal can show. What follows kills the
// run and resumes it through a FRESH `JournalStore.file` over the same
// directory, so the only thing the two processes share is what reached the
// disk. The conformance half reads the corpus's `kill-and-resume-toy` family
// (`PROGRAM_WIRE.md` §10.9) and runs each scenario exactly that way.

/// A directory of its own for one test's store, removed afterwards.
let internal withDirectory (f: string -> 'T) : 'T =
    let directory =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fuaran-journal-" + System.Guid.NewGuid().ToString "N")

    try
        f directory
    finally
        if System.IO.Directory.Exists directory then
            System.IO.Directory.Delete(directory, true)

/// The process killed after `performances` results are recorded, at the next
/// attempt — between two steps, the record of the earlier one on disk.
let private killedAfter (performances: int) (inner: EffectJournal) : EffectJournal =
    let mutable recorded = 0

    { inner with
        Append =
            fun entry ->
                match entry.Phase with
                | JournalPhase.Attempted when entry.Step >= 0 && recorded >= performances ->
                    raise (ProcessDied "killed")
                | JournalPhase.Completed _
                | JournalPhase.Refused _
                | JournalPhase.RefusedRetryable _ when entry.Step >= 0 ->
                    inner.Append entry
                    recorded <- recorded + 1
                | _ -> inner.Append entry }

let private entry step capability subject phase =
    { Invocation = "run"
      Step = step
      Capability = capability
      Subject = subject
      Phase = phase }

let private storeUnits =
    testList
        "the journal store"
        [ test "an entry's stored form round-trips every phase, with and without a subject" {
              for e in
                  [ entry 0 "host:audit" None JournalPhase.Attempted
                    entry 0 "host:audit" None (JournalPhase.Completed(JObj [ "rows", JArr [ JInt 1; JStr "two" ] ]))
                    entry 1 Durable.OpStageCapability (Some "sha256:ab") (JournalPhase.Refused("declined", None))
                    entry
                        2
                        Durable.OpStageCapability
                        (Some "sha256:cd")
                        // An encoded partial receipt (Phase 2224, D68), its members in the
                        // canonical order the rendering sorts them into.
                        (JournalPhase.Refused(
                            "part-way",
                            Some(
                                JObj
                                    [ "detail", JObj []
                                      "writes", JArr [ JObj [ "digest", JStr "sha256:ab"; "target", JStr "footer" ] ] ]
                            )
                        ))
                    // A standing condition's check, both answers (Phase 2793, D70).
                    entry 3 Durable.PlanActCapability (Some "merge") (JournalPhase.Checked("on-present-base", true))
                    entry 3 Durable.PlanActCapability (Some "merge") (JournalPhase.Checked("on-present-base", false))
                    entry Journal.InvocationStep Journal.InvocationCapability None (JournalPhase.Completed(JStr "")) ] do
                  let text = Journal.render e
                  Expect.isFalse (text.Contains "\n") "one line"

                  Expect.equal (Json.parse text |> Result.bind (Journal.decode >> Result.mapError _.Detail)) (Ok e) text
          }

          test "a stored form with an undeclared member or an unknown phase is refused" {
              let refused (text: string) =
                  match Json.parse text |> Result.map Journal.decode with
                  | Ok(Error _) -> true
                  | _ -> false

              Expect.isTrue
                  (refused """{"$type":"Attempted","capability":"c","extra":1,"invocation":"run","step":0}""")
                  "an undeclared member"

              Expect.isTrue (refused """{"$type":"Lost","capability":"c","invocation":"run","step":0}""") "a phase"
              Expect.isTrue (refused """{"$type":"Completed","capability":"c","invocation":"run","step":0}""") "a value"

              Expect.isTrue
                  (refused """{"$type":"Checked","capability":"c","condition":"x","invocation":"run","step":0}""")
                  "a check without what it answered"

              Expect.isTrue
                  (refused
                      """{"$type":"Checked","capability":"c","condition":"","invocation":"run","stands":true,"step":0}""")
                  "a check without a name"

              Expect.equal
                  (Journal.render (entry 0 "PlanAct" (Some "merge") (JournalPhase.Checked("on-present-base", false))))
                  """{"$type":"Checked","capability":"PlanAct","condition":"on-present-base","invocation":"run","stands":false,"step":0,"subject":"merge"}"""
                  "a check's stored form"
          }

          test "a fell check supersedes what it re-made, and the reading survives a fresh store instance (Phase 2793)" {
              withDirectory (fun directory ->
                  let store = JournalStore.file directory
                  let act phase = entry 0 "PlanAct" (Some "merge") phase
                  let later phase = entry 1 "PlanAct" (Some "verify") phase

                  [ act JournalPhase.Attempted
                    act (JournalPhase.Completed(JStr "old"))
                    later JournalPhase.Attempted
                    later (JournalPhase.Completed(JStr "verified old"))
                    act (JournalPhase.Checked("on-present-base", false))
                    act JournalPhase.Attempted
                    act (JournalPhase.Completed(JStr "new")) ]
                  |> List.iter store.Journal.Append

                  let read = (JournalStore.file directory).Journal.Read "run"
                  Expect.equal (List.length read) 7 "the journal stays append-only: nothing was removed"

                  Expect.equal
                      (Journal.stepOf read 0)
                      (JournaledStep.Value(JStr "new"))
                      "the re-made answer is the step's"

                  Expect.equal
                      (Journal.stepOf read 1)
                      JournaledStep.Unrun
                      "the later answer, planned on the old one, is void"

                  Expect.equal (Journal.capabilityOf read 1) None "and has no recorded identity to diverge from"
                  Expect.equal (Journal.attemptsOf read 0) 2 "every attempt is still counted"
                  Expect.equal (List.length (Journal.current read)) 3 "the current reading: the check and the re-make"

                  let stood = read @ [ act (JournalPhase.Checked("on-present-base", true)) ]

                  Expect.equal
                      (Journal.current stood)
                      (Journal.current read @ [ List.last stood ])
                      "a check that stood voids nothing")
          }

          test "the file store keeps each run's entries, in order, across a fresh instance" {
              withDirectory (fun directory ->
                  let first = JournalStore.file directory
                  Expect.isTrue first.Journal.SurvivesRestart "the file store claims to survive a restart"
                  Expect.isEmpty (first.Journal.Read "run") "opening a run with no record reads nothing"
                  let a = entry 0 "host:audit" None JournalPhase.Attempted
                  let b = entry 0 "host:audit" None (JournalPhase.Completed(JStr "ok"))
                  first.Journal.Append a
                  first.Journal.Append { a with Invocation = "other run" }
                  first.Journal.Append b

                  let restarted = JournalStore.file directory
                  Expect.equal (restarted.Journal.Read "run") [ a; b ] "the record outlived the instance"
                  Expect.equal (restarted.Journal.Read "other run") [ { a with Invocation = "other run" } ] "per run")
          }

          test "an append a kill interrupted is ignored, and cut off by the next append" {
              withDirectory (fun directory ->
                  let store = JournalStore.file directory
                  let a = entry 0 "host:audit" None JournalPhase.Attempted
                  store.Journal.Append a
                  let path = JournalStore.fileOf directory "run"
                  System.IO.File.AppendAllText(path, """{"$type":"Comp""")
                  Expect.equal (store.Journal.Read "run") [ a ] "the torn tail was never acknowledged"
                  let b = entry 0 "host:audit" None (JournalPhase.Completed(JStr "ok"))
                  store.Journal.Append b
                  Expect.equal ((JournalStore.file directory).Journal.Read "run") [ a; b ] "the tail was cut, not kept"
                  Expect.isTrue (System.IO.File.ReadAllText(path).EndsWith "\n") "every line is whole")
          }

          test "a damaged line inside the record is refused loudly, never read past" {
              withDirectory (fun directory ->
                  let store = JournalStore.file directory
                  store.Journal.Append(entry 0 "host:audit" None JournalPhase.Attempted)
                  System.IO.File.AppendAllText(JournalStore.fileOf directory "run", "not a record\n")

                  Expect.throwsT<System.IO.InvalidDataException>
                      (fun () -> store.Journal.Read "run" |> ignore)
                      "a read past a lost record would re-run the effect it recorded")
          }

          test "a run closes only once it has completed, and its file goes with it" {
              withDirectory (fun directory ->
                  let store = JournalStore.file directory
                  Expect.equal (store.Close "run") (Ok()) "nothing recorded: nothing to retire"
                  store.Journal.Append(entry 0 "host:audit" None JournalPhase.Attempted)
                  Expect.equal (store.Close "run") (Error JournalStore.RunIncomplete) "an incomplete run is a resume's"
                  Expect.isTrue (System.IO.File.Exists(JournalStore.fileOf directory "run")) "and is kept"

                  store.Journal.Append(
                      entry Journal.InvocationStep Journal.InvocationCapability None (JournalPhase.Completed(JStr "x"))
                  )

                  Expect.equal (store.Close "run") (Ok()) "a completed run closes"
                  Expect.isFalse (System.IO.File.Exists(JournalStore.fileOf directory "run")) "its file is deleted"
                  Expect.equal (store.Close "run") (Ok()) "a second close answers as the first")
          }

          test "the in-memory store closes on the same terms and claims no restart" {
              let store = JournalStore.inMemory ()
              Expect.isFalse store.Journal.SurvivesRestart "in memory dies with the process"
              store.Journal.Append(entry 0 "host:audit" None JournalPhase.Attempted)

              store.Journal.Append
                  { (entry 0 "host:audit" None JournalPhase.Attempted) with
                      Invocation = "kept" }

              Expect.equal (store.Close "run") (Error JournalStore.RunIncomplete) "incomplete"

              store.Journal.Append(
                  entry Journal.InvocationStep Journal.InvocationCapability None (JournalPhase.Completed(JStr "x"))
              )

              Expect.equal (store.Close "run") (Ok()) "complete"
              Expect.isEmpty (store.Journal.Read "run") "retired"
              Expect.isNonEmpty (store.Journal.Read "kept") "another run untouched"
          }

          test "a run under the file store derives the restart-surviving discipline" {
              withDirectory (fun directory ->
                  let services =
                      DurableServices.create
                      |> DurableServices.withStore (JournalStore.file directory)

                  Expect.equal
                      (Durable.discipline services)
                      (PlacementDiscipline.DeterministicReplay
                          { JournalSurvivesRestart = true
                            ReinvokeIndeterminate = false })
                      "the store's claim reaches the facets")
          }

          test "killed between two op stages, a fresh store resumes the run and performs each op once" {
              withDirectory (fun directory ->
                  let log = OpLog()
                  let audit = Counter()

                  let died =
                      crashing (fun () ->
                          runEdits
                              (DurableServices.create
                               |> DurableServices.withJournal (killedAfter 1 (JournalStore.file directory).Journal))
                              (auditRegistry audit)
                              (performing log)
                              editsThenAudit)

                  Expect.isTrue died "the run was killed"
                  Expect.equal log.Performed [ enc relabelTitle ] "the first op performed before the kill"
                  let store = JournalStore.file directory
                  Expect.equal (store.Close "inv") (Error JournalStore.RunIncomplete) "the dead run is kept"

                  let resumed =
                      runEdits
                          (DurableServices.create |> DurableServices.withStore store)
                          (auditRegistry audit)
                          (performing log)
                          editsThenAudit

                  Expect.isTrue resumed.Outcome.Committed "the resume committed"
                  Expect.equal resumed.Replayed [ 0 ] "the recorded op stage was served"
                  Expect.equal log.Performed [ enc relabelTitle; enc relabelFooter ] "each op performed once"
                  Expect.equal audit.Count 1 "the host call performed once"
                  Expect.equal (store.Close "inv") (Ok()) "the completed run closes")
          } ]

/// The corpus's kill-and-resume family (§10.9), read and run at the toy witness.
module KillAndResume =

    [<Literal>]
    let Family = "kill-and-resume-toy"

    [<Literal>]
    let Obligation = "durable-journal"

    /// §10.9's one performer set: three host functions, each answering, each
    /// counted.
    [<Literal>]
    let ToyCounting = "toy-counting"

    type Scenario =
        { Name: string
          Run: Handler<ToyAction, ToyOp>
          Resume: Handler<ToyAction, ToyOp>
          KillAfter: int
          BeforeKill: string list
          Committed: bool
          Performed: string list
          Served: int
          Refusal: string option }

    let private memberOf (path: string list) (value: JVal) : JVal option =
        path
        |> List.fold (fun v name -> v |> Option.bind (Fuaran.Program.Bounded.ProgramWire.tryMember name)) (Some value)

    let private fns (value: JVal option) : string list option =
        match value with
        | Some(JArr items) ->
            items
            |> List.map (function
                | JStr s -> Some s
                | _ -> None)
            |> List.fold (fun acc x -> Option.map2 (fun l y -> l @ [ y ]) acc x) (Some [])
        | _ -> None

    /// The family's scenarios, enumerated from the MANIFEST, never the
    /// directory, each read from its three files.
    let load (root: string) : Result<Scenario list, string> =
        let read (file: string) =
            System.IO.File.ReadAllText(System.IO.Path.Combine(root, file))

        let scenario (s: JVal) : Result<Scenario, string> =
            let text (path: string list) =
                match memberOf path s with
                | Some(JStr v) -> Ok v
                | _ -> Error(sprintf "no string at %s" (String.concat "." path))

            let handler (file: string) =
                HandlerWire.decodeHandler witness (read file) |> Result.mapError _.Detail

            match
                text [ "name" ],
                text [ "requires" ],
                text [ "hostPerformers" ],
                text [ "files"; "run" ] |> Result.bind handler,
                text [ "files"; "resume" ] |> Result.bind handler,
                text [ "files"; "expectation" ] |> Result.bind (read >> Json.parse)
            with
            | Ok name, Ok Obligation, Ok ToyCounting, Ok run, Ok resume, Ok e ->
                match
                    memberOf [ "kill"; "afterPerformances" ] e,
                    fns (memberOf [ "beforeKill"; "performed" ] e),
                    memberOf [ "resume"; "committed" ] e,
                    fns (memberOf [ "resume"; "performed" ] e),
                    memberOf [ "resume"; "served" ] e
                with
                | Some(JInt after), Some before, Some(JBool committed), Some performed, Some(JInt served) ->
                    Ok
                        { Name = name
                          Run = run
                          Resume = resume
                          KillAfter = after
                          BeforeKill = before
                          Committed = committed
                          Performed = performed
                          Served = served
                          Refusal =
                            match memberOf [ "resume"; "refusal" ] e with
                            | Some(JStr r) -> Some r
                            | _ -> None }
                | _ -> Error(name + ": the expectation is not §10.9's shape")
            | Ok name, Ok _, Ok _, Ok _, Ok _, Ok _ -> Error(name + ": not a scenario this host can construct")
            | name, requires, performers, run, resume, e ->
                let why =
                    function
                    | Error why -> Some why
                    | Ok _ -> None

                [ why name; why requires; why performers; why run; why resume; why e ]
                |> List.choose id
                |> List.head
                |> Error

        match Json.parse (read "manifest.json") with
        | Error e -> Error("the manifest does not parse: " + e)
        | Ok manifest ->
            match memberOf [ "durableScenarios" ] manifest with
            | Some(JArr all) ->
                all
                |> List.filter (fun s -> memberOf [ "family" ] s = Some(JStr Family))
                |> List.fold
                    (fun acc s ->
                        acc
                        |> Result.bind (fun made -> scenario s |> Result.map (fun x -> made @ [ x ])))
                    (Ok [])
            | _ -> Error "the manifest declares no durableScenarios array"

    /// What one process saw: the functions it performed, in order, and the run.
    type private Seen =
        { Performed: string list
          Outcome: DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect> option }

    /// Run `handler` as one process over `journal`; a kill is observed, not
    /// thrown.
    let private processRun (journal: EffectJournal) (handler: Handler<ToyAction, ToyOp>) : Seen =
        let performed = ResizeArray<string>()

        let registry =
            [ "first"; "second"; "other" ]
            |> List.fold
                (fun r fn ->
                    ServerEffectRegistry.register
                        fn
                        (fun _ ->
                            performed.Add fn
                            Ok(JStr "done"))
                        r)
                ServerEffectRegistry.denyAll
            |> ServerEffectRegistry.permissive

        let outcome =
            try
                Some(
                    Durable.run
                        witness
                        (DurableServices.create |> DurableServices.withJournal journal)
                        "kill-and-resume"
                        registry
                        Fuaran.Compute.DataFrame.noResolve
                        "node"
                        handler
                        emptyStore
                )
            with ProcessDied _ ->
                None

        { Performed = List.ofSeq performed
          Outcome = outcome }

    /// The scenario, as §10.9 runs it: the run killed, a FRESH store over the
    /// same directory (`restart`), the resume, the completed run closed.
    /// Answers the first divergence from the expectation, or `None`.
    let check (restart: string -> JournalStore) (scenario: Scenario) : string option =
        withDirectory (fun directory ->
            let first =
                processRun (killedAfter scenario.KillAfter (JournalStore.file directory).Journal) scenario.Run

            let store = restart directory
            let second = processRun store.Journal scenario.Resume

            let refusal (o: DurableOutcome<_, _, _, _>) =
                o.Outcome.Diagnostics
                |> List.tryPick (function
                    | ServerDiagnostic.PerformFailed(_, reason) -> Some reason
                    | _ -> None)

            let differs what (seen: 'T) (expected: 'T) =
                if seen = expected then
                    None
                else
                    Some(sprintf "%s: %A, expected %A" what seen expected)

            match first.Outcome, second.Outcome with
            | Some _, _ -> Some "the run was not killed"
            | None, None -> Some "the resume was killed"
            | None, Some o ->
                [ fun () -> differs "performed before the kill" first.Performed scenario.BeforeKill
                  fun () -> differs "the resume committed" o.Outcome.Committed scenario.Committed
                  fun () -> differs "performed on resume" second.Performed scenario.Performed
                  fun () -> differs "served on resume" (List.length o.Replayed) scenario.Served
                  fun () -> differs "the resume's refusal" (refusal o) scenario.Refusal
                  fun () -> differs "closing the completed run" (store.Close "kill-and-resume") (Ok())
                  fun () ->
                      differs
                          "the closed run's file is present"
                          (System.IO.File.Exists(JournalStore.fileOf directory "kill-and-resume"))
                          false ]
                |> List.tryPick (fun c -> c ()))

/// The family's tests: present, every scenario as §10.9 runs it, and a GO RED
/// case that hands the resume a store which kept nothing.
let private family =
    let scenarios =
        match KillAndResume.load ToyCorpus.fixturesRoot with
        | Ok scenarios -> scenarios
        | Error e -> failwith e

    let present =
        test "the family is present and enumerated" {
            Expect.isNonEmpty scenarios "the corpus enumerates no kill-and-resume-toy scenario"
            Expect.isTrue (scenarios |> List.exists (fun s -> s.Committed)) "a scenario resumes and completes"
            Expect.isTrue (scenarios |> List.exists (fun s -> s.Refusal.IsSome)) "a scenario is refused"
        }

    let each =
        scenarios
        |> List.map (fun scenario ->
            test scenario.Name {
                match KillAndResume.check JournalStore.file scenario with
                | Some divergence -> failtestf "%s: %s" scenario.Name divergence
                | None -> ()
            })

    let goRed =
        test "GO RED: a resume over a store that did not survive the kill performs the effect again" {
            // The same scenario, its resume handed a store that kept nothing —
            // an in-memory one, as a restart leaves it. The first call is
            // performed a second time and nothing is served, and the check
            // must say so.
            let scenario = scenarios |> List.find (fun s -> s.Committed)

            Expect.isSome
                (KillAndResume.check (fun _ -> JournalStore.inMemory ()) scenario)
                "a resume without the record is told apart from one with it"
        }

    testList "the kill-and-resume-toy family (PROGRAM_WIRE.md §10.9)" ([ present ] @ each @ [ goRed ])

// ─── Phase 3071: file-backed DigestRef replay & compact journal size ─────────

let private digestRefReplay =
    let fileCodec: ReadCodec<string> =
        { Name = "payload-v1"
          Decode =
            fun text ->
                let marker = "NODE:"

                if text.StartsWith(marker, System.StringComparison.Ordinal) then
                    let nl = text.IndexOf('\n')

                    if nl > marker.Length then
                        Ok(text.Substring(marker.Length, nl - marker.Length))
                    else
                        Error "missing newline after NODE header"
                else
                    Error "missing NODE header" }

    let readAndCommitHandler: Handler<ToyAction, ToyOp> =
        { Name = "read-and-commit"
          Stages =
            [ Effect(ServerEffect.ApplyOps [ Relabel("title", "@read-file") ])
              Effect(ServerEffect.ApplyOps [ Relabel("footer", "@commit") ])
              Effect(ServerEffect.HostCall("audit", JStr "committed", None)) ] }

    let buildWitness
        (useDigest: bool)
        (directory: string)
        (locator: string)
        (seen: ResizeArray<Read<string>>)
        (reader: EntryReader)
        =
        let reads = Reads.Over reader

        let readFile (loc: string) =
            let fullPath = System.IO.Path.Combine(directory, loc)

            if System.IO.File.Exists fullPath then
                Ok(System.IO.File.ReadAllText(fullPath, System.Text.UTF8Encoding(false)))
            else
                Error("file missing: " + loc)

        { witness with
            State =
                { witness.State with
                    Stream =
                        { witness.State.Stream with
                            Apply =
                                fun op tree ->
                                    match op with
                                    | Relabel(id, "@commit") ->
                                        match reads.Refusal() with
                                        | Some r -> Error r
                                        | None -> witness.State.Stream.Apply (Relabel(id, "Committed")) tree
                                    | Relabel(id, "@read-file") ->
                                        let answer =
                                            if useDigest then
                                                reads.ReadByDigest(fileCodec, "large-input", locator, readFile)
                                            else
                                                reads.Read(fileCodec, "large-input", fun () -> readFile locator)

                                        match answer with
                                        | Error tier -> Error tier
                                        | Ok r ->
                                            seen.Add r

                                            match r with
                                            | Read.Available node -> witness.State.Stream.Apply (Relabel(id, node)) tree
                                            | Read.Unavailable _ -> Ok tree
                                    | other -> witness.State.Stream.Apply other tree } } }

    let runFileRead useDigest directory locator journal invocation audits log seen =
        Durable.runReading
            (buildWitness useDigest directory locator seen)
            (DurableServices.create |> DurableServices.withJournal journal)
            invocation
            (auditRegistry audits)
            (performing log)
            Fuaran.Compute.DataFrame.noResolve
            "node"
            readAndCommitHandler
            emptyStore

    let makeLargePayload (node: string) (approxBytes: int) =
        let header = "NODE:" + node + "\n"
        // Include quotes and newlines so inline mode pays JSON escaping too.
        let line = "\"payload-segment-with-quotes-and-text-0123456789abcdef\"\n"
        let sb = System.Text.StringBuilder(approxBytes + 128)
        sb.Append(header) |> ignore

        while sb.Length < approxBytes do
            sb.Append(line) |> ignore

        sb.ToString()

    testList
        "Phase 3071 - file-backed JournalStore claim-check DigestRef replay, compact size, drift refusal and AppendBatch"
        [ test
              "2 MB read journals <2 KB on disk under ReadByDigest vs >2 MB inline, with zero raw payload bytes in .journal" {
              withDirectory (fun directory ->
                  System.IO.Directory.CreateDirectory directory |> ignore
                  let locator = "large-input.txt"
                  let payloadPath = System.IO.Path.Combine(directory, locator)
                  let payload = makeLargePayload "v1" (2 * 1024 * 1024)
                  System.IO.File.WriteAllText(payloadPath, payload, System.Text.UTF8Encoding(false))

                  // 1. Inline Reads.Read run (stopped before close so .journal stays on disk to measure).
                  let inlineDir = System.IO.Path.Combine(directory, "inline-journal")
                  let inlineStore = JournalStore.file inlineDir

                  let inlineOutcome =
                      runFileRead
                          false
                          directory
                          locator
                          inlineStore.Journal
                          "inv-inline"
                          (Counter())
                          (OpLog())
                          (ResizeArray())

                  Expect.isTrue inlineOutcome.Outcome.Committed "inline run committed"

                  let inlineSize =
                      (System.IO.FileInfo(JournalStore.fileOf inlineDir "inv-inline")).Length

                  // 2. DigestRef Reads.ReadByDigest run over the EXACT same 2 MB file.
                  let digestDir = System.IO.Path.Combine(directory, "digest-journal")
                  let digestStore = JournalStore.file digestDir

                  let digestOutcome =
                      runFileRead
                          true
                          directory
                          locator
                          digestStore.Journal
                          "inv-digest"
                          (Counter())
                          (OpLog())
                          (ResizeArray())

                  Expect.isTrue digestOutcome.Outcome.Committed "digest run committed"
                  let digestJournalFile = JournalStore.fileOf digestDir "inv-digest"
                  let digestSize = (System.IO.FileInfo(digestJournalFile)).Length
                  let digestJournalText = System.IO.File.ReadAllText(digestJournalFile)

                  let completedReadValue =
                      digestStore.Journal.Read "inv-digest"
                      |> List.pick (fun e ->
                          match e.Step, e.Phase with
                          | 0, JournalPhase.Completed v -> Some v
                          | _ -> None)

                  let recordValueBytes =
                      (Fuaran.Program.Bounded.ProgramWire.render completedReadValue).Length

                  Expect.isLessThan
                      recordValueBytes
                      180
                      (sprintf "DigestRef ReadRecord value is ~150 B, got %d B" recordValueBytes)

                  Expect.isGreaterThan inlineSize (2L * 1024L * 1024L) "premise: inline .journal exceeds 2 MB"

                  Expect.isLessThan
                      digestSize
                      2048L
                      (sprintf
                          "DigestRef .journal stays compact (<2 KB vs %d B inline), got %d B"
                          inlineSize
                          digestSize)

                  Expect.isFalse
                      (digestJournalText.Contains "payload-segment-with-quotes")
                      "raw payload bytes never enter the hash-chained .journal file"

                  Expect.isTrue
                      (digestJournalText.Contains "\"digestRef\"")
                      ".journal carries the compact digestRef record")
          }

          test "file-backed crash-resume succeeds across a fresh JournalStore.file when source matches Digest" {
              withDirectory (fun directory ->
                  System.IO.Directory.CreateDirectory directory |> ignore
                  let locator = "input.txt"
                  let payloadPath = System.IO.Path.Combine(directory, locator)
                  let payload = makeLargePayload "n-alpha" (1024 * 1024)
                  System.IO.File.WriteAllText(payloadPath, payload, System.Text.UTF8Encoding(false))

                  let journalDir = System.IO.Path.Combine(directory, "journal")
                  let log = OpLog()
                  let audits = Counter()

                  let died =
                      crashing (fun () ->
                          runFileRead
                              true
                              directory
                              locator
                              (dyingBeforeAttempting 3 (JournalStore.file journalDir).Journal)
                              "inv-ok"
                              audits
                              log
                              (ResizeArray())
                          |> ignore)

                  Expect.isTrue died "crashed before host call"
                  Expect.equal audits.Count 0 "host call did not run before crash"
                  Expect.equal log.Performed.Length 2 "both op stages performed before crash"

                  let freshStore = JournalStore.file journalDir
                  let seen = ResizeArray()

                  let resumed =
                      runFileRead true directory locator freshStore.Journal "inv-ok" audits log seen

                  Expect.isTrue resumed.Outcome.Committed "fresh store resumed and committed"
                  Expect.equal resumed.Replayed [ 0; 1; 2 ] "read and both op stages replayed"
                  Expect.equal resumed.Invoked [ 3 ] "only host call invoked on resume"
                  Expect.equal audits.Count 1 "host call ran once"
                  Expect.equal (List.ofSeq seen) [ Read.Available "n-alpha" ] "exact digest verified"
                  Expect.equal (freshStore.Close "inv-ok") (Ok()) "completed run closes cleanly")
          }

          test "file-backed crash-resume refuses deterministically when source file is tampered in place or deleted" {
              withDirectory (fun directory ->
                  System.IO.Directory.CreateDirectory directory |> ignore
                  let locator = "input.txt"
                  let payloadPath = System.IO.Path.Combine(directory, locator)
                  let original = makeLargePayload "n-1" 65536
                  let tampered = makeLargePayload "n-2" 65536
                  Expect.equal original.Length tampered.Length "premise: same byte length"
                  System.IO.File.WriteAllText(payloadPath, original, System.Text.UTF8Encoding(false))

                  let journalDir = System.IO.Path.Combine(directory, "journal")

                  let died =
                      crashing (fun () ->
                          runFileRead
                              true
                              directory
                              locator
                              (dyingBeforeAttempting 3 (JournalStore.file journalDir).Journal)
                              "inv-drift"
                              (Counter())
                              (OpLog())
                              (ResizeArray())
                          |> ignore)

                  Expect.isTrue died "crashed before host call"

                  // 1. Same-length tamper on disk -> refused with moved-since-read.
                  System.IO.File.WriteAllText(payloadPath, tampered, System.Text.UTF8Encoding(false))
                  let audits1 = Counter()
                  let seen1 = ResizeArray()

                  let tamperedResume =
                      runFileRead
                          true
                          directory
                          locator
                          (JournalStore.file journalDir).Journal
                          "inv-drift"
                          audits1
                          (OpLog())
                          seen1

                  Expect.isFalse tamperedResume.Outcome.Committed "tampered file refused"
                  Expect.equal audits1.Count 0 "host call never ran"

                  match List.ofSeq seen1 with
                  | [ Read.Unavailable { Cause = ReadCause.NotRead reason } ] ->
                      Expect.stringStarts reason ReadRef.MovedSinceReadCode "moved-since-read refusal"
                  | other -> failtestf "expected moved-since-read, got %A" other

                  // 2. Deleted file on disk -> refused with missing-file Unavailable.
                  let journalDir2 = System.IO.Path.Combine(directory, "journal2")
                  System.IO.File.WriteAllText(payloadPath, original, System.Text.UTF8Encoding(false))

                  let died2 =
                      crashing (fun () ->
                          runFileRead
                              true
                              directory
                              locator
                              (dyingBeforeAttempting 3 (JournalStore.file journalDir2).Journal)
                              "inv-gone"
                              (Counter())
                              (OpLog())
                              (ResizeArray())
                          |> ignore)

                  Expect.isTrue died2 "crashed before host call (delete case)"
                  System.IO.File.Delete(payloadPath)

                  let audits2 = Counter()
                  let seen2 = ResizeArray()

                  let goneResume =
                      runFileRead
                          true
                          directory
                          locator
                          (JournalStore.file journalDir2).Journal
                          "inv-gone"
                          audits2
                          (OpLog())
                          seen2

                  Expect.isFalse goneResume.Outcome.Committed "deleted file refused"
                  Expect.equal audits2.Count 0 "host call never ran"

                  match List.ofSeq seen2 with
                  | [ Read.Unavailable { Cause = ReadCause.NotRead reason } ] ->
                      Expect.stringContains reason "file missing" "names missing locator"
                  | other -> failtestf "expected missing-file Unavailable, got %A" other)
          }

          test
              "DigestRef entries round-trip through JournalStore.file AppendBatch + SHA-256 hash chain alongside inline records" {
              withDirectory (fun directory ->
                  let store = JournalStore.file directory
                  let readRef = ReadRef.ofText "docs/phases.md" (makeLargePayload "batch" 4096)

                  let digestVal =
                      match ReadRecord.encodeDigestRef readRef with
                      | Ok v -> v
                      | Error e -> failtestf "encode failed: %s" e

                  let entries =
                      [ { Invocation = "batch-run"
                          Step = 0
                          Capability = EntryReader.Capability
                          Subject = Some "large"
                          Phase = JournalPhase.Attempted }
                        { Invocation = "batch-run"
                          Step = 0
                          Capability = EntryReader.Capability
                          Subject = Some "large"
                          Phase = JournalPhase.Completed digestVal }
                        { Invocation = "batch-run"
                          Step = 1
                          Capability = EntryReader.Capability
                          Subject = Some "legacy-inline"
                          Phase = JournalPhase.Attempted }
                        { Invocation = "batch-run"
                          Step = 1
                          Capability = EntryReader.Capability
                          Subject = Some "legacy-inline"
                          Phase = JournalPhase.Completed(ReadRecord.encode (Ok "NODE:inline\n")) } ]

                  store.Journal.AppendBatch entries

                  let reloaded = (JournalStore.file directory).Journal.Read "batch-run"
                  Expect.equal reloaded entries "hash-chained AppendBatch round-trip matches byte for byte"

                  match reloaded[1].Phase, reloaded[3].Phase with
                  | JournalPhase.Completed d, JournalPhase.Completed i ->
                      Expect.equal (ReadRecord.decodeRecord d) (Ok(RecordedRead.DigestRef readRef)) "DigestRef decoded"

                      Expect.equal
                          (ReadRecord.decodeRecord i)
                          (Ok(RecordedRead.Content "NODE:inline\n"))
                          "inline decoded"

                      Expect.equal (ReadRecord.decode i) (Ok(Ok "NODE:inline\n")) "legacy ReadRecord.decode unchanged"
                  | other -> failtestf "unexpected phases: %A" other)
          } ]

// ─── Phase 3072: a batch of reads journals as the reads one after another ────
//
// `Reads.ReadMany` runs the live reads of a batch at once and journals each at
// its ordinal in declared order. These certify the journal it leaves, on disk
// through `JournalStore.file`, against the journal the same reads leave one
// after another: byte for byte, whatever order the live reads finished in, and
// across a resume. Concurrency is ordered by gates the reads wait on, never by
// the clock.

/// A one-shot signal a live read waits on, so a test orders concurrent reads by
/// what each waits for. The bound on the wait is only a hang guard: a gate that
/// never opens fails the test, it orders nothing.
type internal Gate() =
    let signal = new System.Threading.ManualResetEventSlim(false)
    member _.Open() = signal.Set()

    member _.Pass() =
        if not (signal.Wait(System.TimeSpan.FromMinutes 1.0)) then
            failwith "a gate never opened: the reads it orders did not run at once"

/// The read failing by throwing — outside the read's contract, which answers a
/// failure as its `Error`.
exception internal ReadThrew of string

/// The world a batch reads: a content per key, a count of the live reads each
/// key served, and the order the reads finish in where a test fixes it.
type private Sources(contents: Map<string, string>) =
    let reads = System.Collections.Concurrent.ConcurrentDictionary<string, int>()
    let waits = System.Collections.Generic.Dictionary<string, Gate>()
    let opens = System.Collections.Generic.Dictionary<string, Gate>()
    let throws = System.Collections.Generic.HashSet<string>()

    /// The live reads finish in `order`: each waits for the one before it to
    /// have answered.
    member _.Finishing(order: string list) =
        order
        |> List.pairwise
        |> List.iter (fun (first, next) ->
            let gate = Gate()
            opens[first] <- gate
            waits[next] <- gate)

    member _.Throwing(key: string) = throws.Add key |> ignore

    member _.Count(key: string) =
        match reads.TryGetValue key with
        | true, count -> count
        | _ -> 0

    /// The live read of `key`: the content, or the host's reason there is none.
    member _.Read(key: string) : Result<string, string> =
        match waits.TryGetValue key with
        | true, gate -> gate.Pass()
        | _ -> ()

        reads.AddOrUpdate(key, 1, (fun _ count -> count + 1)) |> ignore

        let answer =
            match Map.tryFind key contents with
            | Some content -> Ok content
            | None -> Error("no record " + key)

        match opens.TryGetValue key with
        | true, gate -> gate.Open()
        | _ -> ()

        if throws.Contains key then
            raise (ReadThrew key)

        answer

/// The codec of a source's content: `node:<n>` reads as `<n>`.
let private nodeCodec: ReadCodec<string> =
    { Name = "node-v1"
      Decode =
        fun text ->
            if text.StartsWith("node:", System.StringComparison.Ordinal) then
                Ok(text.Substring 5)
            else
                Error "not a node" }

let private utf8 = System.Text.UTF8Encoding(false)

/// One key's read in each form `Reads` has, chosen by the key's prefix —
/// inline content (`c-`), a text claim check (`t-`), a byte claim check
/// (`b-`) or the one-pass claim check (`o-`) — as a batch member and as the
/// member read on its own.
let private formOf (sources: Sources) (key: string) : ReadRequest<string> * (Reads -> Result<Read<string>, string>) =
    let decodeBytes (bytes: byte[]) = nodeCodec.Decode(utf8.GetString bytes)

    let bytesOf (locator: string) =
        sources.Read locator |> Result.map utf8.GetBytes

    let onePass (locator: string) =
        sources.Read locator
        |> Result.bind (fun text ->
            nodeCodec.Decode text
            |> Result.map (fun node -> node, ReadRef.ofText locator text))

    let read () = sources.Read key

    match key.Substring(0, 2) with
    | "t-" -> ReadRequest.ByDigest(nodeCodec, key, key, sources.Read), _.ReadByDigest(nodeCodec, key, key, sources.Read)
    | "b-" ->
        ReadRequest.BytesByDigest(nodeCodec.Name, decodeBytes, key, key, bytesOf),
        _.ReadBytesByDigest(nodeCodec.Name, decodeBytes, key, key, bytesOf)
    | "o-" ->
        ReadRequest.ByDigest(key, (fun () -> onePass key), (fun readRef -> onePass readRef.Locator)),
        _.ReadByDigest(key, (fun () -> onePass key), (fun readRef -> onePass readRef.Locator))
    | _ -> ReadRequest.Read(nodeCodec, key, read), _.Read(nodeCodec, key, read)

/// The label of node `id` in `root`, where it is a literal.
let private labelIn (id: string) (root: ToyNode) : string option =
    let rec go (n: ToyNode) =
        if n.Id = id then
            match n.Label with
            | Const(JStr label) -> Some label
            | _ -> None
        else
            n.Children |> List.tryPick go

    go root

let private readMarker = "@read:"

/// The toy witness whose `Apply` reads keys and relabels with the nodes read:
/// `Relabel(id, "@read:<k>,<k>")` reads them as ONE batch at `degree` where
/// `batched`, and one after another where not — the same op either way, so the
/// two runs' journals differ only where their reads do.
let private batchWitness (sources: Sources) (degree: int) (batched: bool) (plan: PlanRecorders) =
    let reads = Reads.Over(plan.Read, plan.ReadMany)

    let labelOf (answers: Read<string> list) =
        answers
        |> List.map (function
            | Read.Available node -> node
            | Read.Unavailable why -> "?" + why.Subject)
        |> String.concat ","

    let keysOf (marker: string) (label: string) =
        label.Substring(marker.Length).Split ',' |> List.ofArray

    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) when label.StartsWith readMarker && batched ->
                                    reads.ReadMany(degree, keysOf readMarker label |> List.map (formOf sources >> fst))
                                    |> Result.bind (fun answers ->
                                        witness.State.Stream.Apply (Relabel(id, labelOf answers)) tree)
                                | Relabel(id, label) when label.StartsWith readMarker ->
                                    keysOf readMarker label
                                    |> List.fold
                                        (fun answers key ->
                                            answers
                                            |> Result.bind (fun answers ->
                                                (snd (formOf sources key)) reads
                                                |> Result.map (fun answer -> answer :: answers)))
                                        (Ok [])
                                    |> Result.bind (fun answers ->
                                        witness.State.Stream.Apply (Relabel(id, labelOf (List.rev answers))) tree)
                                | other -> witness.State.Stream.Apply other tree } } }

let private readThenAudit (label: string) : Handler<ToyAction, ToyOp> =
    { Name = "read-then-audit"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", label) ])
          Effect(ServerEffect.HostCall("audit", JStr "read", None)) ] }

let private keys = [ "c-alpha"; "t-beta"; "b-gamma"; "o-delta" ]

let private runReads (sources: Sources) (degree: int) (batched: bool) (journal: EffectJournal) (audits: Counter) =
    Durable.runPlanning
        (batchWitness sources degree batched)
        (DurableServices.create |> DurableServices.withJournal journal)
        "inv"
        (auditRegistry audits)
        (performing (OpLog()))
        Fuaran.Compute.DataFrame.noResolve
        "node"
        (readThenAudit (readMarker + String.concat "," keys))
        emptyStore

let private contents =
    keys |> List.map (fun key -> key, "node:" + key.Substring 2) |> Map.ofList

/// The bytes of the journal file one run left in a directory of its own.
let private journalBytes (directory: string) (name: string) (run: EffectJournal -> unit) : byte[] =
    let store = JournalStore.file (System.IO.Path.Combine(directory, name))
    run store.Journal
    System.IO.File.ReadAllBytes(JournalStore.fileOf (System.IO.Path.Combine(directory, name)) "inv")

let private readManyReplay =
    testList
        "Phase 3072 - a batch of reads journals byte for byte as the reads one after another"
        [ test "every form, whatever order the live reads finish in, journals the bytes the reads one after another do" {
              withDirectory (fun directory ->
                  let alone =
                      journalBytes directory "alone" (fun journal ->
                          let outcome = runReads (Sources contents) 4 false journal (Counter())

                          Expect.isTrue outcome.Outcome.Committed "the reads one after another commit")

                  let finishingIn (order: string list) =
                      journalBytes directory (String.concat "-" order) (fun journal ->
                          let sources = Sources contents
                          sources.Finishing order

                          let outcome = runReads sources 4 true journal (Counter())

                          Expect.isTrue outcome.Outcome.Committed "the batch commits"

                          Expect.equal
                              (labelIn "title" outcome.Outcome.Store.Tree)
                              (Some "alpha,beta,gamma,delta")
                              "every read answered, in declared order")

                  Expect.equal (finishingIn keys) alone "finishing in declared order"
                  Expect.equal (finishingIn (List.rev keys)) alone "finishing in reverse order"

                  Expect.equal (finishingIn [ "b-gamma"; "c-alpha"; "o-delta"; "t-beta" ]) alone "finishing in neither")
          }

          test "the batch's records are appended together, once, and no read record is appended alone" {
              let inner = freshJournal ()
              let alone = ResizeArray<JournalEntry>()
              let batches = ResizeArray<JournalEntry list>()

              let journal =
                  { inner with
                      Append =
                          fun entry ->
                              alone.Add entry
                              inner.Append entry }
                  |> Journal.withAppendBatch (fun entries ->
                      batches.Add entries
                      entries |> List.iter inner.Append)

              let outcome = runReads (Sources contents) 4 true journal (Counter())

              Expect.isTrue outcome.Outcome.Committed "the batch commits"
              Expect.equal batches.Count 1 "one append for the batch"

              Expect.equal
                  (batches[0] |> List.map (fun e -> e.Step, JournalPhase.tag e.Phase))
                  [ for step in 0..3 do
                        yield step, "attempted"
                        yield step, "completed" ]
                  "each read's attempt and answer, in ordinal order"

              Expect.isFalse
                  (alone |> Seq.exists (fun e -> e.Capability = EntryReader.Capability))
                  "no read record was appended on its own"
          }

          test "a resume is served every read the batch journaled, and runs none of their live reads" {
              withDirectory (fun directory ->
                  let sources = Sources contents
                  let audits = Counter()

                  let died =
                      crashing (fun () ->
                          runReads
                              sources
                              4
                              true
                              (dyingBeforeAttempting 5 (JournalStore.file directory).Journal)
                              audits)

                  Expect.isTrue died "the process died before the audit"

                  for key in keys do
                      Expect.equal (sources.Count key) 1 (key + " was read once by the dead run")

                  let resumed = runReads sources 4 true (JournalStore.file directory).Journal audits

                  Expect.isTrue resumed.Outcome.Committed "the resume commits"
                  Expect.equal resumed.Replayed [ 0; 1; 2; 3; 4 ] "the reads and the op stage are served"
                  Expect.equal resumed.Invoked [ 5 ] "only the audit is performed"
                  Expect.equal (sources.Count "c-alpha") 1 "the inline read was not read again"

                  for key in [ "t-beta"; "b-gamma"; "o-delta" ] do
                      Expect.equal
                          (sources.Count key)
                          2
                          (key
                           + " was read once more, by its claim check's verification on the resume (Phase 3071), and never live")

                  Expect.equal
                      (labelIn "title" resumed.Outcome.Store.Tree)
                      (Some "alpha,beta,gamma,delta")
                      "the served answers, in declared order")
          }

          test "a batch resuming a run that died inside the reads serves what was journaled and reads the rest" {
              withDirectory (fun directory ->
                  let sources = Sources contents
                  let audits = Counter()

                  let died =
                      crashing (fun () ->
                          runReads
                              sources
                              4
                              false
                              (dyingBeforeAttempting 2 (JournalStore.file directory).Journal)
                              audits)

                  Expect.isTrue died "the reads one after another died before the third read"

                  let resumed = runReads sources 4 true (JournalStore.file directory).Journal audits

                  Expect.isTrue resumed.Outcome.Committed "the batch resume commits"
                  Expect.equal resumed.Replayed [ 0; 1 ] "the two journaled reads are served"
                  Expect.equal resumed.Invoked [ 2; 3; 4; 5 ] "the rest are read, then performed"
                  Expect.equal (sources.Count "c-alpha") 1 "a served read is not read again"
                  Expect.equal (sources.Count "o-delta") 1 "an unjournaled read is read once, by the resume"

                  let uninterrupted =
                      journalBytes directory "uninterrupted" (fun journal ->
                          runReads (Sources contents) 4 false journal (Counter()) |> ignore)

                  Expect.equal
                      (System.IO.File.ReadAllBytes(JournalStore.fileOf directory "inv"))
                      uninterrupted
                      "the resumed journal is the uninterrupted one, byte for byte")
          }

          test "a read that throws is thrown at its turn: the journal is the one the reads one after another leave" {
              let threw (batched: bool) =
                  let sources = Sources contents
                  sources.Throwing "t-beta"
                  let journal = freshJournal ()

                  let thrown =
                      try
                          runReads sources 4 batched journal (Counter()) |> ignore
                          None
                      with ReadThrew key ->
                          Some key

                  thrown, journal.Read "inv", sources

              let aloneThrown, aloneJournal, _ = threw false
              let batchThrown, batchJournal, batchSources = threw true

              Expect.equal aloneThrown (Some "t-beta") "premise: the reads one after another throw it"
              Expect.equal batchThrown (Some "t-beta") "the batch throws the same read's exception"
              Expect.equal batchJournal aloneJournal "the same records: the read before it, and its attempt"

              Expect.equal
                  (batchJournal |> List.map (fun e -> e.Step, JournalPhase.tag e.Phase))
                  [ 0, "attempted"; 0, "completed"; 1, "attempted" ]
                  "nothing after the read that threw is journaled"

              Expect.equal (batchSources.Count "o-delta") 1 "a read after it ran, and its answer was dropped"
          } ]

[<Tests>]
let storeTests =
    testList
        "Phase 2589 - a restart-surviving journal store, and the kill-and-resume family"
        [ storeUnits; family; digestRefReplay; readManyReplay ]

// ─── Phase 3089 - the async runner, against the synchronous one ─────────────
//
// One world, every act of it awaited, and two runners over it: the
// synchronous one, handed each act run to completion on the calling thread,
// and the async one, handed the same acts through its `DurableAwait`. Each
// scenario runs the same plan through both, over journals of their own, and
// requires the same outcome, the same journal records in the same order and
// the same acts performed. Where an order matters it is forced by the gates
// the acts wait on, never by time.

/// The world both runners act on: a value per key, the acts each name
/// performed, and the answers a host function gives, in turn.
type private AsyncWorld(values: Map<string, string>) =
    let mutable values = values
    let performed = System.Collections.Concurrent.ConcurrentDictionary<string, int>()

    let scripted =
        System.Collections.Generic.Dictionary<string, Result<JVal, string> list>()

    let dying = System.Collections.Generic.HashSet<string>()
    let refusing = System.Collections.Generic.Dictionary<string, string list>()

    let bump (act: string) =
        performed.AddOrUpdate(act, 1, (fun _ count -> count + 1)) |> ignore

    member _.Count(act: string) =
        match performed.TryGetValue act with
        | true, count -> count
        | _ -> 0

    member _.Counts = performed |> Seq.map (fun kv -> kv.Key, kv.Value) |> Map.ofSeq
    member _.Set(key: string, value: string) = values <- Map.add key value values
    member _.Value(key: string) = Map.tryFind key values

    /// The host function `fn` answers these, in turn, then `"ok"`.
    member _.Answering(fn: string, answers: Result<JVal, string> list) = scripted[fn] <- answers

    /// The op relabelling `id` kills the process inside its performer.
    member _.DyingAt(id: string) = dying.Add id |> ignore

    /// No op kills the process any more.
    member _.Heal() = dying.Clear()

    /// The op relabelling `id` refuses with these reasons, in turn, then
    /// performs.
    member _.RefusingOp(id: string, reasons: string list) = refusing[id] <- reasons

    member _.Read(key: string) : unit -> Async<Result<JVal, string>> =
        fun () ->
            async {
                bump ("read:" + key)

                return
                    match Map.tryFind key values with
                    | Some value -> Ok(JStr value)
                    | None -> Error("no " + key)
            }

    member _.Act(name: string) : unit -> Async<Result<JVal, string>> =
        fun () ->
            async {
                bump ("act:" + name)
                values <- Map.add name "held" values
                return Ok(JStr(name + "-ticket"))
            }

    member _.Host(fn: string) : JVal -> Async<Result<JVal, string>> =
        fun _ ->
            async {
                bump ("host:" + fn)

                match scripted.TryGetValue fn with
                | true, next :: rest ->
                    scripted[fn] <- rest
                    return next
                | _ -> return Ok(JStr "ok")
            }

    member _.Release: JVal -> Async<Result<JVal, string>> =
        fun _ ->
            async {
                bump "release"
                values <- Map.remove "claim" values
                return Ok(JStr "released")
            }

    member _.Op(op: ToyOp) : Async<Result<OpReceipt, OpFailure>> =
        async {
            let (Relabel(id, _)) = op
            bump ("op:" + id)

            if dying.Contains id then
                return raise (ProcessDied("inside the op on " + id))
            else
                match refusing.TryGetValue id with
                | true, reason :: rest ->
                    refusing[id] <- rest
                    return Error(OpFailure.plain reason)
                | _ -> return Ok OpReceipt.none
        }

/// How a runner reaches the world's awaited acts.
type private Seams =
    { Perform: (JVal -> Async<Result<JVal, string>>) -> (JVal -> Result<JVal, string>)
      Read: (unit -> Async<Result<JVal, string>>) -> (unit -> Result<JVal, string>)
      Condition: string -> (JVal -> Async<bool>) -> StandingCondition
      Ops: (ToyOp -> Async<Result<OpReceipt, OpFailure>>) -> OpPerformance<ToyNode, ToyOp> }

/// The synchronous runner's seams: each act run to completion where it is
/// reached.
let private completing: Seams =
    { Perform = fun act args -> Async.RunSynchronously(act args)
      Read = fun read () -> Async.RunSynchronously(read ())
      Condition =
        fun name stands ->
            { Name = name
              Stands = fun recorded -> Async.RunSynchronously(stands recorded) }
      Ops = fun perform -> OpPerformance.Performed(fun _ _ op -> Async.RunSynchronously(perform op)) }

/// The async runner's seams, through its `DurableAwait`.
let private awaitedBy (awaiting: DurableAwait) : Seams =
    { Perform = fun act -> awaiting.Perform act
      Read = fun read -> awaiting.Read read
      Condition = fun name stands -> awaiting.Condition(name, stands)
      Ops = fun perform -> awaiting.Performed(fun _ _ op -> perform op) }

let private reading = "@read:"
let private acting = "@act:"
let private batching = "@many:"

let private textOf (value: JVal) =
    match value with
    | JStr text -> text
    | other -> string other

/// The toy witness whose `Apply` reads, acts and reads in a batch through the
/// run's recorders, by the marker the relabel carries; an act declares the
/// compensation that releases what it took.
let private scenarioWitness (seams: Seams) (world: AsyncWorld) (plan: PlanRecorders) =
    let apply op tree = witness.State.Stream.Apply op tree

    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) when label.StartsWith reading ->
                                    let key = label.Substring reading.Length

                                    plan.Read key (seams.Read(world.Read key))
                                    |> Result.bind (fun value -> apply (Relabel(id, textOf value)) tree)
                                | Relabel(id, label) when label.StartsWith acting ->
                                    let name = label.Substring acting.Length

                                    plan.Act name (seams.Read(world.Act name))
                                    |> Result.bind (fun ticket ->
                                        plan.Compensate
                                            { Name = "release-" + name
                                              Argument = ticket
                                              Until = Discharge.hostCall "release" }
                                        |> Result.map (fun () -> ticket))
                                    |> Result.bind (fun ticket -> apply (Relabel(id, textOf ticket)) tree)
                                | Relabel(id, label) when label.StartsWith batching ->
                                    let keys = label.Substring(batching.Length).Split ',' |> List.ofArray

                                    plan.ReadMany 4 [ for key in keys -> key, seams.Read(world.Read key) ]
                                    |> List.fold
                                        (fun texts answer ->
                                            texts
                                            |> Result.bind (fun texts ->
                                                answer |> Result.map (fun value -> textOf value :: texts)))
                                        (Ok [])
                                    |> Result.bind (fun texts ->
                                        apply (Relabel(id, texts |> List.rev |> String.concat ",")) tree)
                                | other -> apply other tree } } }

let private scenarioRegistry (seams: Seams) (world: AsyncWorld) =
    registryOf
        [ "audit", seams.Perform(world.Host "audit")
          "verify", seams.Perform(world.Host "verify")
          "release", seams.Perform world.Release ]

/// What a scenario adds to the services, over the runner's seams.
type private Configure = Seams -> AsyncWorld -> DurableServices -> DurableServices

let private plainly: Configure = fun _ _ services -> services

[<RequireQualifiedAccess>]
type private Runner =
    | Synchronous
    | Awaited

/// One run of `handler` over `journal` through `runner`.
let private runThrough
    (runner: Runner)
    (journal: EffectJournal)
    (world: AsyncWorld)
    (configure: Configure)
    (handler: Handler<ToyAction, ToyOp>)
    =
    match runner with
    | Runner.Synchronous ->
        let seams = completing

        Durable.runPlanning
            (scenarioWitness seams world)
            (DurableServices.create
             |> DurableServices.withJournal journal
             |> configure seams world)
            "inv"
            (scenarioRegistry seams world)
            (seams.Ops world.Op)
            Fuaran.Compute.DataFrame.noResolve
            "node"
            handler
            emptyStore
    | Runner.Awaited ->
        let awaiting = DurableAwait()
        let seams = awaitedBy awaiting

        Durable.runGuardedAsync
            awaiting
            (AsyncEffectJournal.ofSync journal)
            (scenarioWitness seams world)
            (DurableServices.create |> configure seams world)
            "inv"
            (scenarioRegistry seams world)
            (seams.Ops world.Op)
            Fuaran.Compute.DataFrame.noResolve
            "node"
            handler
            emptyStore
        |> Async.RunSynchronously

let private stagesOf (name: string) (ops: ToyOp list) (calls: string list) : Handler<ToyAction, ToyOp> =
    { Name = name
      Stages =
        Effect(ServerEffect.ApplyOps ops)
        :: [ for fn in calls -> Effect(ServerEffect.HostCall(fn, JStr fn, None)) ] }

/// A read, an op, and the audit: the plan reads, the perform phase performs
/// two op stages and a host call.
let private readEditAudit =
    stagesOf "read-edit-audit" [ Relabel("title", reading + "bundle"); relabelFooter ] [ "audit" ]

/// A claim taken by a plan act, a verify under it, and the planned release.
let private claimVerifyRelease =
    stagesOf "claim-verify-release" [ Relabel("title", acting + "claim") ] [ "verify"; "release" ]

let private seed () =
    AsyncWorld(Map.ofList [ "bundle", "v1"; "alpha", "a"; "beta", "b"; "gamma", "c" ])

/// A scenario: the runs it makes, in order, over ONE journal and ONE world.
/// Each run answers its outcome, or the exception it ended with.
let private scenario
    (runner: Runner)
    (prepare: AsyncWorld -> unit)
    (runs:
        (Runner -> EffectJournal -> AsyncWorld -> Result<DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>, string>) list)
    =
    let world = seed ()
    prepare world
    let journal = freshJournal ()
    let outcomes = [ for run in runs -> run runner journal world ]
    outcomes, journal.Read "inv", world.Counts

let private ending (run: unit -> DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>) =
    try
        Ok(run ())
    with ProcessDied why ->
        Error why

let private once configure handler : Runner -> EffectJournal -> AsyncWorld -> _ =
    fun runner journal world -> ending (fun () -> runThrough runner journal world configure handler)

/// An outcome in a form that compares: the toy's nodes carry closures, so
/// they are compared by their printed form, which names each closure's code.
let private shapeOf (outcome: Result<DurableOutcome<ToyNode, ToyStore, ToyOp, ToyEffect>, string>) =
    sprintf "%A" outcome

/// The two runners over one scenario agree on every outcome, on the journal,
/// record for record, and on the acts the world saw performed.
let private agree (label: string) prepare runs =
    let synchronous = scenario Runner.Synchronous prepare runs
    let awaited = scenario Runner.Awaited prepare runs
    let outcomes, journal, counts = synchronous
    let awaitedOutcomes, awaitedJournal, awaitedCounts = awaited

    Expect.equal
        (List.map shapeOf awaitedOutcomes)
        (List.map shapeOf outcomes)
        (label + ": the same outcome from every run")

    Expect.equal awaitedJournal journal (label + ": the same journal, record for record")
    Expect.equal awaitedCounts counts (label + ": the same acts performed")
    synchronous

let private retryBusy: Configure =
    fun _ _ services ->
        services
        |> DurableServices.classingRetryable (fun refusal -> refusal.Reason = "busy")

let private standingBundle: Configure =
    fun seams world services ->
        services
        |> DurableServices.classingRetryable (fun refusal -> refusal.Reason = "busy")
        |> DurableServices.standingRead
            "bundle"
            (seams.Condition "bundle-unmoved" (fun recorded ->
                async { return Some(textOf recorded) = world.Value "bundle" }))

let private releasingClaim: Configure =
    fun seams world services ->
        services
        |> DurableServices.compensating "release-claim" IdempotencyFacet.NonIdempotent (seams.Perform world.Release)

let private asyncParity =
    testList
        "Phase 3089 - the async runner journals what the synchronous one does"
        [ test "live execution: the same outcome, the same journal and the same acts" {
              let outcomes, journal, _ = agree "live" ignore [ once plainly readEditAudit ]

              match outcomes with
              | [ Ok outcome ] ->
                  Expect.isTrue outcome.Outcome.Committed "premise: the run commits"
                  Expect.equal outcome.Invoked [ 0; 1; 2; 3 ] "premise: the read, two op stages and the audit"
              | other -> failtestf "premise: one committed run, got %A" other

              Expect.equal
                  (journal |> List.map (fun e -> e.Step, JournalPhase.tag e.Phase))
                  [ for step in 0..3 do
                        yield step, "attempted"
                        yield step, "completed"
                    yield Journal.InvocationStep, "completed" ]
                  "premise: every step attempted then answered, and the marker"
          }

          test "a crash inside an op: both runs end on it, leave the same attempt alone, and resume alike" {
              let outcomes, journal, _ =
                  agree
                      "crash"
                      (fun world -> world.DyingAt "footer")
                      [ once plainly readEditAudit
                        fun runner journal world ->
                            world.Heal()
                            ending (fun () -> runThrough runner journal world plainly readEditAudit) ]

              match outcomes with
              | [ Error _; Ok resumed ] ->
                  Expect.equal resumed.Indeterminate [ 2 ] "the op the process died inside is undecided"
                  Expect.equal resumed.Replayed [ 0; 1 ] "the read and the first op are served"
                  Expect.isFalse resumed.Outcome.Committed "an undecided op is not performed again"
              | other -> failtestf "premise: a run that dies and a resume, got %A" other

              Expect.equal
                  (journal
                   |> List.filter (fun e -> e.Step = 2)
                   |> List.map (fun e -> JournalPhase.tag e.Phase))
                  [ "attempted" ]
                  "the op's attempt stands alone"
          }

          test "a retryable refusal: recorded as retryable, and performed again by the resume" {
              let verifyThenAudit = stagesOf "verify-audit" [ relabelTitle ] [ "verify"; "audit" ]

              let outcomes, journal, counts =
                  agree
                      "retry"
                      (fun world -> world.Answering("verify", [ Error "busy" ]))
                      [ once retryBusy verifyThenAudit; once retryBusy verifyThenAudit ]

              match outcomes with
              | [ Ok first; Ok resumed ] ->
                  Expect.equal first.Retryable [ 1 ] "the verify refused retryably, so the run is resumable"
                  Expect.isFalse first.Outcome.Committed "and did not commit"
                  Expect.equal resumed.Retried [ 1 ] "the resume performs the verify again"
                  Expect.isTrue resumed.Outcome.Committed "and commits"
              | other -> failtestf "premise: a resumable run and its resume, got %A" other

              Expect.equal (Map.find "host:verify" counts) 2 "the verify was performed once per run"

              Expect.equal
                  (journal
                   |> List.filter (fun e -> e.Step = 1)
                   |> List.map (fun e -> JournalPhase.tag e.Phase))
                  [ "attempted"; "refused-retryable"; "attempted"; "completed" ]
                  "the refusal is recorded as retryable, then the retry's answer"
          }

          test "a standing condition that fell: the resume reads again and re-makes the plan" {
              let readThenAudit =
                  stagesOf "read-audit" [ Relabel("title", reading + "bundle") ] [ "audit" ]

              let outcomes, journal, counts =
                  agree
                      "standing"
                      (fun world -> world.RefusingOp("title", [ "busy" ]))
                      [ once standingBundle readThenAudit
                        fun runner journal world ->
                            world.Set("bundle", "v2")
                            ending (fun () -> runThrough runner journal world standingBundle readThenAudit) ]

              match outcomes with
              | [ Ok first; Ok resumed ] ->
                  Expect.equal first.Retryable [ 1 ] "premise: the op refused retryably, so the run is resumable"
                  Expect.equal resumed.Remade [ 0 ] "the read whose condition fell is read again"
                  Expect.isTrue resumed.Outcome.Committed "and the re-made plan commits"
                  Expect.equal (labelIn "title" resumed.Outcome.Store.Tree) (Some "v2") "on the new answer"
              | other -> failtestf "premise: a resumable run and its resume, got %A" other

              Expect.equal (Map.find "read:bundle" counts) 2 "the bundle was read twice, once per run"

              Expect.isTrue
                  (journal
                   |> List.exists (fun e -> e.Phase = JournalPhase.Checked("bundle-unmoved", false)))
                  "the fallen check is journaled"
          }

          test "a compensation: the exit releases the claim the plan act took" {
              let outcomes, _, counts =
                  agree
                      "compensation"
                      (fun world -> world.Answering("verify", [ Error "verify-red" ]))
                      [ once releasingClaim claimVerifyRelease ]

              match outcomes with
              | [ Ok outcome ] ->
                  Expect.isFalse outcome.Outcome.Committed "premise: the verify refused"
                  Expect.equal outcome.Compensated [ 4 ] "the release was performed past every planned step"
                  Expect.isEmpty outcome.Uncompensated "nothing is left owed"
              | other -> failtestf "premise: one halted run, got %A" other

              Expect.equal (Map.find "release" counts) 1 "the claim was released once"
          }

          test "a batch of reads: the same journal as the synchronous batch" {
              let outcomes, journal, counts =
                  agree
                      "batch"
                      ignore
                      [ once plainly (stagesOf "batch" [ Relabel("title", batching + "alpha,beta,gamma") ] [ "audit" ]) ]

              match outcomes with
              | [ Ok outcome ] ->
                  Expect.equal
                      (labelIn "title" outcome.Outcome.Store.Tree)
                      (Some "a,b,c")
                      "premise: the batch answered every read, in order"
              | other -> failtestf "premise: one committed run, got %A" other

              Expect.equal
                  (journal
                   |> List.filter (fun e -> e.Capability = Durable.EntryReadCapability)
                   |> List.map (fun e -> e.Step, JournalPhase.tag e.Phase))
                  [ for step in 0..2 do
                        yield step, "attempted"
                        yield step, "completed" ]
                  "each read at its own ordinal, attempted before answered"

              Expect.equal (Map.find "read:beta" counts) 1 "each read performed once"
          }

          test "the checked boundary: a breach performs nothing, under either runner" {
              let breached: Fuaran.Program.Bounded.Invariant<ToyExpr, ToyOp> list =
                  [ { Name = "never"
                      Condition = Fuaran.Program.Bounded.InvariantCondition.OverStore(Const(JBool false)) } ]

              let checkedRun (runner: Runner) =
                  let world = seed ()
                  let journal = freshJournal ()

                  let outcome, breaches =
                      match runner with
                      | Runner.Synchronous ->
                          Durable.runChecked
                              witness
                              breached
                              (DurableServices.create |> DurableServices.withJournal journal)
                              "inv"
                              (scenarioRegistry completing world)
                              (completing.Ops world.Op)
                              Fuaran.Compute.DataFrame.noResolve
                              "node"
                              readEditAudit
                              emptyStore
                      | Runner.Awaited ->
                          let awaiting = DurableAwait()
                          let seams = awaitedBy awaiting

                          Durable.runCheckedAsync
                              awaiting
                              (AsyncEffectJournal.ofSync journal)
                              (fun _ -> witness)
                              breached
                              DurableServices.create
                              "inv"
                              (scenarioRegistry seams world)
                              (seams.Ops world.Op)
                              Fuaran.Compute.DataFrame.noResolve
                              "node"
                              readEditAudit
                              emptyStore
                          |> Async.RunSynchronously

                  outcome, breaches, journal.Read "inv", world.Counts

              let syncOutcome, syncBreaches, syncJournal, syncCounts =
                  checkedRun Runner.Synchronous

              let outcome, breaches, journal, counts = checkedRun Runner.Awaited

              Expect.equal
                  (List.map (fun (b: Fuaran.Program.Bounded.InvariantBreach) -> b.Invariant) breaches)
                  [ "never" ]
                  "the breach is named"

              Expect.equal breaches syncBreaches "the same breach"
              Expect.equal (shapeOf (Ok outcome)) (shapeOf (Ok syncOutcome)) "the same outcome"
              Expect.equal journal syncJournal "the same journal"
              Expect.isEmpty counts "nothing outside was performed"
              Expect.equal counts syncCounts "under either runner"
          }

          test "a denial is delivered once, after the run, whatever the passes" {
              let denied = ResizeArray<ServerEffectDenial>()

              let runDenied (runner: Runner) =
                  denied.Clear()
                  let world = seed ()
                  let journal = freshJournal ()

                  // The claim's release is awaited on the exit the denial takes,
                  // so a pass after the denial suspends and the plan is replayed.
                  let handler =
                      stagesOf "denied" [ Relabel("title", acting + "claim") ] [ "unregistered" ]

                  let registry seams =
                      { scenarioRegistry seams world with
                          OnDenied = denied.Add }

                  match runner with
                  | Runner.Synchronous ->
                      Durable.runPlanning
                          (scenarioWitness completing world)
                          (DurableServices.create
                           |> DurableServices.withJournal journal
                           |> releasingClaim completing world)
                          "inv"
                          (registry completing)
                          (completing.Ops world.Op)
                          Fuaran.Compute.DataFrame.noResolve
                          "node"
                          handler
                          emptyStore
                  | Runner.Awaited ->
                      let awaiting = DurableAwait()
                      let seams = awaitedBy awaiting

                      Durable.runGuardedAsync
                          awaiting
                          (AsyncEffectJournal.ofSync journal)
                          (scenarioWitness seams world)
                          (DurableServices.create |> releasingClaim seams world)
                          "inv"
                          (registry seams)
                          (seams.Ops world.Op)
                          Fuaran.Compute.DataFrame.noResolve
                          "node"
                          handler
                          emptyStore
                      |> Async.RunSynchronously
                  |> ignore

                  List.ofSeq denied

              let synchronous = runDenied Runner.Synchronous
              Expect.equal synchronous.Length 1 "premise: the unregistered call is denied"
              Expect.equal (runDenied Runner.Awaited) synchronous "the same denials, each once"
          }

          test "an awaited seam reached outside an async run refuses rather than blocks" {
              let awaiting = DurableAwait()
              let read = awaiting.Read(fun () -> async { return Ok(JStr "never") })
              Expect.throwsT<System.InvalidOperationException> (read >> ignore) "no run holds the seam"
          }

          test "the async runner refuses a services journal, which it would bypass" {
              Expect.throwsT<System.ArgumentException>
                  (fun () ->
                      Durable.runGuardedAsync
                          (DurableAwait())
                          AsyncEffectJournal.none
                          (fun _ -> witness)
                          (DurableServices.create |> DurableServices.withJournal (freshJournal ()))
                          "inv"
                          (registryOf [])
                          OpPerformance.InMemory
                          Fuaran.Compute.DataFrame.noResolve
                          "node"
                          readEditAudit
                          emptyStore
                      |> Async.RunSynchronously
                      |> ignore)
                  "services.Journal must be Journal.none"
          }

          test "an attempt is on the journal before its act is awaited" {
              let journal = freshJournal ()
              let world = seed ()
              let awaiting = DurableAwait()
              let seen = ResizeArray<string list>()

              let audit =
                  awaiting.Perform(fun _ ->
                      async {
                          seen.Add(
                              journal.Read "inv"
                              |> List.filter (fun e -> e.Step = 3)
                              |> List.map (fun e -> JournalPhase.tag e.Phase)
                          )

                          return Ok(JStr "audited")
                      })

              let outcome =
                  Durable.runGuardedAsync
                      awaiting
                      (AsyncEffectJournal.ofSync journal)
                      (scenarioWitness (awaitedBy awaiting) world)
                      DurableServices.create
                      "inv"
                      (registryOf [ "audit", audit ])
                      ((awaitedBy awaiting).Ops world.Op)
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      readEditAudit
                      emptyStore
                  |> Async.RunSynchronously

              Expect.isTrue outcome.Outcome.Committed "premise: the run commits"
              Expect.equal (List.ofSeq seen) [ [ "attempted" ] ] "the audit's attempt was durable when it ran"
          }

          test "a cancellation ends the run where it stands, nothing compensated" {
              use cancel = new System.Threading.CancellationTokenSource()
              use entered = new System.Threading.ManualResetEventSlim(false)
              let journal = freshJournal ()
              let world = seed ()
              let awaiting = DurableAwait()
              let seams = awaitedBy awaiting

              let verify =
                  awaiting.Perform(fun _ ->
                      async {
                          entered.Set()
                          do! Async.Sleep System.Threading.Timeout.Infinite
                          return Ok(JStr "never")
                      })

              let running =
                  Durable.runGuardedTask
                      awaiting
                      (AsyncEffectJournal.ofSync journal)
                      (scenarioWitness seams world)
                      (DurableServices.create |> releasingClaim seams world)
                      "inv"
                      (registryOf [ "verify", verify; "release", seams.Perform world.Release ])
                      (seams.Ops world.Op)
                      Fuaran.Compute.DataFrame.noResolve
                      "node"
                      claimVerifyRelease
                      emptyStore
                      cancel.Token

              entered.Wait()
              cancel.Cancel()

              Expect.throwsT<System.AggregateException> (fun () -> running.Wait()) "the run ended on the cancellation"
              Expect.isTrue running.IsCanceled "as cancelled"
              Expect.equal (world.Count "release") 0 "nothing was given back"

              Expect.equal
                  (journal.Read "inv"
                   |> List.filter (fun e -> e.Step = 3)
                   |> List.map (fun e -> JournalPhase.tag e.Phase))
                  [ "attempted" ]
                  "the interrupted verify reads as attempted"
          } ]

[<Tests>]
let asyncRunnerTests = asyncParity
