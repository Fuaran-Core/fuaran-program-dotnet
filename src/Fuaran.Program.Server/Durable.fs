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
//  delivering the wrong result.
// ============================================================================

module DurableCode =

    /// A step the journal shows as ATTEMPTED with no recorded result. The effect
    /// may have happened and may not, and nothing here can tell the difference —
    /// the effect and the record are not one transaction. Refused under the
    /// default policy, until the host reconciles it (`Journal.reconcile`,
    /// Phase 2904).
    [<Literal>]
    let IndeterminateStep = "durable-indeterminate-step"

    /// The replay reached an ordinal holding a DIFFERENT capability from the one
    /// the recorded run held there. The recomputation diverged, so no recorded
    /// answer is safe to serve. Also the answer, on a replay of a run that has
    /// COMPLETED, at an ordinal where the run recorded nothing (D94): the
    /// replay reaches no performer, and there is no recorded answer to serve.
    [<Literal>]
    let ReplayDivergence = "durable-replay-divergence"

    /// The resumed PLAN reached an ordinal with an entry read the recorded run
    /// did not hold there, or reached another call where the recorded run read
    /// (Phase 2165, D39): the resume would plan differently from the run it
    /// resumes. Refused before any stage, with the read named after the
    /// colon — `durable-entry-read-diverged:<subject>` — so the refusal says
    /// which read moved rather than the domain's own "nothing matched".
    [<Literal>]
    let EntryReadDiverged = "durable-entry-read-diverged"

    /// The refusal text for an entry read that diverged, naming the read.
    let entryReadDiverged (subject: string) : string = EntryReadDiverged + ":" + subject

    /// The resumed PLAN reached an ordinal with a plan-phase ACT the recorded
    /// run did not perform there, or reached another call where the recorded
    /// run acted (Phase 2222, D63). Refused before the act is performed, with
    /// the act named after the colon — `durable-plan-act-diverged:<subject>` —
    /// so the refusal says an act changed, never that the world moved.
    [<Literal>]
    let PlanActDiverged = "durable-plan-act-diverged"

    /// The refusal text for a plan-phase act that diverged, naming the act.
    let planActDiverged (subject: string) : string = PlanActDiverged + ":" + subject

    /// A resume reached a step its run had planned, in a run that has begun
    /// GIVING BACK what it took (Phase 2852, D87): its exit performed a
    /// compensation, so the run goes on with nothing it planned. Refused
    /// before the step is attempted, with nothing recorded; what the journal
    /// answered is still served.
    [<Literal>]
    let RunCompensated = "durable-run-compensated"

/// How a plan READS THE WORLD at entry (Phase 2165, D39): handed the read's
/// NAME — the subject the journal records, a host's own vocabulary, log-safe
/// — and the live read, it answers the value the plan should see. Under the
/// direct interpreter, and under the durable one outside a run, that is the
/// live read (`EntryReader.live`); `Durable.runReading` hands the witness one
/// bound to the run, which journals the read at its ordinal and serves the
/// record on replay. The same shape as `ExtentReader` (Phase 1991), for the
/// same reason: the read is the host's, the record is Program's.
///
/// A domain uses it inside its state witness — `Apply` of the op that reads
/// — so Program never sees the read's type: the host encodes the answer as a
/// `JVal` for the journal and decodes the served one, and a value the host
/// cannot decode is the host's own refusal of the plan.
type EntryReader = string -> (unit -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>

module EntryReader =

    /// The reader that performs the live read — every non-durable placement,
    /// and a witness built outside a durable run.
    let live: EntryReader = fun _ read -> read ()

    /// The capability an entry read is journaled under.
    [<Literal>]
    let Capability = "ReadEntry"

/// How a plan PERFORMS AN ACT that is not a read (Phase 2222, D63): handed
/// the act's NAME — the subject the journal records, a host's own vocabulary,
/// log-safe — and the act itself, it answers what the act answered. Outside a
/// durable run that is the act, performed (`PlanActor.live`);
/// `Durable.runPlanning` hands the witness one bound to the run, which
/// journals the act at its ordinal under `PlanAct`, the act's answer as its
/// completed value, and SERVES that answer on a resume without performing the
/// act again. The shape `EntryReader` has, kept apart from it so the journal
/// says what the plan did: a wait between two peeks, or a fold-first merge an
/// entry read then reads, is an act and never a read.
///
/// An act is the host's, as a read is: Program never sees what it does, and
/// the answer — the empty object where the act has nothing to say — is encoded by the
/// host for the journal. An act is performed in the PLAN phase, before any
/// stage, so it is outside the handler's staging and its rollback: a run that
/// halts afterwards does not undo it, which is why the journal serving it is
/// the only thing that keeps a resume from performing it twice.
type PlanActor = string -> (unit -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>

module PlanActor =

    /// The actor that performs the act — every non-durable placement, and a
    /// witness built outside a durable run. It journals nothing, so a
    /// re-planned invocation performs the act again.
    let live: PlanActor = fun _ act -> act ()

    /// The capability a plan-phase act is journaled under — never `ReadEntry`:
    /// an act may read nothing, and the journal says so.
    [<Literal>]
    let Capability = "PlanAct"

/// What a REFRESHING read moves before it is served (Phase 2579, D86): the
/// named cache or ref, in the host's own log-safe vocabulary, and the refresh
/// itself. A `git fetch` that moves a remote-tracking ref before the read of
/// what it tracks, or a cache fill before the read of its content: the world
/// moves, and nothing a reader of the run observes does, so it is neither an
/// effect nor a plain read.
type Refresh =
    {
        /// What the refresh moves — journaled on the read's entry.
        Target: string
        /// The refresh, performed immediately before the read and only where
        /// the read is performed; its failure is the read's.
        Perform: unit -> Result<unit, string>
    }

/// How a plan reads the world through a REFRESH (Phase 2579, D86): handed the
/// read's NAME, what it refreshes and the live read, it answers the value the
/// plan should see — `EntryReader`'s shape with the refresh declared beside
/// the read rather than hidden inside it. Outside a durable run the refresh
/// is performed and then the read (`RefreshingReader.live`);
/// `Durable.runPlanning` hands the witness one bound to the run, which
/// journals ONE record at the read's ordinal, under `ReadRefreshed`, carrying
/// the target beside the answer, and serves that answer on a resume WITHOUT
/// refreshing: the journaled answer stands, which is what keeps the run
/// replayable. A refresh that fails is the read's failure, recorded as the
/// read's refusal.
type RefreshingReader =
    string -> Refresh -> (unit -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>

module RefreshingReader =

    /// The reader that refreshes and then reads, live — every non-durable
    /// placement, and a witness built outside a durable run.
    let live: RefreshingReader =
        fun _ refresh read -> refresh.Perform() |> Result.bind read

    /// The capability a refreshing read is journaled under: a read, of its own
    /// kind, so a reader of the journal tells it from a plain `ReadEntry`.
    [<Literal>]
    let Capability = "ReadRefreshed"

    /// The tier's refusal of a refreshing typed read made through `Reads`
    /// built over an entry reader alone: there is no reader to journal the
    /// refresh, and performing it unjournaled would hide it in the read.
    [<Literal>]
    let Unbound =
        "a refreshing read needs the run's refreshing reader: Reads.Over(reader, refreshing)"

/// How a TYPED read is journaled through the entry reader (Phase 2175, D41):
/// the raw read's answer — the content read, or the host's reason there was
/// none — as the read's completed value, so an unavailability is journaled
/// like any answer and a resume meets it again. Never the decoded value: the
/// codec is a pure function of the content, so a resume decodes the recorded
/// content and the memo's key and the journal's record are one thing.
module ReadRecord =

    /// The member a recorded read's content is journaled under.
    [<Literal>]
    let ContentMember = "content"

    /// The member a recorded unavailability's reason is journaled under.
    [<Literal>]
    let UnavailableMember = "unavailable"

    /// The tier's refusal of a served record that is not a typed read — the
    /// journal holds, at this read's ordinal, something a `Reads` did not
    /// write.
    [<Literal>]
    let Malformed = "the journal's recorded read is not a typed read"

    /// The record of a raw read.
    let encode (raw: Result<string, string>) : Fuaran.Core.JVal =
        match raw with
        | Ok content -> Fuaran.Core.JObj [ ContentMember, Fuaran.Core.JStr content ]
        | Error reason -> Fuaran.Core.JObj [ UnavailableMember, Fuaran.Core.JStr reason ]

    /// The raw read a record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<Result<string, string>, string> =
        match recorded with
        | Fuaran.Core.JObj [ name, Fuaran.Core.JStr content ] when name = ContentMember -> Ok(Ok content)
        | Fuaran.Core.JObj [ name, Fuaran.Core.JStr reason ] when name = UnavailableMember -> Ok(Error reason)
        | _ -> Error Malformed

/// How a REFRESHING read is journaled (Phase 2579, D86): the refresh's target
/// beside the read's answer, as the completed value of the read's one entry
/// under `ReadRefreshed`. The answer is whatever the plain read would have
/// recorded — a raw read's value, or a typed read's `ReadRecord`.
module RefreshRecord =

    /// The member the refresh's target is journaled under.
    [<Literal>]
    let RefreshedMember = "refreshed"

    /// The member the read's answer is journaled under.
    [<Literal>]
    let ValueMember = "value"

    /// The tier's refusal of a served record that is not a refreshing read's.
    [<Literal>]
    let Malformed = "the journal's recorded refresh is not a refreshing read"

    /// The record of a refreshing read's answer.
    let encode (target: string) (answer: Fuaran.Core.JVal) : Fuaran.Core.JVal =
        Fuaran.Core.JObj [ RefreshedMember, Fuaran.Core.JStr target; ValueMember, answer ]

    /// The target and the answer a record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<string * Fuaran.Core.JVal, string> =
        match recorded with
        | Fuaran.Core.JObj [ refreshed, Fuaran.Core.JStr target; value, answer ] when
            refreshed = RefreshedMember && value = ValueMember
            ->
            Ok(target, answer)
        | _ -> Error Malformed

/// One (codec, subject)'s memo within a run (fuaran#2461). Every read of the
/// pair so far answered ONE content: it is held as read, with its decode, and
/// nothing has been hashed. The first read whose content differs promotes the
/// slot to decodes keyed by a SHA-256 over each content, and the content
/// strings are released.
type private ReadSlot =
    | Unhashed of content: string * decoded: obj
    | ByContent of System.Collections.Generic.Dictionary<string, obj>

/// **The typed, codec-named reads of ONE run** (Phase 2175, D41), over the
/// run's `EntryReader` — so every read is journaled at its ordinal and served
/// on replay exactly as 2165's entry read is (D39), and a resumed run decodes
/// what the dead run READ, never the live world.
///
/// A host builds one per run, inside the `witnessOf` it hands
/// `Durable.runReading` (or over `EntryReader.live` outside a durable run),
/// and its state witness's `Apply` reads through it:
///
///   * `Read(codec, subject, read)` performs the raw read — the store's
///     CONTENT, or the host's reason it could not read — journals that as the
///     read's answer (`ReadRecord`), and decodes the content through the named
///     codec. It answers `Read.Available` with the codec's value, or
///     `Read.Unavailable` naming the subject and the cause: the host's reason,
///     or the codec's own refusal. An `Error` is the TIER's, never the
///     store's — the entry read diverged on a resume, or the journal served a
///     record that is not a typed read — and the plan halts on it.
///   * `Refreshing(codec, subject, refresh, read)` is `Read` through a REFRESH
///     (Phase 2579, D86), over the run's `RefreshingReader` — so built with
///     `Reads.Over(reader, refreshing)`; reads built over the entry reader
///     alone refuse it (`RefreshingReader.Unbound`). The read is journaled
///     once, under `ReadRefreshed`, with the refresh's target beside its
///     `ReadRecord`; a refresh that fails is the read's failure, answered as
///     `Read.Unavailable` with the refresh's reason, exactly as a read that
///     could not read is.
///   * `Degraded` enumerates the run's unavailable reads, in read order, and
///     `Refusal ()` is the refusal a plan returns for them. The plan's step
///     that precedes its first performed op — any `Apply` of the plan phase,
///     since every op is performed after the plan completes (D8) — can
///     therefore refuse "this run could not read X" without host machinery.
///   * The DECODE is memoised for the run by CONTENT — never by metadata about
///     the store, which a same-length rewrite inside one tick of a coarse clock
///     leaves unchanged — and a content hash is computed only when a read
///     could be served by an earlier decode whose content differs from its
///     own (fuaran#2461, amending D41's cost). The memo is slotted by codec
///     name and subject. A slot's first read decodes and holds the content it
///     read, unhashed, so a single read hashes nothing. A later read of the
///     slot is served the held decode when its content is ordinally EQUAL to
///     the held content, which hashes nothing either. The first read whose
///     content differs hashes both contents once, keys the slot's decodes by
///     those hashes and releases the held content; from then on each read of
///     the slot hashes its own content and is served a decode only under an
///     equal hash. `Decodes` counts what the codecs actually ran.
///
/// **Why a served decode is always the decode of this read's content.** The
/// memo serves `d` to a read of content `c` only when `d` was produced by the
/// same-named codec from a content `c'` that is ordinally equal to `c`, or
/// whose SHA-256 equals `c`'s — the collision resistance D41 already relied
/// on. A codec is a pure function of its content (`ReadCodec`), so serving
/// `d` is indistinguishable from decoding `c`. Nothing about the store but its
/// content reaches the comparison, so a same-length rewrite inside one clock
/// tick decodes fresh. And the raw read itself is never memoised: each read
/// is its own journaled answer, so the memo can only ever serve a decode of
/// the bytes this read answered — on a resume, the journaled bytes (D39).
///
/// Mutable for the reason the run's cursor is: the plan fold it is threaded
/// through does not know it exists. It is deterministic under replay — the
/// same served answers, in the same order, rebuild the same ledger and memo.
[<Sealed>]
type Reads private (reader: EntryReader, refreshing: RefreshingReader option) =
    let slots =
        System.Collections.Generic.Dictionary<struct (string * string), ReadSlot>()

    let degraded = ResizeArray<ReadUnavailable>()
    let mutable decodes = 0
    let mutable contentHashes = 0

    let unavailable (subject: string) (cause: ReadCause) =
        let why = { Subject = subject; Cause = cause }

        if not (degraded.Contains why) then
            degraded.Add why

        why

    let hash (content: string) =
        contentHashes <- contentHashes + 1
        Fuaran.Core.Hash.sha256Hex content

    /// The decode of `content` the slot's memo holds, or a fresh one recorded
    /// under the slot's content key.
    let decodeIn (slot: struct (string * string)) (codec: ReadCodec<'T>) (content: string) : Result<'T, string> =
        let decode () =
            decodes <- decodes + 1
            codec.Decode content

        let byContent (keyed: System.Collections.Generic.Dictionary<string, obj>) =
            let key = hash content

            match keyed.TryGetValue key with
            | true, (:? Result<'T, string> as known) -> known
            | _ ->
                let fresh = decode ()
                keyed[key] <- box fresh
                fresh

        match slots.TryGetValue slot with
        | true, Unhashed(held, (:? Result<'T, string> as known)) when
            System.String.Equals(held, content, System.StringComparison.Ordinal)
            ->
            known
        | true, Unhashed(held, decoded) when not (System.String.Equals(held, content, System.StringComparison.Ordinal)) ->
            let keyed = System.Collections.Generic.Dictionary<string, obj>()
            keyed[hash held] <- decoded
            slots[slot] <- ByContent keyed
            byContent keyed
        | true, ByContent keyed -> byContent keyed
        | _ ->
            // The slot's first read — or a held decode another codec type
            // wrote under the same name, which is decoded again rather than
            // served.
            let fresh = decode ()
            slots[slot] <- Unhashed(content, box fresh)
            fresh

    /// A raw read, journaled through `journal` as its `ReadRecord`, decoded
    /// through `codec`.
    let typed
        (journal: (unit -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>)
        (codec: ReadCodec<'T>)
        (subject: string)
        (read: unit -> Result<string, string>)
        : Result<Read<'T>, string> =
        journal (fun () -> Ok(ReadRecord.encode (read ())))
        |> Result.bind ReadRecord.decode
        |> Result.map (fun raw ->
            match raw with
            | Error reason -> Read.Unavailable(unavailable subject (ReadCause.NotRead reason))
            | Ok content ->
                match decodeIn (struct (codec.Name, subject)) codec content with
                | Ok value -> Read.Available value
                | Error reason -> Read.Unavailable(unavailable subject (ReadCause.Undecodable(codec.Name, reason))))

    /// The run's typed reads over `reader` alone: `Refreshing` is refused.
    new(reader: EntryReader) = Reads(reader, None)

    /// The run's typed reads over `reader`.
    static member Over(reader: EntryReader) : Reads = Reads(reader, None)

    /// The run's typed reads over `reader` and its refreshing reader (Phase
    /// 2579, D86) — `plan.Read` and `plan.Refresh` under `Durable.runPlanning`,
    /// or `EntryReader.live` and `RefreshingReader.live` outside a durable run.
    static member Over(reader: EntryReader, refreshing: RefreshingReader) : Reads = Reads(reader, Some refreshing)

    /// Read `subject` through `read` — the store's content, or the host's
    /// reason it could not be read — and decode it through `codec`.
    member _.Read
        (codec: ReadCodec<'T>, subject: string, read: unit -> Result<string, string>)
        : Result<Read<'T>, string> =
        typed (reader subject) codec subject read

    /// `Read` after `refresh` (Phase 2579, D86): journaled once, under
    /// `ReadRefreshed`, and served on a resume without refreshing. A refresh
    /// that fails is the read's failure — `Read.Unavailable` with the
    /// refresh's reason, journaled as the read's answer — and the read is not
    /// attempted.
    member _.Refreshing
        (codec: ReadCodec<'T>, subject: string, refresh: Refresh, read: unit -> Result<string, string>)
        : Result<Read<'T>, string> =
        match refreshing with
        | None -> Error RefreshingReader.Unbound
        | Some refreshing ->
            // The refreshing reader performs the refresh, then the read; a
            // typed read answers a failure as its unavailability rather than
            // a halt, so the refresh's failure is carried into the read.
            let failed = ref None

            let carried =
                { refresh with
                    Perform =
                        fun () ->
                            failed.Value <-
                                match refresh.Perform() with
                                | Ok() -> None
                                | Error reason -> Some reason

                            Ok() }

            typed (fun answer -> refreshing subject carried answer) codec subject (fun () ->
                match failed.Value with
                | Some reason -> Error reason
                | None -> read ())

    /// The run's unavailable reads so far, distinct, in the order first read.
    member _.Degraded: ReadUnavailable list = List.ofSeq degraded

    /// The refusal a plan returns for the run's unavailable reads
    /// (`unavailable:read-unavailable: <subject> (<cause>); …`), or `None` when every
    /// read so far answered.
    member _.Refusal() : string option =
        ReadUnavailable.refusal (List.ofSeq degraded)

    /// How many decodes the codecs actually ran this run — the memo's evidence.
    member _.Decodes: int = decodes

    /// How many content hashes the memo computed this run (fuaran#2461): none
    /// until a slot's content moves. Internal — the evidence the tests read.
    member internal _.ContentHashes: int = contentHashes

// ============================================================================
//  A DERIVED VIEW is computed once per input value and journaled AS DERIVED
//  (Phase 2220, D47).
//
//  A read is the world's answer; a derived view is not a read. It is a PURE
//  projection over a value the run already holds — an index over a tree the
//  plan read, a component map over a relation — which several later steps of
//  the same program consult. Without it each step re-derives the projection,
//  or the host caches it outside the program, where neither the journal nor a
//  replay can see it.
//
//  `Derivations` is the run's ledger of them, beside `Reads`: a view is keyed
//  by its NAME and the CONTENT key of its input, computed at most once per run,
//  and each computation is journaled at its ordinal under `Derive` — the view
//  and the input's key, never the value, because the value is a pure function
//  of an input the journal already holds (the read that produced it), so a
//  resume recomputes it from the SERVED input exactly as `Reads` re-decodes the
//  served content (D41). A derived view over an unavailable read is
//  unavailable for the same reason, naming the same read, and is never
//  computed.
// ============================================================================

/// One derivation a run made: the view's NAME and the CONTENT key of the input
/// it was derived from — both log-safe, neither the value.
type Derivation = { View: string; Input: string }

module Derivation =

    /// The member a recorded derivation's view is journaled under.
    [<Literal>]
    let ViewMember = "view"

    /// The member a recorded derivation's input key is journaled under.
    [<Literal>]
    let InputMember = "input"

    /// The tier's refusal of a served record that is not a derivation.
    [<Literal>]
    let Malformed = "the journal's recorded derivation is not a derivation"

    /// The derivation's journal SUBJECT: `<view>@<input key>`, so a resume that
    /// would derive another view, or the same view over another input, at a
    /// derivation's ordinal is the divergence the durable tier refuses.
    let subject (derivation: Derivation) : string =
        derivation.View + "@" + derivation.Input

    /// The record of a derivation.
    let encode (derivation: Derivation) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ ViewMember, Fuaran.Core.JStr derivation.View
              InputMember, Fuaran.Core.JStr derivation.Input ]

    /// The derivation a record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<Derivation, string> =
        match recorded with
        | Fuaran.Core.JObj [ v, Fuaran.Core.JStr view; i, Fuaran.Core.JStr input ] when
            v = ViewMember && i = InputMember
            ->
            Ok { View = view; Input = input }
        | _ -> Error Malformed

/// How a run RECORDS a derivation (Phase 2220, D47): handed the derivation, it
/// answers the derivation the run's trace carries. Outside a durable run that
/// is the derivation itself (`DerivationRecorder.live`); `Durable.runDeriving`
/// hands the witness one that journals it at its ordinal under `Derive` and
/// serves the record on resume — the shape `EntryReader` and
/// `FindingRecorder` have, for the same reason.
type DerivationRecorder = Derivation -> Result<Derivation, string>

module DerivationRecorder =

    /// The recorder outside a durable run: the derivation, as made.
    let live: DerivationRecorder = Ok

    /// The capability a derivation is journaled under — never `ReadEntry`: a
    /// derivation reads nothing, and the journal says so.
    [<Literal>]
    let Capability = "Derive"

/// The step that GIVES BACK what a compensated act took (Phase 2852, D87),
/// addressed as the journal files it: its capability and its subject — a host
/// call's `host:<fn>` and none, a plan act's `PlanAct` and its name, a
/// performed op stage's `ApplyOps` and its content address
/// (`Durable.opSubject`). A compensation is DISCHARGED where a step at this
/// address, recorded after the declaration, completed with an answer; a step
/// that was refused, or left undecided, gave nothing back.
type Discharge =
    { Capability: string
      Subject: string option }

module Discharge =

    /// The host call to `fn`.
    let hostCall (fn: string) : Discharge =
        { Capability = "host:" + fn
          Subject = None }

    /// The plan-phase act of this name.
    let act (name: string) : Discharge =
        { Capability = PlanActor.Capability
          Subject = Some name }

/// A COMPENSATION a plan declares (Phase 2852, D87) once an act that TOOK
/// something has answered — a claim on a queue, a hold, a reservation. The
/// run's exit performs it unless the run reached `Until` first.
type Compensation =
    {
        /// The compensator, by the name the host registered it under
        /// (`DurableServices.compensating`) — journaled as the declaration's
        /// subject, a host's own log-safe vocabulary.
        Name: string
        /// What the compensator is handed: what it gives back, in the host's
        /// own encoding — the taking act's ticket. Journaled with the
        /// declaration, so the run's exit can perform it from the journal
        /// alone, whatever the plan reached on that run.
        Argument: Fuaran.Core.JVal
        /// The later step that gives the thing back on the run's own path.
        Until: Discharge
    }

/// What the host registers to PERFORM a compensation (Phase 2852, D87): the
/// act that gives back, handed the declaration's argument, and what
/// repeating it does — read only where a process died inside it, so the
/// journal shows it attempted with no answer.
type Compensator =
    { Idempotency: IdempotencyFacet
      Perform: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string> }

/// How a plan DECLARES a compensation (Phase 2852, D87): after the act that
/// took something has answered, handed what gives it back and the step that
/// discharges it. Outside a durable run there is no exit the interpreter
/// performs (`CompensationRecorder.live`); `Durable.runPlanning` hands the
/// witness one bound to the run, which journals the declaration at its
/// ordinal under `Compensates` and refuses a compensator the host has not
/// registered — so a plan never takes on what its run cannot give back.
type CompensationRecorder = Compensation -> Result<unit, string>

module CompensationRecorder =

    /// The recorder outside a durable run: the declaration is accepted and
    /// nothing is journaled or performed — no interpreter owns that run's
    /// exits, so a host that runs a plan live gives back on its own path.
    let live: CompensationRecorder = fun _ -> Ok()

    /// The capability a DECLARATION is journaled under, the compensator's
    /// name its subject: Program's own record, like a finding — it reaches
    /// nothing.
    [<Literal>]
    let Capability = "Compensates"

    /// The capability a PERFORMED compensation is journaled under, at an
    /// ordinal after every step the run recorded, the subject
    /// `<name>@<the declaration's ordinal>`: an act of the run's exit, outside
    /// the staging, as a plan act is outside it.
    [<Literal>]
    let PerformedCapability = Journal.CompensationCapability

    /// The tier's refusal of a declaration whose compensator the host has not
    /// registered, the name after the colon.
    [<Literal>]
    let Unregistered = "durable-compensation-unregistered"

/// How a declaration is journaled (Phase 2852, D87): the argument and the
/// discharge's address, as the declaration's completed value.
module CompensationRecord =

    /// The tier's refusal of a served record that is not a declaration's.
    [<Literal>]
    let Malformed = "the journal's recorded compensation is not a declaration"

    /// The record of a declaration.
    let encode (compensation: Compensation) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ "argument", compensation.Argument
              "until",
              Fuaran.Core.JObj(
                  [ "capability", Fuaran.Core.JStr compensation.Until.Capability ]
                  @ (compensation.Until.Subject
                     |> Option.map (fun subject -> "subject", Fuaran.Core.JStr subject)
                     |> Option.toList)
              ) ]

    /// The argument and the discharge a record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<Fuaran.Core.JVal * Discharge, string> =
        match recorded with
        | Fuaran.Core.JObj [ "argument", argument; "until", Fuaran.Core.JObj until ] ->
            match until with
            | [ "capability", Fuaran.Core.JStr capability ] ->
                Ok(
                    argument,
                    { Capability = capability
                      Subject = None }
                )
            | [ "capability", Fuaran.Core.JStr capability; "subject", Fuaran.Core.JStr subject ] ->
                Ok(
                    argument,
                    { Capability = capability
                      Subject = Some subject }
                )
            | _ -> Error Malformed
        | _ -> Error Malformed

/// **What a durable run hands a witness's plan** (Phase 2222, D63): the run's
/// entry reader (D39), its derivation recorder (D47), its plan actor, its
/// refreshing reader (D86) and its compensation recorder (D87) — each
/// journaled at its ordinal under its own capability and served on a resume.
/// One record rather than one curried argument per recorder, so a witness that
/// reads, derives AND acts is built by one `Durable.runPlanning`, and a further
/// plan-phase recorder is a field rather than another `run*` — which is how
/// `Refresh` (Phase 2579, D86) and `Compensate` (Phase 2852, D87) joined.
type PlanRecorders =
    { Read: EntryReader
      Derive: DerivationRecorder
      Act: PlanActor
      Refresh: RefreshingReader
      Compensate: CompensationRecorder }

module PlanRecorders =

    /// The recorders outside a durable run: the live read, the derivation as
    /// made, the act performed, the refresh and then the read, the
    /// compensation accepted and never performed — nothing journaled, nothing
    /// served.
    let live: PlanRecorders =
        { Read = EntryReader.live
          Derive = DerivationRecorder.live
          Act = PlanActor.live
          Refresh = RefreshingReader.live
          Compensate = CompensationRecorder.live }

/// A pure view of an input value (Phase 2220, D47): its NAME, the CONTENT key
/// of an input — equal inputs must have equal keys, and two inputs that differ
/// must not share one, so a key is a content address, never a reference or a
/// metadata stamp — and the derivation itself, a pure function of the input.
type DerivedView<'T, 'V> =
    { Name: string
      Key: 'T -> string
      Derive: 'T -> 'V }

module DerivedView =

    /// A view keyed by a SHA-256 over the input's canonical form — the content
    /// address `Durable.opSubject` and a finding's subject use. `canonical`
    /// must render equal inputs to equal text.
    let ofContent (name: string) (canonical: 'T -> string) (derive: 'T -> 'V) : DerivedView<'T, 'V> =
        { Name = name
          Key = fun input -> ProgramWire.ContentAddressPrefix + Fuaran.Core.Hash.sha256Hex (canonical input)
          Derive = derive }

/// **The derived views of ONE run** (Phase 2220, D47), over the run's
/// `DerivationRecorder` — built per run beside the run's `Reads`, inside the
/// `witnessOf` a host hands `Durable.runDeriving` (or over
/// `DerivationRecorder.live` outside a durable run):
///
///   * `Of(view, input)` answers the view of `input`, computing it only the
///     first time the run asks for that view over an input with that content
///     key; that first computation is recorded through the recorder (journaled
///     under `Derive`) before it runs. An `Error` is the TIER's — the
///     derivation diverged on a resume, or one view name was asked at two
///     value types — and the plan halts on it.
///   * `OfRead(view, read)` is the same over a TYPED read (D41): an
///     unavailable read derives nothing and answers `Read.Unavailable` with the
///     read's own reason, so the commit step's refusal still names the read
///     that could not answer.
///   * The input's key is computed once per input VALUE the run hands it: the
///     run remembers, by reference, the key of an input object it has keyed,
///     so a step that consults the view of a tree it already keyed computes no
///     second content address. The reference is a cache of the key, never the
///     key itself — the journal and the memo only ever see the content key.
///   * `Derived` lists the run's derivations in the order first made, and
///     `Computations` counts what the views actually computed.
///
/// Mutable for the reason `Reads` is; deterministic under replay for the same
/// reason: the same served inputs, consulted in the same order, rebuild the
/// same ledger.
[<Sealed>]
type Derivations(recorder: DerivationRecorder) =
    let memo = System.Collections.Generic.Dictionary<string, obj>()

    let keys =
        System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<obj, string>>()

    let derived = ResizeArray<Derivation>()
    let mutable computations = 0

    let keyOf (view: DerivedView<'T, 'V>) (input: 'T) : string =
        let boxed = box input

        if isNull boxed || typeof<'T>.IsValueType then
            view.Key input
        else
            let known =
                match keys.TryGetValue view.Name with
                | true, known -> known
                | _ ->
                    let fresh =
                        System.Collections.Generic.Dictionary<obj, string>(HashIdentity.Reference)

                    keys[view.Name] <- fresh
                    fresh

            match known.TryGetValue boxed with
            | true, key -> key
            | _ ->
                let key = view.Key input
                known[boxed] <- key
                key

    /// The run's derived views over `recorder`.
    static member Over(recorder: DerivationRecorder) : Derivations = Derivations recorder

    /// The view of `input`, computed at most once per run per input content.
    member _.Of(view: DerivedView<'T, 'V>, input: 'T) : Result<'V, string> =
        let derivation =
            { View = view.Name
              Input = keyOf view input }

        let slot = Derivation.subject derivation

        match memo.TryGetValue slot with
        | true, (:? 'V as known) -> Ok known
        | true, _ -> Error("derived view " + view.Name + " was asked at two value types")
        | _ ->
            recorder derivation
            |> Result.bind (fun recorded ->
                if recorded <> derivation then
                    Error(Derivation.Malformed + ": " + Derivation.subject recorded)
                else
                    computations <- computations + 1
                    let value = view.Derive input
                    memo[slot] <- box value
                    derived.Add derivation
                    Ok value)

    /// The view of a TYPED read: unavailable, naming the read, when the read
    /// was; otherwise `Of` over the value read.
    member this.OfRead(view: DerivedView<'T, 'V>, read: Read<'T>) : Result<Read<'V>, string> =
        match read with
        | Read.Unavailable why -> Ok(Read.Unavailable why)
        | Read.Available value -> this.Of(view, value) |> Result.map Read.Available

    /// The run's derivations so far, in the order first made.
    member _.Derived: Derivation list = List.ofSeq derived

    /// How many derivations the views actually computed this run — the memo's
    /// evidence.
    member _.Computations: int = computations

/// A step re-invoked despite the journal being unable to say whether it already
/// ran.
///
/// The host may be configured to accept that — and where it is, it MUST record
/// that it did. This record is that obligation as a value, so the recording is
/// something a caller RECEIVES rather than something it is trusted to remember:
/// an override that produced no record would be indistinguishable afterwards
/// from a step that had been safe all along. The same shape, for the same
/// reason, as the resume-replay override record beside it.
type DurableOverrideRecord =
    { Step: int
      Capability: string
      Idempotency: IdempotencyFacet }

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

/// A STANDING CONDITION on a journaled plan-phase answer (Phase 2793, D70): a
/// named check, answered by the host from the present world, of whether the
/// answer the journal holds still stands. Asked on a resume that would serve
/// that answer, never on a first run and never on a completed one; a host
/// that cannot tell answers `false`, and the answer is re-made.
type StandingCondition =
    {
        /// The check's name — journaled with what it answered, so a reader of
        /// the journal sees which check re-made the plan.
        Name: string
        /// Handed the answer the journal holds; `true` where it still stands.
        Stands: Fuaran.Core.JVal -> bool
    }

/// What one invocation DID to the world, counted off its journal alone
/// (Phase 2579, D86): reads, the refreshes among them, and effects, apart —
/// so a run that read six times and refreshed once reads "6 reads, 1 refresh,
/// 0 effects", never "7 reads" or "1 effect". Each count is of PERFORMANCES,
/// the `Attempted` records a step leaves each time it is performed: a step a
/// resume is served counts nothing again, and one performed again (retried,
/// re-made, re-invoked) counts each time, because each time it reached the
/// world. Program's own records — a finding, a derivation, a limit decision,
/// a compensation's declaration (D87), the invocation marker — are none of
/// the three.
type RunTally =
    {
        /// Plan-phase reads of the world: entry reads, refreshing reads, a
        /// stored collection's extent, the host clock.
        Reads: int
        /// The reads among `Reads` that refreshed what they read first.
        Refreshes: int
        /// Steps that act outside the run: host calls, performed op stages,
        /// staged queries (the host could not declare them a pure read),
        /// plan-phase acts and performed compensations (D87).
        Effects: int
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
    /// in ordinal order, each through `decode` — the trace readers below share
    /// it (Phase 2220 folded the second copy into this one). A step attempted
    /// with no recorded result contributes nothing.
    let private completedRecords
        (capability: string)
        (decode: Fuaran.Core.JVal -> Result<'T, string>)
        (journal: EffectJournal)
        (invocation: string)
        : Result<'T list, string> =
        let recorded = journal.Read invocation

        recorded
        |> List.filter (fun entry -> entry.Capability = capability)
        |> List.map (fun entry -> entry.Step)
        |> List.distinct
        |> List.sort
        |> List.fold
            (fun acc step ->
                acc
                |> Result.bind (fun made ->
                    match Journal.stepOf recorded step with
                    | JournaledStep.Value value -> decode value |> Result.map (fun record -> record :: made)
                    | _ -> Ok made))
            (Ok [])
        |> Result.map List.rev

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
        // Mutable for one reason (Phase 2793, D70): a standing condition that
        // FALLS on this resume re-makes the plan from its ordinal, and the
        // check record it appends is added here too, so every later ordinal
        // of this run reads the journal's `current` records — unrun.
        let mutable recorded = services.Journal.Read invocation

        // The ordinal of the next performer invocation. Mutable because the
        // fold it is threaded through does not know this interpreter exists —
        // which is the price of not forking the fold, and a price worth paying:
        // the alternative is a second stage fold that has to be kept in step
        // with the first by hand.
        let mutable cursor = 0

        let replayed = ResizeArray<int>()
        let invoked = ResizeArray<int>()
        let indeterminate = ResizeArray<int>()
        let overrides = ResizeArray<DurableOverrideRecord>()
        let retried = ResizeArray<int>()
        let retryable = ResizeArray<int>()
        let remade = ResizeArray<int>()
        let compensated = ResizeArray<int>()
        let uncompensated = ResizeArray<string>()
        let exitSteps = ResizeArray<int>()
        let complete = Journal.isComplete recorded

        // A run whose exit has PERFORMED a compensation (Phase 2852, D87) has
        // begun giving back what it took: a resume serves what the journal
        // answered and attempts nothing the run planned, asks no standing
        // condition, and goes on only with the compensations still owed —
        // which is what `exiting` lets through.
        let compensating = Journal.compensating recorded

        let mutable exiting = false

        // Whether the run may OWE a compensation: its journal held a
        // declaration at entry, or its plan made one.
        let mutable declaring =
            recorded
            |> List.exists (fun entry -> entry.Capability = DeclareCompensationCapability)

        let append (step: int) (capability: string) (subject: string option) (phase: JournalPhase) =
            services.Journal.Append
                { Invocation = invocation
                  Step = step
                  Capability = capability
                  Subject = subject
                  Phase = phase }

        /// Attempt, invoke, record. The order is the whole contract: the
        /// `Attempted` record is written BEFORE the performer, so a process that
        /// dies inside the performer leaves the step readable as indeterminate
        /// rather than as never-attempted. A refusal is recorded with the
        /// PARTIAL the performer reported beside its reason (Phase 2224, D68)
        /// — after the performer returned, like a completion, so a death
        /// inside the performer records no partial and stays indeterminate.
        /// A refusal is classed when it is recorded (Phase 2792, D69): the
        /// host's classifier, met with the step's repeat-safety where the
        /// refusal performed something — a partial is retried only where
        /// repeating the step is harmless by its own shape.
        let invoke
            (step: int)
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option> =
            append step capability subject JournalPhase.Attempted
            // Nothing below this line runs if the performer does not return.
            // That is not an omission — it is the crash this interpreter exists
            // to survive, and the journal is what it leaves behind.
            let result = performer args
            invoked.Add step

            let retrySafe (reason: string) (partial: Fuaran.Core.JVal option) =
                (partial.IsNone || declared = IdempotencyFacet.Idempotent)
                && services.Retryable
                    { Capability = capability
                      Subject = subject
                      Reason = reason }

            append
                step
                capability
                subject
                (match result with
                 | Ok value -> JournalPhase.Completed value
                 | Error(reason, partial) when retrySafe reason partial ->
                     retryable.Add step
                     JournalPhase.RefusedRetryable(reason, partial)
                 | Error(reason, partial) -> JournalPhase.Refused(reason, partial))

            result

        /// The standing condition declared on a step, by its capability and
        /// subject (Phase 2793, D70) — only a read's or an act's can carry one.
        /// A refreshing read stands on its read's condition (Phase 2579, D86),
        /// asked of the answer its record carries beside the refresh.
        let standingOf (capability: string) (subject: string option) : StandingCondition option =
            subject
            |> Option.bind (fun subject ->
                if capability = RefreshReadCapability then
                    Map.tryFind (EntryReadCapability, subject) services.Standing
                    |> Option.map (fun condition ->
                        { condition with
                            Stands =
                                fun recorded ->
                                    match RefreshRecord.decode recorded with
                                    | Ok(_, answer) -> condition.Stands answer
                                    | Error _ -> false })
                else
                    Map.tryFind (capability, subject) services.Standing)

        /// Whether the journaled answer at `step` is PINNED (Phase 2793, D70):
        /// some step recorded after it — and planned on it, since the plan is
        /// deterministic over its answers — may have changed the world. A
        /// refusal that performed nothing reached nothing; the plan's reads
        /// and records change nothing outside the run; a step carrying a
        /// condition of its own is one the host declared is re-made when its
        /// world moved. Anything else pins, whatever its record — `Attempted`
        /// alone included — and whatever its repeat-safety: a re-plan does not
        /// repeat a call, it performs the one the new answer plans, and the
        /// earlier performance stands in the world beside it.
        let pinned (step: int) : bool =
            // A refresh moves a cache or a ref, which no later step of the
            // run acts on (Phase 2579, D86): it pins nothing, as a read does.
            let changesNothingOutside (capability: string) =
                capability = EntryReadCapability
                || capability = RefreshReadCapability
                || capability = ExtentReader.Capability
                || capability = FindingCapability
                || capability = DeriveCapability
                || capability = ClockCapability
                || capability = LimitCapability
                || capability = DeclareCompensationCapability

            recorded
            |> List.map _.Step
            |> List.distinct
            |> List.exists (fun later ->
                later > step
                && match Journal.stepOf recorded later with
                   | JournaledStep.Unrun
                   | JournaledStep.Refusal(_, None)
                   | JournaledStep.Retryable(_, None) -> false
                   | _ ->
                       match Journal.capabilityOf recorded later with
                       | None -> false
                       | Some capability ->
                           not (changesNothingOutside capability)
                           && (standingOf capability (Journal.subjectOf recorded later |> Option.flatten)).IsNone)

        /// ONE wrapper for every performer the perform phase reaches — a host
        /// call's (`capability` = `host:<fn>`, no subject) and an op stage's
        /// (`ApplyOps`, the op's content address). `declared` is what the host
        /// said about repeating THIS performer. The model's `decide` + `replay`
        /// (`proofs/Staging.fst`). A refusal carries the PARTIAL the performer
        /// reported, encoded, beside its reason (Phase 2224, D68) — journaled
        /// with the `Refused` record and served back from it on a resume;
        /// every performer but an op stage's refuses with `None` there, and
        /// `wrapAt` below is this wrapper over those.
        let wrapAtWith
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (refusal: unit -> string option)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option> =
            let step = cursor
            cursor <- step + 1

            // The operator controls' refusal (Phase 1983) is asked only where the
            // performer WOULD be invoked, and before the `Attempted` record: a
            // refused stage reached nothing, so the effect journal has nothing to
            // say about it, and no override is recorded for a re-invocation that
            // did not happen.
            // A run that has begun compensating (Phase 2852, D87) attempts
            // only what its exit still owes.
            let attempt (beforeInvoking: unit -> unit) =
                match refusal () with
                | Some reason -> Error(reason, None)
                | None when compensating && not exiting -> Error(DurableCode.RunCompensated, None)
                | None ->
                    beforeInvoking ()
                    invoke step capability subject declared performer args

            let previous = Journal.capabilityOf recorded step

            let diverged =
                match previous, Journal.subjectOf recorded step with
                | Some previous, Some previousSubject -> previous <> capability || previousSubject <> subject
                | _ -> false

            // The recomputation reached a different call here than the recorded
            // run did — another arm, or the same arm over another op — or, on a
            // replay of a run that has COMPLETED, a call where the run recorded
            // nothing (D94). Serving a recorded answer would be delivering one
            // call's result to another, and there is none to serve for the
            // second; refusing is the only safe reading, and the handler rolls
            // back around it. Where either side is the plan's ENTRY READ (Phase
            // 2165), the resume would PLAN differently from the run it resumes,
            // and the refusal names the read. Where either side is a plan-phase
            // ACT (Phase 2222), it names the act first: an act changed is not a
            // world moved, and a resume that would skip or swap a performed act
            // is the graver divergence of the two.
            let divergence () =
                let recordedSubject () =
                    Journal.subjectOf recorded step |> Option.flatten |> Option.defaultValue ""

                // A refreshing read is an entry read here (Phase 2579, D86):
                // a resume that adds or drops a refresh reads differently.
                let readsAtEntry (capability: string) =
                    capability = EntryReadCapability || capability = RefreshReadCapability

                let code =
                    if capability = PlanActCapability then
                        DurableCode.planActDiverged (subject |> Option.defaultValue "")
                    elif previous = Some PlanActCapability then
                        DurableCode.planActDiverged (recordedSubject ())
                    elif readsAtEntry capability then
                        DurableCode.entryReadDiverged (subject |> Option.defaultValue "")
                    elif previous |> Option.exists readsAtEntry then
                        DurableCode.entryReadDiverged (recordedSubject ())
                    else
                        DurableCode.ReplayDivergence

                Error(code, None)

            if diverged then
                divergence ()
            else
                match Journal.stepOf recorded step with
                // A served answer that STANDS ON A CONDITION (Phase 2793, D70)
                // is checked before it is served, on a resume of a run that
                // has not completed and while nothing after it pins it; what
                // the host answered is journaled. One that fell is performed
                // again here, and the check record — added to this run's
                // snapshot as to the journal — voids every later ordinal's
                // records, so the plan is re-made on the new answer.
                | JournaledStep.Value value ->
                    let stands =
                        match standingOf capability subject with
                        | Some condition when not complete && not compensating && not (pinned step) ->
                            let stands = condition.Stands value

                            let check =
                                { Invocation = invocation
                                  Step = step
                                  Capability = capability
                                  Subject = subject
                                  Phase = JournalPhase.Checked(condition.Name, stands) }

                            services.Journal.Append check

                            if not stands then
                                recorded <- recorded @ [ check ]

                            stands
                        | _ -> true

                    if stands then
                        replayed.Add step
                        Ok value
                    else
                        attempt (fun () -> remade.Add step)
                | JournaledStep.Refusal(reason, partial) ->
                    replayed.Add step
                    Error(reason, partial)
                // A RETRYABLE refusal (Phase 2792, D69) is performed again, at
                // this ordinal, as an unrun step is — unless the run has
                // completed: a complete invocation is replayed to recompute its
                // outcome and reaches no performer, so it serves the refusal.
                | JournaledStep.Retryable(reason, partial) when complete ->
                    replayed.Add step
                    Error(reason, partial)
                | JournaledStep.Retryable _ -> attempt (fun () -> retried.Add step)
                // A step a COMPLETED run holds no record for (D94) has diverged
                // from the run its replay recomputes, which reaches no
                // performer; a run that has begun compensating answers its
                // planned steps as it always did, below.
                | JournaledStep.Unrun when complete && not (compensating && not exiting) -> divergence ()
                | JournaledStep.Unrun -> attempt ignore
                // A step the host RECONCILED (Phase 2904, D76) never reaches
                // this arm for the attempt it reconciled: the journal reads it
                // as a value or as unrun, above. A retry that died inside its
                // performer does (Phase 2924, D89): it is undecided like any
                // attempt with no result, never retried again unasked.
                // On a replay of a run that has COMPLETED (D93) it answers the
                // default refusal and is listed undecided, whatever the
                // performer's declaration and the override: a complete
                // invocation reaches no performer.
                | JournaledStep.Indeterminate _ when not complete && declared = IdempotencyFacet.Idempotent ->
                    // Re-invoking costs nothing by the performer's own
                    // declared shape, so the window closes without a
                    // policy and without an override to record.
                    attempt ignore
                | JournaledStep.Indeterminate _ when not complete && services.ReinvokeIndeterminate ->
                    attempt (fun () ->
                        overrides.Add
                            { Step = step
                              Capability = capability
                              Idempotency = declared })
                | JournaledStep.Indeterminate _ ->
                    indeterminate.Add step
                    Error(DurableCode.IndeterminateStep, None)

        /// `wrapAtWith` over a performer whose refusal is a reason alone — every
        /// performer the perform phase reaches but the op stage's.
        let wrapAt
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (refusal: unit -> string option)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string> =
            wrapAtWith
                capability
                subject
                declared
                refusal
                (fun args -> performer args |> Result.mapError (fun reason -> reason, None))
                args
            |> Result.mapError fst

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
                    declaring <- true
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
                  Compensate = journalCompensation }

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

        // THE EXIT (Phase 2852, D87): every declared compensation the run did
        // not discharge is performed, last declared first, each through the
        // one wrapper at an ordinal of its own — the ordinal its record
        // already holds, where an earlier exit recorded it, or one past every
        // step the journal holds. The declarations are read off the journal,
        // not off this run's plan, so an exit performs what a run declared
        // whatever its own plan reached. A compensation that answered is
        // served; one that refused retryably is performed again; one left
        // undecided closes by its declared repeat-safety, as any step does.
        // Answers the number of compensations the exit owed.
        let compensateOwed () : int =
            let entries = Journal.current (services.Journal.Read invocation)
            let steps = entries |> List.map _.Step |> List.distinct |> List.sort

            let at (capability: string) (subject: string option) (step: int) =
                Journal.capabilityOf entries step = Some capability
                && Journal.subjectOf entries step = Some subject

            let discharged (declared: int) (until: Discharge) =
                steps
                |> List.exists (fun step ->
                    step > declared
                    && at until.Capability until.Subject step
                    && match Journal.stepOf entries step with
                       | JournaledStep.Value _ -> true
                       | _ -> false)

            let owed =
                steps
                |> List.choose (fun step ->
                    match
                        Journal.capabilityOf entries step, Journal.subjectOf entries step, Journal.stepOf entries step
                    with
                    | Some capability, Some(Some name), JournaledStep.Value recorded when
                        capability = DeclareCompensationCapability
                        ->
                        Some(step, name, CompensationRecord.decode recorded)
                    | _ -> None)
                |> List.filter (fun (declared, _, record) ->
                    match record with
                    | Ok(_, until) -> not (discharged declared until)
                    | Error _ -> true)
                |> List.rev

            let mutable fresh = (List.fold max (cursor - 1) steps) + 1

            for declared, name, record in owed do
                match record, Map.tryFind name services.Compensators with
                | Ok(argument, _), Some compensator ->
                    let subject = Some(sprintf "%s@%d" name declared)

                    let step =
                        match steps |> List.tryFind (at CompensateCapability subject) with
                        | Some recordedAt -> recordedAt
                        | None ->
                            let step = fresh
                            fresh <- step + 1
                            step

                    cursor <- step
                    exitSteps.Add step

                    let answered =
                        wrapAt
                            CompensateCapability
                            subject
                            compensator.Idempotency
                            (fun () -> None)
                            (fun _ -> compensator.Perform argument)
                            (Fuaran.Core.JObj [])

                    match answered with
                    | Ok _ -> compensated.Add step
                    | Error _ when retryable.Contains step || indeterminate.Contains step -> ()
                    | Error _ -> uncompensated.Add name
                | _ -> uncompensated.Add name

            List.length owed

        // A run that holds no declaration, recorded before or made by this
        // run, owes nothing, and its exit reads nothing more.
        let compensateOnExit () : int =
            exiting <- true
            if declaring then compensateOwed () else 0

        // The invocation marker (see below), written once, by the run that
        // completes the invocation.
        let mark (committed: bool) =
            append
                Journal.InvocationStep
                Journal.InvocationCapability
                None
                (JournalPhase.Completed(Fuaran.Core.JStr(if committed then "committed" else "uncommitted")))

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
            with _ ->
                let owed = compensateOnExit ()

                if owed > 0 && compensated.Count = owed && not complete then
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
                let open' = compensated.Count < owed

                open',
                (if open' then
                     retryable |> Seq.filter exitSteps.Contains |> List.ofSeq
                 else
                     [])
            else
                let resumable =
                    not outcome.Committed && (retryable.Count > 0 || indeterminate.Count > 0)

                resumable, (if resumable then List.ofSeq retryable else [])

        if not complete && not resumable then
            mark outcome.Committed

        { Outcome = outcome
          Replayed = List.ofSeq replayed
          Invoked = List.ofSeq invoked
          Indeterminate = List.ofSeq indeterminate
          Overrides = List.ofSeq overrides
          Retried = List.ofSeq retried
          Retryable = toRetry
          Remade = List.ofSeq remade
          Compensated = List.ofSeq compensated
          Uncompensated = List.ofSeq uncompensated },
        breaches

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
            (fun witness planned -> Invariants.breaches witness invariants planned.Tree planned.Bindings)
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

    /// This interpreter's answer to a call action the shared fold recognised —
    /// the direct placement's arm, with the durable interpreter behind it.
    ///
    /// One EVENT may reach several call actions, and each is its own invocation:
    /// they are numbered in fold order under the event's id, which is
    /// deterministic for the same reason the step ordinals are. A caller
    /// resuming an event therefore resumes each of its handlers against its own
    /// journal, rather than against a shared one where the second handler's
    /// steps would be read as the first's.
    ///
    /// `opRefusal` is `runGuarded`'s, asked for every handler this arm answers
    /// (Phase 1983); `arm` passes the refusal that never refuses.
    let internal armGuarded
        (services: DurableServices)
        (invocation: string)
        (opRefusal: unit -> string option)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        let mutable index = 0

        { ReadExtent = ExtentReader.live
          Answer =
            fun nodeId endpoint bindings tally ->
                match Map.tryFind endpoint host.Handlers with
                | None ->
                    Some
                        { Store = bindings
                          Effects = []
                          Diagnostics = []
                          Placement =
                            { tally with
                                Diagnostics = tally.Diagnostics @ [ ServerDiagnostic.HandlerUnregistered ] } }
                | Some handler ->
                    let ordinal = index
                    index <- ordinal + 1

                    // The host's own op performance rides into the run (Phase
                    // 1980), so a session whose ops reach the world is covered
                    // by the journal exactly as its host calls are.
                    let durable =
                        runGuarded
                            (fun _ -> host.Witness)
                            services
                            (sprintf "%s/%d" invocation ordinal)
                            (ServerServices.effects host)
                            host.OpPerformance
                            opRefusal
                            host.Sources
                            nodeId
                            handler
                            { Tree = tally.Tree
                              Bindings = bindings }

                    let outcome = durable.Outcome

                    Some
                        { Store = outcome.Store.Bindings
                          Effects = outcome.ClientEffects
                          Diagnostics = []
                          Placement =
                            { Tree = outcome.Store.Tree
                              Committed = tally.Committed && outcome.Committed
                              Performed = tally.Performed @ outcome.Performed
                              Patches = tally.Patches @ outcome.Patches
                              Notifications = tally.Notifications @ outcome.Notifications
                              Flow = tally.Flow @ outcome.Flow
                              Receipts = tally.Receipts @ outcome.Receipts
                              Findings = tally.Findings @ outcome.Findings
                              Diagnostics = tally.Diagnostics @ outcome.Diagnostics } } }

    /// This interpreter's answer to a call action the shared fold recognised —
    /// `armGuarded` with no control in force.
    let arm
        (services: DurableServices)
        (invocation: string)
        (host: ServerServices<'Node, 'Action, 'Expr, 'Store, 'Op, 'Effect>)
        : HandlerArm<'Store, 'Effect, HandlerTally<'Node, 'Op>> =
        armGuarded services invocation (fun () -> None) host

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
        let state = Controls.stateOf controls.Journal controls.Scope
        let refusals = ResizeArray<ControlRefusal>()
        let controlled = Controls.apply refusals.Add state registry

        let opRefusal = Controls.opStageRefusal refusals.Add state

        { Durable =
            Durable.runGuarded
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
          Controls = state
          Refusals = List.ofSeq refusals }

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
        let state = Controls.stateOf controls.Journal controls.Scope

        Durable.armGuarded
            services
            invocation
            (Controls.opStageRefusal record state)
            { host with
                Effects = Controls.apply record state host.Effects }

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
