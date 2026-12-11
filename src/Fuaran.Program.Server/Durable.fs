namespace Fuaran.Program.Server

open Fuaran.Program.Bounded

// ============================================================================
//  The DURABLE-EXECUTION interpreter — the second interpreter of the SAME
//  server-placement algebra.
//
//  The claim the whole vertical rests on is "one algebra, several placements".
//  A second INTERPRETER is the sharper form of the same claim, and it is sharper
//  precisely because it is easy to fake: two interpreters that share a
//  vocabulary and nothing else prove nothing at all. So this one does not fork
//  the fold, and it does not fork the handler either.
//
//  ── What is second, and what is shared ──────────────────────────────────────
//  Shared, and not copied: the bounded fold (a `Compute` stage is interpreted by
//  the same `BoundedActions` every placement runs), the closed effect vocabulary
//  (`ServerEffect`), the default-deny gate, the two-phase staging that decides
//  what a handler commits (D8), and the stage fold itself — `Handler.run`. This
//  file CALLS that fold rather than reproducing it, which is why the parity
//  claim beside it is structural rather than a coincidence two implementations
//  are asked to maintain.
//
//  Second, and genuinely different: what a host call MEANS the second time the
//  same invocation runs. Under the direct interpreter it means "call the
//  performer". Under this one it means "read the journal; call the performer
//  only if the journal has nothing to say" — which is the durable-execution
//  contract, and the whole of what this file adds.
//
//  ── The contract, named; no engine, named ───────────────────────────────────
//  Deterministic replay plus effect journaling. Re-running an invocation from
//  its entry state recomputes every step it took, and the steps a re-run cannot
//  recompute — the ones whose answer came from outside — are served from the
//  journal instead of being repeated. Nothing here names a product, a protocol
//  or a hosted service, and nothing should: a host may satisfy the port in
//  `Journal.fs` with a table, a log file, or somebody else's workflow engine,
//  and this interpreter cannot tell which.
//
//  ── Every arm that reaches outside is journaled ─────────────────────────────
//  D12 first put it as "only the host call", on D8's premise: a query reads, an
//  op edits an in-memory tree the caller may discard, and a patch and a
//  notification accumulate as values the caller performs after the handler
//  returns — none of them performed by the handler at all, so none of them can
//  be "performed twice" by a re-run; they are RECOMPUTED, deterministically,
//  from the entry state. That premise is still true of the reads and the
//  accumulating arms, and it is what makes the replay discipline worth having
//  rather than an extra ledger to keep. It stopped being true of `ApplyOps` the
//  moment D19 gave ops a registered performer: under `OpPerformance.Performed`
//  every edit of a committed plan is staged as a call of its own and performed
//  in the perform phase beside the host calls, and a performed op reaches
//  outside exactly as a host call does. So the premise is restated (D23): what
//  is journaled is every arm that REACHES OUTSIDE — the host call, and the op
//  stage where a performer is registered — and under `InMemory` nothing is
//  performed and nothing new is journaled. An op the witness views as a LOAD
//  (Phase 2829, D79) is never staged, so it takes no ordinal and no record: it
//  reached nothing, and a read of the world it makes is journaled as the entry
//  read below, under `ReadEntry`, never as an `ApplyOps` stage.
//
//  An op stage's entry is filed under `ApplyOps` with the op's content address
//  as its SUBJECT (`JournalEntry.Subject`): the capability says which arm ran
//  at an ordinal, the subject says which op, and the divergence check reads
//  both. The state handed beside the op is never the subject — it is the
//  planned state, recomputed on replay, not the thing performed. Its
//  `Completed` value is the performer's receipt, encoded (D43), and since
//  Phase 2224 (D68) its `Refused` record carries the PARTIAL receipt of a
//  stage that failed part-way, so a resume is served what the dead run wrote
//  whether the stage completed or not.
//
//  ── The plan's ENTRY READ is journaled too (Phase 2165, D39) ────────────────
//  "Recomputed, deterministically, from the entry state" has a premise of its
//  own: that the plan reads nothing but the entry state. A verb whose plan
//  reads the WORLD — a store its state witness's `Apply` consults before
//  deciding what to perform — breaks it the moment its own perform phase
//  moves what it read: killed after the op and re-entered, the re-plan reads
//  the moved world, plans differently, and reaches the journaled stages
//  never, or holding other calls. Phase 1905 (a staged query) and Phase 1991
//  (a store-bound `Each`'s extent) already journal two plan-phase reads at
//  their ordinals through this file's one wrapper; the entry read is the
//  third, for the read a domain performs inside its own witness: `runReading`
//  hands the witness an `EntryReader` bound to this run, the read is
//  journaled under `ReadEntry` with the read's name as its subject and the
//  value the host answered as its completed value, and a replay is SERVED
//  that value and consults the live world for none of it. A resumed plan
//  therefore observes what the dead run's entry saw — except from an answer
//  whose declared standing condition fell (Phase 2793) — so it stages the same
//  calls and the journaled stages are served; and a resume whose plan would
//  read something else at that ordinal is refused under
//  `durable-entry-read-diverged`, naming the read, before any stage.
//
//  ── A reported FINDING is journaled too (Phase 2195, D45) ──────────────────
//  A `Report` is not an act, so it could be recomputed from the entry state
//  as a notification is. It is journaled anyway, at its ordinal under
//  `Report` with the finding's content address as its subject and the
//  finding as its completed value, because the journal is the trace a host
//  derives an invocation's outcome from: `Durable.findings` reads an
//  invocation's findings off the journal ALONE, in program order, without
//  re-running anything and without a record kept beside the program. A
//  resume is SERVED the recorded finding, and one that would report a
//  different finding at that ordinal is the divergence the wrapper refuses.
//
//  ── A DERIVED VIEW is journaled as derived (Phase 2220, D47) ───────────────
//  A projection the plan computes from a value it holds — an index over the
//  relation it read — is neither a read nor an act. `runDeriving` hands the
//  witness a `DerivationRecorder` beside its entry reader: the run computes
//  each view once per input content, and the first computation is journaled
//  at its ordinal under `Derive`, the subject `<view>@<input key>`, the value
//  the derivation and never the view. A resume is served the record and
//  recomputes the view from the SERVED input; `Durable.derivations` reads the
//  run's derivations off the journal alone.
//
//  ── A plan-phase ACT is journaled as an act (Phase 2222, D63) ───────────────
//  A plan may also ACT without reading: wait between two peeks, or merge a
//  store before the entry read that depends on the merge. Such an act runs in
//  the plan phase, before any stage, so no rollback undoes it and a re-plan
//  would perform it again. `runPlanning` hands the witness a `PlanActor` with
//  its entry reader and derivation recorder: the act is journaled at its
//  ordinal under `PlanAct`, the subject the act's name, the value what the
//  act answered, and a resume is SERVED that answer and does not perform the
//  act. A resume whose plan would act differently at that ordinal is refused
//  under `durable-plan-act-diverged`, naming the act — never as a read that
//  diverged, because nothing was read.
//
//  ── A read that REFRESHES is journaled as a read (Phase 2579, D86) ─────────
//  Some reads are served from a source the read first brings up to date: a
//  `git fetch` that moves a remote-tracking ref before the read of what it
//  tracks, a cache fill before the read of its content. The refresh moves the
//  world and nothing a reader of the run observes, so it is not an effect; and
//  hidden inside a plain read, it is invisible. The plan declares it instead:
//  through the run's `RefreshingReader` (`PlanRecorders.Refresh`, or typed,
//  `Reads.Refreshing`) it names what the read refreshes, and the read is
//  journaled ONCE, at its ordinal, under `ReadRefreshed`, the refresh's target
//  beside the answer. A resume is served the answer and performs no refresh,
//  and a refresh that fails is the read's failure. `Durable.tally` counts a
//  run's reads, refreshes and effects apart, off the journal alone.
//
//  ── A refusal may be RETRYABLE (Phase 2792, D69) ────────────────────────────
//  A refusal is served on every later run, as an answer is — right for one the
//  step's own inputs decide, wrong for one whose cause lies outside the run and
//  can pass. The host classes a refusal when it is recorded
//  (`DurableServices.classingRetryable`, over the step's capability, subject
//  and reason) and the record carries the class (`RefusedRetryable`). A resume
//  of a run that has not completed performs such a step again at its ordinal,
//  one attempt per resume; a run that stops on one writes no invocation marker,
//  so it stays resumable and its outcome says so (`DurableOutcome.Retryable`).
//  A refusal that performed part of its effects is classed retryable only
//  where the step repeats freely, so a retry never duplicates an effect.
//
//  ── A served answer can STAND ON A CONDITION (Phase 2793, D70) ──────────────
//  Serving the dead run's answers is wrong where an answer was good only for
//  the world it was taken in: a merge onto a base that has since moved, a
//  verification of a tree that is no longer the one to push. The host declares
//  a named check beside the read's or act's name (`DurableServices.standingRead`
//  / `standingAct`), and a resume of a run that has not completed asks it of
//  the answer before serving it, journaling what it answered (`Checked`). An
//  answer that fell is performed again at its ordinal, and the check record
//  voids every later record it supersedes (`Journal.current`), so the plan is
//  re-made from there on the new answer — but only while nothing recorded
//  after it may have changed the world. Once a later effect has been performed
//  on the answer it is PINNED: it is served, unasked, and the run completes as
//  the dead one would have. A run that declares no condition replays exactly
//  as before.
//
//  ── A run gives back what it took, on every exit (Phase 2852, D87) ────────
//  A plan act may TAKE something the run must give back — a claim on a queue,
//  a hold, a reservation — and the step that gives it back is planned on the
//  run's own path. Once the act has answered, the plan declares a
//  COMPENSATION (`PlanRecorders.Compensate`): a compensator the host
//  registered by name (`DurableServices.compensating`), the argument it is
//  handed, and the step that discharges it. The declaration is journaled at
//  its ordinal under `Compensates`. Every exit of the run — a refusal, an
//  undecided step, an exception out of a performer, a resume refused —
//  performs each declaration it did not discharge, last declared first, once,
//  journaled under `Compensate` past every step the run recorded; a
//  compensation's refusal is recorded and the run's outcome is the halt's.
//  The declarations are read off the journal, so an exit performs what the
//  run declared whatever its own plan reached. A run all of whose
//  compensations have run is complete; one that has begun compensating
//  attempts nothing it planned again. A process that dies performs nothing:
//  what it held is the holder's own ageing to release.
//
//  The consequence a reader should carry away is the one the facets state: this
//  interpreter's exactly-once claim is about what IT performs — and, since
//  Phase 2165, about what its plan READ — with the one exception a host asks
//  for: an answer whose standing condition fell is performed again, once per
//  fall (Phase 2793). What a caller does with a returned
//  notification is the caller's own delivery posture, and the composition
//  joins the two.
//
//  ── The step ordinal is DERIVED from the fold, not declared ─────────────────
//  A journal entry is addressed by the ordinal of the performer invocation
//  within the invocation — zero for the first call the perform phase makes,
//  host call or op stage, one for the next. That is well defined because the
//  plan phase is deterministic: the same handler against the same entry store
//  stages the same calls in the same order, so a replay reaches ordinal *n*
//  holding the same call the recorded run held there.
//
//  "Well defined because the plan phase is deterministic" is a premise, and a
//  premise a `RunQuery` can break — its rows come from outside and may have
//  moved, so a `Compute` stage branching on them could stage a different call
//  list. That is why every entry records its CAPABILITY and every replay checks
//  it: a replay that finds a different capability at an ordinal REFUSES rather
//  than serving one call's answer to another. Divergence is a real hazard of
//  every replay-based engine; what is not acceptable is discovering it by

/// What one durable run did, beyond the handler outcome itself.
///
/// The outcome is carried WHOLE rather than flattened into this record, because
/// it is the direct interpreter's own value and must stay comparable to one: the
/// parity claim is `Handler.run ... = (Durable.run ...).Outcome`, and a
/// reshaped outcome would make that claim unstateable.
type DurableOutcome<'Node, 'Store, 'Op, 'Effect> =
    {
        /// The handler outcome — the same value, of the same type, the direct
        /// interpreter produces.
        Outcome: HandlerOutcome<'Node, 'Store, 'Op, 'Effect>
        /// Ordinals SERVED from the journal: the performer was not invoked.
        /// This list is the certification's subject — a replay whose every
        /// recorded ordinal appears here performed no duplicate effect.
        Replayed: int list
        /// Ordinals whose performer this run actually invoked.
        Invoked: int list
        /// Ordinals refused because the journal could not decide whether they
        /// had already run. Non-empty leaves the run RESUMABLE (Phase 2904,
        /// D76): no invocation marker is written, so its store keeps it, and a
        /// host that has learned what happened records it (`Journal.reconcile`)
        /// and resumes — unless the run's exit owed compensations and all of
        /// them ran (Phase 2852, D87, `Compensated`), which completes it.
        Indeterminate: int list
        /// Ordinals re-invoked under an explicit override of that refusal.
        Overrides: DurableOverrideRecord list
        /// Ordinals PERFORMED AGAIN because their latest record was a
        /// retryable refusal (Phase 2792, D69) — each also in `Invoked`.
        Retried: int list
        /// Ordinals a resume of this run will perform again (Phase 2792, D69):
        /// non-empty exactly when the run did not commit and recorded a
        /// retryable refusal. Then the run is RESUMABLE — no invocation marker
        /// was written, so its store keeps it — and this is how a host tells
        /// "resume later" from an uncommitted run that will never pass. A run
        /// that stopped on an undecided step is resumable on the same terms and
        /// says so in `Indeterminate` (Phase 2904, D76). A run whose exit owed
        /// compensations (Phase 2852, D87) names here only a compensation that
        /// refused retryably: no resume performs a step it planned again.
        Retryable: int list
        /// Ordinals PERFORMED AGAIN because the standing condition of the
        /// answer they had journaled fell on this resume (Phase 2793, D70) —
        /// each also in `Invoked`; every later ordinal was planned afresh.
        Remade: int list
        /// The COMPENSATIONS that succeeded (Phase 2852, D87; amended by Phase
        /// 3039, D95): the ordinals at which this run's exit performed, or was
        /// served, a declared compensation that completed (`Ok`), last declared
        /// first. Where every compensation the exit owed has succeeded, the run
        /// is complete: its invocation marker is written and no resume goes on
        /// with it, whatever its steps were. One that refused retryably, or was
        /// left undecided, is in `Retryable` or `Indeterminate` instead; one
        /// that refused permanently is preserved in `Uncompensated` so the run
        /// stays open and is never silently marked compensated.
        Compensated: int list
        /// The declared compensations this run's exit could NOT complete
        /// (Phase 2852, D87; amended by Phase 3039, D95): their names, where
        /// the host running it has registered no compensator under the name,
        /// the declaration record was malformed, or the compensator refused
        /// permanently. Non-empty leaves the run open rather than sealing it as
        /// complete.
        Uncompensated: string list
    }


/// The seams the durable interpreter adds to the direct one. Everything else it
/// needs — the gate, the performers, the data sources — it takes unchanged.
type DurableServices =
    {
        /// Where steps are recorded. Defaults to `Journal.none`, under which
        /// this interpreter degrades exactly to the direct one and the facets
        /// say so.
        Journal: EffectJournal
        /// What the host declares about its own performers. Read where the
        /// journal cannot decide a step, where a refusal that performed part of
        /// its effects is classed (Phase 2792, D69), and by the facet
        /// derivation.
        Performers: PerformerFacets
        /// Whether an INDETERMINATE step is re-invoked rather than refused.
        ///
        /// This is the one knob that decides which hazard the placement takes,
        /// and it cannot avoid both: re-invoking may duplicate, refusing may
        /// lose. It defaults to `false` for the reason every other default in
        /// this placement is closed — the permissive answer is the one a host
        /// should have to reach for. A replay of a run that has completed
        /// reaches no performer, so there it changes nothing (D93).
        ReinvokeIndeterminate: bool
        /// The host's clock (Phase 2260, D52): what a windowed limit is judged
        /// against. Read ONCE per invocation, at the first windowed decision,
        /// through the journal wrapper at its ordinal — so a replay is SERVED
        /// the reading the recorded run took and the live clock is never
        /// consulted again for that invocation (D39's discipline for a read of
        /// the world). The unit is the host's; a window and a dwell are
        /// declared in it. `None`, the default, judges no windowed clause: a
        /// capability declaring one is refused `limit-unjudgeable:no-clock`.
        Clock: (unit -> int64) option
        /// Which refusals are RETRYABLE (Phase 2792, D69): asked once, when a
        /// performer's refusal is recorded, with the step as the journal files
        /// it and the performer's reason; the answer is written into the
        /// record, so a resume reads the class and never asks again. The
        /// default classes nothing: every refusal is final and served on
        /// resume. A refusal that recorded a partial is retryable only where
        /// the step is declared `Idempotent`, whatever this answers.
        Retryable: StepRefusal -> bool
        /// The STANDING CONDITIONS on journaled plan-phase answers (Phase
        /// 2793, D70), keyed by the step's capability — `ReadEntry` or
        /// `PlanAct` — and its subject, the read's or the act's name; a
        /// refreshing read's is its read's (Phase 2579, D86). The default
        /// declares none, and every answer is served as recorded.
        Standing: Map<string * string, StandingCondition>
        /// The COMPENSATORS (Phase 2852, D87), by name: what gives back what
        /// a plan act took, performed by the run's exit where the plan
        /// declared one and did not reach its discharge. The default
        /// registers none, and a plan's declaration is refused.
        Compensators: Map<string, Compensator>
    }

module DurableServices =

    /// No journal, nothing declared, indeterminate steps refused.
    ///
    /// Deliberately a working configuration rather than an error: it is the
    /// durable interpreter with its durability switched off, it behaves exactly
    /// as the direct one, and `Durable.discipline` derives the direct one's
    /// facets for it. A host that wired nothing has promised nothing.
    let create: DurableServices =
        { Journal = Journal.none
          Performers = PerformerFacets.none
          ReinvokeIndeterminate = false
          Clock = None
          Retryable = fun _ -> false
          Standing = Map.empty
          Compensators = Map.empty }

    let withJournal (journal: EffectJournal) (services: DurableServices) : DurableServices =
        { services with Journal = journal }

    /// Run against a journal STORE (Phase 2589): the store's journal, keyed by
    /// the invocation id, so a run under `JournalStore.file` resumes after a
    /// process kill from what the dead run recorded. Closing the completed
    /// run is the host's act, once it holds the outcome, and so is releasing
    /// an incomplete one it will not go on with here (`JournalStore`, Phase
    /// 2853, D88). Under the file store the run's first read, the
    /// interpreter's first act, takes the process's hold on the run (Phase
    /// 2797, D72): a run another live process holds raises
    /// `JournalStoreRefusedException` (`JournalStore.RunHeld`) out of the run
    /// before anything is read, performed or recorded. A released run's
    /// resume reads it first, so it re-enters the run, and reads past the
    /// release.
    let withStore (store: JournalStore) (services: DurableServices) : DurableServices =
        withJournal store.Journal services

    /// Supply the host's clock (Phase 2260): the reading a windowed limit is
    /// judged against, in the host's own unit. Without one every windowed
    /// clause is refused rather than admitted.
    let withClock (clock: unit -> int64) (services: DurableServices) : DurableServices =
        { services with Clock = Some clock }

    /// Declare what repeating a registered performer does.
    let declaringPerformer (fn: string) (facet: IdempotencyFacet) (services: DurableServices) : DurableServices =
        { services with
            Performers = PerformerFacets.declare fn facet services.Performers }

    /// Declare what repeating the registered query evaluator does, where the
    /// host registered one it could not declare a pure read (Phase 1905, D34).
    let declaringQueryEvaluator (facet: IdempotencyFacet) (services: DurableServices) : DurableServices =
        { services with
            Performers = PerformerFacets.declareQueryEvaluator facet services.Performers }

    /// Declare what repeating the registered OP performer does (Phase 1980) —
    /// the declaration a domain whose op is a content-addressed write makes to
    /// reach exactly-once, and one whose op is a push cannot make without
    /// saying so.
    let declaringOpPerformer (facet: IdempotencyFacet) (services: DurableServices) : DurableServices =
        { services with
            Performers = PerformerFacets.declareOpPerformer facet services.Performers }

    /// Declare what repeating the registered OP performer does for ONE effect
    /// kind (Phase 2165, D39, F-FACET) — an argument name the op's reach
    /// declares — so a domain declares its writes idempotent and its push not,
    /// and the wrapper reads each op as the meet over the kinds it names.
    let declaringOpKind (kind: string) (facet: IdempotencyFacet) (services: DurableServices) : DurableServices =
        { services with
            Performers = PerformerFacets.declareOpKind kind facet services.Performers }

    /// Declare what repeating ONE plan-phase act does (Phase 2222, D63), by
    /// the act's name — read only when a process died inside that act, so the
    /// journal shows it attempted with no answer. An act the host may safely
    /// repeat (a wait, a merge of what is already merged) is declared
    /// `Idempotent` and its window closes by acting again; an undeclared one
    /// is refused as indeterminate.
    let declaringPlanAct (act: string) (facet: IdempotencyFacet) (services: DurableServices) : DurableServices =
        { services with
            Performers = PerformerFacets.declarePlanAct act facet services.Performers }

    /// Class the refusals `classify` answers `true` for as RETRYABLE (Phase
    /// 2792, D69): a resume performs such a step again rather than serving
    /// its refusal. Declarations accumulate — a refusal is retryable when any
    /// declared classifier says so — and the class is recorded with the
    /// refusal, so it is the classifier in force when the step REFUSED that
    /// decides. A refusal whose cause the step's own inputs decide stays
    /// unclassed: a resume would only refuse it again.
    let classingRetryable (classify: StepRefusal -> bool) (services: DurableServices) : DurableServices =
        let declared = services.Retryable

        { services with
            Retryable = fun refusal -> declared refusal || classify refusal }

    /// Declare that the plan's ENTRY READ of this name stands only while
    /// `condition` holds (Phase 2793, D70): a resume asks it of the recorded
    /// read before serving it, and reads the world again where it fell. A
    /// read of this name that REFRESHES (Phase 2579, D86) stands on the same
    /// condition, asked of its answer; where it fell, the read is made again,
    /// its refresh first.
    let standingRead (read: string) (condition: StandingCondition) (services: DurableServices) : DurableServices =
        { services with
            Standing = Map.add (EntryReader.Capability, read) condition services.Standing }

    /// Declare that the plan-phase ACT of this name stands only while
    /// `condition` holds (Phase 2793, D70): a resume asks it of the recorded
    /// answer before serving it, and performs the act again where it fell —
    /// while nothing recorded after it has changed the world.
    let standingAct (act: string) (condition: StandingCondition) (services: DurableServices) : DurableServices =
        { services with
            Standing = Map.add (PlanActor.Capability, act) condition services.Standing }

    /// Register the COMPENSATOR of this name (Phase 2852, D87): what a plan's
    /// declaration of it gives back, handed the declaration's argument, and
    /// what repeating it does. Only a plan declares that a run owes it, after
    /// the act that took something has answered; the registry says how to
    /// give back, never that a run owes it.
    let compensating
        (name: string)
        (idempotency: IdempotencyFacet)
        (perform: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>)
        (services: DurableServices)
        : DurableServices =
        { services with
            Compensators =
                Map.add
                    name
                    { Idempotency = idempotency
                      Perform = perform }
                    services.Compensators }

    /// **The named opt-in.** Re-invoke a step the journal cannot decide, taking
    /// the duplicate hazard rather than the loss. Naming it is the
    /// configuration, and it is what the override record attaches to. It
    /// re-invokes nothing on a replay of a run that has completed (D93).
    let acceptingIndeterminateReplay (services: DurableServices) : DurableServices =
        { services with
            ReinvokeIndeterminate = true }

/// **The awaited seams of an async durable run** (Phase 3089, D101): one per
/// run, handed to `Durable.runGuardedAsync` and used to build the run's seams.
///
/// Each member turns a host's AWAITED act into the synchronous seam the
/// durable interpreter already takes — a host function, an op performance, an
/// entry read or a plan act, a refresh, a standing condition, a compensator —
/// so the registry, the witness and the services are built exactly as for the
/// synchronous runner, with every combinator that composes onto them. Reached
/// inside a pass of the async runner, such a seam answers what its act
/// answered when the runner holds it, and otherwise SUSPENDS the pass: the
/// runner appends what the pass recorded, awaits the act on no blocked
/// thread, and replays the pass with the answer held. Reached anywhere else —
/// under the synchronous runner, or after the run — it refuses with an
/// `InvalidOperationException`, because the only alternative is to block.
[<Sealed>]
type DurableAwait() =
    let mutable run: DurableReplay.ReplaySession option = None

    member internal _.Bind(session: DurableReplay.ReplaySession) =
        match run with
        | Some _ -> invalidOp "this DurableAwait serves a run in progress: one DurableAwait serves one run at a time"
        | None -> run <- Some session

    member internal _.Unbind() = run <- None

    /// The awaited act's answer inside the run's current step, or the pass's
    /// suspension until the runner holds it.
    member _.Await(work: unit -> Async<'T>) : 'T =
        match run with
        | Some session -> session.Await work
        | None ->
            invalidOp
                "an awaited seam was reached outside an async durable run: only Durable.runGuardedAsync and its forms answer it"

    /// A host function, or a compensator's performance
    /// (`DurableServices.compensating`), whose answer is awaited.
    member this.Perform
        (performer: Fuaran.Core.JVal -> Async<Result<Fuaran.Core.JVal, string>>)
        : Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string> =
        fun args -> this.Await(fun () -> performer args)

    /// A plan-phase read or act whose answer is awaited — handed to the run's
    /// recorders (`PlanRecorders.Read`, `Act`, `Refresh`, `ReadMany`) or to
    /// `Reads`, as the synchronous live read would be.
    member this.Read(read: unit -> Async<Result<'T, string>>) : unit -> Result<'T, string> = fun () -> this.Await read

    /// A refresh whose performance is awaited.
    member this.Refresh(target: string, perform: unit -> Async<Result<unit, string>>) : Refresh =
        { Target = target
          Perform = fun () -> this.Await perform }

    /// A standing condition whose check is awaited.
    member this.Condition(name: string, stands: Fuaran.Core.JVal -> Async<bool>) : StandingCondition =
        { Name = name
          Stands = fun recorded -> this.Await(fun () -> stands recorded) }

    /// An op performance whose performer is awaited.
    member this.Performed
        (perform: OpPrefix<'Node> -> 'Node -> 'Op -> Async<Result<OpReceipt, OpFailure>>)
        : OpPerformance<'Node, 'Op> =
        OpPerformance.Performed(fun prefix state op -> this.Await(fun () -> perform prefix state op))

module Durable =

    /// The discipline these services amount to — the value the facet derivation
    /// reads.
    ///
    /// The journal's own restart claim is carried through rather than assumed:
    /// a journal that dies with the process records nothing across the failure
    /// the guarantee is about.
    let discipline (services: DurableServices) : PlacementDiscipline =
        PlacementDiscipline.DeterministicReplay
            { JournalSurvivesRestart = services.Journal.SurvivesRestart
              ReinvokeIndeterminate = services.ReinvokeIndeterminate }

    /// The journal SUBJECT of a performed op (Phase 1980): the content address
    /// of the op's canonical form, read off the state axis's codec (K6) — the
    /// same shape, for the same reason, as the tree hash a signed envelope
    /// binds. Never the state handed beside the op: that is the planned state,
    /// recomputed on replay, and not the thing performed.
    let opSubject (state: StateWitness<'Node, 'Op>) (op: 'Op) : string =
        ProgramWire.ContentAddressPrefix
        + Fuaran.Core.Hash.sha256Hex (state.Stream.Encode op)

    /// The capability a performed op stage is journaled under — the arm's own,
    /// one entry per op, in the ordinal sequence the host calls share.
    [<Literal>]
    let OpStageCapability = "ApplyOps"

    /// The capability a staged query's journal entries carry (Phase 1905):
    /// the arm's own name, as an op stage's is.
    [<Literal>]
    let QueryStageCapability = "RunQuery"

    /// The capability a plan's entry read is journaled under (Phase 2165,
    /// D39) — `EntryReader.Capability`, restated beside the other two.
    [<Literal>]
    let EntryReadCapability = EntryReader.Capability

    /// The capability a refreshing read is journaled under (Phase 2579, D86)
    /// — `RefreshingReader.Capability`, restated beside the others.
    [<Literal>]
    let RefreshReadCapability = RefreshingReader.Capability

    /// The capability a reported finding is journaled under (Phase 2195,
    /// D45) — `FindingRecorder.Capability`, the arm's own name.
    [<Literal>]
    let FindingCapability = FindingRecorder.Capability

    /// The capability a derivation is journaled under (Phase 2220, D47) —
    /// `DerivationRecorder.Capability`, restated beside the others.
    [<Literal>]
    let DeriveCapability = DerivationRecorder.Capability

    /// The capability a plan-phase act is journaled under (Phase 2222, D63)
    /// — `PlanActor.Capability`, restated beside the others.
    [<Literal>]
    let PlanActCapability = PlanActor.Capability

    /// The capability the host clock's reading is journaled under (Phase
    /// 2260, D52): once per invocation, at the first windowed decision, no
    /// subject, the recorded value the reading as decimal text.
    [<Literal>]
    let ClockCapability = "ReadClock"

    /// The capability a windowed-limit decision is journaled under (Phase
    /// 2260, D52): the subject the capability decided, the recorded value the
    /// counter an admission leaves — or the refusal's own token as a `Refused`
    /// record, so a replay serves the refusal as it serves any other.
    [<Literal>]
    let LimitCapability = "Limit"

    /// The capability a compensation's DECLARATION is journaled under (Phase
    /// 2852, D87) — `CompensationRecorder.Capability`, restated beside the
    /// others.
    [<Literal>]
    let DeclareCompensationCapability = CompensationRecorder.Capability

    /// The capability a PERFORMED compensation is journaled under (Phase
    /// 2852, D87) — `CompensationRecorder.PerformedCapability`.
    [<Literal>]
    let CompensateCapability = CompensationRecorder.PerformedCapability

    /// The discharge of a compensation by a performed OP stage (Phase 2852,
    /// D87): the op's stage, addressed by its content address.
    let opDischarge (state: StateWitness<'Node, 'Op>) (op: 'Op) : Discharge =
        { Capability = OpStageCapability
          Subject = Some(opSubject state op) }


    /// The completed records one capability left in an invocation's journal,
    /// in ordinal order, each through `decode` — delegated to O(E) `DurableReplay`.
    let private completedRecords
        (capability: string)
        (decode: Fuaran.Core.JVal -> Result<'T, string>)
        (journal: EffectJournal)
        (invocation: string)
        : Result<'T list, string> =
        DurableReplay.completedRecords capability decode journal invocation

    /// **The findings an invocation reported, read off its journal ALONE**
    /// (Phase 2195, D45): every completed `Report` step, in ordinal order,
    /// which is program order — so a host derives the invocation's outcome
    /// from the trace, with nothing re-run and no record kept beside the
    /// program. A report step whose record is not a finding is refused with
    /// `Finding.Malformed`; a report the journal shows attempted with no
    /// recorded result names nothing and contributes nothing, because a
    /// finding is recorded in the same step it is attempted and a step that
    /// never completed reported nothing.
    let findings (journal: EffectJournal) (invocation: string) : Result<Finding list, string> =
        completedRecords FindingCapability Finding.decode journal invocation

    /// **The derivations an invocation made, read off its journal ALONE**
    /// (Phase 2220, D47): every completed `Derive` step, in ordinal order —
    /// so a replay, or anyone reading the trace, sees a derived view AS
    /// derived, keyed by its input, and never as a read. A derive step whose
    /// record is not a derivation is refused with `Derivation.Malformed`.
    let derivations (journal: EffectJournal) (invocation: string) : Result<Derivation list, string> =
        completedRecords DeriveCapability Derivation.decode journal invocation

    /// **What an invocation did, counted off its journal ALONE** (Phase 2579,
    /// D86): its reads, the refreshes among them, and its effects, each a
    /// count of performances (`RunTally`). Read after the run, across a kill
    /// and a resume alike, as `findings` is.
    let tally (journal: EffectJournal) (invocation: string) : RunTally =
        let performed =
            journal.Read invocation
            |> List.choose (fun entry ->
                match entry.Phase with
                | JournalPhase.Attempted -> Some entry.Capability
                | _ -> None)

        let count (holds: string -> bool) =
            performed |> List.filter holds |> List.length

        { Reads =
            count (fun capability ->
                capability = EntryReadCapability
                || capability = RefreshReadCapability
                || capability = ExtentReader.Capability
                || capability = ClockCapability)
          Refreshes = count (fun capability -> capability = RefreshReadCapability)
          Effects =
            count (fun capability ->
                capability.StartsWith("host:", System.StringComparison.Ordinal)
                || capability = OpStageCapability
                || capability = QueryStageCapability
                || capability = PlanActCapability
                || capability = CompensateCapability) }

    /// The EFFECT KINDS an op names (Phase 2165, D39): the argument names its
    /// reach declares, Program's own `destination` argument aside, distinct
    /// and in declaration order — what `PerformerFacets.opFacetOf` is keyed
    /// by.
    let opKinds (state: StateWitness<'Node, 'Op>) (op: 'Op) : string list =
        ServerArgumentPolicy.reachOfOp state op
        |> List.map fst
        |> List.filter (fun name -> name <> ServerArgumentPolicy.DestinationArgument)
        |> List.distinct

    /// **Run one handler under deterministic replay, performing its ops as the
    /// placement declares.**
    ///
    /// The plan phase, the gate, the staging and the rollback are
    /// `Handler.runWith`'s — unchanged, and reached through the same call every
    /// other caller makes. What this function supplies is a registry whose
    /// performers consult the journal first and, under a registered op
    /// performer, an op performer that does the same — which is the entire
    /// difference between the two interpreters and is exactly where it should
    /// be: at every arm that commits outside. Both go through ONE wrapper and
    /// one cursor, so an op stage and a host call take their ordinals from the
    /// same sequence, in perform order.
    ///
    /// `invocation` identifies the run whose journal is being read and written.
    /// Two runs sharing an id are the SAME invocation — one crashed and one
    /// resuming it. Two runs with different ids are different invocations and
    /// share nothing, which is what a caller wants for two clicks of the same
    /// button.
    ///
    /// `opRefusal` is the operator controls' half (Phase 1983): asked for an
    /// op stage the journal has NOT served, immediately before it would be
    /// attempted, and a `Some reason` refuses the stage with that reason
    /// without an `Attempted` record and without invoking the performer. A
    /// served stage never asks it — the journal's answer stands — so a resumed
    /// run serves its recorded prefix and refuses the first stage it did not
    /// record. `runWith` passes the refusal that never refuses.
    ///
    /// `witnessOf` builds the witness over this run's ENTRY READER (Phase
    /// 2165, D39): a witness that reads the world in its plan phase closes
    /// over the reader it is handed, so the read is journaled at its ordinal
    /// and served on replay; a witness that reads nothing ignores it, which is
    /// what `runWith` passes. It is handed this run's DERIVATION RECORDER
    /// too (Phase 2220, D47), for the derived views its plan consults, and
    /// its PLAN ACTOR (Phase 2222, D63), for the acts its plan performs, and
    /// its REFRESHING READER (Phase 2579, D86), for the reads that refresh
    /// what they read first — together the run's `PlanRecorders`.
    ///
    /// `boundary` is asked at the handler's phase boundary (Phase 2970, D90),
    /// over the witness this run built and the planned store: its breaches
    /// halt the plan there, so the run performs nothing and rolls back, and
    /// they are returned beside the outcome. `runGuarded` asks nothing.
    ///
    /// The run is one PASS over `session` (Phase 3089, D101): the synchronous
    /// runner makes one, over a session of its own (`runGuardedAt`); the async
    /// runner makes as many as its awaited seams suspend, over one stepwise
    /// session, and every pass is this function.
    let private runGuardedIn
        (session: DurableReplay.ReplaySession)
        (boundary: ProgramWitness<'Node, 'Op, 'Walk, 'Position> -> ServerStore<'Node, 'Store> -> InvariantBreach list)
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (opRefusal: unit -> string option)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        let wrapAtWith = session.WrapAtWith
        let wrapAt = session.WrapAt

        let wrap (fn: string) (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>) =
            wrapAt ("host:" + fn) None (PerformerFacets.facetOf fn services.Performers) (fun () -> None) performer

        // A STAGED query evaluator (Phase 1905, D34) through the same wrapper:
        // its answer is the step's recorded value — the table in the column
        // codec's canonical form — taken at its ordinal in perform order, like
        // a host call's. A pure read is not staged, is recomputed on replay as
        // the in-memory fold is, and `QueryEvaluator.through` leaves it as is.
        let journalQuery (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>) =
            wrapAt
                QueryStageCapability
                None
                (PerformerFacets.queryEvaluatorFacet services.Performers)
                (fun () -> None)
                performer
                (Fuaran.Core.JObj [])

        // A store-bound collection's EXTENT READ (Phase 1991, D36) through
        // the same wrapper: journaled at its ordinal under `ReadExtent`, the
        // subject the collection's name (or the binding keys a compute
        // stage's source reads), the recorded value the extent as a list —
        // so a replay is SERVED the extent the recorded run read and the live
        // state is not consulted, which is the operator's third condition. A
        // read is idempotent by its own shape, so an indeterminate window
        // over it closes by re-reading, with no override to record. A
        // recomputation that reaches another collection at this ordinal is
        // the divergence the wrapper already refuses.
        let journalExtent (subject: string) (read: unit -> Result<Fuaran.Core.JVal list, string>) =
            wrapAt
                ExtentReader.Capability
                (Some subject)
                IdempotencyFacet.Idempotent
                (fun () -> None)
                (fun _ -> read () |> Result.map Fuaran.Core.JArr)
                (Fuaran.Core.JObj [])
            |> Result.bind (fun recorded ->
                match recorded with
                | Fuaran.Core.JArr extent -> Ok extent
                | _ -> Error "the journal's recorded extent is not a list")

        // The plan's ENTRY READ (Phase 2165, D39) through the same wrapper:
        // journaled at its ordinal under `ReadEntry`, the subject the read's
        // name, the recorded value what the host answered — so a replay is
        // SERVED what the recorded run's entry saw and the live world is not
        // consulted, which is what lets a resumed plan stage the same calls
        // the dead run staged. A read is idempotent by its own shape, so an
        // indeterminate window over it closes by re-reading: nothing has been
        // performed yet at a plan-phase ordinal, so the re-read is a first
        // read. A recomputation that reads another subject here, or reaches a
        // stage where the record holds a read, is the divergence the wrapper
        // refuses, naming the read.
        let journalEntry: EntryReader =
            fun subject read ->
                wrapAt
                    EntryReadCapability
                    (Some subject)
                    IdempotencyFacet.Idempotent
                    (fun () -> None)
                    (fun _ -> read ())
                    (Fuaran.Core.JObj [])

        // A BATCH of entry reads (Phase 3072, D100): the reads the wrapper would
        // perform at the next ordinals are read first, up to the degree at
        // once, and every read of the batch is then handed to the entry reader
        // above in declared order, so each is journaled at its ordinal exactly
        // as a read on its own is. A read the journal holds is served and never
        // read. The batch's records are appended together, in that order.
        let journalEntries: EntryBatchReader =
            fun maxDegree reads ->
                session.Batched(fun () ->
                    EntryBatchReader.aheadWith
                        session.Fetch
                        (session.PerformsAhead EntryReadCapability IdempotencyFacet.Idempotent)
                        journalEntry
                        maxDegree
                        reads)

        // A REFRESHING read (Phase 2579, D86) through the same wrapper, as an
        // entry read of its own kind: journaled ONCE at its ordinal under
        // `ReadRefreshed`, the subject the read's name, the recorded value the
        // refresh's target beside what the host answered (`RefreshRecord`).
        // The refresh is performed inside the journaled performance, before
        // the read, so a replay SERVED the answer performs no refresh: the
        // journaled answer stands. A refresh that fails is the read's
        // failure, recorded as the read's refusal. Repeating it is harmless
        // by its shape — a refresh moves the cache to the present, which is
        // what a first refresh does — so an indeterminate window closes by
        // refreshing and reading again. A resume that would refresh another
        // target for the same read is the divergence, naming the read.
        let journalRefreshing: RefreshingReader =
            fun subject refresh read ->
                wrapAt
                    RefreshReadCapability
                    (Some subject)
                    IdempotencyFacet.Idempotent
                    (fun () -> None)
                    (fun _ ->
                        refresh.Perform()
                        |> Result.bind read
                        |> Result.map (RefreshRecord.encode refresh.Target))
                    (Fuaran.Core.JObj [])
                |> Result.bind RefreshRecord.decode
                |> Result.bind (fun (target, answer) ->
                    if target = refresh.Target then
                        Ok answer
                    else
                        Error(DurableCode.entryReadDiverged subject))

        // A reported FINDING (Phase 2195, D45) through the same wrapper:
        // journaled at its ordinal under `Report`, the subject the finding's
        // content address, the recorded value the finding — so the journal
        // is the trace `findings` reads the outcome from, and a replay is
        // SERVED the finding the recorded run reported. Recording repeats
        // freely, so an indeterminate window over it closes by recording
        // again. A recomputation that reports another finding here is the
        // divergence the wrapper already refuses.
        let journalFinding: FindingRecorder =
            fun finding ->
                wrapAt
                    FindingCapability
                    (Some(Finding.subject finding))
                    IdempotencyFacet.Idempotent
                    (fun () -> None)
                    (fun _ -> Ok(Finding.encode finding))
                    (Fuaran.Core.JObj [])
                |> Result.bind Finding.decode

        // A DERIVATION (Phase 2220, D47) through the same wrapper: journaled
        // at its ordinal under `Derive`, the subject `<view>@<input key>`, the
        // recorded value the derivation itself — never the derived value,
        // which is recomputed from the served input on a resume, as a typed
        // read's decode is (D41). Recording repeats freely, so an
        // indeterminate window over it closes by recording again. A
        // recomputation that derives another view, or over another input,
        // here is the divergence the wrapper already refuses.
        let journalDerivation: DerivationRecorder =
            fun derivation ->
                wrapAt
                    DeriveCapability
                    (Some(Derivation.subject derivation))
                    IdempotencyFacet.Idempotent
                    (fun () -> None)
                    (fun _ -> Ok(Derivation.encode derivation))
                    (Fuaran.Core.JObj [])
                |> Result.bind Derivation.decode

        // A plan-phase ACT (Phase 2222, D63) through the same wrapper:
        // journaled at its ordinal under `PlanAct`, the subject the act's
        // name, the recorded value what the act answered — so a replay is
        // SERVED the answer and the act is not performed again, which is the
        // whole of its replay safety: an act runs in the plan phase, outside
        // the staging a rollback undoes. Unlike a read, repeating an act is
        // not safe by its shape, so an indeterminate window over one closes
        // by the facet the host declared for THAT act (`declaringPlanAct`),
        // `NonIdempotent` where it said nothing. A recomputation that would
        // perform another act here, or reach a read or a stage where the
        // record holds an act, is the divergence the wrapper refuses, naming
        // the act.
        let journalAct: PlanActor =
            fun subject act ->
                wrapAt
                    PlanActCapability
                    (Some subject)
                    (PerformerFacets.planActFacet subject services.Performers)
                    (fun () -> None)
                    (fun _ -> act ())
                    (Fuaran.Core.JObj [])

        // A compensation's DECLARATION (Phase 2852, D87) through the same
        // wrapper: journaled at its ordinal under `Compensates`, the subject
        // the compensator's name, the recorded value the argument and the
        // discharge — Program's own record, which reaches nothing, so an
        // indeterminate window over it closes by recording again. It is
        // refused, before anything is recorded, where the host registered no
        // compensator of that name; a resume that would declare it with
        // another argument or discharge is the divergence the wrapper names.
        let journalCompensation: CompensationRecorder =
            fun compensation ->
                if not (Map.containsKey compensation.Name services.Compensators) then
                    Error(CompensationRecorder.Unregistered + ":" + compensation.Name)
                else
                    session.Declaring <- true
                    let record = CompensationRecord.encode compensation

                    wrapAt
                        DeclareCompensationCapability
                        (Some compensation.Name)
                        IdempotencyFacet.Idempotent
                        (fun () -> None)
                        (fun _ -> Ok record)
                        (Fuaran.Core.JObj [])
                    |> Result.bind (fun served ->
                        if served = record then
                            Ok()
                        else
                            Error DurableCode.ReplayDivergence)

        let witness =
            witnessOf
                { Read = journalEntry
                  Derive = journalDerivation
                  Act = journalAct
                  Refresh = journalRefreshing
                  Compensate = journalCompensation
                  ReadMany = journalEntries }

        // The WINDOWED limits (Phase 2260, D52) through the same wrapper,
        // twice over. The host CLOCK is read once per invocation, at the
        // first windowed decision, journaled under `ReadClock` at its
        // ordinal with no subject — so a replay is SERVED the reading the
        // recorded run took and the live clock is not consulted (D39's
        // discipline for a read of the world). Then each DECISION is
        // journaled under `Limit`, the subject the capability, the recorded
        // value the counter an admission leaves or the refusal's own token —
        // so a replay reproduces every decision from the journal and
        // recomputes none, and a host reads admissions and refusals off it.
        // The counters are read off the ENTRY store, under the host-reserved
        // prefix the state witness declares (K5: no program can write
        // there), tallied through the invocation, and written back after the
        // run — committed or not, because an admission the gate let through
        // is spent whatever the handler did with it afterwards.
        let channel =
            (witness.Dispatch :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>).Fold

        let mutable clockReading: Result<int64, ServerConstraintDefect> option = None
        let mutable counters: Map<string, WindowCounter> = Map.empty

        let readClock () : Result<int64, ServerConstraintDefect> =
            match clockReading with
            | Some reading -> reading
            | None ->
                let reading =
                    match services.Clock with
                    | None -> Error(ServerConstraintDefect.Unjudgeable "no-clock")
                    | Some clock ->
                        match
                            wrapAt
                                ClockCapability
                                None
                                IdempotencyFacet.Idempotent
                                (fun () -> None)
                                (fun _ -> Ok(Fuaran.Core.JStr(string (clock ()))))
                                (Fuaran.Core.JObj [])
                        with
                        | Ok(Fuaran.Core.JStr text) ->
                            match ArgumentPolicy.integerOf text with
                            | Some now -> Ok now
                            | None -> Error(ServerConstraintDefect.Unjudgeable "clock-malformed")
                        | Ok _ -> Error(ServerConstraintDefect.Unjudgeable "clock-malformed")
                        | Error code -> Error(ServerConstraintDefect.Recorded code)

                clockReading <- Some reading
                reading

        let journalLimit: WindowedLimiter =
            fun capability limit quantity ->
                match channel with
                | None -> Error(ServerConstraintDefect.Unjudgeable "no-store")
                | Some fold ->
                    readClock ()
                    |> Result.bind (fun now ->
                        let key = WindowCounter.key fold.Store.ReservedPrefix capability

                        let entry =
                            match Map.tryFind capability counters with
                            | Some counter -> Ok counter
                            | None ->
                                match fold.Store.Read key store.Bindings with
                                | None -> Ok WindowCounter.fresh
                                | Some held ->
                                    WindowCounter.decode held |> Result.mapError ServerConstraintDefect.Unjudgeable

                        entry
                        |> Result.bind (fun counter ->
                            match
                                wrapAt
                                    LimitCapability
                                    (Some capability)
                                    IdempotencyFacet.Idempotent
                                    (fun () -> None)
                                    (fun _ ->
                                        match WindowedLimits.decide limit now quantity counter with
                                        | WindowDecision.Admitted next -> Ok(WindowCounter.encode next)
                                        | WindowDecision.Refused defect -> Error(ArgumentPolicy.describe defect))
                                    (Fuaran.Core.JObj [])
                            with
                            | Ok served ->
                                WindowCounter.decode served
                                |> Result.mapError ServerConstraintDefect.Unjudgeable
                                |> Result.map (fun next -> counters <- Map.add capability next counters)
                            | Error token -> Error(ServerConstraintDefect.Recorded token)))


        let journalling =
            { registry with
                HostFunctions = registry.HostFunctions |> Map.map wrap
                QueryEvaluator = registry.QueryEvaluator |> Option.map (QueryEvaluator.through journalQuery)
                ReadExtent = journalExtent
                RecordFinding = journalFinding
                Limiter = journalLimit }

        // The op performer, through the same wrapper. The plan phase stages
        // `fun _ -> perform state op` per edit (`Handler.stagedOp`), so this
        // closure runs in the perform phase, at its ordinal, exactly as a host
        // call's does; the inert argument is the honest spelling of "an op
        // takes no payload", as the staged call's is, and the answer is the
        // performer's RECEIPT (Phase 1981), which is what the journal records
        // as the step's completed value. `perform` here is the performer AS
        // REGISTERED — the contract `performedChecked` composed is inside it —
        // so a receipt the contract rejects reaches this wrapper as the
        // refusal `return-contract:<name>` and is journaled as `Refused`, never
        // as a completed performance; a replay serves that refusal as it
        // serves any other final one — or performs the stage again, where the
        // host classed it retryable (Phase 2792, D69).
        // What repeating THIS op does (Phase 2165, D39, F-FACET): the meet over
        // the effect kinds its reach names, under the per-kind declarations,
        // falling back to the whole-performer one — read per op, so a crash
        // inside a content-addressed write closes its window by re-invoking
        // while one inside a push is refused, in one vocabulary. The prefix
        // (F-RECEIPTS) rides through the wrapper untouched: it is the handler's
        // perform fold's, and a served stage's recorded receipt joins it there.
        // The receipt is TYPED (Phase 2197, D43): journaled as its encoding
        // with the stage's ordinal, capability and op subject, and decoded
        // whether it was just performed or served, so a resumed run's stages
        // answer the dead run's receipts — writes and digests — without
        // re-performing. A served value that is not an encoded receipt (a
        // journal written before receipts were typed) is refused as
        // `op-receipt-malformed`, never read as a receipt with no writes.
        // A stage that FAILS PART-WAY (Phase 2224, D68) is journaled as
        // `Refused` with its partial receipt encoded beside the reason — where
        // it performed anything; a failure that performed nothing records no
        // partial — and a resume is served the refusal WITH the partial, so
        // the resumed outcome's `Receipts` name the dead run's partial writes
        // exactly as a fresh run's would. A served partial that is not an
        // encoded receipt is refused as `op-receipt-malformed` in the reason's
        // place: the stage was refused either way, and the defect in the
        // journal is what an operator has to act on. The partial is written
        // AFTER the performer returned, so a death inside the stage leaves
        // `Attempted` alone and stays indeterminate (D23): a partial known
        // only to the dead process is not a partial the journal can serve.
        let performing =
            match performance with
            | OpPerformance.InMemory -> OpPerformance.InMemory
            | OpPerformance.Performed perform ->
                OpPerformance.Performed(fun prefix state op ->
                    let encodedPartial (failure: OpFailure) =
                        failure.Reason,
                        (if failure.Performed = OpReceipt.none then
                             None
                         else
                             Some(OpReceipt.encode failure.Performed))

                    match
                        wrapAtWith
                            OpStageCapability
                            (Some(opSubject witness.State op))
                            (PerformerFacets.opFacetOf (opKinds witness.State op) services.Performers)
                            opRefusal
                            (fun _ ->
                                perform prefix state op
                                |> Result.map OpReceipt.encode
                                |> Result.mapError encodedPartial)
                            (Fuaran.Core.JObj [])
                    with
                    | Ok value -> OpReceipt.decode value |> OpFailure.lift
                    | Error(reason, None) -> Error(OpFailure.plain reason)
                    | Error(reason, Some partial) ->
                        match OpReceipt.decode partial with
                        | Ok performed -> Error(OpFailure.partial reason performed)
                        | Error malformed -> Error(OpFailure.plain malformed))


        // A run that holds no declaration, recorded before or made by this
        // run, owes nothing, and its exit reads nothing more.
        let compensateOnExit () : int =
            session.Exiting <- true

            if session.Declaring then
                DurableCompensation.compensateOwed services.Journal invocation services.Compensators session
            else
                0

        // The invocation marker (see below), written once, by the run that
        // completes the invocation.
        let mark (committed: bool) =
            session.Append(
                Journal.InvocationStep,
                Journal.InvocationCapability,
                None,
                JournalPhase.Completed(Fuaran.Core.JStr(if committed then "committed" else "uncommitted"))
            )

        // An EXCEPTION out of the run is an exit too (Phase 2852, D87): the
        // compensations owed are performed, the run is marked complete where
        // all of them have run, and the exception goes on. A process that
        // dies performs nothing — a compensation is attempted before it is
        // performed, and nothing a dead process attempts lands — which is the
        // line between the two.
        let outcome, breaches =
            try
                let outcome, _, breaches =
                    Handler.runPlannedAt (boundary witness) witness journalling performing resolve nodeId handler store

                outcome, breaches
            with
            | :? DurableReplay.DurableSuspension -> reraise ()
            | _ ->
                let owed = compensateOnExit ()

                if owed > 0 && session.Compensated.Count = owed && not session.Complete then
                    mark false

                reraise ()

        let owed = compensateOnExit ()

        // The counters an admission moved, written back under the reserved
        // prefix (Phase 2260) — onto the outcome's store whether or not the
        // handler committed: a rolled-back run still spent what the gate let
        // through, and a window that forgot it would be breached by failing.
        let outcome =
            match channel with
            | Some fold when not (Map.isEmpty counters) ->
                { outcome with
                    Store =
                        { outcome.Store with
                            Bindings =
                                counters
                                |> Map.fold
                                    (fun bindings capability counter ->
                                        fold.Store.Assign
                                            (WindowCounter.key fold.Store.ReservedPrefix capability)
                                            (WindowCounter.encode counter)
                                            bindings)
                                    outcome.Store.Bindings } }
            | _ -> outcome

        // An audit fact, not a short circuit. A completed invocation is
        // REPLAYED rather than skipped — the outcome of a handler is a tree and
        // a store, recomputed deterministically and never stored — so this
        // marker says only that a replay of this invocation will reach no
        // performer. Written once: the snapshot read at entry is what decides.
        // Withheld from a run that stopped on a RETRYABLE refusal (Phase 2792,
        // D69): its resume WILL reach a performer, and an incomplete journal is
        // what keeps the run in its store for that resume. Withheld too from
        // one that stopped on an INDETERMINATE step (Phase 2904, D76): the host
        // may reconcile it and resume, and a marker would seal the run first.
        // A run whose exit OWED compensations (Phase 2852, D87) is resumable
        // only for them: once every one has run it is complete, whatever its
        // steps were, and what a resume would perform again is only a
        // compensation that refused retryably.
        let resumable, toRetry =
            if owed > 0 then
                let open' = session.Compensated.Count < owed

                open',
                (if open' then
                     session.Retryable |> Seq.filter session.ExitSteps.Contains |> List.ofSeq
                 else
                     [])
            else
                let resumable =
                    not outcome.Committed
                    && (session.Retryable.Count > 0 || session.Indeterminate.Count > 0)

                resumable, (if resumable then List.ofSeq session.Retryable else [])

        if not session.Complete && not resumable then
            mark outcome.Committed

        { Outcome = outcome
          Replayed = List.ofSeq session.Replayed
          Invoked = List.ofSeq session.Invoked
          Indeterminate = List.ofSeq session.Indeterminate
          Overrides = List.ofSeq session.Overrides
          Retried = List.ofSeq session.Retried
          Retryable = toRetry
          Remade = List.ofSeq session.Remade
          Compensated = List.ofSeq session.Compensated
          Uncompensated = List.ofSeq session.Uncompensated },
        breaches

    /// The synchronous run: ONE pass over a session of its own.
    let internal runGuardedAt
        (boundary: ProgramWitness<'Node, 'Op, 'Walk, 'Position> -> ServerStore<'Node, 'Store> -> InvariantBreach list)
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (opRefusal: unit -> string option)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        let session =
            DurableReplay.ReplaySession(
                services.Journal,
                invocation,
                services.ReinvokeIndeterminate,
                services.Retryable,
                services.Standing,
                false
            )

        runGuardedIn
            session
            boundary
            witnessOf
            services
            invocation
            registry
            performance
            opRefusal
            resolve
            nodeId
            handler
            store

    /// `runGuardedAt` with nothing asked at the phase boundary: the run every
    /// durable entry point made before Phase 2970, unchanged.
    let internal runGuarded
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (opRefusal: unit -> string option)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        runGuardedAt
            (fun _ _ -> [])
            witnessOf
            services
            invocation
            registry
            performance
            opRefusal
            resolve
            nodeId
            handler
            store
        |> fst

    /// The phase boundary a declaration asks: every invariant, both forms,
    /// against the planned state (D85 §4, D90). With nothing declared it
    /// answers nothing, so the run is the unchecked one.
    let internal boundaryOf
        (invariants: Invariant<'Expr, 'Op> list)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (planned: ServerStore<'Node, 'Store>)
        : InvariantBreach list =
        Invariants.breaches witness invariants planned.Tree planned.Bindings

    /// **`runWith`, with the program's declared invariants checked at the
    /// durable boundary** (Phase 2970, D85 §4, D90): every invariant, both
    /// forms, against the planned state at the handler's phase boundary — the
    /// same boundary `Handler.runPlannedChecked` checks, reached through the
    /// journalled run. A breach performs nothing, journals no perform record,
    /// and rolls the run back; nothing about the check is journaled, since it
    /// reads only the plan, and a replay of the invocation reaches the same
    /// breach. The breaches are returned beside the unchanged
    /// `DurableOutcome`. With nothing declared it is `runWith`.
    let runChecked
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list =
        runGuardedAt
            (boundaryOf invariants)
            (fun _ -> witness)
            services
            invocation
            registry
            performance
            (fun () -> None)
            resolve
            nodeId
            handler
            store

    /// **Run one handler under deterministic replay, performing its ops as the
    /// placement declares** — `runGuarded` above with no control in force.
    /// `DurableControls.runWith` is the same run with the operator controls.
    let runWith
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect> =
        runGuarded
            (fun _ -> witness)
            services
            invocation
            registry
            performance
            (fun () -> None)
            resolve
            nodeId
            handler
            store

    /// **`runWith` for a witness whose PLAN reads the world** (Phase 2165,
    /// D39, F-ENTRY). `witnessOf` is handed this run's `EntryReader` and
    /// builds the witness over it — the state witness's `Apply` reads the
    /// world through the reader, under a name of the host's own — so the read
    /// is journaled at its ordinal like a host call's answer and a re-entry of
    /// the same invocation is SERVED it: the resumed plan observes what the
    /// dead run's entry saw, never the live world, stages the same calls, and
    /// the journaled stages are served. Nothing is asked of the host beyond
    /// building its witness over the reader; a host that re-supplied the dead
    /// run's read itself may stop. Outside a durable run the same witness is
    /// built over `EntryReader.live`.
    let runReading
        (witnessOf: EntryReader -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        runGuarded
            (fun plan -> witnessOf plan.Read)
            services
            invocation
            registry
            performance
            (fun () -> None)
            resolve
            nodeId
            handler
            store

    /// **`runReading` for a witness whose plan also consults DERIVED VIEWS**
    /// (Phase 2220, D47). `witnessOf` is handed this run's `EntryReader` and
    /// its `DerivationRecorder`, and builds the run's `Reads` and
    /// `Derivations` over them: each view is computed at most once per run per
    /// input content, journaled at its ordinal under `Derive`, and recomputed
    /// on a resume from the served inputs — `Durable.derivations` reads them
    /// back off the journal. Outside a durable run the same witness is built
    /// over `EntryReader.live` and `DerivationRecorder.live`.
    let runDeriving
        (witnessOf: EntryReader -> DerivationRecorder -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        runGuarded
            (fun plan -> witnessOf plan.Read plan.Derive)
            services
            invocation
            registry
            performance
            (fun () -> None)
            resolve
            nodeId
            handler
            store

    /// **`runWith` for a witness whose plan reads, derives AND ACTS** (Phase
    /// 2222, D63) — the general form `runReading` and `runDeriving` are views
    /// of. `witnessOf` is handed this run's `PlanRecorders`: a read through
    /// `Read` is journaled under `ReadEntry` (D39), a derivation through
    /// `Derive` under `Derive` (D47), and an act through `Act` under `PlanAct`
    /// — each at its ordinal, in the one cursor sequence the staged calls
    /// share, and each SERVED on a re-entry of the same invocation. A served
    /// act is not performed again: a wait that already waited does not wait
    /// twice, and a fold-first merge that already merged does not merge twice,
    /// while an entry read after it reads what the act left. A resume whose
    /// plan would perform another act at that ordinal is refused under
    /// `durable-plan-act-diverged`, naming the act, before it is performed.
    /// A read through `Refresh` (Phase 2579, D86) is journaled once under
    /// `ReadRefreshed`, its refresh's target on the record, and a resume
    /// served it performs no refresh. Outside a durable run the same witness
    /// is built over `PlanRecorders.live`, which performs every act and every
    /// refresh every time.
    let runPlanning
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        runGuarded witnessOf services invocation registry performance (fun () -> None) resolve nodeId handler store

    /// `runWith` at `OpPerformance.InMemory`: ops are performed by being
    /// applied, which is every placement before Phase 1967 and the UI tier
    /// still — so nothing new is journaled, and the signature every caller had
    /// is unchanged. A placement whose ops reach the world registers a
    /// performer and calls `runWith`.
    let run
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : DurableOutcome<'Node, 'Store, 'Op, 'Effect> =
        runWith witness services invocation registry OpPerformance.InMemory resolve nodeId handler store

    /// What every work item of one suspension answered, awaited together, up
    /// to the suspension's degree at once, in the order the work was named. An
    /// exception the work threw is its answer, thrown where the seam is reached
    /// again; a cancellation is not an answer and ends the run where it stands.
    let private awaitAll
        (suspension: DurableReplay.DurableSuspension)
        : Async<(DurableReplay.AwaitKey * Choice<obj, System.Runtime.ExceptionServices.ExceptionDispatchInfo>) list> =
        let answering (key: DurableReplay.AwaitKey, work: Async<obj>) =
            async {
                try
                    let! answer = work
                    return key, Choice1Of2 answer
                with error when not (error :? System.OperationCanceledException) ->
                    return key, Choice2Of2(System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture error)
            }

        match suspension.Work with
        | [ one ] ->
            async {
                let! answered = answering one
                return [ answered ]
            }
        | work ->
            async {
                let! answered = Async.Parallel(work |> List.map answering, max 1 suspension.Degree)
                return List.ofArray answered
            }

    /// **The async run** (Phase 3089, D101): `runGuardedAt`, PASS by pass,
    /// over one stepwise session, with every record a pass writes appended
    /// through `journal` before anything outside is awaited.
    ///
    /// A pass is the synchronous run — the same plan, gate, staging, ordering,
    /// replay wrapper and exit — reaching its seams through `awaiting`. Where
    /// one suspends, the pass's records are appended (so the step's
    /// `Attempted` record is durable first), the work is awaited, and the next
    /// pass replays: every step a pass decided answers as decided and records
    /// nothing, and the suspended step is finished, never attempted again. So
    /// the journal holds the records, in the order, the synchronous run over
    /// the same answers writes. The denials a pass fires are held and the last
    /// pass's delivered when the run ends, so each is delivered once.
    let internal runGuardedAsyncAt
        (boundary: ProgramWitness<'Node, 'Op, 'Walk, 'Position> -> ServerStore<'Node, 'Store> -> InvariantBreach list)
        (awaiting: DurableAwait)
        (journal: AsyncEffectJournal)
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (opRefusal: unit -> string option)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : Async<DurableOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        async {
            if not (obj.ReferenceEquals(services.Journal, Journal.none)) then
                invalidArg
                    (nameof services)
                    "the async durable runner journals through its AsyncEffectJournal: services.Journal must be Journal.none"

            let! recorded = journal.Read invocation
            let appended = ResizeArray<JournalEntry>(recorded)
            let written = ResizeArray<JournalEntry>()

            let passJournal: EffectJournal =
                { EffectJournal.Append = written.Add
                  Read =
                    fun asked ->
                        if asked = invocation then
                            List.ofSeq (Seq.append appended written)
                        else
                            []
                  SurvivesRestart = journal.SurvivesRestart }
                |> Journal.withAppendBatch written.AddRange

            let flush () =
                async {
                    if written.Count > 0 then
                        let entries = List.ofSeq written
                        do! journal.AppendBatch entries
                        appended.AddRange entries
                        written.Clear()
                }

            let denials = ResizeArray<ServerEffectDenial>()

            let deliver () =
                for denial in denials do
                    registry.OnDenied denial

            let passServices = { services with Journal = passJournal }
            let passRegistry = { registry with OnDenied = denials.Add }

            let session =
                DurableReplay.ReplaySession(
                    passJournal,
                    invocation,
                    services.ReinvokeIndeterminate,
                    services.Retryable,
                    services.Standing,
                    true
                )

            awaiting.Bind session

            try
                let rec pass () =
                    async {
                        session.BeginPass()
                        denials.Clear()

                        let ended =
                            try
                                Choice1Of3(
                                    runGuardedIn
                                        session
                                        boundary
                                        witnessOf
                                        passServices
                                        invocation
                                        passRegistry
                                        performance
                                        opRefusal
                                        resolve
                                        nodeId
                                        handler
                                        store
                                )
                            with
                            | :? DurableReplay.DurableSuspension as suspension -> Choice2Of3 suspension
                            | error -> Choice3Of3(System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture error)

                        match ended with
                        | Choice2Of3 suspension ->
                            do! flush ()
                            let! answered = awaitAll suspension
                            session.Resume answered
                            return! pass ()
                        | _ when session.Suspended ->
                            return
                                invalidOp
                                    "an awaited seam's suspension was caught inside the plan: a witness or performer must let it pass"
                        | Choice1Of3 ran ->
                            do! flush ()
                            deliver ()
                            return ran
                        | Choice3Of3 thrown ->
                            do! flush ()
                            deliver ()
                            thrown.Throw()
                            return Unchecked.defaultof<_>
                    }

                return! pass ()
            finally
                awaiting.Unbind()
        }

    /// **Run one handler under deterministic replay, awaiting its seams**
    /// (Phase 3089, D101) — `runPlanning`'s run for a host bound by an
    /// `Async` or `Task` boundary. `journal` is the run's journal, read once
    /// at entry and appended to before every awaited act, so `services.Journal`
    /// is left `Journal.none` (any other is refused); `awaiting` is the run's
    /// own, and every seam that reaches outside — the registry's host
    /// functions, the op performance, the plan's reads, acts and refreshes,
    /// the standing conditions and the compensators — may be built over it.
    /// A seam built without it is called as the synchronous runner calls it.
    ///
    /// The run is the synchronous one, pass by pass: the outcome, and the
    /// journal's records in their order, are what `runPlanning` produces from
    /// the same answers — the parity is structural, not maintained twice. Each
    /// awaited answer costs a replay of the plan up to it, which is the price
    /// of not forking the fold. `witnessOf` is called once per pass, so a
    /// witness reads the world only through the recorders it is handed. A batch
    /// read (`PlanRecorders.ReadMany`) awaits the reads it performs together,
    /// up to its degree at once, and blocks no thread.
    let runGuardedAsync
        (awaiting: DurableAwait)
        (journal: AsyncEffectJournal)
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : Async<DurableOutcome<'Node, 'Store, 'Op, 'Effect>>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        async {
            let! outcome, _ =
                runGuardedAsyncAt
                    (fun _ _ -> [])
                    awaiting
                    journal
                    witnessOf
                    services
                    invocation
                    registry
                    performance
                    (fun () -> None)
                    resolve
                    nodeId
                    handler
                    store

            return outcome
        }

    /// **`runGuardedAsync`, with the program's declared invariants checked at
    /// the durable boundary** — `runChecked`'s check (Phase 2970, D90), reached
    /// on every pass at the same phase boundary, so a breach performs nothing
    /// and is returned beside the outcome. With nothing declared it is
    /// `runGuardedAsync`.
    let runCheckedAsync
        (awaiting: DurableAwait)
        (journal: AsyncEffectJournal)
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : Async<DurableOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        runGuardedAsyncAt
            (boundaryOf invariants)
            awaiting
            journal
            witnessOf
            services
            invocation
            registry
            performance
            (fun () -> None)
            resolve
            nodeId
            handler
            store

    /// `runGuardedAsync` as a `Task`, started on the thread pool under
    /// `cancellation`. A cancellation ends the run where it stands, as a
    /// process that stopped: nothing more is performed or compensated, and a
    /// step it interrupted reads as attempted on resume.
    let runGuardedTask
        (awaiting: DurableAwait)
        (journal: AsyncEffectJournal)
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        (cancellation: System.Threading.CancellationToken)
        : System.Threading.Tasks.Task<DurableOutcome<'Node, 'Store, 'Op, 'Effect>>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        Async.StartAsTask(
            runGuardedAsync
                awaiting
                journal
                witnessOf
                services
                invocation
                registry
                performance
                resolve
                nodeId
                handler
                store,
            cancellationToken = cancellation
        )

    /// `runCheckedAsync` as a `Task`, on `runGuardedTask`'s terms.
    let runCheckedTask
        (awaiting: DurableAwait)
        (journal: AsyncEffectJournal)
        (witnessOf: PlanRecorders -> ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        (cancellation: System.Threading.CancellationToken)
        : System.Threading.Tasks.Task<DurableOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list>
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        Async.StartAsTask(
            runCheckedAsync
                awaiting
                journal
                witnessOf
                invariants
                services
                invocation
                registry
                performance
                resolve
                nodeId
                handler
                store,
            cancellationToken = cancellation
        )

    /// The durable handler run an arm answers with, checked at the phase
    /// boundary `boundary` asks (Phase 3018; `fun _ _ -> []` asks nothing).
    ///
    /// One EVENT may reach several call actions, and each is its own invocation:
    /// they are numbered in fold order under the event's id, which is
    /// deterministic for the same reason the step ordinals are. A caller
    /// resuming an event therefore resumes each of its handlers against its own
    /// journal, rather than against a shared one where the second handler's
    /// steps would be read as the first's. The numbering is this value's, so
    /// one is built per step.
    ///
    /// The host's own op performance rides into the run (Phase 1980), so a
    /// session whose ops reach the world is covered by the journal exactly as
    /// its host calls are. `opRefusal` is `runGuarded`'s, asked for every
    /// handler this run answers (Phase 1983).
    let private handlerRunAt
        (boundary:
            FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> ServerStore<'Node, 'Store>
                -> InvariantBreach list)
        (services: DurableServices)
        (invocation: string)
        (opRefusal: unit -> string option)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : string
              -> Handler<'Action, 'Op>
              -> ServerStore<'Node, 'Store>
              -> HandlerOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list
        =
        let mutable index = 0

        fun nodeId handler store ->
            let ordinal = index
            index <- ordinal + 1

            let durable, breaches =
                runGuardedAt
                    boundary
                    (fun _ -> host.Witness)
                    services
                    (sprintf "%s/%d" invocation ordinal)
                    (ServerServices.effects host)
                    host.OpPerformance
                    opRefusal
                    host.Sources
                    nodeId
                    handler
                    store

            durable.Outcome, breaches

    /// This interpreter's answer to a call action the shared fold recognised —
    /// the direct placement's arm (`ServerSession.armWith`), with the durable
    /// run behind it, checked at `boundary`. `record` is handed each handler's
    /// breaches by its registered name, when it has any.
    let internal armGuardedAt
        (boundary:
            FullWitness<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> ServerStore<'Node, 'Store>
                -> InvariantBreach list)
        (record: string * InvariantBreach list -> unit)
        (services: DurableServices)
        (invocation: string)
        (opRefusal: unit -> string option)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        let run = handlerRunAt boundary services invocation opRefusal host

        ServerSession.armWith
            (fun nodeId handler store ->
                let outcome, breaches = run nodeId handler store

                if not (List.isEmpty breaches) then
                    record (handler.Name, breaches)

                outcome)
            host

    /// `armGuardedAt` asking nothing at the boundary: the arm every durable
    /// session stepped through before Phase 3018.
    let internal armGuarded
        (services: DurableServices)
        (invocation: string)
        (opRefusal: unit -> string option)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        armGuardedAt (fun _ _ -> []) ignore services invocation opRefusal host

    /// This interpreter's answer to a call action the shared fold recognised —
    /// `armGuarded` with no control in force.
    let arm
        (services: DurableServices)
        (invocation: string)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        armGuarded services invocation (fun () -> None) host

    /// **`arm`, with the program's declared invariants checked at each
    /// handler's durable boundary** (Phase 3018, D99): every handler a call
    /// reaches is run as `runChecked` runs it, so one that would breach
    /// performs nothing, journals no perform record and rolls itself back
    /// while the fold carries on, and `record` is handed its breaches by its
    /// registered name. An arm answers HANDLERS: the store the event's own
    /// fold leaves is not its to check, which is why the checked session step
    /// is `stepViaChecked` and not `stepVia` over this arm. With nothing
    /// declared it is `arm`.
    let armChecked
        (invariants: Invariant<'Expr, 'Op> list)
        (record: string * InvariantBreach list -> unit)
        (services: DurableServices)
        (invocation: string)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        armGuardedAt (boundaryOf invariants) record services invocation (fun () -> None) host

    /// Step a server session with this interpreter behind its call actions,
    /// through a TRANSPORT's step (K8): `transport arm session` runs that
    /// transport's own validate and hands the chosen action to
    /// `ServerSession.dispatchWith arm`.
    ///
    /// The loop is the session's — the same validate, the same budget, the
    /// same fold, the same re-resolution and diff. Only the arm differs, which
    /// is the shape the placement seam was cut for.
    let stepVia
        (transport:
            HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>>
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
        (services: DurableServices)
        (invocation: string)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> * ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> =
        transport (arm services invocation session.Services) session

    /// `stepViaChecked`, its handlers run against `host` under `opRefusal` —
    /// the half `DurableControls.stepViaChecked` shares.
    let internal stepViaCheckedAt
        (opRefusal: unit -> string option)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        (transport:
            (ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> string
                -> 'Action
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (invocation: string)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
          ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> *
          (string option * InvariantBreach list) list
        =
        let run = handlerRunAt (boundaryOf invariants) services invocation opRefusal host

        let recorded = ResizeArray<string option * InvariantBreach list>()

        let dispatch session nodeId action =
            let next, output, breaches =
                ServerSession.dispatchCheckedVia run invariants session nodeId action

            recorded.AddRange breaches
            next, output

        let next, output = transport dispatch session
        next, output, List.ofSeq recorded

    /// **`stepVia`, with the program's declared invariants checked as
    /// `ServerSession.dispatchChecked` checks them** (Phase 3018, D99): each
    /// handler the event reaches at its durable boundary, as `armChecked`
    /// runs it, and the store the event's fold leaves, store forms, before
    /// the commit. An event breach rolls the bindings back to the LAST
    /// CHECKED STATE — the store the last committed handler left, or the
    /// entry store — never past a handler that committed, and the step
    /// reports itself uncommitted with no client effect.
    ///
    /// The transport is handed the DISPATCH rather than an arm: `transport
    /// dispatch session` runs its own validate and hands the chosen action to
    /// `dispatch`, where `stepVia`'s transport calls `ServerSession.dispatchWith
    /// arm`. That is the one difference, and it is forced: the event's check
    /// reads the fold's final store, which no arm sees. A transport written
    /// over the dispatch serves both steps — `fun arm -> t
    /// (ServerSession.dispatchWith arm)` is its arm form.
    ///
    /// Beside the step, every breach by unit, as `dispatchChecked` returns
    /// them. With nothing declared it is `stepVia` over the same transport.
    let stepViaChecked
        (transport:
            (ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> string
                -> 'Action
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (invocation: string)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
          ServerStepOutput<'Node, 'Op, 'Effect, 'Reject> *
          (string option * InvariantBreach list) list
        =
        stepViaCheckedAt (fun () -> None) session.Services transport invariants services invocation session

    // ─── the placement declaration ───────────────────────────────────────────

    /// What this interpreter guarantees for a registration — derived, never
    /// authored. `None` where the derivation proves both delivery hazards and no
    /// facet says both. `performance` is how the host performs an op (Phase
    /// 1980) — the same value its `ServerServices` carries — because an
    /// `ApplyOps` arm that is performed reaches outside and is derived on a
    /// host call's terms, and one applied in memory is recomputed.
    let guarantees
        (services: DurableServices)
        (performance: OpPerformance<'Node, 'Op>)
        (handlers: Handler<'Action, 'Op> seq)
        : DerivedGuarantees =
        Facets.ofHandlers (discipline services) services.Performers performance handlers

    /// **The declaration a composition's logic-tree slot can carry** for this
    /// placement, derived from the registration it is about.
    let declaration
        (services: DurableServices)
        (performance: OpPerformance<'Node, 'Op>)
        (logicTree: LogicTreeRef)
        (handlers: Handler<'Action, 'Op> seq)
        : PlacementDeclaration option =
        Facets.declare PlacementId.durable logicTree (discipline services) services.Performers performance handlers

    /// The end-to-end facet check for a declaration a composition already holds,
    /// against the registration this host actually runs.
    let checkDeclaration
        (services: DurableServices)
        (performance: OpPerformance<'Node, 'Op>)
        (handlers: Handler<'Action, 'Op> seq)
        (declared: PlacementDeclaration)
        : FacetFinding list =
        Facets.checkDeclaration (discipline services) services.Performers performance handlers declared

// ============================================================================
//  The OPERATOR CONTROLS, wired to this interpreter.
//
//  The vocabulary and the fold are in `Journal.fs` beside the effect journal,
//  because they are a durability contract and not an interpreter. This section
//  is the other half: what a folded `ControlState` MEANS to a running session.
//
//  ── Nothing above this line changed ─────────────────────────────────────────
//  `Durable.run`, `Durable.arm` and `Durable.step` are untouched, and the
//  controls-aware forms below CALL them rather than reproducing them — the same
//  discipline D12 records for the two interpreters, one level down. A control
//  takes effect by wrapping the REGISTRY the run is handed, which is the one
//  place every effect already passes through — and, since Phase 1983, by
//  handing the run the op stage's refusal, because the one performer the
//  registry does NOT hold is the op performer. Until then "there is no arm a
//  control can be forgotten for" was true of every arm but that one: an
//  operator who revoked every host performer still had ops performed (D23's
//  finding, closed by D26). `runGuarded` / `armGuarded` are the uncontrolled
//  forms with that one hook exposed, so the controlled forms still call the
//  interpreter rather than reproducing it.
//
//  ── Where each act lands ────────────────────────────────────────────────────
//  Three of the four land at the effect gate and are `Controls.apply`'s work —
//  a revoke of the op performer (`OpPerformance.RegistrationKey`) excepted,
//  which lands at the op STAGE, before the stage is attempted
//  (`Controls.opStageRefusal`).
//  The fourth — the suspend's "refuse every dispatch" — lands one level up, at
//  the session's own G1 gate, because a dispatch is refused before a handler is
//  reached and therefore before any registry is consulted. `stepControlled`
//  expresses it by closing `ServerServices.CanDispatch`, which is the gate the
//  loop already asks, so a suspended step is refused through the SAME path and
//  with the same `ServerReject.Gate` shape as any other policy refusal. No new
//  refusal type, and nothing for a host's existing rejection handling to learn.
//
//  A suspension refuses a DISPATCH. An event carrying no action dispatches
//  nothing, so it stays inert rather than being refused — that is the honest
//  reading of the word, and the alternative would have a suspended session
//  reporting refusals of things nobody asked it to do.
//
//  ── Why resume needs no resume ENGINE ───────────────────────────────────────
//  Because the suspend performed nothing. A refused dispatch leaves the session
//  value untouched, so the continuation after a `Resume` is the continuation the
//  uninterrupted session would have had — not reconstructed, the same value. The
//  case that DOES need replay is a suspend raised across a live invocation, and
//  that is the durable interpreter's existing job: the resumed run re-reads the
//  journal, serves every recorded step and re-invokes none of them. So the
//  controls add a decision and no second replay path, which is the whole reason
//  they were worth expressing as journal ops.
// ============================================================================

/// Where a session's control stream lives, and under which key.
///
/// A record rather than two parameters so a call site reads as a stream a host
/// wired rather than as a string somebody passed, and so a later control-side
/// question extends it without changing every signature — the same shape, for
/// the same reason, as `ReplayPolicy`.
type ControlServices =
    {
        Journal: ControlJournal
        /// The SESSION this stream is keyed by. Not an invocation id: see the
        /// scope note in `Journal.fs`.
        Scope: string
    }

module ControlServices =

    /// No stream, so no control can ever be in force. The default, and the
    /// configuration under which every controls-aware function below is exactly
    /// its uncontrolled counterpart.
    let create (scope: string) : ControlServices =
        { Journal = Controls.none
          Scope = scope }

    let withJournal (journal: ControlJournal) (services: ControlServices) : ControlServices =
        { services with Journal = journal }

/// What one controlled run did, beyond the durable outcome itself.
///
/// The durable outcome is carried WHOLE rather than flattened, for the reason
/// `DurableOutcome` carries the handler outcome whole: the parity claim is
/// stated against the uncontrolled value, and a reshaped one would make it
/// unstateable.
type ControlledOutcome<'Node, 'Store, 'Op, 'Effect> =
    {
        /// The durable outcome — the same value, of the same type, an
        /// uncontrolled run produces.
        Durable: DurableOutcome<'Node, 'Store, 'Op, 'Effect>
        /// The state the stream folded to at entry. The prefix this run was
        /// decided by, so a reader can say which acts were in force without
        /// re-reading the stream and hoping it has not moved.
        Controls: ControlState
        /// Every refusal the controls caused, in order. Empty on a session with
        /// no control recorded, which is the whole cost of the feature there.
        Refusals: ControlRefusal list
    }

/// One controlled step of a server session.
type ControlledStep<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect, 'Reject> =
    { Session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
      Output: ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>
      Controls: ControlState
      Refusals: ControlRefusal list }

module DurableControls =

    /// `runWith`, its run checked at the phase boundary `boundary` asks.
    let private runWithAt
        (boundary: ProgramWitness<'Node, 'Op, 'Walk, 'Position> -> ServerStore<'Node, 'Store> -> InvariantBreach list)
        (witness: ProgramWitness<'Node, 'Op, 'Walk, 'Position>)
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : ControlledOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list
              when 'Position :> IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>
        =
        let state = Controls.stateOf controls.Journal controls.Scope
        let refusals = ResizeArray<ControlRefusal>()
        let controlled = Controls.apply refusals.Add state registry

        let opRefusal = Controls.opStageRefusal refusals.Add state

        let durable, breaches =
            Durable.runGuardedAt
                boundary
                (fun _ -> witness)
                services
                invocation
                controlled
                performance
                opRefusal
                resolve
                nodeId
                handler
                store

        { Durable = durable
          Controls = state
          Refusals = List.ofSeq refusals },
        breaches

    /// **Run one handler under deterministic replay, with the operator controls
    /// in force.**
    ///
    /// Exactly `Durable.run` against a registry `Controls.apply` has wrapped.
    /// That is the whole implementation, and it is worth saying why it can be:
    /// every effect this placement performs passes the gate first (`Handler.run`
    /// consults it before a pipeline is evaluated, before an op reaches the
    /// apply engine and before a performer is looked up), so a control expressed
    /// at the registry reaches every arm of the closed vocabulary without this
    /// file enumerating them — every arm but a PERFORMED op, whose performer
    /// is the placement's `OpPerformance` and not a registry member. That arm
    /// is handed `Controls.opStageRefusal` (Phase 1983): a withdrawn op
    /// performer refuses each op stage the journal has not served, at its
    /// ordinal and before it is attempted.
    let runWith
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : ControlledOutcome<'Node, 'Store, 'Op, 'Effect> =
        runWithAt (fun _ _ -> []) witness services controls invocation registry performance resolve nodeId handler store
        |> fst

    /// **`runWith`, with the program's declared invariants checked at the
    /// durable boundary** (Phase 3018, D99), as `Durable.runChecked` checks
    /// them. The two refusals meet in a fixed order, because each is asked
    /// where it always was: a suspension, a throttle or a withdrawn HOST
    /// performer refuses while the plan is made, so the plan halts before the
    /// boundary and nothing is checked; a withdrawn OP performer refuses at
    /// the op stage, in the perform phase, so a breach at the boundary comes
    /// first and the stage is never reached, and no control refusal is
    /// recorded. With nothing declared it is `runWith`.
    let runWithChecked
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : ControlledOutcome<'Node, 'Store, 'Op, 'Effect> * InvariantBreach list =
        runWithAt
            (Durable.boundaryOf invariants)
            witness
            services
            controls
            invocation
            registry
            performance
            resolve
            nodeId
            handler
            store

    /// `runWith` at `OpPerformance.InMemory` — the signature every caller had.
    let run
        (witness: ProgramWitness<'Node, 'Op, 'Walk, #IDispatchPosition<'Action, 'Expr, 'Store, 'Effect>>)
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (registry: ServerEffectRegistry)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        (nodeId: string)
        (handler: Handler<'Action, 'Op>)
        (store: ServerStore<'Node, 'Store>)
        : ControlledOutcome<'Node, 'Store, 'Op, 'Effect> =
        runWith witness services controls invocation registry OpPerformance.InMemory resolve nodeId handler store

    /// The host's handlers run with the controls in force: the op stage's
    /// refusal (Phase 1983) and the registry `Controls.apply` has wrapped,
    /// each reporting to `record`.
    let private underControls
        (record: ControlRefusal -> unit)
        (controls: ControlServices)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : (unit -> string option) * ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> =
        let state = Controls.stateOf controls.Journal controls.Scope

        Controls.opStageRefusal record state,
        { host with
            Effects = Controls.apply record state host.Effects }

    /// This interpreter's answer to a call action, with the controls in force.
    ///
    /// `record` receives every control refusal the handlers this arm answers
    /// caused. It is a sink rather than a return value because an arm is a
    /// closure the fold calls — the same shape, and for the same reason, as the
    /// registry's own `OnDenied`.
    let arm
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (record: ControlRefusal -> unit)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        let opRefusal, controlled = underControls record controls host
        Durable.armGuarded services invocation opRefusal controlled

    /// **`arm`, with the program's declared invariants checked at each
    /// handler's durable boundary** (Phase 3018, D99): `Durable.armChecked`
    /// with the controls in force. `record` receives every control refusal,
    /// as `arm`'s does, and `breached` each handler's breaches by its
    /// registered name; the two refusals meet in `runWithChecked`'s order.
    /// With nothing declared it is `arm`.
    let armChecked
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (record: ControlRefusal -> unit)
        (breached: string * InvariantBreach list -> unit)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        let opRefusal, controlled = underControls record controls host
        Durable.armGuardedAt (Durable.boundaryOf invariants) breached services invocation opRefusal controlled

    /// **Step a server session with the controls in force.**
    ///
    /// A suspended session refuses the dispatch through its own G1 gate and
    /// leaves the session value untouched — see the header. An unsuspended one
    /// runs the durable interpreter against a controlled registry. The step is
    /// a TRANSPORT's (K8): `transport arm session` validates the event and
    /// hands the chosen action to `ServerSession.dispatchWith arm`.
    let stepVia
        (transport:
            HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>>
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ControlledStep<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect, 'Reject> =
        let state = Controls.stateOf controls.Journal controls.Scope
        let refusals = ResizeArray<ControlRefusal>()

        match state.Suspended with
        | Some(actor, reason) ->
            // The G1 gate, closed. The refusal travels the loop's own path, so
            // the session is carried forward unchanged by the same code that
            // carries it forward under any other policy refusal — and the
            // session RETURNED is the caller's own, so a suspension leaves no
            // trace on the value a resume continues from.
            let closed =
                { session with
                    Services =
                        { session.Services with
                            CanDispatch = fun _ -> false } }

            let _, output = transport (Durable.arm services invocation closed.Services) closed

            { Session = session
              Output = output
              Controls = state
              Refusals =
                match output.Rejected with
                | Some _ -> [ ControlRefusal.Suspended(ControlCode.DispatchCapability, actor, reason) ]
                | None -> [] }
        | None ->
            let next, output =
                transport (arm services controls invocation refusals.Add session.Services) session

            { Session = next
              Output = output
              Controls = state
              Refusals = List.ofSeq refusals }

    /// **`stepVia`, with the program's declared invariants checked as
    /// `Durable.stepViaChecked` checks them** (Phase 3018, D99), the transport
    /// handed the dispatch for the same reason.
    ///
    /// The refusals meet in a fixed order. A SUSPENDED session refuses the
    /// dispatch at its own G1 gate, before any handler or fold runs, so
    /// nothing is checked, no breach is returned, and the session value is
    /// the caller's own, as `stepVia` leaves it. Under a session that is not
    /// suspended, each handler meets the two in `runWithChecked`'s order: a
    /// throttle or a withdrawn host performer halts its plan before the
    /// boundary, so it is not checked; a breach at the boundary comes before
    /// a withdrawn op performer's stage, which it never reaches. The event's
    /// own check follows the fold, after every handler has answered.
    ///
    /// Beside the controlled step, every breach by unit. With nothing
    /// declared it is `stepVia` over the same transport.
    let stepViaChecked
        (transport:
            (ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> string
                -> 'Action
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>
                -> ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect> *
                ServerStepOutput<'Node, 'Op, 'Effect, 'Reject>)
        (invariants: Invariant<'Expr, 'Op> list)
        (services: DurableServices)
        (controls: ControlServices)
        (invocation: string)
        (session: ServerSession<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ControlledStep<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect, 'Reject> *
          (string option * InvariantBreach list) list
        =
        let state = Controls.stateOf controls.Journal controls.Scope

        match state.Suspended with
        | Some(actor, reason) ->
            // The G1 gate, closed, exactly as `stepVia` closes it.
            let closed =
                { session with
                    Services =
                        { session.Services with
                            CanDispatch = fun _ -> false } }

            let _, output, breaches =
                Durable.stepViaChecked transport invariants services invocation closed

            { Session = session
              Output = output
              Controls = state
              Refusals =
                match output.Rejected with
                | Some _ -> [ ControlRefusal.Suspended(ControlCode.DispatchCapability, actor, reason) ]
                | None -> [] },
            breaches
        | None ->
            let refusals = ResizeArray<ControlRefusal>()
            let opRefusal, controlled = underControls refusals.Add controls session.Services

            let next, output, breaches =
                Durable.stepViaCheckedAt opRefusal controlled transport invariants services invocation session

            { Session = next
              Output = output
              Controls = state
              Refusals = List.ofSeq refusals },
            breaches

    /// The controls in force on a session, without running anything.
    let stateOf (controls: ControlServices) : ControlState =
        Controls.stateOf controls.Journal controls.Scope

    /// Record one act on a session's stream, returning the entry as it landed.
    ///
    /// The one write path, so a raiser never has to know the stream's key twice.
    /// A machine raiser and an operator reach it identically — the difference is
    /// the `ControlActor` inside `request`, and nothing here reads it.
    let record (controls: ControlServices) (request: ControlRequest) : ControlEntry =
        Controls.record controls.Journal controls.Scope request

    /// Suspend a session ACROSS whatever indeterminate window is open on these
    /// invocations — the mid-stage case, with the window read from the effect
    /// journal rather than asserted by the raiser.
    ///
    /// A suspend raised between invocations records no window, and that is a
    /// statement rather than an omission: it says the journal was asked and
    /// answered nothing, which is exactly the fact a resume needs and cannot
    /// recover later.
    let suspendMidStage
        (services: DurableServices)
        (controls: ControlServices)
        (invocations: string seq)
        (actor: ControlActor)
        (reason: string)
        : ControlEntry =
        Controls.midStageWindows services.Journal invocations
        |> Controls.suspendMidStage actor reason
        |> record controls

    /// This host's server-tier coverage with the controls in force — what a
    /// demanded-effect check is asked once a performer has been withdrawn.
    /// Both performer kinds: the host record carries the registry AND the
    /// placement's `OpPerformance`, so a withdrawn op performer is reported
    /// here as surely as a withdrawn host function (Phase 1986, D28).
    let coverage
        (controls: ControlServices)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : ServerCoverage =
        Controls.coverage (stateOf controls) host.Effects host.OpPerformance
