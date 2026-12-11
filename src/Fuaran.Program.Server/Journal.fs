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
/// Process-wide weak table attaching native batch-append writers to specific
/// `EffectJournal` instances (Phase 3070, D97). Keeping the hook off the
/// record's stored fields preserves the three-field record layout so external
/// literals and `{ inner with Append = ... }` wrappers remain source- and
/// binary-compatible, and any wrapper overriding `Append` automatically falls
/// back to calling its own `Append` per entry.
module internal EffectJournalBatch =
    let writers =
        System.Runtime.CompilerServices.ConditionalWeakTable<obj, JournalEntry list -> unit>()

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

    /// Append a batch of records in order (Phase 3070, D97). Stores that attach
    /// a native batch writer via `Journal.withAppendBatch` (such as
    /// `JournalStore.file`) persist the whole batch under one lock acquisition,
    /// one file open, and one fsync; custom and wrapped journals fall back to
    /// calling `Append` on each entry in order.
    member this.AppendBatch: JournalEntry list -> unit =
        match EffectJournalBatch.writers.TryGetValue(box this) with
        | true, appendBatch -> appendBatch
        | false, _ -> fun entries -> entries |> List.iter this.Append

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

    /// Attach a native `AppendBatch` implementation to `journal` (Phase 3070,
    /// D97), returning a fresh `EffectJournal` instance so existing references
    /// are never mutated. `appendBatch` must be observationally equivalent to
    /// calling `journal.Append` on each entry in order, and a no-op on `[]`.
    let withAppendBatch (appendBatch: JournalEntry list -> unit) (journal: EffectJournal) : EffectJournal =
        let copy =
            { Append = journal.Append
              Read = journal.Read
              SurvivesRestart = journal.SurvivesRestart }

        EffectJournalBatch.writers.Add(box copy, appendBatch)
        copy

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
        |> withAppendBatch ignore

    /// The in-memory journal over `entries` — `inMemory`'s storage, named so
    /// the in-memory journal STORE (Phase 2589) can retire a run from the same
    /// list it appends to.
    let internal over (entries: ResizeArray<JournalEntry>) : EffectJournal =
        { Append = entries.Add
          Read = fun invocation -> entries |> Seq.filter (fun e -> e.Invocation = invocation) |> List.ofSeq
          SurvivesRestart = false }
        |> withAppendBatch entries.AddRange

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
    /// about. Preserves any `AppendBatch` writer attached via `withAppendBatch`.
    let declaringDurable (journal: EffectJournal) : EffectJournal =
        let copy = { journal with SurvivesRestart = true }

        match EffectJournalBatch.writers.TryGetValue(box journal) with
        | true, appendBatch -> EffectJournalBatch.writers.Add(box copy, appendBatch)
        | false, _ -> ()

        copy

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

    /// One step's summarised record over `Journal.current` entries, indexed in
    /// a single O(E) pass (Phase 3042, D96). `Capability` and `Subject` are the
    /// FIRST current entry's (matching `capabilityOf` / `subjectOf`), and `State`
    /// is the exact forward-fold equivalent of `stepOf`.
    [<Struct>]
    type internal IndexedStep =
        { Capability: string
          Subject: string option
          State: JournaledStep }

    /// Exact forward transition of `stepOf` over `Journal.current` entries in
    /// oldest-to-newest order (Phase 3042, D96).
    let internal advanceStep (state: JournaledStep) (entry: JournalEntry) : JournaledStep =
        match entry.Phase with
        | JournalPhase.Completed value -> JournaledStep.Value value
        | JournalPhase.Refused(reason, partial) -> JournaledStep.Refusal(reason, partial)
        | JournalPhase.RefusedRetryable(reason, partial) -> JournaledStep.Retryable(reason, partial)
        | JournalPhase.Reconciled(_, Reconciliation.Committed answer) -> JournaledStep.Value answer
        | JournalPhase.Reconciled(_, Reconciliation.NotCommitted) -> JournaledStep.Unrun
        | JournalPhase.Attempted ->
            match state with
            | JournaledStep.Unrun
            | JournaledStep.Retryable _ -> JournaledStep.Indeterminate entry.Capability
            | JournaledStep.Indeterminate _
            | JournaledStep.Value _
            | JournaledStep.Refusal _ -> state
        | JournalPhase.Checked _ -> state

    /// O(E)-built index over `Journal.current entries` supporting O(1) lookup of
    /// `StepOf`, `CapabilityOf`, `SubjectOf`, and O(1) voiding on a fell standing
    /// check (Phase 3042, D96).
    [<Sealed>]
    type internal JournalIndex(entries: JournalEntry list) =
        let steps = System.Collections.Generic.Dictionary<int, IndexedStep>()
        let mutable voidCutoff = System.Int32.MaxValue

        do
            for e in current entries do
                match steps.TryGetValue e.Step with
                | true, existing ->
                    steps[e.Step] <-
                        { existing with
                            State = advanceStep existing.State e }
                | false, _ ->
                    steps[e.Step] <-
                        { Capability = e.Capability
                          Subject = e.Subject
                          State = advanceStep JournaledStep.Unrun e }

        let isVoided (step: int) =
            step <> InvocationStep && step >= voidCutoff

        member _.Steps: System.Collections.Generic.Dictionary<int, IndexedStep> = steps

        member _.VoidCutoff: int = voidCutoff

        member _.IsVoided(step: int) : bool = isVoided step

        /// Record a fell standing condition at `step`: mirrors appending
        /// `Checked(name, false)` at `step` to the end of `recorded` and reading
        /// `Journal.current`, voiding every step > `step` and resetting `step`
        /// itself to `Unrun` with the check's capability and subject.
        member _.RecordFellCheck(step: int, capability: string, subject: string option) =
            if step <> InvocationStep && step < voidCutoff then
                voidCutoff <- step + 1

                steps[step] <-
                    { Capability = capability
                      Subject = subject
                      State = JournaledStep.Unrun }

        member _.StepOf(step: int) : JournaledStep =
            if isVoided step then
                JournaledStep.Unrun
            else
                match steps.TryGetValue step with
                | true, record -> record.State
                | false, _ -> JournaledStep.Unrun

        member _.CapabilityOf(step: int) : string option =
            if isVoided step then
                None
            else
                match steps.TryGetValue step with
                | true, record -> Some record.Capability
                | false, _ -> None

        member _.SubjectOf(step: int) : string option option =
            if isVoided step then
                None
            else
                match steps.TryGetValue step with
                | true, record -> Some record.Subject
                | false, _ -> None

        member this.IsComplete: bool =
            match this.StepOf InvocationStep with
            | JournaledStep.Value _ -> true
            | _ -> false

        /// All non-voided step ordinals in ascending ordinal order.
        member _.SortedSteps() : int[] =
            let arr = ResizeArray<int>(steps.Count)

            for kv in steps do
                if not (isVoided kv.Key) then
                    arr.Add kv.Key

            let result = arr.ToArray()
            System.Array.Sort result
            result

    /// The ordinals, in ordinal order, whose reading answers `holds` — none for
    /// a run that has completed, which no resume goes on with, and only its
    /// compensations for a run that has begun compensating (D87).
    let private resumableWhere (holds: JournaledStep -> bool) (entries: JournalEntry list) : int list =
        let index = JournalIndex entries

        if index.IsComplete then
            []
        else
            let compensating = compensating entries

            [ for step in index.SortedSteps() do
                  if
                      (not compensating || index.CapabilityOf step = Some CompensationCapability)
                      && holds (index.StepOf step)
                  then
                      step ]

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

/// The durability port of the ASYNC durable runner (Phase 3089, D101): the
/// shape `EffectJournal` has, with every act a host's storage performs
/// awaited rather than blocked on, and the batch append a field of its own.
///
/// The async runner reads the invocation's records ONCE, at entry, and writes
/// through `AppendBatch` alone: every record a step of the run leaves is held
/// until the run is about to reach outside or has ended, and is then appended
/// in the order written, before anything outside is performed. So the
/// `Attempted` record of a step is durable before its performer is reached,
/// as under the synchronous runner, and the journal holds the same records in
/// the same order; only the number of appends that carry them differs.
type AsyncEffectJournal =
    {
        /// Append one record, awaited.
        Append: JournalEntry -> Async<unit>
        /// Append records in order, awaited. Observationally the same as
        /// `Append` on each in order, and nothing on `[]`.
        AppendBatch: JournalEntry list -> Async<unit>
        /// Every record for one invocation, in append order, awaited.
        Read: string -> Async<JournalEntry list>
        /// The host's restart claim, as `EffectJournal.SurvivesRestart`.
        SurvivesRestart: bool
    }

module AsyncEffectJournal =

    /// A journal whose storage is a synchronous `EffectJournal`: each act is
    /// the synchronous one, run when the returned computation runs, with the
    /// journal's own batch writer (`EffectJournal.AppendBatch`) behind
    /// `AppendBatch`. A store that blocks still blocks here; one that answers
    /// from memory never waits.
    let ofSync (journal: EffectJournal) : AsyncEffectJournal =
        { Append = fun entry -> async { journal.Append entry }
          AppendBatch = fun entries -> async { journal.AppendBatch entries }
          Read = fun invocation -> async { return journal.Read invocation }
          SurvivesRestart = journal.SurvivesRestart }

    /// A journal over a host's own awaited storage, from its single append and
    /// its read: the batch appends each record in order, awaiting each. A
    /// store with a native batch sets `AppendBatch` on the result.
    let create
        (append: JournalEntry -> Async<unit>)
        (read: string -> Async<JournalEntry list>)
        (survivesRestart: bool)
        : AsyncEffectJournal =
        { Append = append
          AppendBatch =
            fun entries ->
                async {
                    for entry in entries do
                        do! append entry
                }
          Read = read
          SurvivesRestart = survivesRestart }

    /// The journal that records nothing: `Journal.none`, awaited.
    let none: AsyncEffectJournal = ofSync Journal.none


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
