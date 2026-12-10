namespace Fuaran.Program.Server

open Fuaran.Program.Bounded

// ============================================================================
//  The EFFECT JOURNAL — the durable-execution contract, as a port.
//
//  This file names a CONTRACT, never an engine. Durable execution is a
//  well-understood discipline with several implementations, and what they share
//  is exactly two obligations:
//
//    DETERMINISTIC REPLAY   re-running a program from its entry state
//                           reproduces every step it took.
//    EFFECT JOURNALING      the steps a re-run cannot reproduce — the ones
//                           whose result came from outside — are RECORDED, and
//                           a re-run reads the record instead of repeating the
//                           step.
//
//  Nothing below names a product, a protocol or a hosted service, and nothing
//  should be added that does: the whole value of writing the contract down is
//  that a host may satisfy it with a table, a log file, or somebody else's
//  workflow engine, and this placement cannot tell which.
//
//  ── Two records per step, not one ───────────────────────────────────────────
//  A step is journaled TWICE: `Attempted` before the effect runs and
//  `Completed` / `Refused` after it returns. One record would be enough if a
//  crash could not land between the effect and the write — and that is exactly
//  where a crash can land, because the effect commits in a system this host does
//  not own and the journal is a second system.
//
//  So the three readable states of a step are:
//
//    nothing recorded          the effect never ran. Run it.
//    `Attempted` + a result    the effect ran and its answer is known. SERVE the
//                              answer; do not run it again.
//    `Attempted` alone         INDETERMINATE. The effect may have run and may
//                              not, and no amount of engineering here can tell
//                              the difference — the record and the effect are
//                              not one transaction.
//
//  The third state is not a defect in this design; it is where "exactly once"
//  genuinely ends, and `Facets.fs` beside this file is the vocabulary for saying
//  so out loud rather than rounding it up. What CAN decide it is the system the
//  effect committed in, and a host that has asked it records the answer
//  (`Journal.reconcile`, Phase 2904): a record of its own, naming who decided.
//
//  ── What a journal entry may carry ──────────────────────────────────────────
//  The same rule the rest of this placement keeps: the CAPABILITY, never the
//  payload. An entry names the step's ordinal and its derived capability, and
//  carries the effect's own RESULT because a replay has to serve it — that value
//  is the host performer's answer, of the same class as the reason text a
//  `PerformFailed` already surfaces verbatim. A journal never records a
//  handler's arguments, a pipeline, or an endpoint.
// ============================================================================

/// What a host decided about a step the journal holds as attempted with no
/// result (Phase 2904, D76), having learned it from the system the effect
/// commits in. How it learned is the host's: Program records the decision and
/// who made it, never the evidence.
[<RequireQualifiedAccess>]
type Reconciliation =
    /// The effect committed, and `answer` is what its performer would have
    /// answered. A resume serves it as it serves a completed step's answer
    /// and reaches no performer.
    | Committed of answer: Fuaran.Core.JVal
    /// The effect did not commit. A resume performs the step once at its
    /// ordinal, as it performs a step never run.
    | NotCommitted

/// How far one journaled step got.
///
/// Three arms and not two: `Attempted` is a state a step can be LEFT in, not
/// merely a moment it passes through, and collapsing it into "no record" would
/// turn the indeterminate window into a silent re-run.
[<RequireQualifiedAccess>]
type JournalPhase =
    /// The step is about to run. Written BEFORE the effect, so a crash during
    /// the effect leaves this record behind and the step is readable as
    /// indeterminate rather than as never-attempted.
    | Attempted
    /// The step ran and returned this value. Written AFTER.
    | Completed of value: Fuaran.Core.JVal
    /// The step ran and the performer refused. `reason` is the host performer's
    /// own text — the same value a `PerformFailed` diagnostic already carries.
    /// `partial` (Phase 2224, D68) is what the performer performed before it
    /// refused, where it said so: an op stage's partial receipt, encoded as a
    /// completed one is (`OpReceipt.encode`), so a resume is served the dead
    /// run's partial writes as it is served its completed ones. `None` for a
    /// host call, a read, and an op stage whose failure performed nothing.
    /// Written AFTER, like `Completed`: a step the performer never returned
    /// from has no partial and stays `Attempted` alone, indeterminate.
    | Refused of reason: string * partial: Fuaran.Core.JVal option
    /// The step ran and the performer refused, and the refusal was classed
    /// RETRYABLE when it was recorded (Phase 2792, D69): its cause lies outside
    /// the run and can pass, so a resume performs the step again at this
    /// ordinal rather than serving the refusal. The host classes it
    /// (`DurableServices.classingRetryable`); a refusal that recorded a
    /// `partial` is classed retryable only where the step repeats freely.
    /// Written AFTER, like `Refused`, with the same members.
    | RefusedRetryable of reason: string * partial: Fuaran.Core.JVal option
    /// A resume asked the step's STANDING CONDITION of the answer it would
    /// serve (Phase 2793, D70): `condition` is the check's name, `stands`
    /// what the host answered from the present world. Not a result — the
    /// answer recorded before it is still the step's — except that a check
    /// that FELL supersedes every record appended before it at its ordinal
    /// or a later one (`Journal.current`): the answer is performed again,
    /// and the plan re-made from there.
    | Checked of condition: string * stands: bool
    /// The host RECONCILED the step (Phase 2904, D76): it was attempted with no
    /// result, and `actor` — the host's own name for whoever answers for the
    /// decision — recorded the `verdict`. Written by `Journal.reconcile`, never
    /// by the interpreter, and only over an indeterminate step. A result for
    /// the attempt it reconciles: committed reads as the step's answer, not
    /// committed as a step never run. Distinguishable afterwards from a
    /// completion, which the performer answered, and from an override, which
    /// re-invoked without knowing.
    | Reconciled of actor: string * verdict: Reconciliation

/// A refusal as the host classes it (Phase 2792, D69): the step as the journal
/// files it — its derived capability and its subject, where the arm has one —
/// and the performer's own reason. What `DurableServices.classingRetryable`
/// is handed, once, when the refusal is recorded.
type StepRefusal =
    { Capability: string
      Subject: string option
      Reason: string }

/// One journal record.
///
/// `Step` is the step's ORDINAL within the invocation, on exactly the terms
/// `ReplayReason.Stage` is an ordinal: a position addresses a step without
/// echoing any string a document chose. `Capability` is the derived capability
/// (`ServerEffect.capability`), recorded so a replay can prove it is serving the
/// step it thinks it is.
///
/// `Subject` (Phase 1980) is what the step was ABOUT, where the capability
/// alone cannot say: `None` for a host call, whose capability already names
/// the function; for a performed OP STAGE — journaled under `ApplyOps` since
/// every op of a committed plan is staged and performed like a host call — the
/// content address (`sha256:` + the digest) of the op's canonical form, read
/// off the state axis's codec and never the state handed beside it. A hash
/// rather than the form itself for the reason `describe` renders no value: an
/// op can carry a payload, and the journal's identity for it must stay
/// log-safe and fixed-size. The divergence check compares it beside the
/// capability, which is what tells two ops at one ordinal apart.
type JournalEntry =
    { Invocation: string
      Step: int
      Capability: string
      Subject: string option
      Phase: JournalPhase }

/// The durability port. Two functions and a declaration, and deliberately
/// nothing else — a host satisfies this with whatever it already trusts.
///
/// `SurvivesRestart` is the host's own claim about its storage, and it is a
/// FIELD rather than an assumption because the honest facet depends on it: a
/// journal that dies with the process cannot make anything exactly-once across a
/// restart, and a placement that assumed otherwise would publish a guarantee its
/// substrate does not provide. It defaults to `false` everywhere in this file;
/// claiming it is a deliberate act.
type EffectJournal =
    {
        /// Append one record. Append-only: nothing in this placement ever edits
        /// or removes an entry, because a journal a replay can rewrite is a
        /// journal a replay cannot trust.
        Append: JournalEntry -> unit
        /// Every record for one invocation, in append order.
        Read: string -> JournalEntry list
        /// Whether this journal's storage survives a process restart. The
        /// host's claim; nothing here can check it.
        SurvivesRestart: bool
    }

module JournalPhase =

    /// The phase's log-safe tag.
    let tag (phase: JournalPhase) : string =
        match phase with
        | JournalPhase.Attempted -> "attempted"
        | JournalPhase.Completed _ -> "completed"
        | JournalPhase.Refused _ -> "refused"
        | JournalPhase.RefusedRetryable _ -> "refused-retryable"
        | JournalPhase.Checked(_, true) -> "checked-stands"
        | JournalPhase.Checked(_, false) -> "checked-fell"
        | JournalPhase.Reconciled(_, Reconciliation.Committed _) -> "reconciled-committed"
        | JournalPhase.Reconciled(_, Reconciliation.NotCommitted) -> "reconciled-not-committed"

/// The refusals of a reconciliation (Phase 2904, D76). Each leaves the journal
/// unchanged.
[<RequireQualifiedAccess>]
module Reconciliation =

    /// The step does not read as indeterminate: never attempted, or decided
    /// by a result the performer answered.
    [<Literal>]
    let NotIndeterminate = "journal-reconcile-not-indeterminate"

    /// The step's attempt has already been reconciled. A step reconciled as not
    /// committed and attempted again since is indeterminate again, and the new
    /// attempt may be reconciled.
    [<Literal>]
    let AlreadyReconciled = "journal-reconcile-already-reconciled"

    /// The run holds its invocation marker: it completed, and a complete run's
    /// replay reaches no performer.
    [<Literal>]
    let RunComplete = "journal-reconcile-run-complete"

    /// The reconciliation names nobody as having decided it.
    [<Literal>]
    let NoActor = "journal-reconcile-no-actor"

/// What the journal knows about one step, after the records for it are read
/// together. This is the three-state reading the header describes, as a value —
/// so the interpreter branches on a decided fact rather than re-deriving it from
/// a list at every call site.
[<RequireQualifiedAccess>]
type JournaledStep =
    /// No record: the step never ran.
    | Unrun
    /// The step ran and returned this value.
    | Value of value: Fuaran.Core.JVal
    /// The step ran and was refused, for this reason — with the partial
    /// receipt the refusal recorded, where it recorded one (Phase 2224, D68).
    | Refusal of reason: string * partial: Fuaran.Core.JVal option
    /// The step ran and was refused RETRYABLY (Phase 2792, D69): a resume of a
    /// run that has not completed performs it again; a completed run's replay
    /// serves it as a refusal.
    | Retryable of reason: string * partial: Fuaran.Core.JVal option
    /// `Attempted` with no result. The effect may or may not have happened, and
    /// the capability it was attempted under is carried so a caller can say
    /// WHICH step it cannot decide.
    | Indeterminate of capability: string

/// The two member readers both host documents in this file decode with — the
/// operator-control stream and, since Phase 2589, a stored journal entry.
module internal JournalWire =

    let requireInt (name: string) (value: Fuaran.Core.JVal) : Result<int, WireRefusal> =
        match ProgramWire.tryMember name value with
        | None -> ProgramWire.refuse RefusalClass.MissingMember ("required member '" + name + "' is absent")
        | Some(Fuaran.Core.JInt i) -> Ok i
        | Some _ -> ProgramWire.refuse RefusalClass.MissingMember ("member '" + name + "' is not an integer")

    let requireNonEmpty (name: string) (value: Fuaran.Core.JVal) : Result<string, WireRefusal> =
        ProgramWire.requireString name value
        |> Result.bind (fun text ->
            if text = "" then
                ProgramWire.refuse RefusalClass.EmptyName ("member '" + name + "' is empty")
            else
                Ok text)

module Journal =

    /// A journal that records nothing and remembers nothing.
    ///
    /// Named rather than implied, because it is a legitimate configuration with
    /// an honest consequence: under it every replay re-runs every step, so the
    /// durable interpreter degrades exactly to the direct one and
    /// `Facets.fs` derives the direct one's guarantees for it. It is the DEFAULT
    /// for the same reason `denyAll` is — a host that wired nothing has promised
    /// nothing.
    let none: EffectJournal =
        { Append = ignore
          Read = fun _ -> []
          SurvivesRestart = false }

    /// The in-memory journal over `entries` — `inMemory`'s storage, named so
    /// the in-memory journal STORE (Phase 2589) can retire a run from the same
    /// list it appends to.
    let internal over (entries: ResizeArray<JournalEntry>) : EffectJournal =
        { Append = entries.Add
          Read = fun invocation -> entries |> Seq.filter (fun e -> e.Invocation = invocation) |> List.ofSeq
          SurvivesRestart = false }

    /// An in-memory reference journal.
    ///
    /// It satisfies the contract for a replay WITHIN one process — which is
    /// precisely what a crash-and-replay fixture needs to observe, since the
    /// fixture's "crash" is a performer that does not return. It does NOT claim
    /// to survive a restart, and saying so is not modesty: an in-memory journal
    /// that declared otherwise would let a test certify a guarantee no
    /// deployment of it could keep.
    let inMemory () : EffectJournal = over (ResizeArray<JournalEntry>())

    /// The same journal, with the host's restart claim attached.
    ///
    /// The one way to set the flag, and it takes a whole journal rather than a
    /// boolean at a call site, so the claim is attached to the storage it is
    /// about.
    let declaringDurable (journal: EffectJournal) : EffectJournal = { journal with SurvivesRestart = true }

    /// The ordinal reserved for the INVOCATION itself rather than for one of its
    /// steps.
    ///
    /// Negative, so it can never collide with a step ordinal, which is a
    /// zero-based position. The record it carries is an audit fact and nothing
    /// more: a completed invocation is REPLAYED rather than short-circuited,
    /// because the outcome of a handler is a tree and a store and is recomputed
    /// deterministically, never stored. A host reading this marker learns that a
    /// replay of that invocation will reach no performer.
    [<Literal>]
    let InvocationStep = -1

    /// The capability an invocation-level record is filed under.
    [<Literal>]
    let InvocationCapability = "Invocation"

    /// The ordinal a RELEASE is recorded at (Phase 2853, D88): a live process
    /// gave up its hold on the run while it was incomplete (`JournalStore`'s
    /// `Release`). Negative and apart from `InvocationStep`, so it is never a
    /// step's and never the invocation marker: every reader of a step, of the
    /// marker and of a compensation passes it by, and a resume reads the run
    /// as it would have read it unreleased.
    [<Literal>]
    let ReleaseStep = -2

    /// The capability a release is filed under.
    [<Literal>]
    let ReleaseCapability = "Release"


    /// The records of a journal that are still the run's (Phase 2793, D70): the
    /// journal less every record a FELL check supersedes — one appended before
    /// a `Checked(_, false)` record, at that check's ordinal or a later one.
    /// The check re-made the plan from its ordinal, so what the run recorded
    /// there and after it, before the check, describes a plan the run no
    /// longer holds. Nothing is removed: the journal stays append-only, and
    /// this is a reading of it. The invocation marker is never superseded; a
    /// journal with no fell check is answered as it is.
    ///
    /// `stepOf`, `capabilityOf` and `subjectOf` read through it, so every
    /// reader of a step reads the run as it now stands.
    let current (entries: JournalEntry list) : JournalEntry list =
        let fell (e: JournalEntry) =
            match e.Phase with
            | JournalPhase.Checked(_, false) -> true
            | _ -> false

        if not (List.exists fell entries) then
            entries
        else
            // From the newest record back, the lowest ordinal a later fell
            // check re-made the plan from: a record at or after it is void.
            List.foldBack
                (fun (e: JournalEntry) (kept, from) ->
                    let kept =
                        if e.Step <> InvocationStep && e.Step >= from then
                            kept
                        else
                            e :: kept

                    kept, (if fell e then min from e.Step else from))
                entries
                ([], System.Int32.MaxValue)
            |> fst

    /// What the journal says about `step` of `invocation`, over its `current`
    /// records.
    ///
    /// The LAST result record wins where several exist. A journal holds several
    /// where a resume performed the step again — a retryable refusal (Phase
    /// 2792, D69), or an answer whose standing condition fell (Phase 2793,
    /// D70) — and a journal is shared storage, so "read the newest" is the only
    /// rule that is total against a host that also writes. A check record is
    /// not a result; a step whose only records are checks reads as unrun.
    ///
    /// A RECONCILIATION (Phase 2904, D76) is a result for the attempt it
    /// reconciled: committed reads as the step's value; not committed reads as
    /// a step never run — unless the step was attempted again after it, when
    /// that new attempt is indeterminate in its own right.
    ///
    /// So is a RETRYABLE refusal (Phase 2924, D89): it decides the attempt it
    /// answered and no later one. A step attempted again after it — by the
    /// resume that retried it — with no result since, is undecided, naming
    /// that attempt's capability: the retry may have reached the world before
    /// its process died. These are the two results after which a resume
    /// attempts a step again; after any other a resume serves the step.
    let stepOf (entries: JournalEntry list) (step: int) : JournaledStep =
        // Newest first; `attempt` is the capability of the oldest attempt
        // seen since the newest result, so an undecided step names it.
        let rec read (attempt: string option) (newestFirst: JournalEntry list) =
            let undecided () =
                match attempt with
                | Some capability -> JournaledStep.Indeterminate capability
                | None -> JournaledStep.Unrun

            match newestFirst with
            | [] -> undecided ()
            | e :: older ->
                match e.Phase with
                | JournalPhase.Completed value -> JournaledStep.Value value
                | JournalPhase.Refused(reason, partial) -> JournaledStep.Refusal(reason, partial)
                | JournalPhase.RefusedRetryable(reason, partial) when attempt.IsNone ->
                    JournaledStep.Retryable(reason, partial)
                | JournalPhase.RefusedRetryable _ -> undecided ()
                | JournalPhase.Reconciled(_, Reconciliation.Committed answer) -> JournaledStep.Value answer
                | JournalPhase.Reconciled(_, Reconciliation.NotCommitted) -> undecided ()
                | JournalPhase.Attempted -> read (Some e.Capability) older
                | JournalPhase.Checked _ -> read attempt older

        current entries |> List.filter (fun e -> e.Step = step) |> List.rev |> read None

    /// The capability recorded against `step`, if the journal's `current`
    /// records have seen it. Read by the replay-divergence check, which compares
    /// what a replay is about to do against what the recorded run did at the
    /// same ordinal.
    let capabilityOf (entries: JournalEntry list) (step: int) : string option =
        current entries
        |> List.tryFind (fun e -> e.Step = step)
        |> Option.map _.Capability

    /// The subject recorded against `step`, if the journal's `current` records
    /// have seen the step — `Some (Some address)` for an op stage, `Some None`
    /// for a host call, and `None` where nothing was recorded. Read beside
    /// `capabilityOf` by the replay-divergence check (Phase 1980): the
    /// capability says which arm ran at an ordinal, the subject says which op.
    let subjectOf (entries: JournalEntry list) (step: int) : string option option =
        current entries |> List.tryFind (fun e -> e.Step = step) |> Option.map _.Subject

    /// Whether `invocation` has a recorded completion.
    let isComplete (entries: JournalEntry list) : bool =
        match stepOf entries InvocationStep with
        | JournaledStep.Value _ -> true
        | _ -> false

    /// How many times `step` was attempted (Phase 2792, D69): the journal
    /// keeps every attempt, each resume that performs a retryable step again
    /// appending its own `Attempted` and result at the same ordinal. Program
    /// bounds nothing — each resume is one attempt — so a host that wants a
    /// bound reads it here and stops resuming. It reads the RAW records, not
    /// the `current` ones: an attempt a fell check later voided (Phase 2793,
    /// D70) is still an attempt the journal keeps.
    let attemptsOf (entries: JournalEntry list) (step: int) : int =
        entries
        |> List.filter (fun e -> e.Step = step && e.Phase = JournalPhase.Attempted)
        |> List.length

    /// The capability a performed COMPENSATION is journaled under (Phase 2852,
    /// D87), named here because the readers below read it: a run that holds
    /// one has begun giving back what it took, and a resume of it performs
    /// nothing it planned again — only the compensations it still owes.
    [<Literal>]
    let CompensationCapability = "Compensate"

    /// Whether the run has begun COMPENSATING (Phase 2852, D87): it holds a
    /// record of a compensation its exit performed.
    let compensating (entries: JournalEntry list) : bool =
        entries |> List.exists (fun e -> e.Capability = CompensationCapability)

    /// The ordinals, in ordinal order, whose reading answers `holds` — none for
    /// a run that has completed, which no resume goes on with, and only its
    /// compensations for a run that has begun compensating (D87).
    let private resumableWhere (holds: JournaledStep -> bool) (entries: JournalEntry list) : int list =
        if isComplete entries then
            []
        else
            let compensating = compensating entries

            entries
            |> List.map _.Step
            |> List.distinct
            |> List.sort
            |> List.filter (fun step ->
                (not compensating || capabilityOf entries step = Some CompensationCapability)
                && holds (stepOf entries step))

    /// The ordinals a resume of this run would perform again (Phase 2792,
    /// D69): those whose latest record is a RETRYABLE refusal, in ordinal
    /// order — empty for a run that has completed, whose replay serves every
    /// refusal. Non-empty is "resume later"; a host that sees only the store
    /// tells it from "this will never pass" here.
    let retryable (entries: JournalEntry list) : int list =
        resumableWhere
            (function
            | JournaledStep.Retryable _ -> true
            | _ -> false)
            entries

    /// The ordinals a resume of this run meets UNDECIDED (Phase 2904, D76):
    /// attempted with no result, in ordinal order — empty for a run that has
    /// completed. What a host reconciles (`reconcile`) before a resume, where
    /// the default policy would refuse the step; a host that sees only the
    /// store finds them here.
    let indeterminate (entries: JournalEntry list) : int list =
        resumableWhere
            (function
            | JournaledStep.Indeterminate _ -> true
            | _ -> false)
            entries

    /// **Reconcile an INDETERMINATE step** (Phase 2904, D76): record, at the
    /// step's ordinal, what the host has learned about the attempt the journal
    /// cannot decide, and who decided it. An act on the journal, taken between
    /// runs — the stopped run's `DurableOutcome.Indeterminate`, or
    /// `indeterminate` over its record, names the step — and read by the next
    /// resume as any record is: committed is served and reaches no performer;
    /// not committed is performed once at its ordinal.
    ///
    /// Refused, appending nothing, where the actor is blank
    /// (`Reconciliation.NoActor`), the run has completed
    /// (`Reconciliation.RunComplete`), the step's attempt was reconciled
    /// already (`Reconciliation.AlreadyReconciled`), or the step does not read
    /// as indeterminate (`Reconciliation.NotIndeterminate`). The record carries
    /// the capability and subject the step was attempted under, so the
    /// replay's divergence check reads it as it reads the attempt. It reads
    /// and then appends: under the file store the read takes the process's
    /// hold on the run (D72), and a host that resumes the run from the same
    /// process while reconciling it carries the one-writer obligation itself.
    let reconcile
        (journal: EffectJournal)
        (invocation: string)
        (step: int)
        (actor: string)
        (verdict: Reconciliation)
        : Result<unit, string> =
        if System.String.IsNullOrWhiteSpace actor then
            Error Reconciliation.NoActor
        else
            let entries = journal.Read invocation

            let forStep () =
                current entries
                |> List.filter (fun e ->
                    e.Step = step
                    && (match e.Phase with
                        | JournalPhase.Checked _ -> false
                        | _ -> true))

            if isComplete entries then
                Error Reconciliation.RunComplete
            else
                match stepOf entries step with
                | JournaledStep.Indeterminate _ ->
                    let attempt =
                        forStep () |> List.findBack (fun e -> e.Phase = JournalPhase.Attempted)

                    journal.Append
                        { attempt with
                            Phase = JournalPhase.Reconciled(actor, verdict) }

                    Ok()
                | _ ->
                    match forStep () |> List.tryLast with
                    | Some { Phase = JournalPhase.Reconciled _ } -> Error Reconciliation.AlreadyReconciled
                    | _ -> Error Reconciliation.NotIndeterminate

    /// A log-safe rendering of one invocation's journal — ordinals, capabilities,
    /// an op stage's subject (a content address, so it is log-safe by
    /// construction) and phase tags, and no recorded value. The values are safe
    /// to SERVE (a performer's own answer) and needlessly wide to LOG, which is
    /// the same distinction `ServerDiagnostic` draws between a reason and a
    /// payload.
    let describe (entries: JournalEntry list) : string list =
        entries
        |> List.map (fun e ->
            match e.Subject with
            | None -> sprintf "%d %s %s" e.Step e.Capability (JournalPhase.tag e.Phase)
            | Some subject -> sprintf "%d %s %s %s" e.Step e.Capability subject (JournalPhase.tag e.Phase))

    // ─── the stored form (Phase 2589) ────────────────────────────────────────
    //
    //  One entry's canonical document, for a store that keeps entries as text
    //  (the file store below writes one per line): `$type` the phase's arm,
    //  members Ordinal-ordered, no JSON null, an absent subject omitted. A HOST
    //  document and not a specified one, on the operator-control stream's terms
    //  and for its reason: the program wire specifies what a handler declares
    //  and reports, and a journal is what one host recorded while running it.
    //  The recorded value rides whole, because a resume serves it.

    /// One entry's canonical document.
    let encode (entry: JournalEntry) : Fuaran.Core.JVal =
        let refusal (reason: string) (partial: Fuaran.Core.JVal option) =
            [ "reason", Fuaran.Core.JStr reason ]
            @ (match partial with
               | None -> []
               | Some performed -> [ "partial", performed ])

        let subject =
            match entry.Subject with
            | None -> []
            | Some subject -> [ "subject", Fuaran.Core.JStr subject ]

        let arm, result =
            match entry.Phase with
            | JournalPhase.Attempted -> "Attempted", []
            | JournalPhase.Completed value -> "Completed", [ "value", value ]
            | JournalPhase.Refused(reason, partial) -> "Refused", refusal reason partial
            | JournalPhase.RefusedRetryable(reason, partial) -> "RefusedRetryable", refusal reason partial
            | JournalPhase.Checked(condition, stands) ->
                "Checked", [ "condition", Fuaran.Core.JStr condition; "stands", Fuaran.Core.JBool stands ]
            | JournalPhase.Reconciled(actor, Reconciliation.Committed answer) ->
                "ReconciledCommitted", [ "actor", Fuaran.Core.JStr actor; "value", answer ]
            | JournalPhase.Reconciled(actor, Reconciliation.NotCommitted) ->
                "ReconciledNotCommitted", [ "actor", Fuaran.Core.JStr actor ]

        Fuaran.Core.Canonical.typed
            arm
            ([ "capability", Fuaran.Core.JStr entry.Capability
               "invocation", Fuaran.Core.JStr entry.Invocation
               "step", Fuaran.Core.JInt entry.Step ]
             @ subject
             @ result)

    /// The canonical rendering of one entry: one line, no trailing newline.
    let render (entry: JournalEntry) : string = ProgramWire.render (encode entry)

    /// One entry back from its document. Every member is checked and an
    /// undeclared one refused, so a store cannot hand a resume a record that
    /// only resembles one.
    let decode (value: Fuaran.Core.JVal) : Result<JournalEntry, WireRefusal> =
        let entry (declared: string list) (phase: Fuaran.Core.JVal -> Result<JournalPhase, WireRefusal>) =
            ProgramWire.declaredOnly ([ "$type"; "capability"; "invocation"; "step"; "subject" ] @ declared) value
            |> Result.bind (fun () -> ProgramWire.requireString "invocation" value)
            |> Result.bind (fun invocation ->
                JournalWire.requireInt "step" value
                |> Result.bind (fun step ->
                    JournalWire.requireNonEmpty "capability" value
                    |> Result.bind (fun capability ->
                        (match ProgramWire.tryMember "subject" value with
                         | None -> Ok None
                         | Some _ -> ProgramWire.requireString "subject" value |> Result.map Some)
                        |> Result.bind (fun subject ->
                            phase value
                            |> Result.map (fun phase ->
                                { Invocation = invocation
                                  Step = step
                                  Capability = capability
                                  Subject = subject
                                  Phase = phase })))))

        let refusal (phase: string * Fuaran.Core.JVal option -> JournalPhase) (v: Fuaran.Core.JVal) =
            ProgramWire.requireString "reason" v
            |> Result.map (fun reason -> phase (reason, ProgramWire.tryMember "partial" v))

        match ProgramWire.tag value with
        | None -> ProgramWire.refuse RefusalClass.MissingMember "required member '$type' is absent"
        | Some "Attempted" -> entry [] (fun _ -> Ok JournalPhase.Attempted)
        | Some "Completed" ->
            entry [ "value" ] (fun v -> ProgramWire.requireMember "value" v |> Result.map JournalPhase.Completed)
        // `partial` is optional (Phase 2224, D68): a record written before
        // refusals carried one, or by a step that performed nothing, has none,
        // and reads as a refusal with no partial. A retryable refusal (Phase
        // 2792, D69) is its own arm with the same members.
        | Some "Refused" -> entry [ "reason"; "partial" ] (refusal JournalPhase.Refused)
        | Some "RefusedRetryable" -> entry [ "reason"; "partial" ] (refusal JournalPhase.RefusedRetryable)
        // A standing condition's check (Phase 2793, D70): its name and what
        // the host answered, both required.
        | Some "Checked" ->
            entry [ "condition"; "stands" ] (fun v ->
                JournalWire.requireNonEmpty "condition" v
                |> Result.bind (fun condition ->
                    ProgramWire.requireBool "stands" v
                    |> Result.map (fun stands -> JournalPhase.Checked(condition, stands))))
        // A reconciliation (Phase 2904, D76): who decided, both arms; the
        // answer, for a committed one, rides whole as a completion's does.
        | Some "ReconciledCommitted" ->
            entry [ "actor"; "value" ] (fun v ->
                JournalWire.requireNonEmpty "actor" v
                |> Result.bind (fun actor ->
                    ProgramWire.requireMember "value" v
                    |> Result.map (fun answer -> JournalPhase.Reconciled(actor, Reconciliation.Committed answer))))
        | Some "ReconciledNotCommitted" ->
            entry [ "actor" ] (fun v ->
                JournalWire.requireNonEmpty "actor" v
                |> Result.map (fun actor -> JournalPhase.Reconciled(actor, Reconciliation.NotCommitted)))
        | Some other -> ProgramWire.refuse RefusalClass.UnknownEffectArm ("'" + other + "' is not a journal phase")

// ============================================================================
//  The journal STORE — where a run's journal lives (Phase 2589, D61).
//
//  `EffectJournal` above is the port the interpreter writes through, and until
//  this section every journal Program offered died with its process: `none`
//  remembers nothing and `inMemory` remembers until exit. The durable tier's
//  promise — a run killed after an effect resumes and does not perform it
//  again — needs the record to outlive the process, so a host that wanted the
//  promise had to write a store of its own beside Program. The store is the
//  tier's to offer: the property is the same for every program, and the one
//  host-specific part is WHERE the record lives, which is the store's argument.
//
//  ── The port, by run ────────────────────────────────────────────────────────
//  A store is a journal keyed by RUN — the invocation id the interpreter already
//  files every entry under — plus the one act a journal never performs, closing
//  a run. Opening a run's journal is reading it by id (nothing recorded reads as
//  the empty list, so a fresh run and a resumed one take one path); appending
//  and reading are the journal's own two functions, so the interpreter takes
//  the store's journal through `DurableServices.withStore` and nothing it does
//  changes.
//
//  ── Closing is the host's act, and only a completed run closes ──────────────
//  A run's journal is retired once its run has COMPLETED — the interpreter's
//  invocation marker (`Journal.InvocationStep`) is recorded — and never before:
//  until then it is exactly what a resume reads. The interpreter does not close
//  a run itself. A completed invocation is REPLAYED rather than short-circuited,
//  so a host that dies between the run returning and its outcome being
//  delivered re-runs it against the record and performs nothing; and the
//  trace readers (`Durable.findings`, `Durable.derivations`) read the journal
//  after the run. Retiring is therefore the host's act, taken once the outcome
//  is in hand, and a close of a run with no completion is REFUSED rather than
//  performed. Closing a run that holds no record is not a refusal: it has
//  nothing to retire, so a second close is answered as the first was.
//
//  ── The file store ──────────────────────────────────────────────────────────
//  One append-only file per run, under a directory the host names; one entry
//  per line, in `Journal.render`'s canonical form. The file is named by the
//  SHA-256 of the run id, so any id names a file every file system accepts, and
//  each line still carries its invocation, so a read takes only its own run's
//  entries. An append reaches the disk before it returns — the `Attempted`
//  record the interpreter writes ahead of an effect is worth nothing if a kill
//  can leave it in a buffer.
//
//  A kill can still land INSIDE an append, leaving a final line with no newline.
//  That line was never acknowledged — the append that wrote it did not return —
//  so a read ignores it and the next append cuts it off before writing. Any
//  OTHER line that does not decode is a damaged store, and a read RAISES rather
//  than skipping it: a journal read past a lost record would re-run the effect
//  the record was there to stop.
//
//  ── One live process holds a run (Phase 2797, D72) ──────────────────────────
//  A run's records are written by one live process at a time, and the file
//  store enforces it rather than assuming it. The first read or append of a run
//  in a process takes an EXCLUSIVE HOLD on the run: a lock file beside its
//  journal (the same name, `.lock`), opened with no sharing and kept until the
//  hold is given up. Every file store in the process over that directory shares
//  the hold, and serialises its reads and appends of the run on it. A read
//  takes the hold as an append does, because a read is how a resume begins: a
//  process that read a run another process then wrote to would append on a
//  record it never saw.
//
//  A second live process asking for a held run, by a read, an append or a
//  close, is REFUSED before it reads or writes anything: `Read` and `Append`
//  raise `JournalStoreRefusedException` naming the run and the refusal
//  (`JournalStore.RunHeld`), and `Close` answers `Error JournalStore.RunHeld`.
//  A host that only reads sees exactly that while another process holds the
//  run, and holds the run itself once it has read it, until it gives it up or
//  ends. A run that stops resumably stays held by the live process that ran
//  it, which may resume it.
//
//  ── Giving a hold up (Phase 2853, D88) ──────────────────────────────────────
//  The hold is given up in three ways. A `Close` that retires the run (or finds
//  nothing to retire). A `Release`, the process saying it will not go on with
//  an INCOMPLETE run here and now: it records the release in the run's journal
//  (`Journal.ReleaseStep`, under `Journal.ReleaseCapability`) and gives the
//  hold up, and the run stays incomplete and resumable by the next process
//  that reads it, this one included. And the process's end, a kill included:
//  the operating system releases the lock with the process, so a dead holder
//  blocks nobody. A release of a completed run, or of one with no record,
//  records nothing; a release of a run this process does not hold touches
//  nothing and answers `Ok`. A close this process's hold was not taken for (a
//  released run, say) takes the hold only to answer: refused because the run
//  is incomplete, it gives the hold back.
//
//  A released run is the next READ's. Until this process reads it again, an
//  append to it in this process is refused (`JournalStore.RunReleased`), so a
//  live process cannot write on a record it read before it let the run go
//  while another process may have resumed it since; a read takes the hold
//  afresh and re-enters the run. The record a resume reads holds the release
//  and is read past it: the release is no step, no result and no
//  compensation, so a released run resumes exactly as an unreleased one, and
//  a compensation it declared stays owed, or performed, as it stood.
//
//  ── The lock files leave with the hold ──────────────────────────────────────
//  A lock file exists while a live process holds its run, and the store
//  removes it when it gives the hold up, so a host that has closed or released
//  every run it holds finds only journals under the directory. On Windows it
//  is opened DELETE-ON-CLOSE: the system removes the file the handle opened
//  when the handle closes, a kill included, and never another file of the same
//  name. On Linux the store removes the file its descriptor names at that
//  moment (read from `/proc/self/fd`), and a hold it takes checks the same
//  table that the file it locked is still named: one a giving-up holder
//  removed between this process's open and its lock is opened again, so two
//  processes never hold two files under one name (the reason D72 kept the
//  files). A process killed on Linux leaves its lock file, which the next
//  holder of that run takes and removes. Elsewhere (macOS) the store cannot
//  see whether a file it locked is still named, so there it never removes one,
//  as D72 did. Program offers no listing of a run's files; `fileOf` names the
//  journal, and the lock file's name is the store's own.
//
//  ── A host disposing its directory under a live hold ────────────────────────
//  The store's guarantee is the release: a host that closes or releases every
//  run it holds can then move or remove the directory on every platform, and
//  nothing of the store's is open in it. Disposing UNDER a live hold is the
//  host's act and its outcome is the platform's: on Windows a move of the
//  directory is refused by the system (an `IOException` out of the host's own
//  move, the hold and the run untouched), while removing it is admitted, the
//  lock file being deletable; on Linux both are admitted, and the hold stays on
//  the lock file wherever the move put it. Either way a later `Release` or
//  `Close` of the run is answered, not raised: it gives the hold up and removes
//  the lock file wherever it now is, and records nothing where no journal is
//  left at the directory's path.
//
//  The mechanism is the runtime's exclusive open. On Windows it is the share
//  mode: an open asking for no sharing is refused by the system to every other
//  open of the file, whatever opened it. On Linux and macOS the runtime takes
//  `flock(LOCK_EX | LOCK_NB)` on the open: it binds every process that opens
//  the file through a file store (or through `flock`), which is every writer
//  this store admits; a process that writes the store's files by other means
//  is outside any store's contract on any platform. Windows is measured by this
//  repository's process test on Windows, and Linux by the same test on the
//  repository's Linux CI; macOS runs the Linux mechanism and is NOT measured.
//
//  A file system that cannot give an exclusive hold — one whose locks the
//  runtime cannot take, or a runtime with file locking switched off
//  (`DOTNET_SYSTEM_IO_DISABLEFILELOCKING`), or on Linux a process that cannot
//  read its own descriptor table — makes the store REFUSE TO OPEN the run
//  (`JournalStore.HoldUnavailable`), rather than write on a hold that is not
//  there. The hold proves itself: once taken, a second exclusive open of
//  the same lock file from this process must be refused exactly as another
//  process's would be, and where it is admitted the store gives the hold back
//  and refuses.
//
//  The in-memory store answers the same contract by construction: its records
//  live in one process's memory, so no second process can reach a run, and it
//  never raises the refusal.
// ============================================================================

/// A file store's refusal of a run (Phase 2797, D72): `Refusal` is
/// `JournalStore.RunHeld` — another live process holds the run —,
/// `JournalStore.HoldUnavailable` — the file system or the runtime cannot give
/// an exclusive hold — or `JournalStore.RunReleased` — this process released
/// the run and appends before reading it again (Phase 2853, D88) —, and `Run`
/// the run it refused. Raised by a read or an append before anything is read
/// or written; an `IOException`, since it is an answer about storage.
type JournalStoreRefusedException(refusal: string, run: string, detail: string) =
    inherit System.IO.IOException(refusal + ": run '" + run + "' " + detail)

    /// The refusal's class: `JournalStore.RunHeld`,
    /// `JournalStore.HoldUnavailable` or `JournalStore.RunReleased`.
    member _.Refusal = refusal

    /// The run the store refused.
    member _.Run = run

/// A journal's storage, by run: the journal the durable interpreter appends to
/// and reads, the act that retires a completed run's record, and the act that
/// lets an incomplete one go.
type JournalStore =
    {
        /// The journal a run under this store writes and a resume reads, keyed
        /// by the run id every entry carries. Its `SurvivesRestart` is the
        /// store's own claim.
        Journal: EffectJournal
        /// Retire the record of a COMPLETED run. Refused, naming
        /// `JournalStore.RunIncomplete`, while the run's journal holds no
        /// completion; answered `Ok` for a run with no record.
        Close: string -> Result<unit, string>
        /// Give up this process's hold on a run it will not go on with here
        /// and now (Phase 2853, D88). An incomplete run records the release
        /// (`Journal.ReleaseStep`) and stays resumable by the next process that
        /// reads it, this one included; a completed run, or one with no record,
        /// records nothing. Answered `Ok`, and `Ok` with nothing touched for a
        /// run this process does not hold.
        Release: string -> Result<unit, string>
    }

module JournalStore =

    /// The refusal a close of a run that has not completed raises.
    [<Literal>]
    let RunIncomplete = "journal-store-run-incomplete"

    /// The refusal a file store gives a run another live process holds
    /// (Phase 2797, D72): raised by a read or an append
    /// (`JournalStoreRefusedException`), answered by a close.
    [<Literal>]
    let RunHeld = "journal-store-run-held"

    /// The refusal a file store gives a run it cannot hold exclusively, on a
    /// file system or a runtime that gives no exclusive hold (Phase 2797, D72).
    [<Literal>]
    let HoldUnavailable = "journal-store-hold-unavailable"

    /// The refusal a file store gives an append to a run this process
    /// RELEASED and has not read since (Phase 2853, D88), raised as a
    /// `JournalStoreRefusedException`: the record the append would extend was
    /// read before the release, and another process may have resumed the run
    /// since. A read re-enters the run.
    [<Literal>]
    let RunReleased = "journal-store-run-released"

    /// The decision every store's close takes, over the run's entries: `Ok`
    /// when there is nothing to retire or the run completed, the refusal
    /// otherwise. `retire` is the store's own removal.
    let private closing (entries: JournalEntry list) (retire: unit -> unit) : Result<unit, string> =
        if List.isEmpty entries || Journal.isComplete entries then
            retire ()
            Ok()
        else
            Error RunIncomplete

    /// The decision every store's release takes, over the run's entries
    /// (Phase 2853, D88): an incomplete run with a record records its release
    /// through `append`; a completed run, or one with none, records nothing.
    let private releasing (run: string) (entries: JournalEntry list) (append: JournalEntry -> unit) : unit =
        if not (List.isEmpty entries || Journal.isComplete entries) then
            append
                { Invocation = run
                  Step = Journal.ReleaseStep
                  Capability = Journal.ReleaseCapability
                  Subject = None
                  Phase = JournalPhase.Completed(Fuaran.Core.JStr "released") }

    /// The in-memory store: `Journal.inMemory`'s storage with a close. It does
    /// not survive a restart and does not claim to — it is the store a
    /// single-process fixture or a host with no durable storage binds. One
    /// process writes its runs by construction (Phase 2797, D72): no other
    /// process can reach them, so it never refuses a run as held, and a
    /// release has no hold to give up — it records the release as the file
    /// store does, and nothing else.
    let inMemory () : JournalStore =
        let entries = ResizeArray<JournalEntry>()
        let journal = Journal.over entries

        { Journal = journal
          Close =
            fun run -> closing (journal.Read run) (fun () -> entries.RemoveAll(fun e -> e.Invocation = run) |> ignore)
          Release =
            fun run ->
                releasing run (journal.Read run) journal.Append
                Ok() }

    /// A run's files under `directory`, by the SHA-256 of its id and an extension.
    let private named (extension: string) (directory: string) (run: string) : string =
        let digest =
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes run)

        System.IO.Path.Combine(directory, System.Convert.ToHexString(digest).ToLowerInvariant() + extension)

    /// The file a run's journal lives in under `directory`.
    let fileOf (directory: string) (run: string) : string = named ".journal" directory run

    /// The lock file whose exclusive open is the hold on a run (Phase 2797,
    /// D72), as a full path: the key the process's holds are kept under.
    let private lockOf (directory: string) (run: string) : string =
        System.IO.Path.GetFullPath(named ".lock" directory run)

    /// Paths compared as the file system compares them: ordinally on Linux,
    /// ignoring case elsewhere.
    let private paths: System.StringComparer =
        if System.OperatingSystem.IsLinux() then
            System.StringComparer.Ordinal
        else
            System.StringComparer.OrdinalIgnoreCase

    /// Upper bound on runs simultaneously held open by this process (Phase
    /// 3039, D95). Exceeding it fails closed with `HoldUnavailable` rather than
    /// leaking file handles or silently dropping an active hold.
    [<Literal>]
    let MaxHeldRuns = 4096

    /// Upper bound on released-run tombstones retained by this process (Phase
    /// 3039, D95). When full, retired runs whose journal file no longer exists
    /// are pruned first and the oldest tombstone is evicted thereafter.
    [<Literal>]
    let MaxReleasedRuns = 4096

    /// The runs THIS PROCESS holds (Phase 2797, D72), by the full path of the
    /// lock file: the open handle that is the hold, shared by every file store
    /// in the process. Locked for its own reads and writes, and `released`'s.
    let private held =
        System.Collections.Generic.Dictionary<string, System.IO.FileStream>(paths)

    /// The runs this process RELEASED and has not read since (Phase 2853,
    /// D88), by the same key: an append to one is refused until a read
    /// re-enters it. Bounded by `MaxReleasedRuns` via `releasedOrder`.
    let private released = System.Collections.Generic.HashSet<string>(paths)

    /// Insertion order for `released` so eviction stays bounded in O(1)
    /// amortised time. Guarded by `lock held`.
    let private releasedOrder = System.Collections.Generic.Queue<string>()

    let private journalForLock (lockPath: string) : string =
        if lockPath.EndsWith(".lock", System.StringComparison.OrdinalIgnoreCase) then
            lockPath.Substring(0, lockPath.Length - 5) + ".journal"
        else
            lockPath + ".journal"

    /// Record `path` in `released` while keeping both `released` and
    /// `releasedOrder` within `maxReleased`. Must be called under `lock held`.
    let private rememberReleased (maxReleased: int) (path: string) : unit =
        let cap = max 1 maxReleased

        if released.Add path then
            releasedOrder.Enqueue path

        if released.Count > cap then
            // First pass: prune tombstones for runs whose journal has already been retired.
            let stale =
                released
                |> Seq.filter (fun p -> not (paths.Equals(p, path)) && not (System.IO.File.Exists(journalForLock p)))
                |> List.ofSeq

            for p in stale do
                released.Remove p |> ignore

        while released.Count > cap && releasedOrder.Count > 0 do
            let oldest = releasedOrder.Dequeue()

            if not (paths.Equals(oldest, path)) then
                released.Remove oldest |> ignore

        // Compact dead queue entries so `releasedOrder` stays bounded too.
        if releasedOrder.Count > cap * 2 then
            let live = releasedOrder |> Seq.filter released.Contains |> List.ofSeq
            releasedOrder.Clear()

            for p in live do
                releasedOrder.Enqueue p

    /// Internal diagnostics for bounded cache verification in tests.
    let internal cacheCounts () : int * int =
        lock held (fun () -> held.Count, released.Count)

    /// How the store reaches a run (Phase 2853, D88): a read re-enters a
    /// released run, an append is refused on one, and the store's own close
    /// and release do neither.
    type private Reach =
        | Reading
        | Appending
        | Settling

    /// Whether an open was refused because another open holds the file: the
    /// share-mode refusal on Windows, `flock`'s `EWOULDBLOCK` elsewhere, which
    /// the runtime raises as an `IOException` carrying the errno (11 on Linux,
    /// 35 on macOS).
    let private refusedAsHeld (e: System.IO.IOException) : bool =
        if System.OperatingSystem.IsWindows() then
            // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION.
            let code = e.HResult &&& 0xFFFF
            code = 32 || code = 33
        elif System.OperatingSystem.IsLinux() then
            e.HResult = 11
        else
            e.HResult = 35

    /// The exclusive open that is a hold. On Windows the file may still be
    /// deleted under it, so a host can remove a store's directory, and the
    /// system removes the file the handle opened when the handle closes (Phase
    /// 2853, D88). Elsewhere the runtime takes `flock(LOCK_EX)` for a `None`
    /// share.
    let private exclusive (path: string) : System.IO.FileStream =
        if System.OperatingSystem.IsWindows() then
            new System.IO.FileStream(
                path,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.Delete,
                1,
                System.IO.FileOptions.DeleteOnClose
            )
        else
            new System.IO.FileStream(
                path,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            )

    /// Where the file a hold's descriptor opened is named now, on Linux, read
    /// from the process's own descriptor table (Phase 2853, D88): `Ok(Some
    /// path)`, `Ok None` once it has been removed, `Error` naming the entry
    /// where the table cannot be read.
    let private namedNow (stream: System.IO.FileStream) : Result<string option, string> =
        let entry = "/proc/self/fd/" + string (stream.SafeFileHandle.DangerousGetHandle())

        match
            (try
                System.IO.FileInfo(entry).LinkTarget
             with _ ->
                 null)
        with
        | null -> Error entry
        | target when target.EndsWith(" (deleted)", System.StringComparison.Ordinal) -> Ok None
        | target -> Ok(Some target)

    /// Remove the lock file a hold opened, wherever it is named now (Phase
    /// 2853, D88). On Windows the handle's close removes it; on Linux the store
    /// removes the file its descriptor names; elsewhere it stays (see the
    /// header). A removal that fails leaves the file for the next holder of
    /// the run to take: the hold is given up either way.
    let private removeLock (stream: System.IO.FileStream) : unit =
        if System.OperatingSystem.IsLinux() then
            match namedNow stream with
            | Ok(Some target) ->
                try
                    System.IO.File.Delete target
                with
                | :? System.IO.IOException
                | :? System.UnauthorizedAccessException -> ()
            | _ -> ()

    /// How many times a hold re-opens a lock file the last holder was removing
    /// as this process opened it (Phase 2853, D88).
    [<Literal>]
    let private Reopens = 50

    /// The exclusive open of `run`'s lock file, refused as held where another
    /// open holds it. A lock file the last holder was removing as this process
    /// opened it is opened again, a bounded number of times: on Windows the
    /// open of a file being deleted on close is refused as access denied; on
    /// Linux the open can find, and lock, a file already removed, which the
    /// descriptor table shows.
    let private opened (run: string) (path: string) : System.IO.FileStream =
        let heldElsewhere () =
            JournalStoreRefusedException(RunHeld, run, "is held by another live process")

        let rec attempt (left: int) =
            let stream =
                try
                    Some(exclusive path)
                with
                | :? System.IO.IOException as e when refusedAsHeld e -> raise (heldElsewhere ())
                | :? System.UnauthorizedAccessException when System.OperatingSystem.IsWindows() && left > 0 -> None

            match stream with
            | None ->
                System.Threading.Thread.Sleep 1
                attempt (left - 1)
            | Some stream when System.OperatingSystem.IsLinux() ->
                match namedNow stream with
                | Ok(Some _) -> stream
                | Ok None ->
                    stream.Dispose()

                    if left > 0 then
                        attempt (left - 1)
                    else
                        raise (heldElsewhere ())
                | Error entry ->
                    stream.Dispose()

                    raise (
                        JournalStoreRefusedException(
                            HoldUnavailable,
                            run,
                            "cannot be held: the process cannot read its descriptor table at " + entry
                        )
                    )
            | Some stream -> stream

        attempt Reopens

    /// The process's hold on `run` under `directory`, taken here if the
    /// process does not yet hold it; refused, raising, if another live process
    /// does, if no exclusive hold can be had, if the process hold table is at
    /// `maxHeld`, or if `reach` is an append to a run this process released and
    /// has not read since. The handle is the gate a file store serialises the
    /// run's reads and appends on.
    let private holdWith (maxHeld: int) (directory: string) (run: string) (reach: Reach) : System.IO.FileStream =
        let path = lockOf directory run

        lock held (fun () ->
            if reach = Appending && released.Contains path then
                raise (
                    JournalStoreRefusedException(
                        RunReleased,
                        run,
                        "was released by this process, which reads it again before it appends to it"
                    )
                )

            let stream =
                match held.TryGetValue path with
                | true, stream -> stream
                | _ ->
                    if held.Count >= max 1 maxHeld then
                        raise (
                            JournalStoreRefusedException(
                                HoldUnavailable,
                                run,
                                sprintf
                                    "cannot be held: process hold table is full (%d held); close or release runs first"
                                    held.Count
                            )
                        )

                    System.IO.Directory.CreateDirectory directory |> ignore

                    let stream = opened run path

                    // The hold proves itself: a second exclusive open from this
                    // process must be refused as another process's would be.
                    let proven =
                        try
                            try
                                (exclusive path).Dispose()
                                false
                            with :? System.IO.IOException as e when refusedAsHeld e ->
                                true
                        with _ ->
                            stream.Dispose()
                            reraise ()

                    if not proven then
                        stream.Dispose()

                        raise (
                            JournalStoreRefusedException(
                                HoldUnavailable,
                                run,
                                "cannot be held exclusively: the file system or the runtime gives no exclusive lock at "
                                + path
                            )
                        )

                    held.[path] <- stream
                    stream

            if reach = Reading then
                released.Remove path |> ignore

            stream)

    /// Whether `gate` is still the process's hold on the run at `path`: a
    /// hold given up while a caller waited on it is not written under.
    let private live (path: string) (gate: System.IO.FileStream) : bool =
        lock held (fun () ->
            match held.TryGetValue path with
            | true, stream -> obj.ReferenceEquals(stream, gate)
            | _ -> false)

    /// `f` under the process's hold on `run`, serialised with every other read,
    /// append, close and release of the run in this process. A hold given up
    /// while `f` waited is taken afresh rather than written under.
    let private holdingWith (maxHeld: int) (directory: string) (run: string) (reach: Reach) (f: unit -> 'T) : 'T =
        let path = lockOf directory run

        let rec attempt () =
            let gate = holdWith maxHeld directory run reach

            match lock gate (fun () -> if live path gate then Some(f ()) else None) with
            | Some value -> value
            | None -> attempt ()

        attempt ()

    /// `f` under the process's hold on `run` where the process holds it, and
    /// `None`, with nothing taken, where it does not (Phase 2853, D88).
    let private ifHolding (directory: string) (run: string) (f: unit -> 'T) : 'T option =
        let path = lockOf directory run

        match
            lock held (fun () ->
                match held.TryGetValue path with
                | true, stream -> Some stream
                | _ -> None)
        with
        | None -> None
        | Some gate -> lock gate (fun () -> if live path gate then Some(f ()) else None)

    /// Give up the process's hold on `run`, removing its lock file (see the
    /// header).
    let private giveUp (directory: string) (run: string) : unit =
        let path = lockOf directory run

        lock held (fun () ->
            match held.TryGetValue path with
            | true, stream ->
                held.Remove path |> ignore
                removeLock stream
                stream.Dispose()
            | _ -> ())

    /// SHA-256 hex digest of UTF-8 `text` (Phase 3039, D95).
    let private sha256Hex (text: string) : string =
        let hash =
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes text)

        System.Convert.ToHexString(hash).ToLowerInvariant()

    /// Chain root bound to `run`'s invocation id so one run's file cannot be
    /// replayed under another run's name.
    let private genesisHash (run: string) : string = sha256Hex ("fuaran-journal-v1\n" + run)

    /// Hash-chain link over the previous digest and the canonical JSON line.
    let private chainHash (prevHash: string) (payload: string) : string = sha256Hex (prevHash + "\n" + payload)

    let private isHex64 (text: string) : bool =
        text.Length = 64
        && text |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))

    /// Split `<64-hex>\t<json>` or fail closed with `InvalidDataException`.
    let private splitIntegrityLine (path: string) (lineNo: int) (line: string) : string * string =
        if line.Length < 66 || line[64] <> '\t' then
            raise (
                System.IO.InvalidDataException(
                    sprintf "the journal store at %s is missing an integrity digest at line %d" path lineNo
                )
            )

        let digest = line.Substring(0, 64)

        if not (isHex64 digest) then
            raise (
                System.IO.InvalidDataException(
                    sprintf "the journal store at %s has a malformed integrity digest at line %d" path lineNo
                )
            )

        digest, line.Substring(65)

    /// Offset of the last `'\n'` byte strictly before `endExclusive`, or `-1L`
    /// if none exists. Scans backward in bounded chunks so large journals are
    /// never loaded whole just to trim a torn tail or read the tip hash.
    let private lastNewlineBefore (stream: System.IO.FileStream) (endExclusive: int64) : int64 =
        let newline = byte '\n'
        let chunk = Array.zeroCreate<byte> 4096
        let mutable remaining = endExclusive
        let mutable found = -1L

        while found < 0L && remaining > 0L do
            let size = int (min (int64 chunk.Length) remaining)
            let start = remaining - int64 size
            stream.Seek(start, System.IO.SeekOrigin.Begin) |> ignore
            stream.ReadExactly(chunk, 0, size)
            let idx = System.Array.LastIndexOf(chunk, newline, size - 1, size)

            if idx >= 0 then
                found <- start + int64 idx
            else
                remaining <- start

        found

    /// File store with explicit cache bounds (internal so tests can pin the
    /// bounds without opening thousands of OS handles).
    let internal fileWithBounds (maxHeld: int) (maxReleased: int) (directory: string) : JournalStore =
        let newline = byte '\n'

        // The run's journal, appended to and read under a hold the caller took.
        let appendHeld (entry: JournalEntry) =
            let path = fileOf directory entry.Invocation

            use stream =
                new System.IO.FileStream(
                    path,
                    System.IO.FileMode.OpenOrCreate,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.Read,
                    4096,
                    System.IO.FileOptions.WriteThrough
                )

            // A final line with no newline is an append a kill interrupted:
            // never acknowledged, so it is cut off before this one lands.
            if stream.Length > 0L then
                stream.Seek(-1L, System.IO.SeekOrigin.End) |> ignore

                if stream.ReadByte() <> int newline then
                    let lastNl = lastNewlineBefore stream stream.Length
                    stream.SetLength(lastNl + 1L)

            let prevHash =
                if stream.Length = 0L then
                    genesisHash entry.Invocation
                else
                    let prevNl = lastNewlineBefore stream (stream.Length - 1L)
                    let lineStart = prevNl + 1L
                    let lineLen = stream.Length - 1L - lineStart

                    if lineLen < 66L || lineLen > int64 System.Int32.MaxValue then
                        raise (
                            System.IO.InvalidDataException(
                                sprintf "the journal store at %s has a damaged tail record" path
                            )
                        )

                    let bytes = Array.zeroCreate<byte> (int lineLen)
                    stream.Seek(lineStart, System.IO.SeekOrigin.Begin) |> ignore
                    stream.ReadExactly(bytes, 0, bytes.Length)
                    let lastLine = System.Text.Encoding.UTF8.GetString bytes
                    splitIntegrityLine path 0 lastLine |> fst

            let payload = Journal.render entry
            let digest = chainHash prevHash payload
            stream.Seek(0L, System.IO.SeekOrigin.End) |> ignore
            let line = System.Text.Encoding.UTF8.GetBytes(digest + "\t" + payload + "\n")
            stream.Write(line, 0, line.Length)
            stream.Flush true

        let readHeld (run: string) : JournalEntry list =
            let path = fileOf directory run

            if not (System.IO.File.Exists path) then
                []
            else
                let lines = System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8).Split '\n'
                let mutable prev = genesisHash run
                let entries = ResizeArray<JournalEntry>(max 0 (lines.Length - 1))

                // The last element is what follows the final newline: empty
                // for a whole file, an interrupted append's tail otherwise.
                for i in 0 .. lines.Length - 2 do
                    let lineNo = i + 1
                    let recordedHash, payload = splitIntegrityLine path lineNo lines[i]
                    let expectedHash = chainHash prev payload

                    if not (System.String.Equals(recordedHash, expectedHash, System.StringComparison.Ordinal)) then
                        raise (
                            System.IO.InvalidDataException(
                                sprintf "the journal store at %s failed integrity verification at line %d" path lineNo
                            )
                        )

                    let entry =
                        Fuaran.Core.Json.parse payload
                        |> Result.bind (fun value ->
                            Journal.decode value |> Result.mapError (fun r -> r.Class + ": " + r.Detail))
                        |> Result.defaultWith (fun e ->
                            raise (
                                System.IO.InvalidDataException(
                                    sprintf "the journal store at %s is damaged at line %d: %s" path lineNo e
                                )
                            ))

                    if entry.Invocation <> run then
                        raise (
                            System.IO.InvalidDataException(
                                sprintf
                                    "the journal store at %s contains an entry for another invocation at line %d"
                                    path
                                    lineNo
                            )
                        )

                    prev <- recordedHash
                    entries.Add entry

                List.ofSeq entries

        { Journal =
            Journal.declaringDurable
                { Append =
                    fun entry -> holdingWith maxHeld directory entry.Invocation Appending (fun () -> appendHeld entry)
                  Read = fun run -> holdingWith maxHeld directory run Reading (fun () -> readHeld run)
                  SurvivesRestart = false }
          Close =
            fun run ->
                let path = lockOf directory run
                let wasHeld = lock held (fun () -> held.ContainsKey path)

                let forget () =
                    lock held (fun () -> released.Remove path |> ignore)

                // A run this process does not hold, under a directory that is
                // gone, has no record to retire and no hold to give up: it is
                // closed as a run with no record is, without taking a hold,
                // which would make the directory again.
                if not wasHeld && not (System.IO.Directory.Exists directory) then
                    closing [] forget
                else
                    try
                        holdingWith maxHeld directory run Settling (fun () ->
                            let answer =
                                closing (readHeld run) (fun () ->
                                    let journal = fileOf directory run

                                    if System.IO.File.Exists journal then
                                        System.IO.File.Delete journal

                                    forget ())

                            // Retired, or nothing to retire: the hold is given up.
                            // Refused, a hold taken only to answer is given back.
                            if Result.isOk answer || not wasHeld then
                                giveUp directory run

                            answer)
                    with :? JournalStoreRefusedException as e ->
                        Error e.Refusal
          Release =
            fun run ->
                ifHolding directory run (fun () ->
                    try
                        releasing run (readHeld run) appendHeld
                    finally
                        giveUp directory run
                        lock held (fun () -> rememberReleased maxReleased (lockOf directory run)))
                |> ignore

                Ok() }

    /// The file store: one append-only, hash-chained file per run under
    /// `directory`, created on the first append, and one live process holding a
    /// run at a time (Phase 2797, D72), until it closes, releases or ends
    /// (Phase 2853, D88; bounded and integrity-verified since Phase 3039, D95).
    /// It survives a restart, and claims to.
    let file (directory: string) : JournalStore =
        fileWithBounds MaxHeldRuns MaxReleasedRuns directory

// ============================================================================
//  OPERATOR CONTROLS — suspend, throttle, revoke and resume, as RECORDED OPS.
//
//  `InteractionBudget` refuses a single interaction that costs too much, and the
//  journal above records the one arm that reaches outside. Neither of them can
//  halt a session that is already running, slow one effect kind, or withdraw a
//  performer while a handler is live — the three acts an operator reaches for
//  first, and the three a kill-switch obligation asks for by name.
//
//  This section is those acts. What makes them cheap is that nothing new has to
//  be invented to carry them: a bounded, journalled program already records what
//  it did, so a suspension is a POSITION on a stream, a resumption is a replay
//  from it, and a revocation is a registry edit the gate already consults before
//  every performer.
//
//  ── Why ops and not calls ───────────────────────────────────────────────────
//  An imperative "suspend this session" leaves a running process in a different
//  state and nothing else. It cannot be replayed, so a resumed session does not
//  know it was ever stopped; it cannot be audited, so "what did the AI do" omits
//  the part where somebody stopped it; and it cannot be shown monotone, because
//  there is no record to be monotone over.
//
//  Recording the act instead buys all three from one mechanism. `Controls.fold`
//  below is a pure function of the stream, so the state a resume reaches is the
//  state any reader of the same prefix reaches; the stream is the audit trail;
//  and the revocation arm of `Controls.step` never removes from `Revoked`, which
//  is a property of six lines rather than a promise about a lifetime.
//
//  ── One op, two raisers ─────────────────────────────────────────────────────
//  A machine-raised suspend and an operator-raised one are THE SAME OP with a
//  different `ControlActor`. That is a deliberate constraint rather than a
//  convenience: two mechanisms would mean two fold rules, two audit vocabularies
//  and two places for a future control to be added to only one of. An automated
//  raiser — a denial-pattern detector, a spend guard — records
//  `ControlActor.machine`; a human records `ControlActor.operator`; every rule
//  below reads them identically, and only the record says which.
//
//  ── What the stream is scoped to ────────────────────────────────────────────
//  A SESSION, where an `EffectJournal` entry is scoped to an INVOCATION. The two
//  keys are kept apart rather than collapsed because an operator suspends a
//  session, not a handler call: filing a suspend under one invocation id would
//  make it invisible to the next one, which is the opposite of what a kill
//  switch is for. That is also why this is a second port beside `EffectJournal`
//  rather than a field added to it — the shapes agree, the keys do not, and a
//  host may satisfy one with storage it would not choose for the other.
//
//  ── What a control record may carry ─────────────────────────────────────────
//  The same rule as everything else in this placement: the CAPABILITY and the
//  host's own vocabulary, never a payload. A revoke names the performer (the
//  host's own registration key, or `OpPerformance.RegistrationKey` for the op
//  performer — Phase 1983), a throttle names the capability, and the reason
//  is the raiser's own text of the same class as a `PerformFailed` reason. No
//  arguments, no pipeline, no endpoint.
// ============================================================================

/// Whether a control was raised by a person or by a machine.
///
/// A discriminator and not two op families: see the header. It exists so an
/// audit can answer "who stopped this" without the fold ever branching on the
/// answer.
[<RequireQualifiedAccess>]
type ControlActorKind =
    /// A human operator.
    | Operator
    /// An automated raiser — a detector, a guard, a policy runner.
    | Machine

/// Who raised a control. `Id` is the raiser's own identifier: an operator's
/// name, or the automated raiser's registered id. Host vocabulary, never
/// anything a generated tree supplied.
type ControlActor = { Kind: ControlActorKind; Id: string }

module ControlActor =

    let operator (id: string) : ControlActor =
        { Kind = ControlActorKind.Operator
          Id = id }

    let machine (id: string) : ControlActor =
        { Kind = ControlActorKind.Machine
          Id = id }

    /// The actor kind's log-safe tag.
    let tag (actor: ControlActor) : string =
        match actor.Kind with
        | ControlActorKind.Operator -> "operator"
        | ControlActorKind.Machine -> "machine"

/// A throttle's window: at most `MaxPerInvocation` attempts of `Capability`
/// within one handler invocation.
///
/// **The window is COUNTED, never timed, and that is a decision rather than a
/// simplification.** A rate over wall-clock time cannot be replayed — the same
/// stream re-read a second later would fold to a different answer, and the whole
/// value of recording these acts is that it does not. An invocation is the unit
/// this placement already prices, it is derived from the fold exactly as a
/// journal step ordinal is, and a replay recounts it to the same number.
///
/// It counts ATTEMPTS, not successes: a capability that fails is still a
/// capability the handler reached for, and a throttle that counted only the
/// successful ones would be free to breach by failing.
type ThrottleWindow =
    { Capability: string
      MaxPerInvocation: int }

/// The four operator acts.
///
/// Closed, and closed for D3's reason read one level up: a host extends what a
/// program can REACH by registering a performer, never by widening a vocabulary
/// the gate switches on. A fifth control is a decision, not a configuration.
[<RequireQualifiedAccess>]
type ControlOp =
    /// Refuse every dispatch until a `Resume`. The kill switch.
    | Suspend
    /// Refuse `window.Capability` past its per-invocation budget. A later
    /// throttle of the same capability REPLACES the earlier one.
    | Throttle of window: ThrottleWindow
    /// Withdraw a performer's registration for this session. Never lifted — see
    /// `Controls.step`. `performer` is a host function's registration key, or
    /// `OpPerformance.RegistrationKey` for the op performer (Phase 1983), which
    /// withdraws every op stage a plan would perform.
    | Revoke of performer: string
    /// Lift the suspend. Deliberately lifts THAT and nothing else: a throttle is
    /// a standing limit and a revocation is monotone, so a resume that cleared
    /// them would make the mildest-sounding word in this vocabulary the most
    /// consequential.
    | Resume

module ControlOp =

    /// The op's log-safe tag, and the `$type` its wire form carries.
    let tag (op: ControlOp) : string =
        match op with
        | ControlOp.Suspend -> "Suspend"
        | ControlOp.Throttle _ -> "Throttle"
        | ControlOp.Revoke _ -> "Revoke"
        | ControlOp.Resume -> "Resume"

    /// The whole closed vocabulary, for host introspection.
    let tags: string list = [ "Suspend"; "Throttle"; "Revoke"; "Resume" ]

/// A step the effect journal showed as ATTEMPTED with no result at the moment a
/// control was recorded — the indeterminate window of D12, named on the record
/// that closed over it.
///
/// A suspend that lands mid-stage is the case the window is about: the effect
/// may have committed and may not, and no ordering of two writes to two systems
/// can decide it. Recording the window WITH the suspend is the difference
/// between a resume that knows it is resuming across an undecidable step and one
/// that discovers it afterwards — which, on the evidence of every replay engine,
/// it does not.
type MidStageWindow =
    { Invocation: string
      Step: int
      Capability: string }

/// One entry on the control stream.
///
/// `Sequence` is the entry's ORDINAL within the stream, on exactly the terms a
/// `JournalEntry.Step` is an ordinal: a position addresses an act without
/// echoing any string a document chose, and it is what makes a prefix of the
/// stream a well-defined thing to fold.
type ControlEntry =
    {
        Sequence: int
        Op: ControlOp
        Actor: ControlActor
        /// The raiser's own text. Every op carries one, `Resume` included: lifting
        /// a suspension is as much a decision as raising it, and an audit that
        /// recorded why a session stopped and not why it restarted answers half
        /// the question.
        Reason: string
        /// The indeterminate windows open when this act was recorded. Empty for a
        /// control raised between invocations, which is the ordinary case.
        MidStage: MidStageWindow list
    }

/// What a raiser supplies. The sequence is absent because it is the STREAM's,
/// derived at record time — two raisers cannot disagree about an ordinal neither
/// of them chose.
type ControlRequest =
    { Op: ControlOp
      Actor: ControlActor
      Reason: string
      MidStage: MidStageWindow list }

/// The control stream's port. The same shape as `EffectJournal`, keyed by
/// SESSION rather than by invocation — see the header for why the two are not
/// one port.
type ControlJournal =
    {
        /// Append one entry to a session's stream. Append-only: nothing here
        /// edits or removes an act, because a kill switch a later act can
        /// rewrite is a kill switch nobody can audit.
        Append: string -> ControlEntry -> unit
        /// Every entry for one session, in append order.
        Read: string -> ControlEntry list
        /// Whether this stream's storage survives a process restart. The host's
        /// claim; nothing here can check it. A suspension that dies with the
        /// process is not a suspension, so a host that means it says so.
        SurvivesRestart: bool
    }

/// What the stream folds to. DERIVED, never stored: this is a function of the
/// entries and of nothing else, which is the whole of what "replayable" means
/// here.
type ControlState =
    {
        /// The actor and reason of the suspend in force, if any.
        Suspended: (ControlActor * string) option
        /// The standing throttles, by capability.
        Throttles: Map<string, ThrottleWindow>
        /// The withdrawn performers, by registration key, with who withdrew each
        /// and why. **Monotone**: no op in this vocabulary removes from it.
        Revoked: Map<string, ControlActor * string>
        /// How many entries were folded to reach this state — the prefix this
        /// value is about.
        Folded: int
    }

/// Why a control refused something. Each names the capability and the act that
/// refused it; none carries a payload.
[<RequireQualifiedAccess>]
type ControlRefusal =
    /// The session is suspended, so this capability was refused with everything
    /// else.
    | Suspended of capability: string * actor: ControlActor * reason: string
    /// The capability's per-invocation window is spent. `attempt` is the
    /// one-based ordinal of the attempt that breached it, so a reader sees the
    /// window AND where it was crossed rather than only that it was.
    | Throttled of capability: string * window: ThrottleWindow * attempt: int
    /// The performer behind this capability was withdrawn. A host call reads as
    /// `ServerEffectDenial.Unregistered`, which is the honest report to the
    /// gate; an op stage (capability `ApplyOps`, Phase 1983) reads as a
    /// `PerformFailed` naming `ControlCode.PerformerRevoked` at the stage's
    /// ordinal. This record is the reason behind either, in one shape.
    | Revoked of capability: string * actor: ControlActor * reason: string

module ControlCode =

    /// The refusal a suspended session raises at the gate.
    [<Literal>]
    let SessionSuspended = "control-session-suspended"

    /// The refusal a spent throttle window raises.
    [<Literal>]
    let CapabilityThrottled = "control-capability-throttled"

    /// The refusal a withdrawn performer raises.
    [<Literal>]
    let PerformerRevoked = "control-performer-revoked"

    /// The pseudo-capability a suspended DISPATCH is refused under.
    ///
    /// Deliberately not an arm of `ServerEffect.kinds`: a suspension is refused
    /// one level above the effect gate, before any effect is named, so naming it
    /// after an effect would be a lie about where the refusal happened. It is a
    /// literal rather than an inline string so a reader's grep finds the refusal
    /// and its one producer together.
    [<Literal>]
    let DispatchCapability = "Dispatch"

module Controls =

    // ─── raising ─────────────────────────────────────────────────────────────

    /// Halt the session. `actor` is what distinguishes an operator's hand from a
    /// detector's; nothing downstream reads it.
    let suspend (actor: ControlActor) (reason: string) : ControlRequest =
        { Op = ControlOp.Suspend
          Actor = actor
          Reason = reason
          MidStage = [] }

    /// Halt the session across a known indeterminate window — the mid-stage
    /// case. Separate from `suspend` so that recording no window is a statement
    /// ("none was open") rather than an omission.
    let suspendMidStage (actor: ControlActor) (reason: string) (windows: MidStageWindow list) : ControlRequest =
        { suspend actor reason with
            MidStage = windows }

    let throttle (actor: ControlActor) (reason: string) (window: ThrottleWindow) : ControlRequest =
        { Op = ControlOp.Throttle window
          Actor = actor
          Reason = reason
          MidStage = [] }

    let revoke (actor: ControlActor) (reason: string) (performer: string) : ControlRequest =
        { Op = ControlOp.Revoke performer
          Actor = actor
          Reason = reason
          MidStage = [] }

    let resume (actor: ControlActor) (reason: string) : ControlRequest =
        { Op = ControlOp.Resume
          Actor = actor
          Reason = reason
          MidStage = [] }

    // ─── the port's reference implementations ────────────────────────────────

    /// A stream that records nothing and remembers nothing.
    ///
    /// The DEFAULT, and a legitimate configuration with an honest consequence: a
    /// host that wired no control stream cannot be suspended, and the controls
    /// cost it exactly one empty read. The durable interpreter is unchanged
    /// under it by construction rather than by a branch.
    let none: ControlJournal =
        { Append = fun _ _ -> ()
          Read = fun _ -> []
          SurvivesRestart = false }

    /// An in-memory reference stream. Satisfies the contract within one process,
    /// and says plainly that it does not survive a restart.
    let inMemory () : ControlJournal =
        let entries = ResizeArray<string * ControlEntry>()

        { Append = fun scope entry -> entries.Add(scope, entry)
          Read = fun scope -> entries |> Seq.filter (fun (s, _) -> s = scope) |> Seq.map snd |> List.ofSeq
          SurvivesRestart = false }

    /// The same stream, with the host's restart claim attached.
    let declaringDurable (journal: ControlJournal) : ControlJournal = { journal with SurvivesRestart = true }

    /// Record one act, returning the entry as it landed.
    ///
    /// The sequence is read off the stream rather than supplied, so an act is
    /// ordered by what was already there. Two raisers appending concurrently to
    /// one host-side stream can therefore land on the same ordinal — which is a
    /// property of the host's storage and is where it must be resolved, exactly
    /// as it is for the effect journal above.
    let record (journal: ControlJournal) (scope: string) (request: ControlRequest) : ControlEntry =
        let entry =
            { Sequence = (journal.Read scope) |> List.length
              Op = request.Op
              Actor = request.Actor
              Reason = request.Reason
              MidStage = request.MidStage }

        journal.Append scope entry
        entry

    /// The indeterminate windows open across these invocations, right now — what
    /// a mid-stage suspend records. A step's ordinal is a zero-based position,
    /// so every negative one — the invocation marker's, a release's (D88) — is
    /// passed by.
    let midStageWindows (journal: EffectJournal) (invocations: string seq) : MidStageWindow list =
        invocations
        |> Seq.collect (fun invocation ->
            let entries = journal.Read invocation

            entries
            |> List.map _.Step
            |> List.distinct
            |> List.filter (fun step -> step >= 0)
            |> List.sort
            |> List.choose (fun step ->
                match Journal.stepOf entries step with
                | JournaledStep.Indeterminate capability ->
                    Some
                        { Invocation = invocation
                          Step = step
                          Capability = capability }
                | _ -> None))
        |> List.ofSeq

    // ─── the fold ────────────────────────────────────────────────────────────

    /// Nothing recorded: not suspended, nothing throttled, nothing withdrawn.
    let initial: ControlState =
        { Suspended = None
          Throttles = Map.empty
          Revoked = Map.empty
          Folded = 0 }

    /// One entry's effect on the state.
    ///
    /// **`Revoked` is only ever added to.** That is the monotonicity claim, and
    /// it is a property of this function rather than a promise about the
    /// vocabulary: there is no arm here that removes a key, so no sequence of
    /// acts can produce a state in which a withdrawn performer is registered
    /// again. Re-registering one is a host act on a fresh session, which is
    /// exactly the ceremony it should be.
    let step (state: ControlState) (entry: ControlEntry) : ControlState =
        let folded = { state with Folded = state.Folded + 1 }

        match entry.Op with
        | ControlOp.Suspend ->
            { folded with
                Suspended = Some(entry.Actor, entry.Reason) }
        | ControlOp.Resume -> { folded with Suspended = None }
        | ControlOp.Throttle window ->
            { folded with
                Throttles = Map.add window.Capability window folded.Throttles }
        | ControlOp.Revoke performer ->
            { folded with
                Revoked = Map.add performer (entry.Actor, entry.Reason) folded.Revoked }

    /// Fold a stream — or any PREFIX of one, which is the same function and is
    /// why a resume reaches the state the record says it should.
    let fold (entries: ControlEntry list) : ControlState = entries |> List.fold step initial

    /// The state of one session's controls.
    let stateOf (journal: ControlJournal) (scope: string) : ControlState = fold (journal.Read scope)

    /// Whether a session is suspended.
    let isSuspended (state: ControlState) : bool = state.Suspended.IsSome

    // ─── the effect at the gate ──────────────────────────────────────────────

    /// The capability a withdrawn performer is reached through.
    let private revokedCapability (performer: string) = "host:" + performer

    /// **The controls in force, as a registry.**
    ///
    /// This is where the four acts MEAN something, and each one is expressed in
    /// the registry's existing vocabulary rather than in a new one:
    ///
    ///   SUSPEND   closes the gate over every capability. A suspended session
    ///             performs nothing, and every refusal is a `GateRefused` — the
    ///             arm that says "this host has the capability and refused this
    ///             use of it", which is exactly true of a suspension.
    ///   THROTTLE  closes the gate over one capability once its window is spent.
    ///             Also a `GateRefused`, for the same reason, with the window
    ///             named on the control record beside it.
    ///   REVOKE    REMOVES the performer. The effect then reads as
    ///             `Unregistered` — the arm that says "the capability is absent
    ///             from this host" — which is the honest report, and is what
    ///             carries the withdrawal through to `ServerCoverage` and so to
    ///             the demanded-effect check, with no second vocabulary to teach
    ///             it. The OP performer is not a member of the registry — it
    ///             is the placement's `OpPerformance` — so its revocation is
    ///             not this function's work: see `performance` and
    ///             `opStageRefusal` below (Phase 1983), and `coverage`, which
    ///             reports it (Phase 1986).
    ///   RESUME    is the ABSENCE of a suspend and needs nothing here.
    ///
    /// The counter is per CALL of this function, which is what makes a throttle
    /// window per-invocation: the durable interpreter wraps a registry once per
    /// invocation, so a fresh call is a fresh window. `record` receives every
    /// refusal the controls caused and only those — a capability the host's own
    /// gate refuses is not this function's news.
    let apply
        (record: ControlRefusal -> unit)
        (state: ControlState)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        let mutable attempts = Map.empty<string, int>

        let revokedByCapability =
            state.Revoked
            |> Map.toList
            |> List.map (fun (performer, who) -> revokedCapability performer, who)
            |> Map.ofList

        let gate (capability: string) =
            match state.Suspended with
            | Some(actor, reason) ->
                record (ControlRefusal.Suspended(capability, actor, reason))
                false
            | None ->
                match Map.tryFind capability state.Throttles with
                | None -> registry.Gate capability
                | Some window ->
                    let attempt = (attempts |> Map.tryFind capability |> Option.defaultValue 0) + 1
                    attempts <- Map.add capability attempt attempts

                    if attempt > window.MaxPerInvocation then
                        record (ControlRefusal.Throttled(capability, window, attempt))
                        false
                    else
                        registry.Gate capability

        let onDenied (denial: ServerEffectDenial) =
            match denial with
            | ServerEffectDenial.Unregistered capability ->
                match Map.tryFind capability revokedByCapability with
                | Some(actor, reason) -> record (ControlRefusal.Revoked(capability, actor, reason))
                | None -> ()
            | ServerEffectDenial.GateRefused _ -> ()

            registry.OnDenied denial

        { registry with
            HostFunctions =
                state.Revoked
                |> Map.fold (fun functions performer _ -> Map.remove performer functions) registry.HostFunctions
            Gate = gate
            OnDenied = onDenied }

    // ─── the op performer (Phase 1983, D26) ─────────────────────────────────
    //
    //  The registry holds the host performers; the OP performer is the
    //  placement's `OpPerformance`, handed to the interpreter beside it — so a
    //  revoke expressed only at the registry withdrew every arm that reaches
    //  outside except one. These are that arm's half of the same act.
    //
    //  It refuses at the op STAGE, in the perform phase, at the stage's
    //  ordinal and before the performer is invoked — not while planning, where
    //  a revoked host function is refused as `Unregistered`. The plan phase
    //  never looks the op performer up (an edit is applied in memory and
    //  STAGED, whatever is registered), so the stage is the first point the
    //  performer would be reached, and refusing there is what lets a resumed
    //  durable run serve the stages its journal recorded and refuse the first
    //  it did not. The refusal is a `PerformFailed` under `ApplyOps` naming
    //  `ControlCode.PerformerRevoked`, with the prefix that ran reported (D8's
    //  residual, unchanged in shape), and the control record beside it is
    //  `ControlRefusal.Revoked` — the shape a revoked host call's has.
    //
    //  In memory there is no op performer and nothing reaches outside, so
    //  there is nothing to withdraw: a revoke of the key changes nothing there.

    /// Who withdrew the op performer, and why — `None` while it stands.
    let opPerformerRevocation (state: ControlState) : (ControlActor * string) option =
        Map.tryFind OpPerformance.RegistrationKey state.Revoked

    /// One refused op stage: the control record, then the reason the stage
    /// fails with. The capability is `ApplyOps` — the registration key IS the
    /// capability the arm is gated under (D26).
    let private refuseOpStage (record: ControlRefusal -> unit) (actor: ControlActor) (reason: string) : string =
        record (ControlRefusal.Revoked(OpPerformance.RegistrationKey, actor, reason))
        ControlCode.PerformerRevoked

    /// **The refusal an op stage meets, decided BEFORE the stage is attempted.**
    ///
    /// `None` while the op performer stands. Once it is withdrawn, every call
    /// records `ControlRefusal.Revoked` under `ApplyOps` through `record` and
    /// answers the reason the stage fails with. The durable interpreter asks
    /// it for a stage its journal has not served, before the `Attempted`
    /// record — so a withdrawn performer leaves the effect journal untouched,
    /// and every run, a resumed one included, re-decides from the control
    /// stream rather than from a refusal frozen into the effect journal.
    let opStageRefusal (record: ControlRefusal -> unit) (state: ControlState) : unit -> string option =
        match opPerformerRevocation state with
        | None -> fun () -> None
        | Some(actor, reason) -> fun () -> Some(refuseOpStage record actor reason)

    /// **The placement's op performance with the controls in force** — the
    /// direct interpreter's half (`Handler.runWith`), beside `apply` for the
    /// registry. A withdrawn op performer is REPLACED: every staged op answers
    /// `opStageRefusal`'s reason and the registered performer is never
    /// invoked. In memory, or with nothing withdrawn, the value is returned
    /// as it was.
    let performance
        (record: ControlRefusal -> unit)
        (state: ControlState)
        (performance: OpPerformance<'Node, 'Op>)
        : OpPerformance<'Node, 'Op> =
        match performance, opPerformerRevocation state with
        | OpPerformance.Performed _, Some(actor, reason) ->
            OpPerformance.Performed(fun _ _ _ -> Error(OpFailure.plain (refuseOpStage record actor reason)))
        | _ -> performance

    /// This host's server-tier coverage **with the controls in force** — what a
    /// demanded-effect check is asked, so a withdrawn host performer is reported
    /// as `CoverageFinding.UnregisteredServerFunction`, a withdrawn OP performer
    /// as `CoverageFinding.ServerCapabilityWithdrawn "ApplyOps"` (Phase 1993,
    /// D37, amending D28 item 2), and a suspended session as a gate refusal.
    /// The split is the coverage vocabulary's own: a revoke is monotone — no
    /// arm of `step` lifts it — so both kinds of revoked performer read as
    /// ABSENCES, and only the suspend, which a `Resume` lifts, reads as policy.
    ///
    /// It reads the placement's `performance` beside the registry because the
    /// op performer is not a registry member: a revoke of
    /// `OpPerformance.RegistrationKey` withdraws nothing `apply` can see, and a
    /// coverage read off the registry alone reported `ApplyOps` covered after
    /// the revoke had taken (Phase 1986). The withdrawal is carried in
    /// `ServerCoverage.Withdrawn`, the registration fact for the arms that need
    /// no host function; the gate is the registry's under the controls,
    /// untouched. Under `OpPerformance.InMemory` the apply IS the effect,
    /// nothing reaches outside, and a revoke of the key withdraws nothing
    /// (D26 §5): coverage is the registry's, unchanged.
    ///
    /// It wraps a throwaway registry, so asking the question never spends a
    /// throttle window. A capability that is throttled but not yet spent reads
    /// as COVERED, which is the honest answer: a throttle is a limit on a
    /// capability the host has, not the absence of one.
    let coverage
        (state: ControlState)
        (registry: ServerEffectRegistry)
        (performance: OpPerformance<'Node, 'Op>)
        : ServerCoverage =
        let ofRegistry = ServerDemanded.coverageOfRegistry (apply ignore state registry)

        match performance, opPerformerRevocation state with
        | OpPerformance.Performed _, Some _ ->
            ofRegistry
            |> ServerCoverage.withWithdrawn (Set.add OpPerformance.RegistrationKey ofRegistry.Withdrawn)
        | _ -> ofRegistry

    // ─── the wire ────────────────────────────────────────────────────────────
    //
    //  A control entry's canonical form, under the same JSON discipline the rest
    //  of this placement's documents keep: `$type` first, members Ordinal-
    //  ordered, no JSON null, an absent optional member omitted.
    //
    //  It is deliberately a HOST document and not a specified one. The program
    //  wire specifies what a handler declares, what it may reach and what it
    //  reports; the control stream is what a host's operator did to a session,
    //  and specifying it now would pin an encoding before a second host has ever
    //  read one — the same posture the demanded-effect projection takes, and for
    //  the same reason. Round-tripping it here is what makes the acts portable
    //  between this host's own stores in the meantime.

    let private encodeActor (actor: ControlActor) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ "id", Fuaran.Core.JStr actor.Id
              "kind", Fuaran.Core.JStr(ControlActor.tag actor) ]

    let private decodeActor (value: Fuaran.Core.JVal) : Result<ControlActor, WireRefusal> =
        ProgramWire.declaredOnly [ "id"; "kind" ] value
        |> Result.bind (fun () -> JournalWire.requireNonEmpty "id" value)
        |> Result.bind (fun id ->
            ProgramWire.requireString "kind" value
            |> Result.bind (fun kind ->
                match kind with
                | "operator" -> Ok(ControlActor.operator id)
                | "machine" -> Ok(ControlActor.machine id)
                | other -> ProgramWire.refuse RefusalClass.UnknownEffectArm ("'" + other + "' is not an actor kind")))

    let private encodeWindow (window: ThrottleWindow) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ "capability", Fuaran.Core.JStr window.Capability
              "maxPerInvocation", Fuaran.Core.JInt window.MaxPerInvocation ]

    let private decodeWindow (value: Fuaran.Core.JVal) : Result<ThrottleWindow, WireRefusal> =
        ProgramWire.declaredOnly [ "capability"; "maxPerInvocation" ] value
        |> Result.bind (fun () -> JournalWire.requireNonEmpty "capability" value)
        |> Result.bind (fun capability ->
            JournalWire.requireInt "maxPerInvocation" value
            |> Result.bind (fun limit ->
                if limit < 0 then
                    ProgramWire.refuse RefusalClass.ImpossibleOutcome "a throttle window cannot be negative"
                else
                    Ok
                        { Capability = capability
                          MaxPerInvocation = limit }))

    let private encodeMidStage (window: MidStageWindow) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ "capability", Fuaran.Core.JStr window.Capability
              "invocation", Fuaran.Core.JStr window.Invocation
              "step", Fuaran.Core.JInt window.Step ]

    let private decodeMidStage (value: Fuaran.Core.JVal) : Result<MidStageWindow, WireRefusal> =
        ProgramWire.declaredOnly [ "capability"; "invocation"; "step" ] value
        |> Result.bind (fun () -> JournalWire.requireNonEmpty "capability" value)
        |> Result.bind (fun capability ->
            JournalWire.requireNonEmpty "invocation" value
            |> Result.bind (fun invocation ->
                JournalWire.requireInt "step" value
                |> Result.map (fun step ->
                    { Invocation = invocation
                      Step = step
                      Capability = capability })))

    /// One entry's canonical document.
    let encode (entry: ControlEntry) : Fuaran.Core.JVal =
        let common =
            [ "actor", encodeActor entry.Actor
              "reason", Fuaran.Core.JStr entry.Reason
              "sequence", Fuaran.Core.JInt entry.Sequence ]

        let midStage =
            match entry.MidStage with
            | [] -> []
            | windows -> [ "midStage", Fuaran.Core.JArr(windows |> List.map encodeMidStage) ]

        let specific =
            match entry.Op with
            | ControlOp.Suspend
            | ControlOp.Resume -> []
            | ControlOp.Throttle window -> [ "window", encodeWindow window ]
            | ControlOp.Revoke performer -> [ "performer", Fuaran.Core.JStr performer ]

        Fuaran.Core.Canonical.typed (ControlOp.tag entry.Op) (common @ midStage @ specific)

    /// The canonical rendering of one entry.
    let render (entry: ControlEntry) : string = ProgramWire.render (encode entry)

    let decode (value: Fuaran.Core.JVal) : Result<ControlEntry, WireRefusal> =
        let common (declared: string list) (op: Fuaran.Core.JVal -> Result<ControlOp, WireRefusal>) =
            ProgramWire.declaredOnly ([ "$type"; "actor"; "midStage"; "reason"; "sequence" ] @ declared) value
            |> Result.bind (fun () -> JournalWire.requireInt "sequence" value)
            |> Result.bind (fun sequence ->
                ProgramWire.requireMember "actor" value
                |> Result.bind decodeActor
                |> Result.bind (fun actor ->
                    ProgramWire.requireString "reason" value
                    |> Result.bind (fun reason ->
                        (match ProgramWire.tryMember "midStage" value with
                         | None -> Ok []
                         | Some _ ->
                             ProgramWire.requireArray "midStage" value
                             |> Result.bind (ProgramWire.traverse decodeMidStage))
                        |> Result.bind (fun midStage ->
                            op value
                            |> Result.map (fun decoded ->
                                { Sequence = sequence
                                  Op = decoded
                                  Actor = actor
                                  Reason = reason
                                  MidStage = midStage })))))

        match ProgramWire.tag value with
        | None -> ProgramWire.refuse RefusalClass.MissingMember "required member '$type' is absent"
        | Some "Suspend" -> common [] (fun _ -> Ok ControlOp.Suspend)
        | Some "Resume" -> common [] (fun _ -> Ok ControlOp.Resume)
        | Some "Throttle" ->
            common [ "window" ] (fun v ->
                ProgramWire.requireMember "window" v
                |> Result.bind decodeWindow
                |> Result.map ControlOp.Throttle)
        | Some "Revoke" ->
            common [ "performer" ] (fun v -> JournalWire.requireNonEmpty "performer" v |> Result.map ControlOp.Revoke)
        | Some other ->
            ProgramWire.refuse
                RefusalClass.UnknownEffectArm
                ("'" + other + "' is not an arm of the closed operator-control vocabulary")

    // ─── reading ─────────────────────────────────────────────────────────────

    /// A log-safe rendering of one control refusal.
    let describeRefusal (refusal: ControlRefusal) : string =
        match refusal with
        | ControlRefusal.Suspended(capability, actor, reason) ->
            sprintf
                "%s: '%s' refused — the session is suspended by %s '%s' (%s)"
                ControlCode.SessionSuspended
                capability
                (ControlActor.tag actor)
                actor.Id
                reason
        | ControlRefusal.Throttled(capability, window, attempt) ->
            sprintf
                "%s: '%s' refused — attempt %d exceeds the window of %d per invocation"
                ControlCode.CapabilityThrottled
                capability
                attempt
                window.MaxPerInvocation
        | ControlRefusal.Revoked(capability, actor, reason) ->
            sprintf
                "%s: '%s' refused — its performer was withdrawn by %s '%s' (%s)"
                ControlCode.PerformerRevoked
                capability
                (ControlActor.tag actor)
                actor.Id
                reason

    /// A log-safe rendering of one session's control stream — ordinals, op tags,
    /// actors and the raisers' own reasons, and no payload.
    let describe (entries: ControlEntry list) : string list =
        entries
        |> List.map (fun e ->
            sprintf "%d %s %s:%s %s" e.Sequence (ControlOp.tag e.Op) (ControlActor.tag e.Actor) e.Actor.Id e.Reason)
