# Server handlers — atomicity, replay, and schema coupling

Open questions surfaced by the server-logic placement spike (`Fuaran.Program.Server`), with the
answers that spike currently implements. **This is a design note, not a decision record.** Nothing
here binds the way [`DECISIONS.md`](../DECISIONS.md) binds; each section records what the spike does,
why, and what remains unanswered — so the wire cut for the handler family starts from a written
position rather than from whatever the code happened to do.

They are recorded because a spike's real output is what it *found*, and a question answered silently
in code is a question that gets re-answered differently by the next person.

> **Four of the questions below have since been DECIDED**, deliberately and before the wire cut, and
> the decisions bind where this note does not: the host-effect atomicity mode (§1 →
> [D8](../DECISIONS.md)), result-target ownership (§3's last open item → D9), where a nested call is
> recognised (§4's first finding → D7), and what a query's reader declares (§3 → D10). **§3's static
> schema check — the follow-on this note calls its most valuable — is now BUILT**, which is why D10 had
> to be taken. The open items around them — replay modes, the idempotency key, concurrency — are
> untouched and still open. The sections are kept as they were written, with a marker at each decided
> point, because the argument that led to a decision is worth more than the decision restated.

---

## 1. Transaction and atomicity semantics for a multi-stage handler

**The question.** A handler is an ordered stage list — a query, two op applications, a host call. The
third stage fails. Does the first op application stay? Does the op journal see one entry, three, or
none? And what does a client that already received a patch from stage two believe?

**What the spike does.** The **handler** is the unit of atomicity, not the stage. Stages thread a
value rather than mutating anything; a denial or a failure sets a halt flag, the remaining stages are
skipped, and the accumulated store, ops, client effects and notifications are all discarded in favour
of the state the handler started from. The diagnostics survive, because they are the entire record of
why nothing happened. The outcome carries `Committed`, so a caller is told which of the two it got
rather than having to infer it. The op sink is called **once**, after the handler, with the
re-resolution diff — never per stage.

A partially-applied handler is therefore unrepresentable in the returned value, which is a stronger
guarantee than "we roll back on error" because there is no code path that could forget to.

**What remains open.** Two things, and the first is the important one.

*Host effects are outside the transaction.* A `HostCall` in stage two has done whatever it does by
the time stage three fails, and no rollback in a pure fold reaches it. The same is true of any
`Notify` a host has already shipped if a host chooses to stream rather than batch. So the honest
statement is: **domain-state atomicity is total; host-effect atomicity is not, and cannot be without
a vocabulary the algebra does not have.** Closing it means one of three things, and the choice is a
wire-family decision:

- **Compensation.** A handler declares an undo stage per effect. Expressive, and it doubles the
  authoring burden while making a handler's correctness depend on an author writing a correct
  inverse — which is the failure mode compensating transactions are famous for.
- **Constrained host calls.** `HostCall` is restricted to *reads*, and every write exits through
  `ApplyOps`. Cheap, checkable before execution, and it forecloses the case the escape hatch exists
  for (D2's "genuinely unbounded computation"), which frequently *is* a write.
- **Two-phase staging.** Effects are collected and performed only after every stage has succeeded,
  so a failure happens before anything external runs. This is the most attractive of the three
  because it needs no new authoring vocabulary — but it forbids a later stage reading an earlier
  host call's result, which is a real handler shape.

The spike deliberately implements none of them: it performs effects in stage order and reports the
truth. Picking one without demand evidence would be exactly the premature commitment the spike
exists to avoid.

> **DECIDED — two-phase staging ([D8](../DECISIONS.md)).** Chosen on the arguments above: it needs no
> new authoring vocabulary, so every handler written before the decision gains the property. Only
> `HostCall` stages — the reads and the accumulating arms were never performed by the handler in the
> first place, and deferring a read would break the read → compute → mutate shape a stage list exists
> for. The stated cost (a later stage cannot read an earlier host call's result) is now structural.
> The residual the decision does **not** abolish — a performer failing in the perform phase leaves its
> predecessors run — is reported rather than absorbed: `Committed = false` with `Performed` naming the
> calls that did happen, under a `PerformFailed` diagnostic distinct from the planning-phase `Failed`.
>
> **Amended by [D19](../DECISIONS.md) (2026-10-01).** "Only `HostCall` stages" describes the
> in-memory placement. A placement that registers an op performer (`OpPerformance.Performed`) stages
> `ApplyOps` as well: its ops are applied in memory while planning and performed after the plan
> commits, one staged call per op, under the same law and the same residual report.
>
> **Amended by [D23](../DECISIONS.md) (2026-10-02).** The residual is now RESUMABLE under the
> durable interpreter for ops as it was for host calls: D12's journal covered "the one arm that
> reaches outside", and under a registered op performer that premise was false — a performed op
> reaches outside exactly as a host call does. `Durable.runWith` journals every op stage under
> `ApplyOps` at its ordinal in the one sequence the host calls share, with the op's content address
> as the entry's subject, so a plan interrupted after a performed op resumes without repeating it,
> a crash inside a performer leaves an indeterminate step the default replay refuses, and in memory
> nothing new is journaled. The discipline is proved over the staged list (`proofs/Staging.fst`,
> `durable_resume` and the seven beside it) before the code moved.
>
> **What an operator's revoke reaches — amended by [D26](../DECISIONS.md) (2026-10-02).** A revoke
> (`Controls.revoke`) withdraws a performer for the session, and now reaches every arm that commits
> outside. A HOST performer, named by its registration key, is removed from the registry, so its
> call reads as `Unregistered` while PLANNING and the handler performs nothing. The OP performer,
> named by the reserved key `OpPerformance.RegistrationKey` (`ApplyOps`), is refused at each op
> STAGE in the perform phase, at the stage's ordinal and before the performer is invoked, as a
> `PerformFailed` under `ApplyOps` naming `control-performer-revoked` — the same residual report
> as any perform-phase failure, so a host call staged before the op has run and is named in
> `Performed`. Under the durable interpreter a resumed run serves the stages its journal recorded
> and refuses the first it did not, and a refused stage leaves no journal entry. In memory there is
> no op performer and a revoke of the key withdraws nothing. The control record is
> `ControlRefusal.Revoked` for both.
>
> **What coverage under controls reports — amended by [D28](../DECISIONS.md) (2026-10-02) and
> [D37](../DECISIONS.md) (2026-10-08).** `Controls.coverage` / `DurableControls.coverage` read the
> placement's `OpPerformance` beside the registry, so the report agrees with the effect for both
> performer kinds, and both kinds of revoke read as ABSENCES, because a revoke is monotone and no
> policy lifts it. A revoked HOST performer is absent from the registry and reads as
> `UnregisteredServerFunction`. A revoked OP performer, under a registered op performer, is carried
> in `ServerCoverage.Withdrawn` — the registration fact for the arms that need no host function —
> and reads as `ServerCapabilityWithdrawn "ApplyOps"`, reported before the gate is asked; the gate
> is the registry's, untouched. A suspended session, which a `Resume` lifts, is the policy class
> and reads as `ServerGateRefusesCapability`. In memory nothing is withdrawn and `ApplyOps` stays
> covered. Coverage names the capability; who revoked it and why is on the control state and on the
> `ControlRefusal.Revoked` record a run produces.
>
> **What a halted run gives back — added by [D87](../DECISIONS.md) (2026-12-06).** The compensation
> option above was not taken for the handler's stages, and still is not: two-phase staging decides
> what a handler commits. What D87 adds is narrower, and sits at the RUN, not the stage. A plan act
> that TAKES something — a claim on a queue under a bounded wait — happens in the plan phase, outside
> the staging, so no rollback reaches it. Once it has answered, the plan declares a compensation
> (`PlanRecorders.Compensate`): a compensator the host registered by name, what it gives back, and the
> step that discharges it on the run's own path. Every exit of the run that did not reach that step —
> a refused step, an undecided one, an exception out of a performer, a resume refused — performs it,
> last declared first, once, journaled under `Compensate`; the outcome is the halt's, and a run whose
> compensations have all run is complete. Against op UNDO (`UndoClass.Compensate`, `Undo.run`, D22):
> op undo reverses a COMMITTED plan's ops when a host asks, by the witness's declaration per op, and
> refuses an uncommitted plan; a run's compensation gives back what a plan act took, when the run
> stops WITHOUT committing — or commits without reaching the step that gives it back — and the plan,
> not the witness, declares it. A process that dies performs neither.

*Concurrency is not addressed at all.* One session, one event, one handler. Two sessions running
handlers against the same domain tree is a question about where durable state actually lives, which
is a host concern today and may not stay one. One narrower question IS answered: two processes
resuming ONE durable run under the file journal store. A run's records are written by one live
process at a time (§2, [D72](../DECISIONS.md)). That is a property of one run's journal, and it says
nothing about two runs, or two sessions, over the same domain state.

---

## 2. Idempotency on replay

**The question.** The op stream is replayable — that is much of the point of modelling behaviour as
data. Replaying a session that invoked a handler would re-run the handler: re-issuing its host calls,
re-evaluating its query, re-notifying its channels. That is not replay, it is re-execution.

**What the spike does.** It journals **ops, not invocations.** A handler's output — the re-resolution
diff — reaches `OnApply`; the handler invocation itself is recorded nowhere. Replay therefore
reconstructs state by applying ops, and is effect-free by construction: there is no recorded artefact
from which a replaying host *could* re-issue a host call even if it wanted to. This is not a new
seam; it is the seam both other placements already have, used deliberately.

> **Still true under the durable interpreter, and checked against it ([D12](../DECISIONS.md),
> [D23](../DECISIONS.md)).** The durable interpreter's EFFECT journal is a different record from the
> op stream this section is about: a step record, keyed by ordinal within an invocation, written
> before and after each performer so a resumed run can serve the steps that ran rather than perform
> them twice. It records host-call steps (D12) and, since D23, performed op stages — under
> `ApplyOps`, with the op's content address as the subject. Neither is an invocation journaled as a
> replayable record: a resume recomputes the invocation from its entry state and reads the journal
> only at the perform phase, and nothing in it is an artefact from which a host re-issues the
> invocation. Which is why the journal extension is not a specification act (D23 item 5).
>
> **And the plan's ENTRY READ, since [D39](../DECISIONS.md) (Phase 2165).** "Recomputes the
> invocation from its entry state" has a premise: that the plan reads nothing but the entry state. A
> verb whose plan reads the world — inside its state witness's `Apply`, before deciding what to
> perform — breaks it the moment its own perform phase moves what it read: killed after the op and
> re-entered, the re-plan reads the moved world and is refused by the domain before any journaled
> stage is reached. `Durable.runReading` hands the witness an `EntryReader` bound to the run: the
> read is journaled at its own ordinal, in the same cursor sequence as the staged calls, under
> `ReadEntry` with the read's name as its subject and the host's answer as its completed value, and a
> re-entry of the same invocation is SERVED it — the resumed plan observes what the dead run's entry
> saw, never the live world, so it stages the same calls and the journaled stages are served
> (`entry_read_served`, `resumed_plan_observes_entry` in `proofs/Staging.fst`). A resume whose plan
> would read something else at that ordinal is refused under `durable-entry-read-diverged` naming the
> read, before any stage. The exactly-once claim therefore covers what a plan READ as well as what it
> performed; it is still a step record and not a replayable invocation, and still not a
> specification act — the journal port gained no case, only a capability value. The op performer and
> its contracts are also handed the run's PREFIX — the pre-op state and the receipts of the earlier op
> stages, a served stage's recorded receipt among them on a resume — so a stage whose act is "the
> receipts before me" no longer reads them back from the host's own journal; the idempotency facet is
> declared per effect kind, so a vocabulary that mixes a content-addressed write with a push declares
> them apart; and several contracts over one performer are composed by Program, first declared first.
>
> **And a plan-phase ACT, since [D63](../DECISIONS.md) (Phase 2222).** A plan may act without
> reading: wait between two peeks of a queue, or merge a store before the entry read that depends on
> the merge. Such an act runs in the plan phase, before any stage, so it is OUTSIDE the staging this
> section describes: no rollback undoes it, and a re-plan performs it again. `Durable.runPlanning`
> hands the witness a `PlanActor` beside its entry reader and derivation recorder (`PlanRecorders`):
> the act is journaled at its ordinal under `PlanAct`, its name as the subject and its answer as the
> completed value, and a re-entry of the same invocation is SERVED the answer and does not perform the
> act. **That is the act's whole replay safety: it is replay-safe because it is journaled and served,
> and only then.** A non-durable placement — the direct interpreter, or a witness built over
> `PlanActor.live` — journals nothing and performs every act every time it plans, as it reads the live
> world every time. An act may write, and an entry read after it in the same invocation sees what it
> wrote, so a fold-first prefix runs inside the verb's own durable invocation rather than as a
> separate run whose completion a resume cannot see. A resume whose plan would perform another act at
> that ordinal, or read where the record holds an act, is refused under `durable-plan-act-diverged`
> naming the act — never as a read that diverged. A process that dies INSIDE an act leaves it
> indeterminate, and the window closes by the facet the host declared for that act
> (`declaringPlanAct`), refused where it declared none: repeating an act is not safe by its shape, as
> repeating a read is.
>
> **And a plan's read is TYPED, since [D41](../DECISIONS.md) (Phase 2175).** A read the plan makes
> through the entry reader can now answer `Read.Unavailable` — the store could not be read, or its own
> codec refused what it answered — as a case the plan must match, never as a default standing in for a
> read that did not happen. `Reads`, built per run over the run's entry reader, journals the raw read
> (the content, or the host's reason there was none) as the read's completed value, so an unavailable
> read is journaled like any answer: a resume meets the same unavailability rather than re-reading a
> world that has since moved, and a run that refused on it replays the same refusal. Its `Degraded`
> ledger is what makes a refusal before the first performed op a property of the plan rather than of
> the host: every op is performed after the plan completes (§1), so an `Apply` that refuses on
> `Refusal ()` refuses with nothing performed, naming each read it could not make. A read's decode is
> memoised for the run by the codec's name and a digest of the content read, never by metadata about
> the store, and the raw read is never memoised, so on a resume the memo can only serve a decode of the
> journaled bytes.
>
> **And a performed write's receipt is TYPED, since [D43](../DECISIONS.md) (Phase 2197).** An op
> performer RETURNS an `OpReceipt`: the writes it performed, each a target and a SHA-256 digest of the
> exact bytes written, beside a free-form detail. The durable tier journals that receipt, encoded, as
> the op stage's completed value, and decodes it whether it was performed or served — so a resumed run
> is handed, in the next performer's prefix and in the outcome's `Receipts`, the very writes and digests
> the dead run's performers returned, with nothing re-performed. What an invocation changed is the
> union of its receipts (`HandlerOutcome.changed`), and a commit stage accounts what it would stage
> against them (`Receipts.accountAll`), refusing a write no receipt names, or one whose content is not
> what the invocation last wrote there, as `foreign-write`. The exactly-once claim thereby extends to
> the record of what was written: a host no longer keeps a receipt book beside the effect to know it. A
> journaled value that is not an encoded receipt — a journal written before receipts were typed — is
> refused on resume as `op-receipt-malformed`, never read as a receipt that wrote nothing.
>
> **A write receipt names its KIND, since [D65](../DECISIONS.md) (Phase 2223).** A write is a replace (the
> digest covers the content it left), an append (the digest covers the bytes it added; the target's final
> content is not claimed) or a delete (no digest; the target is absent after). What an invocation left at
> a target is its last replace or delete and every append after it (`Receipts.final`), and a commit stage
> states what it would stage in the same three kinds: an appended file as its additions over the content
> it held before the invocation, each digested as the performer digested it, in order; a removed file as
> a delete. So an op-stream append and a file removal are accounted like any other write, on a fresh run
> and on a resume, and a target receipted as deleted but staged present is foreign. A replace is still
> journaled in the 0.9.0 form, so an older journal's receipts read as replaces.
>
> **The residual is PER EFFECT, since [D68](../DECISIONS.md) (Phase 2224).** D8's "the ops that ran
> before it" is stage-granular, and a multi-write op stage that fails part-way used to leave the receipts
> of the writes it had made nowhere: a performer could only answer `Error reason`. A performer now fails
> with `OpFailure` — the reason beside the receipt of what it performed before failing — and the perform
> fold keeps a failing stage's partial receipt in the uncommitted outcome's `Receipts`, after the
> completed stages'. `Performed` does not move (the failing capability is still not reported as
> performed, and `residual_is_prefix` is still the theorem it was, over capabilities), so the two
> prefixes differ in granularity on purpose: `Performed` says which stages ran, `Receipts` says what was
> written. The durable journal records the partial on the `Refused` record and serves it on a resume; a
> death INSIDE a stage records no partial and stays indeterminate (D23). A partially performed stage
> contributes no inverse: `Undo.run` still refuses an uncommitted plan, and what a host does with the
> files the stage left is the host's, read off `changed`.
>
> **A refusal may be RETRYABLE, since [D69](../DECISIONS.md) (Phase 2792).** A refusal is otherwise
> served on every later run, as an answer is: right for a refusal the step's own inputs decide, wrong
> for one whose cause lies outside the run and can pass (a push rejected because the remote moved, a
> lock another process holds, a store briefly unreachable). The host classes a refusal when it is
> recorded (`DurableServices.classingRetryable`, over the step's capability, subject and reason), and
> the record carries the class (`RefusedRetryable`); an unclassed refusal is final, as before. A resume
> of a run that has not completed performs a retryable step AGAIN at its ordinal, after the same
> divergence check and the same operator controls an unrun step meets, one attempt per resume; steps
> before it are served. A run that stops on one writes no invocation marker, so it stays in its store
> for the resume, and its outcome names the step (`DurableOutcome.Retryable`), which is how a host
> tells "resume later" from "this will never pass"; `Journal.attemptsOf` counts the attempts the
> journal keeps, for a host that bounds its resumes. **What it does to exactly-once: nothing.** A
> refusal is classed retryable only where it performed nothing, or where the step is declared
> `Idempotent` and its partial repeats freely, so the retry duplicates no effect. **What it does to the
> receipts a contract checks:** a retried op stage is performed through the registered performer, its
> contracts composed in front, so the receipt is the retry's and is checked as a first performance's
> is; nothing of the refused attempt is reported as performed. A complete run's replay never retries:
> it serves the refusal, and reaches no performer. A retry is an attempt like any other, and since
> [D89](../DECISIONS.md) one that dies inside its performer is undecided rather than retryable (below).
>
> **A served answer can STAND ON A CONDITION, since [D70](../DECISIONS.md) (Phase 2793).** A resume
> otherwise replays the dead run's world, which is wrong for an answer that was good only for the world it
> was taken in: a run that merged a target branch, verified the merged tree, and died before pushing, is
> resumed after the branch moved, and serving its merge and its verification would push work verified
> against a stale base. The host declares a named check beside the entry read's or plan act's name
> (`DurableServices.standingRead` / `standingAct`). A resume of a run that has not completed asks it of
> the answer it would serve, and journals what it answered (`Checked`). An answer that FELL is performed
> again at its ordinal, and the check record supersedes every record appended before it at that ordinal or
> a later one (`Journal.current`), so the plan is re-made from there on the new answer and a second resume
> reads the re-made run, not the dead one. That holds only while nothing recorded after the answer may
> have changed the world: a host call, an op stage, a staged query or a plan act with no condition of its
> own, with any record, PINS it, and a pinned answer is served unasked and the run completes as the dead
> one would have. So the merge and the verification are re-made before the push, and nothing is re-made
> after it. **What it does to exactly-once:** every step is performed once, except an answer the host
> declared a condition on, which is performed again once per fall; no effect was performed on the voided
> answer, because one would have pinned it. **What it does to "a resumed plan observes what the dead run's
> entry saw":** true, except from an answer whose condition fell, where the resumed plan observes the
> present world. A step whose record is a retryable refusal that performed nothing does not pin, so a push
> refused because the remote moved leaves the merge to be checked, and re-made, on the resume.
>
> **Under the file store, a run's records are written by one live process at a time, since
> [D72](../DECISIONS.md) (Phase 2797).** Every claim above rests on it: a resume serves what the journal
> holds as the run's own record, and before this a second process resuming the same run read the first
> one's records as its own, wrote beside them at the same ordinals, or died on a raw I/O error at a random
> step. `JournalStore.file` now holds a run for the process that first reads or appends it: a lock file
> beside the run's journal, opened exclusively for the process's lifetime and shared by every file store
> in that process. Another live process asking for the run, by a read, an append or a close, is refused
> before it reads or writes anything (`JournalStoreRefusedException`, class `JournalStore.RunHeld`,
> naming the run; a close answers `Error JournalStore.RunHeld`). A read takes the hold as an append does,
> because a read is how a resume begins, so a host that only reads is refused the same way and holds the
> run once it has read it. The hold is given up by a close that retires the run, or by the process's end,
> a kill included: the system releases it, so a dead holder blocks nobody and the next process resumes.
> Windows enforces it with a share mode; Linux and macOS with `flock`, binding every process that opens
> the run through a file store. Windows and Linux are measured by a test that starts child processes;
> macOS runs the Linux mechanism and is not measured. Where no exclusive hold can be had, the store
> refuses the run (`JournalStore.HoldUnavailable`) rather than writing on a hold that is not there. The
> in-memory store holds by construction: no other process can reach it. A journal a host supplies itself
> carries the obligation itself.
>
> **A live process can give a run up, since [D88](../DECISIONS.md) (Phase 2853).** `JournalStore.Release`
> gives up the process's hold on a run it will not go on with here: an incomplete run records the release
> (`Journal.ReleaseStep`) and stays resumable by the next process that reads it, which reads past the release
> as though it were not there, so a compensation the run declared stays owed, or performed, as it stood. The
> claim above still holds across a release, because the process that let the run go may not write on what it
> read before: until it reads the run again, its append is refused (`JournalStore.RunReleased`). The lock
> files leave with the hold, so a host that closes or releases every run it holds finds only journals, and
> can move or remove the directory on every platform; disposing the directory under a live hold is the
> platform's act (Windows refuses a move, Linux admits it), and a later release or close is answered, never
> raised.
>
> **An undecided step can be RECONCILED by the host, since [D76](../DECISIONS.md) (Phase 2904).** A step
> the journal holds as attempted with no result had two courses on a resume: the default refuses it
> (`durable-indeterminate-step`), and `acceptingIndeterminateReplay` performs it again, recording an
> override — the first may lose the effect, the second may duplicate it. A host that has since asked the
> system the effect commits in has a third: it records the answer (`Journal.reconcile`, an act on the
> run's journal, taken between runs) and names who decided. Reconciled as COMMITTED, with the answer the
> performer would have given, a resume serves it as it serves a completed step and reaches no performer;
> reconciled as NOT COMMITTED, a resume performs the step once at its ordinal, as it performs a step
> never run. The record is its own arm (`JournalPhase.Reconciled`, stored as `ReconciledCommitted` /
> `ReconciledNotCommitted`), so the journal tells it apart afterwards from a completion, which the
> performer answered, and from an override, which is a second attempt with the performer's answer. For
> the resume to follow it, a run that stops on an undecided step now writes no invocation marker, as one
> that stops on a retryable refusal does: its store keeps it, its outcome names the step
> (`DurableOutcome.Indeterminate`), and `Journal.indeterminate` reads the same from the store. The
> reconciliation is refused, appending nothing, for a step that is not undecided, for one whose attempt
> was reconciled already, for a completed run and for a blank actor. **Against the three courses beside
> it:** a REFUSAL is the default and stays it; an OVERRIDE re-invokes without knowing and may duplicate;
> a RETRY (D69) performs again a step whose refusal the host classed as passing, and is never a step the
> performer did not answer. A reconciliation is the only one that rests on knowledge of what happened,
> and that knowledge is the host's word, which Program records and does not check. **What it does to
> exactly-once:** a reconciled step is observed once in that run on the host's word; the facet
> derivation reads no reconciliation, so a performer not declared idempotent is not raised to
> `ExactlyOnceEffective` by being reconcilable (`Facets.ofEffect`).
>
> **A retry that dies inside its performer is UNDECIDED, since [D89](../DECISIONS.md) (Phase 2924).** A
> retryable refusal decides the attempt it answered and no later one. Until this, the journal of a step
> refused retryably, attempted again by the resume that retried it, and left there because the process died
> inside the performer, read as retryable — the refusal was the newest RESULT — so the next resume performed
> the step a third time; if the dead retry had reached the world, that was a duplicate nothing recorded as
> possible. It now reads as undecided, naming the retry's capability, and takes the courses above: refused
> (`durable-indeterminate-step`) by default with no performer reached, re-invoked for a performer declared
> `Idempotent` or under `acceptingIndeterminateReplay` (recorded as an override), or reconciled, which then
> decides the retry's attempt. A step refused retryably with no later attempt is performed again on resume
> exactly as before, and a compensation's retry reads the same way, since an exit performs it through the
> same wrapper. **What it does to exactly-once:** it restores the claim D69 made, that a retry duplicates
> no effect: a retry whose answer was lost is never performed again without the host's say. No record form
> moved, so a journal written before reads this way too.

**What remains open.**

*Audit-replay and resume-replay are different modes and this note is the first place they are named.*
Replaying the recorded ops reconstructs what the session *did*, which is what an audit wants. It does
not re-derive a `RunQuery` result against current data, which is what a "resume this session" wants.
Both are legitimate; they cannot both be the default; and the wire family should name them rather
than letting a host discover the distinction the hard way.

*A retry is not a replay.* A client that loses a response and re-sends the same event produces a
**new invocation** — correctly, since the loop cannot tell a retry from a genuine second click.
Deduplicating it needs an idempotency key travelling with the event, and neither the event nor the
tree carries one. That is a wire question with a real cost either way: a key on every event is
overhead on the common case, and a key on none makes exactly-once impossible to offer.

*A handler that is idempotent by construction is checkable.* `ApplyOps` with absolute addressing and
`SetState` with a literal are idempotent; `HostCall` is opaque. So a validator could classify a
handler as replay-safe or not, before it runs, from its declaration alone — the same "it is data, so
check it first" move the rest of the domain makes. Worth doing at the wire cut, when handlers have a
declared form to check.

---

## 3. Schema coupling between demanded queries and target domain trees

**The question.** A `RunQuery` declares a pipeline over a source and lands a table in a slot. Some
node in the domain tree reads that slot. Nothing checks that the pipeline's output schema is what the
reader expects, and nothing checks the source's schema is what the pipeline assumes. Both are silent
until they are a runtime failure — or worse, until they are a wrong-looking screen.

**What the spike does.** It keeps the coupling a **runtime failure and says so.** A pipeline whose
schema assumptions fail produces an evaluation error, which halts the handler (§1), rolls it back,
and surfaces as a diagnostic. The diagnostic carries the error's *discriminator only* — not its
message — because the engine's messages quote column and parameter names taken from the pipeline, and
a pipeline is handler-declared today but wire-carried after the cut. A verbatim message would become
a payload leak the day that changes, which is a bad property to have to remember to fix.

The cost is real: `UnknownColumn` without the column name is a thinner error than a developer wants.
That is recorded here rather than argued away, and it is the strongest argument for the pre-execution
check below — an error you can raise *before* the untrusted tree is involved can afford to be
detailed.

**What remains open.**

*The check should be static, and it can be.* `Transform` is data, and its output schema is derivable
from its input schema without evaluating anything. So a validator family could reject a handler whose
query cannot satisfy its reader before the tree ever runs — the same posture the tree wire takes with
its pre-emit validator, applied to the compute layer. This is the most valuable single follow-on this
note identifies.

> **BUILT — the walk exists, and so does the detailed error.** The schema walk (the evaluator package's
> `SchemaWalk.ofTransform` since fuaran#2878, D75) derives a
> pipeline's output schema over the closed verb set without evaluating anything, and a validator family
> checks it against the tree's readers at the server placement's opt-in strict construction. A handler
> whose query drops a column its reader needs is now refused *before* the untrusted tree runs, and the
> refusal names the column, the reader, and what the query does provide. **The cost this section
> recorded is repaid rather than removed:** the runtime diagnostic still carries the discriminator
> only — it is still the thing that runs while a wire-carried pipeline is in scope — and the detailed
> error now exists on the side where names cost nothing. The two are pinned by one test read twice.

*What the reader declares is undecided.* The check needs an expectation to compare against, and the
reading node does not declare one — the accessor is the only statement of what shape it wants. Either
the slot gains a declared schema (typed, checkable, more to author) or the expectation is inferred
from the accessor (no authoring cost, and inference across a wire boundary is exactly where inference
stops being cheap).

> **DECIDED — declared, and the declaration already existed ([D10](../DECISIONS.md)).** Neither option
> above ships. Inference from the accessor is not merely expensive across the wire, it is EMPTY there:
> the accessor is a closure and decodes to an identity projection, so it says nothing about columns on
> exactly the trees this check exists for. And a new declared slot schema is D9's problem again — a
> chart names its axes and a grid column names its field, in wire-carried strings, so a second
> declaration would be two mechanisms for one job with the new one free to drift. The expectation is
> therefore declared by the reading node's EXISTING fields and harvested rather than deduced; a
> closure-held projection makes it a lower bound, reported as such.

*A `Ref` source has no schema at validation time.* Its rows are host-side by design — the wire carries
the name, never the data. So a pipeline over a `Ref` either degrades the check to "unknown", or the
host declares source schemas as part of wiring its sources. The second is better and is not free.

> **DECIDED — both, in that order ([D10](../DECISIONS.md)).** The host declares source schemas at
> registration, beside the resolver that serves the rows; an undeclared source degrades to "unknown"
> and the report says which query it cost. The third option the paragraph does not name — resolve the
> source at validation time and read the schema off the table — was refused explicitly: a check that
> calls a host's data resolver to decide whether a handler may run has already run half the handler.

*The call action's result target is not honoured, and that is a schema question too.* The tree's call
action carries an optional result target, and this spike ignores it: the handler's own stages declare
where their results land. Two mechanisms for one job is one too many, and choosing between them is a
schema-coupling decision — does the **tree** say where a handler's answer goes (the reader's view,
which keeps the handler reusable), or does the **handler** (the writer's view, which keeps the
contract in one place)? The spike takes the second by omission, not by argument.

> **DECIDED — the handler declares, and the tree's target is REFUSED ([D9](../DECISIONS.md)).** The
> spike's answer survives, now by argument: a tree-declared landing slot would let an untrusted tree
> choose where a privileged handler's answer is written, which is the one thing the fixed capability
> envelope exists to prevent — and one target cannot in any case address a handler's several
> result-landing stages. Refusal rather than silent omission is the load-bearing half: the retired
> mechanism now says so out loud instead of looking alive to anyone reading the wire vocabulary. The
> reusability the reader's view bought is recovered by registering one stage list under two endpoints.

---

## 4. Smaller findings, recorded so they are not rediscovered

- **Handler recognition is top-level only.** A call action nested inside a chain remains the shared
  interpreter's documented no-op. Reaching into the action tree to find nested calls would mean
  matching on an action a second time, which is precisely what D1 forbids; doing it properly means
  the shared fold itself gaining a handler-effect arm, which is a change to the shared algebra and
  not a spike's decision. The wire cut should take it deliberately, in the fold, once.

  > **DECIDED — taken in the fold, once ([D7](../DECISIONS.md)).** The fold gained the handler-effect
  > arm and the placement supplies only the answer, so recognition is uniform at any depth and a
  > nested call is spliced in place. The guard the finding was worried about came out stronger, not
  > weaker: exactly one site in the domain interprets an action, and the server package matches on an
  > `Action` nowhere at all. One boundary is drawn deliberately — a call inside a *handler
  > stage* stays the no-op, which keeps handler composition a host act and keeps D2's totality
  > structural rather than budget-dependent.
- **A handler's body is host data; only its name comes off the wire.** That is what makes it safe to
  log a host-function name and unsafe to log an endpoint, and it is why the unregistered-handler
  diagnostic deliberately does not say which endpoint was named. When handlers gain a wire form,
  that asymmetry disappears and every string in a handler becomes untrusted — a consequence of the
  cut that is easy to miss because it changes no code, only what the code is allowed to say.
- **The tree can now change under the loop.** Both other placements hold a fixed base tree; a handler
  can edit it. The resource budget is therefore re-priced after a handler commits, and an
  over-budget result is carried unresolved so the *next* event is refused — rather than a mutation
  that already succeeded being un-done by a budget check that ran too late. Correct, and a shape to
  keep in mind: the budget bounds what happens next, not what just happened.
