# Fuaran.Program — API stability

**Status:** pre-1.0. The version is single-sourced from `<Version>` in `Directory.Build.props`, and
every package (`Fuaran.Program`, `.Bounded`, `.Runtime`, `.Server`) shares it: a minor bump on an
untouched package costs nothing, and a per-package line would have to be right four times. From 0.6.0
to 0.7.1 the two UI adapter packages, `.UI` and `.Server.UI`, shared it too; since fuaran#2012 they
release from the UI tier's repository (see the next section). This file records, per version slot,
what a consumer pays to adopt it and why.

## Versioning policy

- A change to a package's public contract — or to the contract it was BUILT against — ships on a
  version AHEAD of every tagged or publicly pinned one. A tagged slot is some consumer's contract
  and is never re-packed.
- An untagged, publicly unpinned `<Version>` is a **draft** slot: an additive change rides it; a
  change of a higher class advances it.
- A draft is not a release. Tagging `v<version>` is the release gesture — the publish workflow fires
  on the tag — and it is a separate, recorded act, never a side effect of a change landing.

This document starts at `0.6.0`. The slots before it are recorded where they were cut, in the
comments beside `<Version>` in `Directory.Build.props`, and are not restated here.

## Contract members and their witnesses

What the program wire's conformance corpus certifies, member by member, and through which witness
families (`PROGRAM_WIRE.md` §10.10). A member is a document kind, an obligation a scenario requires, or
a profile; its families are the union of the `witnesses` every vector, profile vector and scenario
exercising it declares in the corpus manifest. A member with one family is marked **PROPOSED** beside
its class: specified and certifiable, but the need of one domain rather than a shape two have been
shown to share. It leaves PROPOSED when a second witness family's vectors exercise it, never by editing
this table.

The table is DERIVED: `dotnet fsi tools/witness-coverage.fsx --write` rewrites it from the manifest,
and the gate fails when it differs from what the manifest derives. `DECISIONS.md` D62 records the
first sweep.

<!-- witness-coverage: derived from the specification manifest by tools/witness-coverage.fsx; do not edit by hand -->
| Member | Class | Witnesses | Families |
|---|---|---|---|
| `client-effect` | document | 2 | `toy`, `ui` |
| `handler` | document | 2 | `toy`, `ui` |
| `invocation` | document | 2 | `toy`, `ui` |
| `logic-tree-ref` | document | 2 | `toy`, `ui` |
| `outcome` | document | 2 | `toy`, `ui` |
| `server-effect` | document | 2 | `toy`, `ui` |
| `bounded-loop` | obligation | 2 | `toy`, `ui` |
| `durable-journal` | obligation, **PROPOSED** | 1 | `toy` |
| `handler-loop` | obligation, **PROPOSED** | 1 | `toy` |
| `canonical-bytes` | profile, **PROPOSED** | 1 | `toy` |
| `integer-only` | profile, **PROPOSED** | 1 | `toy` |
<!-- /witness-coverage -->

## 0.21.0 — the argument policy reads every JSON shape or refuses it (Phase 3031), and what rides the draft (Phases 3032, 3199, 3203, 3080)

> **Note (superseded on the same `0.21.0` draft by Phase 3080 below):** Phase 3031 (D103) and Phase 3203 (D107) hardened and corpus-certified the internal eleven-clause evaluator before **Phase 3080 (D108)** retired `Fuaran.Program`'s internal clause/egress/window types altogether onto host-installed policy (such as `Fuaran.Policy`) over `Fuaran.Core.Function`'s context+grant registry seam. Consumers upgrading from `v0.20.0` to `0.21.0` migrate directly to Phase 3080's surface below while keeping every behavioural guarantee and §10.11 vector from Phases 3031, 3032, 3199 and 3203.

**Class: breaking.** Released 2026-12-20 as `v0.21.0` (over `v0.20.0`). `DECISIONS.md` D103–D108 record the rulings on this slot.

### Phase 3031 baseline (superseded in surface by Phase 3080 below; behaviour preserved via `Fuaran.Policy`)

`DECISIONS.md` D103 recorded the fail-closed JSON-shape, saturating-quantity, and `AllowPrefix` NUL/empty-segment rules first proved on the internal evaluator and now enforced identically when a host installs `Fuaran.Policy` (`0.1.0`) at the gate seam:

### What a consumer gains (Phase 3031 behavioural rules, preserved under §10.11)

- **No JSON shape passes a clause by being dropped.** `ArgumentPolicy.ofObject` reads a host call's number members
  in every JSON shape — `3000000000` and `100000.0` arrive as a float, and are now read as the whole numbers they
  are, so `AtMost("n", 100)` refuses them as `argument-not-allowed:n`. A member no clause can read — a boolean, an
  array, an object, a fraction, a non-finite float, a magnitude past `int64` — is named in `Uncheckable`, and every
  clause naming its argument (`AllowList`, `DenyList`, `AtMost`, `AtLeast`, `AllowPrefix`, `Required` and
  `QuantityPerWindow`) refuses it as `argument-type-unexpected:<argument>`. Before, such a member was dropped and every
  clause on its argument passed vacuously, so `{"n": true}`, `{"n": {}}` and `{"role": ["admin"]}` satisfied
  `AtMost`, `AllowList` and `DenyList` alike. A member no clause names is still admitted, as every unconstrained
  member is.
- **A summed quantity cannot wrap.** `ArgumentPolicy.quantityOf` saturates at `Int64.MaxValue`, as the limiter's
  own arithmetic does; ten eighteen-digit values used to wrap to a negative that the limiter admitted and that
  bought back the window's spent cap.
- **`AllowPrefix` refuses a NUL and an empty segment.** `ArgumentPolicy.underPrefix` refuses a value carrying a NUL
  or two adjacent separators (`//`, `\\`, `/\`, `\/`), on D80's terms for `..`: refused, never cleaned.

### What a consumer pays

- **`ArgumentPolicy.check` takes an `EffectArguments`** (`Values`, the pairs; `Uncheckable`, the names) where it
  took `(string * string) list`. `ArgumentPolicy.ofObject` returns one, so a leaf witness calling
  `check ... (ArgumentPolicy.ofObject arguments) ...` compiles unchanged; a call passing pairs it built itself
  wraps them in `ArgumentPolicy.ofPairs`. Code reading `ofObject`'s result as a list reads `.Values`.
- **`ServerConstraintDefect` gains `UnexpectedArgType`**, declared last. An exhaustive match over the union (an
  error under FS0025) gains an arm; `ArgumentPolicy.describe` and `ServerArgumentPolicy.describe` already spell it.
- **Refusals that were admissions.** A host call whose constrained argument carries a whole float over a bound, or
  any shape no clause can read, is refused where it was admitted; a `Required` argument holding such a shape is
  refused `argument-type-unexpected` where D55's reading refused it `argument-required`; an `AllowPrefix` value with
  a NUL or an empty segment is refused `argument-not-allowed`. A host that relied on a boolean or nested member
  under a constrained name declares its bound on a name it carries as a string or a whole number.

### What did not move

`ServerConstraintClause` and its demanded encoding, `Demanded.Version` (16), `integerOf`'s canonical reading,
`ServerArgumentPolicy.arguments` (what a handler's outline and demanded document show as reach: a member no clause
can read is not a reach), the windowed limiter and its counters, the program wire, and every `.fst`.

### Rides the draft: every action-lowering walk refuses past `Budget.maxLoweredActions` without expanding (Phase 3199)

**Class: behavioural (breaking for over-ceiling actions built in process, no signature change) — rides `0.21.0`**,
alongside Phase 3032 (D104) and D105. `DECISIONS.md` D106 records the ruling. Every walk that lowers an action's `Each`
(`Demanded.ofAction`, `Demanded.ofTree` and `Demanded.check`; `ProgramWire.replayDefectsOfActionIn` and
`HandlerWire.replayReasons` / `replaySafety`; `BoundedActions.run`, `runInert`, `runChecked`, `runTraced`, `reversible`
and `reverse`; and `Undo.firstRefused`, `run`, `runChecked`, `restoreBindings`, `reasons` and `posture`) measures
`Budget.loweredSize` first and refuses an action past `Budget.maxLoweredActions` (65 536) without building its lowered
elements, so an action constructed in process without passing a decoder meets the same ceiling a decoded document meets.
No public type or signature, no wire or demanded-document version, and no `.fst` model or extraction moves.

### Rides the draft: shared `argument-policy` corpus vectors and named `loweredActions` declared limit (Phase 3203)

**Class: conformance and specification alignment (no public signature or wire byte change) — rides `0.21.0`**,
superseding Phase 3031's note above that the specification carried no argument-policy vectors. `DECISIONS.md` D107
records the ruling. `PROGRAM_WIRE.md` now specifies the eleven-clause argument-policy evaluator and its closed refusal
vocabulary (§10.11), carries the shared vector family `wire-fixtures/argument-policy/vectors.json` (`manifest.json`
`policyFamilies` / `policyVectors`), and names `loweredActions` (`65 536`, refused as `limit-exceeded` /
`loweredActions`) beside §2.11. `ArgumentPolicyConformanceTests` certifies `ArgumentPolicy.check` and
`ServerArgumentPolicy.check` against every corpus vector, and mirrored parity rows in the host test suites are retired.

### Rides the draft: retire internal clause evaluator onto host-installed policy over Core's context+grant seam (Phase 3080)

**Class: breaking — rides `0.21.0`**, superseding Phase 3031's internal clause types (`ArgumentPolicy.fs`, `ServerConstraintClause`, `ServerConstraintDefect`, `EffectDestination`, `ServerArgumentPolicy`, `WindowedLimits`, `EgressPolicy`) and moving `Demanded.Version` from `16` to `17`. `DECISIONS.md` D108 records the ruling.

**What a consumer gains.**

- **One policy engine across the stack, with zero `Fuaran.Policy` coupling in shipping `Fuaran.Program` packages.** `Fuaran.Program`, `.Bounded`, `.Runtime`, `.Server` and `Fuaran.Program.Proofs.Oracle` depend only on `Fuaran.Core.*` (`0.48.0`, adding `Fuaran.Core.Function` on `.Runtime` and `.Server`) and `Fuaran.Compute.DataFrame` (`0.49.0`). A host that evaluates policy (such as `Fuaran.Policy` `0.1.0`) installs its `PolicyGate` (for example `Fuaran.Policy.PolicyEvaluator.toCoreGate`) directly on `ServerEffectRegistry` or `EffectRegistry`.
- **Three-way `PolicyDecision` (`Allow | NeedsApproval | Deny`) and single-use Core `Grant`s (`fuaran-core#638`).** Both `ServerEffectRegistry` (`withContext`, `withGrants`, `withGrant`, `withPolicyGate`, `addPolicyGate`, `decideInvocation`, `decideEffect`) and `EffectRegistry<'Ctx, 'Effect>` (`withPolicyGate`, `addPolicyGate`, `decideWith`, `performWith`, `performAllWith`) run Core's `Seam`: multiple gates compose monotonically under `PolicyDecision.join` (`Allow < NeedsApproval < Deny`), `NeedsApproval` halts or refuses unless a single-use `Grant` bound to the exact invocation preimage (`ServerEffectInvocation.preimage` / `ClientEffectInvocation.preimage`) is presented, and a `Grant` never lifts a `Deny`.
- **Opaque canonical policy documents carried by value under `SignedEnvelope` (`Demanded.Version = 17`).** `ServerDemand.Policies : JVal list` (`"policies":[...]`, each element a canonical JSON object rendered via `Canonical.write Rendering.CrossHost` with zero `null` tokens) and `ServerDemanded.withPolicy` replace `ServerDemand.Constraints` and `ServerDemanded.withConstraints`. `SignedEnvelope` continues to bind the host's canonical policy document by value under the existing signature and detects policy drift structurally without `Fuaran.Program.Bounded` holding a copy of any policy-clause union.

**What a consumer pays (migration from `v0.20.0`).**

- **Witness destination typing (`Fuaran.Program.Bounded`).** `EffectDestination` is removed; `OpReach.Destination` and `EffectWitness.Destination` are now `string option` (`EffectDestination.Absent` -> `None`, `EffectDestination.Local` -> `Some "local"`, `EffectDestination.Remote label` -> `Some label`). `ProgramWire.tryParseCanonicalInt64` replaces `ArgumentPolicy.integerOf`.
- **Client registry (`Fuaran.Program.Runtime`).** `EffectRegistry<'Effect>` widens to `EffectRegistry<'Ctx, 'Effect>` (use `EffectRegistry<unit, 'Effect>` with `decide`, `perform`, `performAll` when no custom context or grant is needed, or `decideWith` / `performWith` / `performAllWith` with `'Ctx` and `Grant option`). `EgressOrigin`, `EgressRule`, `EgressPolicy` and `EffectRegistry.withEgress` are removed: install a Core `PolicyGate` (such as `Fuaran.Policy` egress rules via `PolicyEvaluator.toCoreGate`) with `EffectRegistry.withPolicyGate`; destination-grounded `[destination-*]` denials still map to `EffectDenial.DestinationRefused(capability, origin)` (§5.3 wire bytes unchanged).
- **Server registry & durable windowing (`Fuaran.Program.Server`).** `ServerConstraintClause`, `ServerConstraintDefect`, `ArgumentPolicy`, `ServerArgumentPolicy`, `WindowCounter`, `WindowDecision`, `WindowedLimits`, `ServerEffectRegistry.constrain` and `ServerEffectRegistry.withLimiter` are removed. Hosts install stateless/3-way policy via `ServerEffectRegistry.withPolicyGate` / `addPolicyGate`, optional per-capability clock/state transitions via `ServerEffectRegistry.withStateCheck` (`ServerGateStateCheck.NeedsClockAndState(validate, step)` persisting opaque `JVal` state under `ServerGateStatePort.storeKey`), and canonical policy JSON documents via `ServerEffectRegistry.withPolicyDocument` / `withPolicyDocuments`. Reach/argument inspection moves from `ServerArgumentPolicy.arguments` to `ServerEffectInvocation.arguments` / `ServerEffectInvocation.ofEffect`.
- **Demanded documents & signed envelopes (`Demanded.Version = 17`).** `Demanded.Version` advances from `16` to `17`, `ServerDemand.Constraints` becomes `ServerDemand.Policies : JVal list`, and `ServerDemanded.withConstraints` becomes `ServerDemanded.withPolicy`. Envelopes signed over v16 demanded documents report version drift and are re-signed over v17.

**What did not move.** `EffectDenial` and §5.3 wire encoding, `SignedEnvelope`'s record versions (`1` and `2`) and signature preimage discipline, `Durable`'s journaled `ReadClock` and `Limit` step ordinals and replay discipline, `PROGRAM_WIRE.md` and all §10.11 `wire-fixtures/argument-policy/vectors.json` corpus vectors (all 226 now certified against host-installed `Fuaran.Policy` `0.1.0` in `ArgumentPolicyConformanceTests`), and all five F* proof models (`BoundedFold.fst`, `Budget.fst`, `Staging.fst`, `EffectGate.fst`, `Undo.fst`), their committed oracle extractions, and `proofs/asset.json`.

## 0.20.0 — a durable session checks its declared invariants (Phase 3018), and what rode the draft (Phases 3072, 3089)

**Class: breaking since Phase 3072** (below), which gives `PlanRecorders` a field; Phase 3018 opened the slot
additive. Released 2026-12-11 as `v0.20.0` (over `v0.19.0`). The change adds public members to `Fuaran.Program.Server` and
nothing else: new entry points, no union case added to an existing union, no record field, no existing member
retyped. `DECISIONS.md` D99 records the build; D85 and D90 the design it extends. The program wire specification
does not move, and no model does: the durable session's check is recorded on the proof ladder as tested and not
modelled. A later change riding this draft appends a `### Rides the draft:` section below and names its phase in
this heading.

### What a consumer gains

- **Checked forms of the durable session's entry points**, each beside its unchanged unchecked form:
  `Durable.armChecked` and `Durable.stepViaChecked`; under the operator controls
  `DurableControls.runWithChecked`, `DurableControls.armChecked` and `DurableControls.stepViaChecked`.
  A handler that would breach at its durable boundary performs nothing, journals no perform record and rolls
  itself back; a session event that breaches a store form rolls its bindings back to the last checked state,
  never past a committed handler, and emits no client effect. The steps return the breaches by unit beside
  the step, as `ServerSession.dispatchChecked` does; the arms hand each handler's breaches to a sink, as
  `DurableControls.arm` hands its control refusals.
- **A stated order of refusals under the controls**: a suspended session refuses before anything is checked,
  a throttle or a withdrawn host performer halts the plan before the boundary, and a breach at the boundary
  comes before a withdrawn op performer's stage.

### What a consumer pays

Nothing: no existing member changes, and with nothing declared each checked form is its unchecked one. A
transport that wants the checked step is written over the DISPATCH the step hands it (`session -> nodeId ->
action -> step`) rather than over an arm, because the event's check reads the fold's final store and no arm
sees it; `fun arm -> t (ServerSession.dispatchWith arm)` is the same transport's arm form, so one definition
serves both steps.

### What did not move

`Durable.arm`, `Durable.stepVia`, `DurableControls.runWith`, `arm` and `stepVia`, `Durable.runChecked`,
`ServerSession.dispatchChecked`, every outcome record, `ControlledOutcome`, `ControlledStep`, `ServerStepOutput`,
the journal and its records, D93 and D94 (a replay of a completed run reaches no performer), the program wire,
and every `.fst`.

### Rides the draft: several independent reads at once, journaled as the reads one after another (Phase 3072)

**Class: breaking — rides `0.20.0`**, which Phase 3018 opened additive: the slot does not advance, its class does.
The surface guard over `Fuaran.Program.Server` reports one added-but-breaking record field, `PlanRecorders.ReadMany`
(with the record's constructor), and every other member added: `EntryBatchReader` and `EntryBatchReader.live`,
`ReadRequest<'T>` (`Read`, both `ByDigest` forms, `BytesByDigest`), `Reads.ReadMany`, and `Reads.Over(reader,
batch)` and `Reads.Over(reader, refreshing, batch)`. `Fuaran.Program.Bounded` does not move. `DECISIONS.md` D100
records the ruling.

**What a consumer gains.**

- **`reads.ReadMany(maxDegree, requests)`**, several independent reads at once: each `ReadRequest` names the
  `Reads` member it stands for, and the batch answers what those members, called one after another in declared
  order, answer. Under `Durable.runPlanning` a plan reads through `Reads.Over(plan.Read, plan.ReadMany)`: the reads
  the run would perform are read first, up to `maxDegree` at once, and each is then journaled at its ordinal by the
  run's entry reader, so the journal is byte for byte the one the reads one after another leave, whatever order the
  live reads finish in. A read the journal holds is served on a resume and never read; the batch's records are
  appended together with one `EffectJournal.AppendBatch`.
- **Failure stays in its slot.** A read that could not read, or that its codec refuses, is its own
  `Read.Unavailable`; a read that throws is thrown at its turn, leaving the journal the sequential reads would.

**What a consumer pays.**

- **`PlanRecorders` gains `ReadMany`** (`EntryBatchReader`), declared last. A host that builds the record in full
  adds the field (`EntryBatchReader.live` outside a run); one that takes `PlanRecorders.live`, or the recorders a
  run hands it, changes nothing.
- **A `Reads` built without a batch reader reads a batch one read after another**, so a plan that wants the overlap
  builds its reads with `plan.ReadMany`.

**What did not move.** `EntryReader`, every `Reads` member and its answers, `ReadRecord` and the journal's records
and stored form, `RefreshingReader` (a refreshing read is not a batch member), the program wire and every `.fst`.

### Rides the draft: an async durable runner for a host bound by a task boundary (Phase 3089)

**Class: additive — rides `0.20.0`**, whose class is already breaking since Phase 3072, so the slot does not
advance. The surface guard over `Fuaran.Program.Server` reports added members only: `AsyncEffectJournal` and its
module (`ofSync`, `create`, `none`), `DurableAwait` (`Await`, `Perform`, `Read`, `Refresh`, `Condition`, `Performed`),
and `Durable.runGuardedAsync`, `runCheckedAsync`, `runGuardedTask` and `runCheckedTask`. No union case, record
field or existing member changes; `Fuaran.Program.Bounded` does not move. `DECISIONS.md` D101 records the design.

**What a consumer gains.**

- **`Durable.runGuardedAsync awaiting journal witnessOf services ...`**, `runPlanning`'s run for a host whose
  boundary is an `Async` or a `Task`: every seam that reaches outside — a host function, the op performance, a
  plan read, act or refresh, a standing condition, a compensator — may be built over the run's `DurableAwait`, and
  is awaited on no blocked thread. The journal is appended through the `AsyncEffectJournal` before anything is
  awaited, so an act's `Attempted` record is durable before the act runs.
- **The synchronous run's journal and outcome.** The async run is the synchronous run, pass by pass, over one
  replay session that answers each decided step as decided: over the same answers it writes the same records in
  the same order, byte for byte, and returns the same outcome — a step interrupted inside its act reads as
  undecided on resume, a retryable refusal is retried, a fallen standing condition re-makes the plan, and every
  exit compensates what it owes.
- **`runCheckedAsync`**, the checked boundary (D90, D99) under the async run; **`runGuardedTask`** and
  **`runCheckedTask`**, the same runs as a `Task` under a `CancellationToken`, a cancellation ending the run where
  it stands.
- **A batch read** (`PlanRecorders.ReadMany`) awaits its reads together, up to its degree, and blocks no thread.

**What a consumer pays.**

- **`services.Journal` stays `Journal.none`** under the async runner, which journals through its
  `AsyncEffectJournal`; any other is refused.
- **`witnessOf` is called once per pass**, and each awaited answer costs a replay of the plan up to it; a witness
  reads and acts on the world only through the recorders it is handed. A plan that catches an exception must let
  the runner's suspension pass, or the run is refused.
- **The registry's `OnDenied` is called once per denial when the run ends**, not as the plan reaches it.
- **A seam built over a `DurableAwait` answers only inside that run**: reached anywhere else it refuses with
  `InvalidOperationException` rather than block.

**What did not move.** Every synchronous entry point, its signature and its behaviour (`runChecked`, `runWith`,
`runReading`, `runDeriving`, `runPlanning`, `run`, the arms and steps, `DurableControls`), `EffectJournal`, the
registry, the witness, `PlanRecorders`, `OpPerformance`, `StandingCondition`, `Compensator`, every outcome record,
the journal's records and stored form, the program wire and every `.fst`. The operator controls and the session
forms have no async form.

## 0.19.0 — an indeterminate step can be reconciled by the host (Phase 2904), and what rode the draft (Phases 2905, 2906, 2829, 2830, 2831, 2832, 2834, 2579, 2852, 2853, 2924, 2970, 2973, 3039, 3042, 3070, 3071)

**Class: breaking.** Released 2026-12-11 as `v0.19.0` (over `v0.18.0`). The surface guard over `Fuaran.Program.Server` reports one
added-but-breaking member, the union case `JournalPhase.Reconciled`, beside sixteen additive ones. The behaviour
moves too: a run that stops on an undecided step is no longer complete. `DECISIONS.md` D76 records the ruling.
The program wire specification does not move, and the staging model does not: the reconciliation is recorded on
the proof ladder as not claimed. A later change riding this draft appends a `### Rides the draft:` section below
and names its phase in this heading.

### What a consumer gains

- **A third course for an undecided step.** `Journal.reconcile journal invocation step actor verdict` records
  what the host learned from the system the effect commits in, and who decided it. With
  `Reconciliation.Committed answer`, a resume serves `answer` as a completed step's and reaches no performer.
  With `Reconciliation.NotCommitted`, a resume performs the step once at its ordinal. It answers `Ok ()`, or
  `Error` with one of `Reconciliation.NotIndeterminate`, `.AlreadyReconciled`, `.RunComplete` or `.NoActor`,
  and a refusal appends nothing.
- **`Journal.indeterminate entries`**, the undecided ordinals of a run that has not completed, read from the
  store alone, as `Journal.retryable` reads the retryable ones.
- The record is its own arm, `JournalPhase.Reconciled(actor, verdict)`, stored as `ReconciledCommitted` /
  `ReconciledNotCommitted` and described as `reconciled-committed` / `reconciled-not-committed`, so a reader of
  the journal tells it apart from a completion and from an override.

### What a consumer pays

- **`JournalPhase` gains the case `Reconciled`.** An exhaustive match over it needs the arm; `JournalPhase.tag`
  and `Journal.encode` / `decode` cover it here.
- **A run that stops on an undecided step writes no invocation marker.** On 0.18.0 it wrote `"uncommitted"`, so
  `Journal.isComplete` was true and `JournalStore.Close` retired it. Now the run stays resumable, as one that stops
  on a retryable refusal does: `Journal.isComplete` is false and `Close` answers
  `Error JournalStore.RunIncomplete` until the host reconciles the step (or re-invokes it under
  `acceptingIndeterminateReplay`) and a resume completes the run. A host that read "uncommitted, `Retryable`
  empty" as "this will never pass" reads `Indeterminate` too. A journal 0.18.0 sealed this way is not reopened:
  reconciling it is refused `journal-reconcile-run-complete`.
- **An older reader refuses the new arms** as an unknown journal phase, so a store holding a reconciliation is
  resumed only by 0.19.0 or later.
- **The D59 forwarding names are gone.** `Fuaran.Program.Server` no longer spells `ServerConstraintDefect`,
  `WindowedLimit` (with `none` and `ofClauses`), `WindowedLimiter` (with `unjudgeable`) or
  `ServerArgumentPolicy.describe`; they were scheduled out in 0.15.0 and the deletion rides this draft. A consumer
  that opens only `Fuaran.Program.Server` for these names moves to the `Fuaran.Program.Bounded` spellings
  (`open Fuaran.Program.Bounded`; `ServerArgumentPolicy.describe` becomes `ArgumentPolicy.describe`). The types
  were already the Bounded ones, so no value changes shape.

### What did not move

The default refusal and its code, `acceptingIndeterminateReplay` and its override record, `JournaledStep`,
`DurableOutcome`, `DurableServices`, the facet derivation (a reconcilable performer is not raised to
`ExactlyOnceEffective`; `Facets.ofEffect` says why), every staging theorem and every `.fst`, the program wire, the
corpus, and every journal that holds no reconciliation, which reads, renders and describes byte for byte as
before.

### Rides the draft: the signed envelope says where and when it is valid (Phase 2905)

**Class: breaking — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The
surface guard over `Fuaran.Program.Bounded` reports ten members removed or retyped (the two records' shapes
and every sign and verify function's signature) and eleven added-but-breaking (two record fields, one
`SignRefusal` case, five `VerifyRefusal` cases); over `Fuaran.Program.Server`, the four signed-envelope
functions retyped. `DECISIONS.md` D77 records the design. The demanded document does not move, and the program
wire specification does not carry the signed record.

**What a consumer gains.**

- **A binding.** `EnvelopeBinding { Audience; NotBefore; NotAfter }`: the audience the signer vouched for and
  the half-open interval `[NotBefore, NotAfter)`, in seconds since the Unix epoch, UTC. A bound pair is signed
  over version 2 of the record, so the binding is inside the preimage and a tampered audience or interval is a
  `BadSignature`.
- **A check.** `BindingCheck.Within(audience, now)` verifies a bound pair only for that audience at that
  clock reading, refusing `WrongAudience(expected, signedFor)`, `NotYetValid(now, notBefore)` or
  `Expired(now, notAfter)`. `VerifiedEnvelope.Binding` is the binding that verified.
- **`SignedEnvelope.BoundVersion`** (2), beside `Version` (1, the unbound record, unchanged).

**What a consumer pays.**

- **Every sign takes a binding and every verify a check.** `SignedEnvelope.sign state sink binding project root`,
  `signAddressed sink binding address projection`, `ServerDemanded.sign witness sink binding handlers root`,
  `signWithRegistry witness sink binding registry handlers root`; `verify state crypto key check project root
  signed`, `verifyAddressed crypto key check address projection signed`, and `ServerDemanded.verify` /
  `verifyWithRegistry` with `check` after `key`. `SignedEnvelope.preimage treeHash envelope binding`. To keep
  today's behaviour, pass `None` and `BindingCheck.Neither`.
- **`SignedEnvelope` and `VerifiedEnvelope` gain `Binding`.** A record literal needs the field (`Binding = None`).
- **Exhaustive matches meet new cases:** `SignRefusal.BindingUnusable` (an empty audience, an interval holding no
  instant, or an instant beyond ±(10^18 − 1), refused before the sink is asked) and `VerifyRefusal.Unbound`,
  `.UncheckedBinding`, `.WrongAudience`, `.NotYetValid`, `.Expired`.
- **A bound pair verified with `BindingCheck.Neither` is refused** (`UncheckedBinding`), and an unbound pair
  verified with `Within` is refused (`Unbound`): a host that starts binding must start checking, and a host that
  checks must be handed bound pairs.
- **An older reader refuses a bound record** as an unknown version (`"version":2`), never reading it as unbound.
  A version-1 record carrying a binding member is refused by this reader, too.

**What did not move.** Every unbound pair: its preimage, its encoded record and its signature are byte for byte
as before, and it verifies under `BindingCheck.Neither` as it did. D15's ruling, the demanded document and its
wire, `Demanded.check`, and the corpus.

### Rides the draft: a signed envelope names the one it replaces (Phase 2906)

**Class: breaking — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The surface
guard over `Fuaran.Program.Bounded` reports one member retyped (`EnvelopeBinding`'s constructor) and one
added-but-breaking (the record field `EnvelopeBinding.Predecessor`), beside eleven additive ones (the
`LineageRefusal` union, `SignedEnvelope.digest` and `SignedEnvelope.lineage`); `Fuaran.Program.Server` does not
move. `DECISIONS.md` D78 records the design.

**What a consumer gains.**

- **A predecessor.** `EnvelopeBinding.Predecessor = Some (SignedEnvelope.digest replaced)` signs a bound pair as
  the successor of `replaced`. The digest is the tree hash's SHA-256 over the replaced pair's preimage, in the
  same `sha256:` form, and it rides inside the successor's preimage as the binding's last member, so a tampered
  predecessor is a `BadSignature`.
- **A lineage check.** `SignedEnvelope.lineage successor predecessor` answers `Ok ()` when the successor names
  exactly that predecessor, and otherwise `LineageRefusal.NoPredecessor held` or
  `LineageRefusal.WrongPredecessor(named, held)`. It verifies neither signature: verify both pairs first.

**What a consumer pays.**

- **`EnvelopeBinding` gains `Predecessor`.** A record literal needs the field (`Predecessor = None` keeps the
  record as Phase 2905 wrote it).
- **A predecessor that is not a `sha256:` content address is refused at sign**, `SignRefusal.BindingUnusable`,
  and at read, `wrong-type` at `predecessor`.
- **Only a bound pair names one.** A version-1 record carrying a `predecessor` member is refused as an undeclared
  member, never read as unbound.

**What did not move.** Every pair signed before this change: version 1, and version 2 naming no predecessor, are
byte for byte as before in the preimage, the encoded record and the signature. `BindingCheck`, `VerifyRefusal`,
`VerifiedEnvelope`'s shape, the demanded document and the program wire specification.

### Rides the draft: a step that is planned and never performed (Phase 2829)

**Class: breaking — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The surface
guard over `Fuaran.Program.Bounded` reports one added-but-breaking member, the union case `OpView.Load`, and one
additive member, its tag literal; no other case's tag moves, because the case is declared last. The surface over
`Fuaran.Program.Server` does not move. `DECISIONS.md` D79 records the ruling.

**What a consumer gains.**

- **A plan-only op.** A state witness views an op as `OpView.Load` when the op moves the PLAN and reaches nothing
  in the world: the read a verb makes of what it is about to rewrite. It is applied, gated, checked by the
  argument policy, named in the demanded document and recorded on the undo trail exactly as an edit is, and it is
  never staged. Under a registered op performer it is never handed to the performer, so `Performed` and `Receipts`
  name only the acts that reached the world: a handler of one load and three writes reports three performed ops
  and three receipts, and a dry run that loads and writes nothing reports none.
- **The durable interpreter agrees.** A load takes no ordinal and no journal record. A read of the world it makes
  through the run's entry reader is journaled under `ReadEntry`, as every plan-phase read is.

**What a consumer pays.**

- **`OpView` gains the case `Load`.** An exhaustive match over it needs the arm. Where the match reads an op's undo
  class, its reach or its replay class, the arm is the edit's; where it stages, the arm stages nothing.
- **Nothing moves until a witness views an op as a load.** A witness that keeps viewing a plan-only step as an
  `Edit` runs exactly as on 0.18.0. One that changes the view changes what its runs perform and journal: under the
  durable interpreter, a run recorded with the step as an edit holds an op stage at that ordinal, so a resume of it
  under the new view is refused as a divergence, never served the wrong record. Drain such runs before the witness
  changes its view.

**What did not move.** `Edit`, `Require` and the flow shapes and their tags; the in-memory placement, where a load
is an edit; the gate, the argument policy and the demanded document, which read a load's reach as they read an
edit's; `OpPerformance`, `OpPrefix`, `OpReceipt` and the journal's records; the program wire, which carries no view;
and every staging theorem and every `.fst`: the staging model has no plan-only op, and D79 records it as behind.

### Rides the draft: a state-only witness is built from its short form (Phase 2831)

**Class: additive — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. No union case
and no record field is added: `StateWitness.simple` and `ProgramWitness.stateOnly` are two new module functions in
`Fuaran.Program.Bounded`, and `StateWitness`, `ProgramWitness` and `UndoClass` keep their shapes. `Demanded.Version`
does not move and neither does the program wire. `DECISIONS.md` D81 records the ruling.

**What a consumer gains.**

- **`StateWitness.simple stream reach view absoluteTarget canonical`**, the five members a state-only domain has
  something to say about. The other four are filled by the safe answer: `Undo` reads `OneWay` with a stated reason
  (never `Inverse`), `Diff` is empty, `Substitute` is the identity and `Placeholders` is none.
- **`ProgramWitness.stateOnly state`**, the composition that fills neither optional axis (`Walk` and `Dispatch` are
  `Unfilled`).
- A domain graduates by record update, `{ shortForm with Undo = … }`, or by writing the full record as before.

**What a consumer pays.** Nothing: a witness written out in full is unchanged.

**What did not move.** The surface of every existing member, the demanded document, the program wire and every
`.fst`. A witness built from the short form is, member for member, the full record with those four defaults.

### Rides the draft: the argument policy bounds a path by its prefix (Phase 2830)

**Class: breaking — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The surface
guard over `Fuaran.Program.Bounded` reports one added-but-breaking member, the union case
`ServerConstraintClause.AllowPrefix`, and additive members beside it (`ArgumentPolicy.underPrefix` and the
discriminator literal); `Demanded.Version` moves from 15 to 16. `Fuaran.Program.Server` does not move.
`DECISIONS.md` D80 records the ruling.

**What a consumer gains.**

- **A subtree bound.** `ServerConstraintClause.AllowPrefix(argument, prefixes)` admits an effect when every value it
  carries under `argument` is under one of `prefixes`: `ServerEffectRegistry.constrain "ApplyOps"
  [ ServerConstraintClause.AllowPrefix("path", [ "archive/" ]) ]` admits `archive/2026/x.md` and refuses
  `archive-old/x`, `archive/../secrets/x` and `secrets/x`, each as `argument-not-allowed:path`, never naming the value.
  An effect naming nothing under the argument passes, as under `AllowList`; declare `Required` beside it to refuse that.
- **The rule, callable.** `ArgumentPolicy.underPrefix prefix value`: ordinal on the value as carried, the prefix
  ending at a `/`, a `..` segment (split on `/` or `\`) refused rather than normalised, an empty prefix admitting
  nothing.

**What a consumer pays.**

- **`ServerConstraintClause` gains the case `AllowPrefix`.** An exhaustive match over it needs the arm.
- **The demanded document is version 16.** It carries `{"clause":"allowPrefix","argument":…,"prefixes":[…]}`, the
  prefixes sorted. A version-15 reader refuses every version-16 document as an unknown version, and this reader
  refuses version 15, so a stored or signed document is re-made by the new producer, not read across the boundary.
  A document declaring no prefix differs from its version-15 bytes in the version alone.

**What did not move.** Every other clause's reading and refusal token, the order refusals are reported in, the
windowed limits, `SignedEnvelope` (a widened prefix is reported as drift by the comparison it already makes), the
program wire specification, which carries no demanded-document vocabulary, and every staging theorem and every
`.fst`: the model takes the argument policy as an arbitrary function, so its laws hold of the new clause as they stand.

### Rides the draft: a closed step vocabulary gets its codec from one declaration (Phase 2832)

**Class: additive — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. Eight module
functions are added to `ProgramWire` in `Fuaran.Program.Bounded`; no union case, record field or existing member
moves. `Demanded.Version` does not move and neither does the program wire. `DECISIONS.md` D82 records the ruling.

**What a consumer gains.**

- **`ProgramWire.steps name cases`**, a closed step vocabulary under the `$type` discriminator, declared on Core's
  `Codec` combinators (`Codec.case`, `Codec.record`, `Codec.field`, `Codec.string`, `Codec.int`, `Codec.enum`,
  `Codec.list`): one declaration yields the writer and a strict reader that looks members up by name, so member
  order is never read and an undeclared member is refused. A declaration naming a tag or a member twice is refused
  when it is built.
- **`ProgramWire.encodeText` / `decodeText`**, the declaration as the two halves `StreamWitness.Encode` and
  `Decode` carry; **`encodeWith` / `decodeWith`**, the same over a `JVal`, refusing as a `WireRefusal`.
- **`ProgramWire.classOf` / `refusalOf`**, a Core `DecodeError` read in the program wire's classes:
  `undeclared-member`; `missing-member` for an absent member or one of the wrong kind; `malformed-referenced-value`
  for an unknown case, a name outside a closed set or an out-of-range value. The detail names the code, the path and
  the expectation, never the value found.
- **`ProgramWire.embedded codec`**, a value carried as its canonical text in a string member.

**What a consumer pays.** Nothing: no existing codec changes.

**What did not move.** Every existing member, the demanded document, the program wire and every `.fst`. The verb
witness in this repository's tests is re-expressed on the declaration and writes the same bytes it wrote before.

### Rides the draft: a handler document reads as an outline (Phase 2834)

**Class: additive — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. New types and
functions in `Fuaran.Program.Server` only; no union case, record field or existing member moves, and no witness is
asked for anything new: the words for an op are supplied to the projection, not added to the state witness.
`Demanded.Version` does not move and neither does the program wire. `DECISIONS.md` D83 records the ruling.

**What a consumer gains.**

- **`HandlerWire.outline witness describe document`**, the outline of a handler DOCUMENT, decoded exactly as a
  received handler is: a document the host would refuse is refused with the same `WireRefusal`, never outlined.
  **`HandlerWire.outlineOf witness describe handler`**, the same of a handler value. `describe: 'Op -> string` is
  the domain's words for an op, asked of every edit, load, guard and branch condition, and held to a reach's
  discipline: no operand's payload.
- **`HandlerOutline`**, the structured form: its stages (`OutlineStage.Compute`, or `OutlineStage.Effect` with the
  arm's kind, capability, landing slot and own reach), and each op as an `OutlineStep` — `Edit`, `Load`, `Require`,
  `Choose` (condition, both arms, exit assertion), `Repeat`, `Each` (`OutlineCollection.Literal` with the reach over
  its elements, or `Stored` with the collection's name and ceiling) and `Let` — each with its own reach as the
  argument policy reads it.
- **`HandlerOutline.render`**, the outline as indented text written from that value; every string the document or
  the domain supplied is quoted by `HandlerOutline.quoted` (JSON-escaped, cut at `HandlerOutline.MaxShownLength`,
  120 characters). **`HandlerOutline.reach`**, every reach the outline shows, with its capability, as
  `OpReachDemand`s: the argument policy's reading, and the demanded document's for the arms it states reach for.

**What a consumer pays.** Nothing: no existing member changes.

**What did not move.** The state witness, `OpView`, the argument policy, the demanded document, the program wire and
every `.fst`. A compute stage is named in an outline and its action not opened.

### Rides the draft: a read that refreshes is journaled as a read and tallied apart (Phase 2579)

**Class: breaking — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. Over
`Fuaran.Program.Server` the record `PlanRecorders` gains the field `Refresh`, and `Reads`'s primary constructor
becomes private (its public one-argument constructor stays); every other member is additive: `Refresh`,
`RefreshingReader` (with `live`, `Capability` and `Unbound`), `RefreshRecord`, `RunTally`,
`Reads.Over(reader, refreshing)`, `Reads.Refreshing`, `Durable.RefreshReadCapability` and `Durable.tally`. No union
case moves, the journal's records and their stored form do not move, and neither does the program wire.
`DECISIONS.md` D86 records the ruling.

**What a consumer gains.**

- **A read that says it refreshes.** Under `Durable.runPlanning`, a plan reads through `plan.Refresh name
  { Target = "refs/remotes/origin/main"; Perform = fetch } read`: the refresh is performed immediately before the
  read, and the read is journaled ONCE, at its ordinal, under `ReadRefreshed`, its record
  `{"refreshed": <target>, "value": <answer>}`. A resume is served the answer and performs no refresh. A refresh
  that fails is the read's failure, recorded as the read's refusal. `RefreshingReader.live` refreshes and reads
  every time, outside a durable run.
- **Typed.** `Reads.Over(plan.Read, plan.Refresh)` and `reads.Refreshing(codec, subject, refresh, read)`: the
  read's `ReadRecord` rides beside the target, and a refresh that fails answers `Read.Unavailable` with its
  reason. Reads built over the entry reader alone refuse a refreshing read (`RefreshingReader.Unbound`).
- **A tally.** `Durable.tally journal invocation` answers `RunTally { Reads; Refreshes; Effects }` off the journal
  alone, each a count of performances: a run of one refreshing read reads `1, 1, 0`, and its resume adds nothing.
- A condition declared with `standingRead` on a read's name stands for its refreshing form too, asked of the
  answer; a resume that drops, adds or retargets the refresh is refused `durable-entry-read-diverged:<read>`.

**What a consumer pays.**

- **`PlanRecorders` gains `Refresh`.** A host that constructs the record in full adds the field; one that takes
  `PlanRecorders.live`, or the recorders a run hands it, changes nothing.
- **`Reads`'s two-argument primary constructor is private.** `Reads(reader)` and `Reads.Over reader` read as before.
- **An older reader resumes a journal holding a refreshing read only as a divergence**: it has no reader for the
  `ReadRefreshed` capability, so its plan reaches that ordinal under `ReadEntry` and is refused naming the read.

**What did not move.** `EntryReader` and every plain read's record; `JournalEntry`, `JournalPhase` and the stored
form; `DurableOutcome` and `DurableServices`; the witness, the bounded fold and its halting reading (a refresh that
fails is a read's failure, which the plan meets as any read's); the program wire and its specification, which
carry no journal record; and every `.fst`: the staging model's `entry_read` already answers a resume with the
record whatever the live answer, and D86 says why it needs no refreshing form.

### Rides the draft: a run gives back what it took, on every exit (Phase 2852)

**Class: breaking — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The surface
guard over `Fuaran.Program.Server` reports four added-but-breaking record fields — `PlanRecorders.Compensate`,
`DurableServices.Compensators`, `DurableOutcome.Compensated` and `DurableOutcome.Uncompensated` — and the three
primary constructors they widen; every other member is additive: `Discharge` (with `hostCall` and `act`),
`Compensation`, `Compensator`, `CompensationRecorder` (with `live`, `Capability`, `PerformedCapability` and
`Unregistered`), `CompensationRecord`, `DurableServices.compensating`, `Durable.DeclareCompensationCapability`,
`Durable.CompensateCapability`, `Durable.opDischarge`, `DurableCode.RunCompensated`, `Journal.CompensationCapability`
and `Journal.compensating`. No union case moves, the
journal's records and their stored form do not move, and neither does the program wire. `DECISIONS.md` D87 records
the ruling.

**What a consumer gains.**

- **A compensation, declared by the plan.** The host registers what gives a thing back, by name
  (`DurableServices.compensating "release-claim" facet release`). Once an act that took something has answered, the
  plan declares it through `plan.Compensate { Name = "release-claim"; Argument = ticket; Until = Discharge.hostCall
  "release" }`; the declaration is journaled at its ordinal under `Compensates`, and one naming a compensator the
  host has not registered is refused `durable-compensation-unregistered:<name>`.
- **Performed on every exit.** A run that halts without reaching `Until` — a refused step, an undecided one, an
  exception out of a performer, a resume refused — performs each compensation it owes, last declared first, once,
  journaled under `Compensate` past every step it recorded. A compensation's refusal is recorded; the run's outcome
  is the halt's. The declarations are read off the journal, so a resume refused before its plan reaches them still
  performs them.
- **Seen on resume.** A compensation that ran is served and named in `DurableOutcome.Compensated`; one left
  undecided refuses the resume by the standing rule, at its ordinal, until it is reconciled; one refused retryably
  is performed again. A run whose compensations have all run writes its invocation marker: it is complete.
- `Durable.tally` counts a performed compensation among a run's effects; a declaration is none of the three.

**What a consumer pays.**

- **`PlanRecorders` gains `Compensate`, `DurableServices` gains `Compensators`, `DurableOutcome` gains
  `Compensated` and `Uncompensated`.** A host that constructs one of them in full adds the field; one built from
  `PlanRecorders.live` or `DurableServices.create`, or handed one by the run, changes nothing.
- **A run that has begun compensating goes on with nothing it planned.** A resume of it serves what its journal
  answered and refuses a step it would perform `durable-run-compensated`, so a retryable step, an undecided one a
  host declared safe to repeat, or a reconciled one is not performed again; only the compensations it still owes
  are. Read off the store, `Journal.retryable` and `Journal.indeterminate` name only its compensations. A run
  that declares no compensation is unaffected.
- **An older reader resumes a journal holding a compensation only as a divergence or a stop**: it has no recorder
  for the `Compensates` capability.

**What did not move.** `JournalEntry`, `JournalPhase`, `JournaledStep` and the stored form; op undo
(`UndoClass.Compensate`, `Undo.run`), which undoes a committed plan's ops and is not a run's exit; the witness, the
bounded fold and the staging; the facets, which derive from the handlers and read no compensation; the program wire
and its specification; and every `.fst`.

### Rides the draft: a live process gives up its hold on an incomplete run, and the lock files leave with it (Phase 2853)

**Class: breaking — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The surface
guard over `Fuaran.Program.Server` reports one added-but-breaking record field, `JournalStore.Release`, and the
primary constructor it widens; `Journal.ReleaseStep`, `Journal.ReleaseCapability` and `JournalStore.RunReleased`
are additive. No union case moves, the journal's records and their stored form do not move, and neither does the
program wire. `DECISIONS.md` D88 records the ruling.

**What a consumer gains.**

- **A release.** `store.Release run` gives up this process's hold on a run it will not go on with here and now.
  An incomplete run records the release (`-2 Release completed`, at `Journal.ReleaseStep` under
  `Journal.ReleaseCapability`) and stays resumable: the next process that reads it takes it, this one included,
  and a resume reads past the release exactly as it would read the run unreleased. A completed run, or one with
  no record, records nothing; a run this process does not hold is answered `Ok` with nothing touched.
- **A compensation stands as it stood.** A release performs, declares and discharges nothing: a compensation the
  run declared and has not performed is still owed and is performed by the resume's exit, one refused retryably
  is performed again, and a run whose compensations all ran is complete, so its release records nothing and
  `Close` retires it.
- **No lock files left behind.** A run's lock file exists while a live process holds the run and leaves with the
  hold: removed by the system when the handle closes on Windows (a kill included), removed by the store on Linux
  once it has checked its descriptor still names the file. A host that closes or releases every run it holds
  finds only journals under the directory, and can move or remove it on every platform.

**What a consumer pays.**

- **`JournalStore` gains `Release`.** A host that constructs a store record itself adds the member; one built from
  `JournalStore.file` or `JournalStore.inMemory` changes nothing.
- **A released run is the next READ's.** Until this process reads a run it released, an append to it is refused
  (`JournalStoreRefusedException`, class `JournalStore.RunReleased`). The durable interpreter reads first, so a
  resume is unaffected; a host appending by hand reads first.
- **A close refused on a run this process did not hold gives back the hold it took to answer.** On 0.18.0 the
  refused close kept that hold until the process ended.
- **On Linux the store reads `/proc/self/fd`** to tell a lock file it locked is still named; a process that cannot
  read it is refused the run (`JournalStore.HoldUnavailable`) rather than trusted. On macOS (not measured) the
  lock files stay, as before.

**What did not move.** `JournalEntry`, `JournalPhase`, `JournaledStep` and the stored form (a release is an
ordinary entry, a completion at a negative ordinal no step takes); the hold itself (one
live process per run, `RunHeld`, `HoldUnavailable`); the in-memory store's contract, which records a release and
holds nothing; the durable interpreter, its exit and its compensations; the facets; the program wire and its
specification; every `.fst`.

### Rides the draft: a retry that dies inside its performer reads as undecided (Phase 2924)

**Class: no type moves — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. No
union case, record field, member or signature changes; the change is a READING of records the journal already
holds, and a consumer can observe it. `DECISIONS.md` D89 records the ruling, amending D69.

**What a consumer gains.**

- **A retry whose answer was lost is never performed again unasked.** A step refused retryably, attempted again
  by the resume that retried it, and left with no result because the process died inside the performer, reads as
  undecided (`JournaledStep.Indeterminate`, naming the retry's capability), not as retryable. A resume refuses it
  with `durable-indeterminate-step` and reaches no performer; a performer declared `Idempotent` is re-invoked; under
  `acceptingIndeterminateReplay` it is re-invoked and the override recorded; and `Journal.reconcile` accepts it,
  deciding the retry's attempt. A compensation's retry reads the same way.

**What a consumer pays.**

- **A resume that performed such a step again now refuses it.** On 0.18.0, and on this draft before this change,
  the next resume performed the step once more: a duplicate, if the dead retry had reached the world. Now the run
  stops undecided, with `DurableOutcome.Indeterminate` naming the step, `Retryable` empty, and no invocation
  marker, so `Journal.isComplete` is false and `JournalStore.Close` keeps the run. A host that resumed such a run
  in a loop until it passed now resolves the step first: by reconciling it, by declaring the performer idempotent,
  or by resuming under the override.
- **`Journal.retryable` no longer lists that step; `Journal.indeterminate` does.** A step is listed by exactly one
  of them. `Controls.midStageWindows` now reports a retry in flight, or dead, as an open window, which a mid-stage
  suspend records.
- **A journal written before this change reads this way too.** No record form moved, so a stored run left in that
  state is undecided when it is next read.

**What did not move.** A step refused retryably with no later attempt is performed again on resume, one attempt
per resume and no count in Program, as D69 ruled; a retry that answered is decided by its answer. `JournalEntry`,
`JournalPhase`, `JournaledStep` and the stored form; `Journal.attemptsOf` (it counts both attempts); the facets;
the program wire and its specification; every theorem statement and every `.fst`.

### Rides the draft: a replay of a completed run reaches no performer for an undecided step (D93)

**Class: no type moves — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. No
union case, record field, member or signature changes; the change is a behaviour a consumer can observe.
`DECISIONS.md` D93 records the ruling, amending D89 §3.

**What a consumer gains.**

- **A completed run's replay performs nothing, whatever the host declared.** A run whose journal holds the
  invocation marker and an undecided step is replayed to recompute its outcome; the step answers the default
  `durable-indeterminate-step` refusal and is listed in `DurableOutcome.Indeterminate`, and no performer is
  reached, for a performer declared `Idempotent` and under `acceptingIndeterminateReplay` as by default. Nothing
  is appended to the journal and no override is recorded.

**What a consumer pays.**

- **Such a replay no longer re-invokes the step.** On 0.18.0, and on this draft before this change, a performer
  declared `Idempotent`, or any performer under the override, was invoked again on that replay, and the run's
  sealed journal gained its records. A host that relied on that re-invocation resolves the step outside the run:
  a completed run cannot be reconciled (D76).

**What did not move.** A run that has not completed resumes an undecided step as D76 and D89 rule. An UNRUN step
reached by a replay of a completed run was left open here; D94, below, refuses it. `Journal.indeterminate` stays empty for a completed run. The journal's records and stored form; the facets;
the program wire and its specification; every theorem statement and every `.fst`.

### Rides the draft: a replay of a completed run refuses a step it holds no record for (D94)

**Class: no type moves — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. No
union case, record field, member, signature or refusal code changes; the change is a behaviour a consumer can
observe. `DECISIONS.md` D94 records the ruling, closing D93 §4.

**What a consumer gains.**

- **A completed run's replay never performs a step its journal did not record.** Where the recomputation reaches
  an ordinal the sealed journal holds nothing for, the step is refused as the replay's divergence:
  `durable-replay-divergence`, or `durable-plan-act-diverged:` / `durable-entry-read-diverged:` naming the act or
  read, as a divergence at a recorded ordinal always was. No performer is reached, nothing after it is reached,
  and nothing is appended to the sealed journal. The step is not listed in `DurableOutcome.Indeterminate`.

**What a consumer pays.**

- **Such a replay no longer performs the step.** On 0.18.0, and on this draft before this change, it was performed
  and its records appended after the invocation marker: a duplicate run of a call the completed run never made,
  for example after a handler gained a stage. A host that relied on it runs the new work under a new invocation.

**What did not move.** A run that has not completed performs an unrun step as before; a run that has begun
compensating answers a step it planned with `durable-run-compensated` as before. The refusal codes, the journal's
records and stored form, the facets, the program wire and its specification, every theorem statement and every
`.fst`.

### Rides the draft: a declared invariant is checked at every unit's boundary (Phase 2970)

**Class: additive — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The surface
guard over `Fuaran.Program.Bounded` and `Fuaran.Program.Server` reports added members only: new types and new
entry points, no union case added to an existing union, no record field, no existing member retyped.
`DECISIONS.md` D90 records the build and D85 the design.

**What a consumer gains.**

- **The vocabulary** (`Fuaran.Program.Bounded`): `Invariant` (a name and an `InvariantCondition`, `OverStore` or
  `OverState`), `InvariantBreach` and `InvariantReading`, and `Invariants.validate` with its
  `InvariantDeclarationDefect` tokens; `Invariants.breaches`, `storeBreaches` and `stateBreaches` are the check.
- **Checked entry points**, each returning the breaches beside the outcome it already returned:
  `BoundedActions.runChecked`, `Handler.runPlannedChecked`, `Handler.runWithChecked`, `Durable.runChecked`,
  `Undo.runChecked`, `ServerSession.initChecked` and `ServerSession.dispatchChecked`. A breach at a server
  boundary performs nothing and rolls the handler back; a client run rolls back to its entry store; a session
  event rolls back to the last checked state, never past a committed handler.

**What a consumer pays.** Nothing: no existing member changes, and with nothing declared each checked entry
point is the run it wraps.

**What did not move.** `run`, `runWith`, `runPlanned`, `Undo.run`, the durable entry points, every outcome record,
`ServerStepOutput`, the demanded document, the program wire, and every statement already in
`proofs/BoundedFold.fst` and `proofs/Staging.fst`; the new theorems are appended.

### Rides the draft: the outline lists a program's declared invariants (Phase 2973)

**Class: additive — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. The surface
guard over `Fuaran.Program.Server` reports fourteen added members and nothing else; `Fuaran.Program.Bounded` does
not move. `DECISIONS.md` D92 records the ruling.

**What a consumer gains.**

- **`HandlerWire.invariantsOf witness describe declared`**, a program's declared invariants as the outline lists
  them: `OutlineInvariant` (the name and an `OutlineInvariantCondition`), a state form as its guard step
  (`OverState`, the domain's words and the op's own reach), a store form as what its expression reads
  (`OverStore`, the `BindingUse`s). A declaration the host would refuse is refused with
  `Invariants.validate`'s defects.
- **`HandlerOutline.renderWithInvariants invariants outline`**, the outline's text followed by the invariants, every
  string quoted as `HandlerOutline.quoted` quotes one; with none it is `HandlerOutline.render`, byte for byte.

**What a consumer pays.** Nothing: no existing member changes.

**What did not move.** `HandlerOutline`, `outlineOf`, `outline`, `render`, `reach`, the invariant vocabulary, the
witnesses, the program wire and every `.fst`.

### Rides the draft: `EffectJournal.AppendBatch` with single-fsync flush (Phase 3070)

**Class: additive — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. Adds the
`EffectJournal.AppendBatch` member and `Journal.withAppendBatch` helper on `Fuaran.Program.Server`; no stored record
field is added to `EffectJournal`, no existing member changes signature, and `Fuaran.Program.Bounded` does not move.
`DECISIONS.md` D97 records the design and measurements.

**What a consumer gains.**

- **`EffectJournal.AppendBatch : JournalEntry list -> unit`** — appends a batch of journal entries in order. On
  `JournalStore.file`, a single-invocation batch executes under one process hold (`holdingWith`), one `FileStream`
  open, torn-tail truncation before the first line, pooled UTF-8 buffer serialization with continuous per-line SHA-256
  hash chaining, one write, and one `Flush(true)`. Empty batches are a zero-I/O no-op.
- **`Journal.withAppendBatch : (JournalEntry list -> unit) -> EffectJournal -> EffectJournal`** — attaches a native
  batch writer to a fresh `EffectJournal` copy without mutating the original reference; `Journal.declaringDurable`
  preserves it, while custom 3-field `EffectJournal` literals and `{ inner with Append = ... }` wrappers fall back
  automatically to calling `Append` on each entry in order.

**What a consumer pays.** Nothing: existing 3-field `EffectJournal` record literals, `{ inner with Append = ... }`
wrappers, and on-disk hash-chained JSONL journal files remain byte-for-byte compatible.

**What did not move.** `EffectJournal`'s stored record fields (`Append`, `Read`, `SurvivesRestart`), `JournalStore.file`
on-disk `<hex64>\t<json>\n` line format and crash/tamper-recovery semantics, `Close`/`Release` semantics, the program
wire, and every `.fst`.

### Rides the draft: native claim-check digest-only `ReadRef` and `Reads.ReadByDigest` (Phase 3071)

**Class: additive — rides `0.19.0`**, whose class is already breaking, so the slot does not advance. Adds `ReadRef`,
`module ReadRef`, `RecordedRead`, additive `ReadRecord` digest-ref wire helpers, and `Reads.ReadByDigest` /
`Reads.ReadBytesByDigest` on `Fuaran.Program.Server`; no existing record field, union case, or member signature moves,
and `Fuaran.Program.Bounded` does not move. `DECISIONS.md` D98 records the design, compact journal measurements, and
proof verification.

**What a consumer gains.**

- **`ReadRef = { Digest: string; ByteLength: int64; Locator: string }`** and **`module ReadRef`** (`ofBytes`, `ofText`,
  `validate`, `MovedSinceReadCode`, `unavailableReason`, `movedSinceReadReason`) — a claim-check reference carrying a
  strict `sha256:` content digest, exact non-negative byte length, and log-safe host locator.
- **`RecordedRead`** (`Content | Unavailable | DigestRef of ReadRef`) and **`ReadRecord` additive members**
  (`DigestRefMember = "digestRef"`, `encodeDigestRef`, `decodeDigestRef`, `encodeRecord`, `decodeRecord`) — journals
  compact ~150-byte `{"digestRef":{"byteLength":"...","digest":"sha256:...","locator":"..."}}` entries instead of
  inline multi-megabyte JSON-escaped payloads while decoding legacy inline `content` and `unavailable` records
  unchanged.
- **`Reads.ReadByDigest`** (both `ReadCodec<'T>` and one-pass `(read, resolve)` overloads) and
  **`Reads.ReadBytesByDigest`** — compute and journal compact `DigestRef` records on live runs without JSON-escaping raw
  payloads or pinning large strings in memory, and on resumed runs invoke the host resolver for `Locator`, verify the
  returned content's SHA-256 and byte length match `Digest` / `ByteLength`, and refuse deterministically with
  `Read.Unavailable` (`ReadCause.NotRead`, `"moved-since-read: ..."`) if missing or drifted.

**What a consumer pays.** Nothing: existing inline `ReadCodec<'T>`, `ReadRecord.encode` / `decode`, `ReadCause`,
`Reads.Read` / `Refreshing`, and inline `.journal` files remain 100% source-, binary-, and wire-compatible.

**What did not move.** `ReadCause`, `ReadCodec<'T>`, `ReadRecord.encode` / `decode`, `Journal` wire framing,
`JournalStore.file` hash-chain format, the program wire, and every `.fst`.

## 0.18.0 — the query-schema check asks the evaluator package's schema walk (fuaran#2878)

**Class: breaking.** `v0.17.0` is tagged, so the change opens 0.18.0. Public types leave `Fuaran.Program.Bounded`
for the evaluator package's own, a finding case is generalised, a public function is removed, and findings change
their spelling. `DECISIONS.md` D75 records the ruling: no source here names a step of the evaluator's pipeline or
a case of its evaluation error. The substrate pins rise to `Fuaran.Core.*` 0.46.0 and `Fuaran.Compute.DataFrame`
0.49.0, the release carrying fuaran-core#739 and #743. The program wire specification does not move.

### What a consumer gains

- A step or an evaluation error the evaluator package adds is handled here the day it is released, with no
  release of this repository: what a step answers, reads of its input and of its other tables, and is called come
  from `SchemaWalk.ofTransform`, `readsOf`, `peerReadsOf`, `namesMustMatch` and `Transform.verbName`; the tables a
  step reads, for the argument policy and the demanded projection, from `Transform.sourcesOf`; an evaluation
  error's discriminator from `EvalError.kind`.
- `SourceSchemas.knowledgeOf sources source` (the knowledge before any step) and
  `SourceSchemas.outputOf sources source pipeline` (the walk's general form over the declared schemas).

### What a consumer pays

- **The walk's types are the evaluator package's.** `Fuaran.Program.Bounded.ColumnKnowledge` and
  `.SchemaKnowledge` are removed; use `Fuaran.Compute.ColumnKnowledge` and `Fuaran.Compute.SchemaKnowledge`
  (same case names; a column carries more than a name and a type). `QueryEvaluator.renderKnowledge` and
  `conforms` take the package's type.
- **The `Schema` module is removed.** `columns`, `names`, `isClosed`, `typeOf`, `has` → `SchemaWalk`'s
  functions of those names; `ofSource sources` → `SourceSchemas.knowledgeOf sources`; `ofPipeline` →
  `SourceSchemas.outputOf`; `ofTransform sources` → `SchemaWalk.ofTransform (SchemaWalk.ofMap sources)`;
  `readsOfTransform` → `SchemaWalk.readsOf`; `verbOf` → `Transform.verbName`; `readsOfExpr` has no
  replacement (read a step's columns with `SchemaWalk.readsOf`).
- **`QueryFault.evalErrorKind` is removed**; use `Fuaran.Compute.EvalError.kind`, which answers the same string
  for every error the old function named, and names the package's newer ones too. A halt reason reads as it did.
- **`QuerySchemaFinding.UnionColumnMismatch(query, step, left, right)` becomes
  `PeerColumnMismatch(query, step, verb, left, right)`**: it is raised for every step whose input must carry its
  peer's column names in order (`SchemaWalk.namesMustMatch`), and carries the step's name. Its description reads
  `step N (union) combines schemas that do not match — left: …; right: …` where it read
  `step N (Union) joins schemas that do not match — …`.
- **A finding names a step as the package spells it — its wire tag** (an operator ruling). `UnknownColumn`'s
  `verb`, and `describe`'s `step N (<verb>)`, read `filter`, `groupBy`, `join`, `kmeans` where they read `Filter`,
  `GroupBy`, `Join`.
- **More is checked, each where the evaluator refuses:**
  - an `Intersect` and an `Except` whose peer's ordered names differ from the input's are a finding, as a
    `Union`'s always was;
  - a prediction's model table — its training rows, or its coefficient table's group keys, `term` and
    `estimate` — is held to what the prediction reads of it, as a join's right-hand keys are;
  - a `Sort` key, and a `Window`'s partition and order keys, are required reads of the input.

  Each is a handler that passed the static check and halted when run; it is now refused before it runs.
- **A query's output is the evaluator's, so a reader can be refuted where it was not.** The knowledge a reader
  is held to is the package's walk of the pipeline, which follows the evaluator where Program's copy did not:
  - a `Semi` or `Anti` join contributes no right-hand columns (it keeps the left schema only), where Program's
    copy appended them;
  - a right column whose name collides with a left one takes the evaluator's first free suffix
    (`DataFrame.joinRightNames`: `x_right`, then `x_right_2`, …), where Program's copy always wrote `x_right`.

  A reader naming a column the old walk invented is now a `ReaderColumnMissing` finding: a reader that read
  nothing when run.
- **Underivable reasons are the package's wording.** An undeclared `Ref` reads `source 'x' is a Ref with no
  declared schema` (was `… no host-declared schema`).
- **The answered-schema check is sharper.** `QueryEvaluator.checkedAgainst` holds an answer to the package's
  knowledge: a `Derive` the typer decides is held to that type, and a join's columns to the rules above. It
  walks the pipeline with its functions expanded, as the evaluator runs it; the pre-execution check walks it as
  written, so that a finding's step is the declared one. The two agree on every column name.

### What did not move

`QuerySchemaReport`, `QuerySchema.readersOfTree`, `checkQuery`'s signature, `SourceSchemas` and its `none` /
`declare`, the `ReaderColumnMissing` finding and its text, that a table's absence of a column is concluded only
from CLOSED knowledge, the strict construction that refuses on findings, the sources the argument policy and the
demanded projection read (the same tables, now from `Transform.sourcesOf`), every halt reason, the program wire,
the corpus, the demanded document and its version (15), and the journal.

## 0.17.0 — a document names its own type at the root (Phase 2449), and what rode the draft (Phase 2828)

**Class: breaking.** The draft stood at 0.16.1, untagged, carrying Phase 2828's additive change; a change of
a higher class advances a draft rather than riding it, so the slot moves to 0.17.0 and 2828's entry rides it
below. The surface is additive — one public function — but the readers start refusing documents they
accepted: an outcome, an invocation or a logic-tree reference whose root `$type` names another document, or
none, decoded on 0.16.x and is refused now. `DECISIONS.md` D74 records the reading. The program wire
specification moves with it: §2 states the rule, Appendix A's `missing-member` row names it, and the corpus
carries a `reject-root-type` vector for each of the four documents.

### What a consumer gains

- `ProgramWire.requireDocument expected what value` in `Fuaran.Program.Bounded`: `Ok ()` when the value's
  root `$type` is `expected`, else a `missing-member` refusal whose detail is `the document is not <what>`
  and never the tag the document chose.
- The four document readers agree on what a document is before they read it: `HandlerWire.decodeHandlerJson`
  (`Handler`), `HandlerWire.decodeReportJson` (`HandlerReport`), `ProgramWire.decodeInvocation`
  (`Invocation`) and `ProgramWire.decodeLogicTreeRef` (`LogicTreeRef`) each read the root first, as the
  specification now requires and a second host already did.

### What a consumer pays

- **An outcome, invocation or reference under another root is refused.** Each decoded on 0.16.x whatever
  its `$type` said, and whether it had one. No conformant producer wrote such a document — every encoder
  here emits the right tag — so what stops decoding is a document some other producer mislabelled, or
  bytes handed to the wrong reader.
- **The class of a whole document of another kind moves.** The root is read before the member check, so
  a document of another kind handed to any of the four readers is refused as `missing-member`. The handler
  reader used to check members first and refused such a document as `undeclared-member` wherever its
  members differed.
- **The handler reader's root-refusal detail moves.** `'<tag>' is not a handler document` and
  `required member '$type' is absent` are both now `the document is not a handler document`, which no
  longer echoes the tag.

### What did not move

Every document a conformant encoder writes, every round-trip vector and golden, every other refusal class,
the server-effect reader (its root names an arm; an unknown one is still `unknown-effect-arm`), the
journal's records, the demanded document and its version (15), and the staging model.

### Rides the draft: the op channel carries a structured refusal, and a branch stops reading a condition it could not evaluate as false (Phase 2828)

**Class: additive by the surface rule.** `v0.16.0` is tagged, so this could not ride it: it advanced the
slot to 0.16.1, an untagged draft, and rides 0.17.0 since Phase 2449's breaking change advanced that draft. No record gains a field and no existing closed union gains a case; what is public and new is two
types and their modules in `Fuaran.Program.Bounded`. The behaviour it changes is listed below, and three of
those changes reach a consumer that already runs. `DECISIONS.md` D73 records the design, amending D19 §4 and
D21. The program wire specification does not move: the outcome report keeps its shape, and a `Failed`
diagnostic's `reason` becomes the discriminator the specification already asks an engine failure to carry.

#### What a consumer gains

- `OpRefusalClass` (`Refused` | `Malformed` | `Unavailable`) and `OpRefusal = { Class; Code; Detail }` in
  `Fuaran.Program.Bounded`, with `OpRefusal.refused` / `malformed` / `unavailable` (class, code, detail),
  `render` (the canonical text, `<class>:<code>` then `: <detail>` when there is one), `tryParse` (the
  refusal a canonical text spells, else `None`), `parse` (total: a text in no canonical form is class
  `Refused` with no code and the whole text its detail), `discriminator` (`<class>:<code>`), `halts`, and
  `NoCode` (`-`, the code a refusal that names none is written with). `OpRefusalClass.token` and
  `tryOfToken`.
- An op-channel branch (`OpView.Choose`) whose entry condition, or exit assertion, answers a refusal of
  class `malformed` or `unavailable` HALTS the `ApplyOps` effect with that refusal: neither arm plans,
  nothing is staged or performed. A witness that renders its refusals through `OpRefusal.render` can say
  "this condition could not be evaluated" where it used to be able to say only "no".

#### What a consumer pays

- **A branch over an unavailable read halts.** `ReadUnavailable.refusal` (and so `Reads.Refusal()`) is now
  written in the canonical form, class `unavailable`, code `read-unavailable`:
  `unavailable:read-unavailable: <subject> (<cause>); …` where it was `read-unavailable: <subject> (<cause>); …`.
  A plan that returns it from a branch's condition used to take the false arm; it now halts. A host that
  matched the old text by prefix matches `unavailable:read-unavailable` or reads it with `OpRefusal.tryParse`.
- **The outcome report carries a structured refusal's discriminator only.** `HandlerReport.ofOutcome`
  writes a `Failed` diagnostic whose reason is in the canonical form as `Failed(capability, "<class>:<code>")`.
  The host's `HandlerOutcome` keeps the reason whole, detail included. A run that halts on an unavailable
  read is therefore reported as `unavailable:read-unavailable`, where the report used to carry the subjects
  and causes.
- **An exit assertion that answers `malformed` or `unavailable` halts on its own refusal**, after either
  arm. After the true arm it is reported as the refusal, not wrapped as an assertion that did not hold;
  after the false arm the effect used to commit.

#### What did not move

A refusal in no canonical form — every reason a witness wrote before this version, the in-repo verb's
canonical-JSON refusals among them — reads exactly as it did: the false answer on a branch, the halt reason
verbatim on a guard, and verbatim on the report. `OpView.Require`, `ActionView.Choose`, the op channel's
rejection type (`string`, D19 §4), `StreamWitness`, `ServerDiagnostic`, `HandlerReport`'s members, the
outcome document's shape, every corpus vector and golden, the demanded document and its version (15), and
the journal. **The staging model is behind:** `proofs/Staging.fst` reads every refusal of a branch's
condition as the false answer, so `choose_plans_the_taken_arm` and `exit_violation_halts` say nothing about
the two halting classes; the differential host's toy witness never answers in the canonical form, so it and
the model agree on every case it runs (D73 §5).

## 0.16.0 — the closure share is one projection of the demanded document (Phase 2446), and what rode the draft (Phase 2797)

**Class: breaking.** `v0.15.0` is tagged, so this cannot ride it: the demanded document's version moves,
so a reader pinned to 0.15.0 refuses every document this version writes. `DECISIONS.md` D71 records the
definition. The program wire specification does not move: it does not spell the demanded document.

### What a consumer gains

- `ClosureShare = { Inside; Exits }` in `Fuaran.Program.Bounded`, with `BasisPoints`: how much of one tier
  of the demanded document stays inside the closed vocabularies against how much exits to a host, counted
  over DISTINCT demands, the share in basis points rounded down (10000 for a tier demanding nothing).
- `DemandedProjection.Closure`: the client tier's share — its effect kinds and state namespaces inside,
  its host calls, opaque handlers and opaque leaves out. `ServerDemand.Closure`: the server tier's — the
  closed arms' capabilities inside, the host functions out. The two are never added together, and a
  document with no server walk has the client tier's alone.
- The demanded document carries both, so a consumer reads the figure instead of recounting it, and the
  reader holds the carried counts to the lists they are counted from.
- `conformance/demanded-closure-share.json`: a family certifying the definition over real walks (a tree
  with no exits, a tree whose only behaviour is a host call, a server handler mixing compute stages and
  performed effects, a hand-authored tree with opaque handlers, an opaque leaf, a server walk that found
  nothing) and the refusals of a carried share that disagrees.

### What a consumer pays

- **The demanded document moves to version 15.** `Demanded.Version` and `decodableVersions` are `15`; a
  version-14 document is refused `UnknownVersion`, and an envelope signed under version 14 reports
  `Unreadable` drift until re-signed. Every document gains `"closure":{"inside":n,"exits":m,"shareBasisPoints":b}`
  after `quantities`, and every server tier the same member after `constraints`; no other byte moves.
- **A reader refuses a document whose carried share its lists do not project** (`NotCanonical`, at
  `closure` or `server.closure`), and one without the member (`MissingMember`). A producer that writes
  the document by hand rather than through `Demanded.encode` computes the counts as the definition says.
- **`conformance/demanded-effect-projection.json` is re-cut at version 15** by hand, every document
  carrying its shares and nothing else moved, each reading unchanged. The emitter in the UI tier's
  repository re-emits it when that tier adopts this release.
- **No F# construction breaks.** The share is a member computed from the lists, not a field, so a record
  literal of `DemandedProjection` or `ServerDemand` compiles unchanged, and a projection cannot carry a
  share its lists contradict.

### What did not move

Every walk (`Demanded.ofTree`, `ofAction`, `union`, `ServerDemanded.*`), every coverage finding and
`checkProjection`, the quantities and their pricing, the signed envelope's verification by recomputation,
the specification, and every theorem: the share is a count over the document, and no model owns it.

### Rides the draft: the file journal store holds a run for one live process (Phase 2797)

**Class: additive by the surface rule — rides `0.16.0`**, whose class is already breaking. No record gains a
member and no closed union gains a case: `JournalStore` keeps its two members, and what is new is a type
and two literals beside the existing ones. The behaviour it adds is a refusal, and two hosts meet it, below.
`DECISIONS.md` D72 records the design. The program wire specification does not move: the journal is a
host store, and the concurrency question the specification leaves open is a different one (D72 §6).

**What a consumer gains.**

- Under `JournalStore.file`, a run's records are written by one live process at a time. The first read or
  append of a run in a process takes an exclusive hold on it, for the process's lifetime, shared by every
  file store in the process; a second live process is refused before it reads or writes anything.
- `JournalStoreRefusedException` (an `IOException`), raised by the file store's `Read` and `Append`, with
  `Refusal` and `Run`; `JournalStore.RunHeld` (another live process holds the run) and
  `JournalStore.HoldUnavailable` (no exclusive hold can be had here). `Close` answers `Error RunHeld` for
  a run another process holds.
- A process that dies holding a run blocks nobody: the system releases the hold, and the next process
  takes the run and resumes from what the dead one recorded.

**What a consumer pays.**

- **A second process resuming a run another live process holds is refused** where it used to interleave
  its records with the first's, or die on a raw I/O error. A durable run raises the refusal out of
  `Durable.run` before anything is read, performed or recorded. That is the change.
- **A host whose file system or runtime gives no exclusive lock is refused** (`HoldUnavailable`) at the
  first read or append of a run, where it used to run unprotected. On Linux and macOS this includes a
  process with `DOTNET_SYSTEM_IO_DISABLEFILELOCKING` set.
- **A run stays held by the live process that touched it** until a `Close` retires it or the process ends;
  there is no other release. A long-lived process that leaves a run resumable, or only reads one, keeps it
  from other processes until it ends.
- **The store's directory gains one empty `<sha256>.lock` file per run id it has held**, never removed,
  and the directory is created at a run's first read as well as its first append.
- Measured: Windows, and Linux on this repository's CI. **macOS is not measured**: it runs the Linux
  mechanism (`flock`), and no runner here can show it.

**What did not move.** `JournalStore.inMemory`, which one process writes by construction and which never
refuses; `EffectJournal`; the stored entry's form; every journal, golden, replay and toy-witness test.

## 0.15.0 — an op stage that fails part-way keeps the receipts of the effects it did perform (Phase 2224), and what rode the draft (the Core 0.41.0 floor, Phases 2792, 2793)

**Class: breaking.** `v0.14.1` is tagged, so this cannot ride it: `OpPerformance.Performed`'s function
type moves, and so do two records a host that pattern-matches the journal reads. `DECISIONS.md` D68
records the design, amending D43 (the receipt) and D8 (the residual). The program wire specification
does not move: the receipt crosses no wire, and the `PerformFailed` document keeps `(capability, reason)`.

### What a consumer gains

- `OpFailure = { Reason; Performed: OpReceipt }` in `Fuaran.Program.Server`, with `OpFailure.plain`,
  `OpFailure.partial` and `OpFailure.lift`: how an op performer fails — the reason the `PerformFailed`
  diagnostic surfaces, beside the receipt of what it performed before failing.
- `OpPerformance.performedWithFailure`: the registration for a performer that can fail part-way.
  Contracts compose in front of it — `performedWithFailure (OpContract.checkAll contracts perform)`.
- `HandlerOutcome.Receipts` on an UNCOMMITTED outcome names every effect performed: the completed
  stages' receipts and, last, the failing stage's partial. `HandlerOutcome.changed` therefore names the
  files a part-way failure left, and a host cleaning up reads them off Program rather than the disk.
  `Performed` is unchanged — still the stages before the failing one.
- Under the durable interpreter the refusal is journaled WITH the partial (`JournalPhase.Refused`'s
  new `partial` member, absent when there is none), and a resumed run is served it: the resume's
  `Receipts` are the dead run's, partial included, with nothing re-performed. A journal written before
  this version reads unchanged (`partial` absent ⇒ none).

### What a consumer pays

- **Every direct construction of `OpPerformance.Performed` re-types its refusal.** The function is
  `OpPrefix -> 'Node -> 'Op -> Result<OpReceipt, OpFailure>` where it answered `Result<OpReceipt, string>`.
  A performer registered through `performedBy`, `performedWithDetail`, `performedWithPrefix`,
  `performedChecked` or `performedWithoutReceipt` is UNCHANGED — those keep their `string`-refusing
  signatures and lift. A host that constructs the case by hand, or reads `perform` out of it, maps with
  `OpFailure.lift` / `Result.mapError _.Reason`.
- **`OpContract.check` and `OpContract.checkAll` run over `Result<OpReceipt, OpFailure>`.** A caller
  that composed them over a `string`-refusing performer lifts the performer first (`OpFailure.lift`).
- **`JournalPhase.Refused` is `Refused of reason * partial: JVal option`** and `JournaledStep.Refusal`
  likewise: a host that constructs or pattern-matches either adds the member (`Refused(reason, None)`
  / `Refusal(reason, _)`). The stored form gains an optional `"partial"` member on a `Refused` record;
  a reader that refuses undeclared members declares it.
- **A plain failure's outcome is byte-identical to 0.14.1's.** A consumer whose performers never answer
  a partial sees `Receipts` exactly as before; only a performer that reports one moves the outcome.
- **A served partial that is not an encoded receipt is refused** (`op-receipt-malformed` in the
  reason's place) — the same refusal a malformed completed receipt has met since 0.9.0.


### The Core floor moves to 0.41.0 (cohort raise, 2026-11-09) — rides the draft, breaking by dependency

**What changed.** The five `Fuaran.Core.*` pins (`Wire`, `Column`, `Tree`, `OpStream`, `Unit`) move
0.40.2 → 0.41.0, Core's release of 2026-11-08 (`v0.41.0`, every package on nuget.org). Nothing in this
repository's own surface moves for it; `Fuaran.Compute.DataFrame` moves 0.43.0 → 0.44.0, which pins
Core 0.41.0. The act is recorded in the estate's version ledger.

**The class.** A consumer's Core floor rises with this version — a consumer on Core 0.40.2 that takes
0.15.0 takes Core 0.41.0 with it — so the move is breaking by dependency. It RIDES `0.15.0`, whose class
is already breaking: the draft is untagged and no public-path consumer pins it. The plane members that
run the published `Fuaran.Program` (the roadmap engine's verb host and the packages restored beside it)
stay on Core 0.40.2 under recorded `cohort-lag(0.41.0)` markers until a Program built on this line is
released; that release is the operator's act, not this entry's.


### Rides the draft: a refused step can be declared retryable, so a resume performs it again (Phase 2792)

**Class: breaking — rides `0.15.0`**, whose class is already breaking: two closed unions gain a case and
two records gain fields. `DECISIONS.md` D69 records the design. The program wire specification does not
move: no specified document carries a refusal class, and the journal is a host store.

**What a consumer gains.**

- `DurableServices.classingRetryable (classify: StepRefusal -> bool)`: the host classes a refusal as
  RETRYABLE when it is recorded, over `StepRefusal = { Capability; Subject; Reason }`. Declarations
  accumulate. A resume of a run that has not completed performs a retryable step again at its ordinal,
  one attempt per resume; steps before it are served.
- `DurableOutcome.Retryable`: the ordinals a resume will perform again, non-empty exactly when the run
  stopped resumable ("resume later", as against an uncommitted run that will never pass), and
  `DurableOutcome.Retried`: the ordinals this run performed again.
- `Journal.retryable` (the same answer from the store alone) and `Journal.attemptsOf` (the attempts the
  journal keeps at a step, for a host that bounds its resumes; Program bounds nothing).

**What a consumer pays.**

- **`JournalPhase` gains `RefusedRetryable of reason * partial`, and `JournaledStep` gains
  `Retryable of reason * partial`.** A host that matches either exhaustively adds the arm. A retryable
  record is stored under its own `$type`, `"RefusedRetryable"`, with `Refused`'s members; a reader that
  refuses unknown arms refuses it, which is right for a reader that does not know the class.
- **`DurableServices` gains `Retryable: StepRefusal -> bool`, and `DurableOutcome` gains `Retried` and
  `Retryable`.** A host that builds `DurableServices` from `DurableServices.create` is unaffected; one
  that writes the record in full adds `Retryable = fun _ -> false`.
- **A run that stops on a retryable refusal writes no invocation marker**, so `Journal.isComplete` is
  false for it and `JournalStore.Close` refuses it until a resume completes it. That is the store keeping
  the run for its resume.
- **Nothing moves for a host that classes nothing.** Every refusal is final and served on resume, and
  every journal, rendered entry and outcome is byte-identical to the draft before this entry.


### Rides the draft: a served answer can be checked against the present world on resume (Phase 2793)

**Class: breaking — rides `0.15.0`**, whose class is already breaking: a closed union gains a case and two
records gain fields. `DECISIONS.md` D70 records the design. The program wire specification does not move:
no specified document carries a condition or a check, and the journal is a host store.

**What a consumer gains.**

- `StandingCondition = { Name; Stands: JVal -> bool }`, declared with `DurableServices.standingRead` (an
  entry read, by name) or `DurableServices.standingAct` (a plan-phase act, by name). A resume of a run that
  has not completed asks it of the answer it would serve; an answer that no longer stands is performed again
  at its ordinal and the plan re-made from there, while nothing recorded after it may have changed the world.
  An answer a later effect was performed on is served unasked.
- `DurableOutcome.Remade`: the ordinals this run performed again because their condition fell.
- `Journal.current`: the records a fell check has not superseded — what `stepOf`, `capabilityOf` and
  `subjectOf` now read.

**What a consumer pays.**

- **`JournalPhase` gains `Checked of condition * stands`.** A host that matches it exhaustively adds the
  arm. A check is stored under its own `$type`, `"Checked"`, with `condition` and `stands`; a reader that
  refuses unknown arms refuses it, which is right for a reader that would serve a voided answer.
- **`DurableServices` gains `Standing`, and `DurableOutcome` gains `Remade`.** A host that builds
  `DurableServices` from `DurableServices.create` is unaffected; one that writes the record in full adds
  `Standing = Map.empty`.
- **`Journal.stepOf`, `capabilityOf` and `subjectOf` read the journal's current records**, so after a fell
  check they no longer answer the records it superseded; a journal with no fell check reads as before.
  `Journal.attemptsOf` still counts every attempt the journal keeps.
- **Nothing moves for a host that declares no condition.** No check is asked or recorded, and every journal,
  rendered entry and outcome is byte-identical to the draft before this entry.


## 0.14.1 — a server effect declares the quantities it spends, priced per event through the calls (Phase 2438), and what rode the draft (Phases 2440, 2441, 2589, 2590, 2222, 2223, 2620, 2383)

**0.14.0 was never released.** It was a draft slot that was packed to a local feed more than once while its
public surface was still moving (`Fuaran.Program.Bounded` and `Fuaran.Program.Server` each packed with two
different surfaces), and local consumers built against those packs. A released version names one contract, so
the release names the next patch instead; every entry below ships in `0.14.1`. Nothing published carries 0.14.0.

**Class: breaking.** `v0.13.1` is tagged, so this cannot ride it: a public record gains a field, so
the work lands for the `0.14.0` slot. The substrate does not move, and neither does the demanded
document's shape or version. `DECISIONS.md` D58 records the design.

### What a consumer gains

- `ServerEffectRegistry.spends capability declarations` and `ServerEffectRegistry.quantitiesFor`: the
  named quantities ONE performance of a capability spends, in `QuantityDeclaration`'s shape (D54),
  held in the registry's new `Quantities` member.
- `ServerDemanded.ofTreeHandlersAndRegistry` (and so `signWithRegistry`, `verifyWithRegistry` and
  `ServerSession.initStrict`) prices every effect stage with it, so a host's quantity ceiling refuses
  money, egress or heater-minutes spent through effects before the first stage.
- `Budget.quantityCostThrough witness called name unit action` and `CalledStage<'Action>` (`Walked` /
  `Spent`) in `Fuaran.Program.Bounded`: the quantity walk with each call priced as the stages of the
  handler it reaches. `Budget.quantityCost` is its no-call case and answers exactly as before.

### What a consumer pays

- **`ServerEffectRegistry` gains a field.** A full record literal fails with FS0764; build from
  `ServerEffectRegistry.denyAll` (`{ denyAll with … }`), which carries the empty default.
- **The server placement's quantities are priced per event.** `ServerDemanded.ofTreeAndHandlers`
  (and every document built on it) used to sum each reachable handler's compute-stage quantities
  ONCE beside the tree's. It now takes, per (name, unit), the dearest of the tree's actions with each
  call priced through its handler. A tree that calls a handler inside a repeat now prices higher:
  the old figure was not a bound for it. A tree whose actions call several handlers in different
  events can price lower, because one event reaches only the handlers its own action calls. A
  signed envelope over such a tree reports drift until re-signed.
- `initStrict` checks the registry-aware document, so a host's declared argument policy joins the
  projection it checks. The policy adds no finding there, because `checkProjection` does not read it.

### What did not move

The demanded document's members, ordering, encoding and version (14): an effect stage's quantity is
a `QuantityDemand` like a leaf's. The client tier's quantities (`Demanded.ofTree`, `ofAction`). Every
refusal token. Every theorem in `proofs/Budget.fst`: the walk prices a call by inlining its handler,
which is an `act` the model already has, and the oracle host runs the extraction beside
`quantityCostThrough` over calls (D58 states why the model did not move).

### Rides the draft: the argument-policy check lives beside its clauses (Phase 2440)

**Class: breaking** — the draft's own class, so it rides rather than advances it. Types move between
assemblies; source stays compatible through forwarding names, binaries compiled against 0.13.x do
not. `DECISIONS.md` D59 records what was decided.

**What a consumer gains.**

- `ArgumentPolicy` in `Fuaran.Program.Bounded`, beside `ServerConstraintClause`:
  `check limiter capability clauses arguments payloadBytes`, the whole argument-policy decision
  (every stateless clause in declaration order, then the windowed clauses through `limiter`), with
  `integerOf`, `ofObject` (the host call's flat string and integer members), `quantityOf` and
  `describe` beside it. A witness that gates its own leaves references only `Fuaran.Program.Bounded`
  and gets the server placement's refusals token for token.
- `ArgumentPolicy.integerOf` is public. It was `internal` on `ServerArgumentPolicy`.

**What moved.** From `Fuaran.Program.Server` to `Fuaran.Program.Bounded`, unchanged in shape:
`ServerConstraintDefect`, `WindowedLimit` (with `WindowedLimit.none` and `ofClauses`),
`WindowedLimiter` and `WindowedLimiter.unjudgeable`. `ServerArgumentPolicy.describe`'s body moved
to `ArgumentPolicy.describe`. `ServerArgumentPolicy.check` now reads the effect and delegates; its
signature is unchanged.

**What a consumer pays.**

- **Nothing at the source, through 0.14.0, with one exception.** `Fuaran.Program.Server` keeps
  `ServerConstraintDefect`, `WindowedLimit` and `WindowedLimiter` as type abbreviations of the moved
  types, `WindowedLimit.none` / `ofClauses` and `WindowedLimiter.unjudgeable` as forwards, and
  `ServerArgumentPolicy.describe` as a forward. Each is the same type or function, so values cross
  freely. The exception: an unannotated `WindowedLimit` record literal (`{ Count = …; Quantity = …;
  Dwell = … }`) in a file that opens only `Fuaran.Program.Server` no longer finds its labels
  (FS0039). Annotate the type, build from `WindowedLimit.none`, or `open Fuaran.Program.Bounded`.
- **Recompile.** The types live in another assembly now. A binary compiled against 0.13.x fails to
  load them beside 0.14.0.
- **The forwarding names are removed in 0.15.0.** Move to the `Fuaran.Program.Bounded` names
  (`open Fuaran.Program.Bounded`; `ServerArgumentPolicy.describe` becomes `ArgumentPolicy.describe`)
  before adopting it. They carry no `[<Obsolete>]`, so a build with warnings as errors does not
  break on 0.14.0. The removal is announced here, in D59 and on each name's doc comment.

**What did not move.** Every refusal token and the order refusals are reported in, the integer
reading, the vacuous reading of an absent argument and `Required`'s exception to it, and
`ServerArgumentPolicy`'s `check` signature, `arguments`, `payloadBytes`, `reachOfOp`, constants and
source readers. Also the windowed decision (`WindowCounter`, `WindowDecision`,
`WindowedLimits.decide`) and its journal, the demanded document and its version (14), and every
theorem in `proofs/EffectGate.fst`.

### Rides the draft: a witness declares how its refusals read, and a halting witness's run is all or nothing (Phase 2441)

**Class: breaking** — the draft's own class, so it rides rather than advances it. A public record
gains a member, so a full literal fails with FS0764. `DECISIONS.md` D60 records what was decided;
`docs/migrations/phase-2441.md` is the diff per construction site.

**What a consumer gains.**

- `RefusalReading` in `Fuaran.Program.Bounded` — `Continues` | `Halts` — and `ActionWitness.Refusals`,
  the witness's one declaration of how its refusals read.
- Under `Halts`, every refusal the fold produces — a leaf's `Refuse` and the fold's own four (a
  reserved-key write, a write whose source did not resolve or errored, a call declaring a result
  target) — HALTS the fold as a guard does, and `BoundedActions.run` / `runTraced` / `runInert`
  settle a halted run to the ENTRY store with NO effect, diagnostics kept, the refusal last. A guard
  halt and a flow halt settle the same way. The outcome of a run under such a witness is one of two
  things and never a third: every effect of a run every step of which was admitted, or none. A
  witness over an actuator gets its all-or-nothing plans from the core rather than from a wrapper at
  its placement.
- The model proves it: `halting_run_all_or_nothing`, `halted_ends_with_refusal`,
  `halting_unhalted_is_refusal_free`, `continuing_run_is_fold`, `traced_run_settles_alike` in
  `proofs/BoundedFold.fst` section 12; the differential host runs the extraction beside the core at
  both readings.

**What a consumer pays.**

- **`ActionWitness` gains a member.** A full record literal fails with FS0764. Add
  `Refusals = RefusalReading.Continues` to keep today's reading, byte for byte — that is the reading
  every witness had before the member existed, and the UI tier's. Declare `Halts` only for a witness
  whose refusals should stop the run; nothing in this repository does, and the first external
  adopter is the actuator domain (Phase 2455).
- **Recompile.** A binary compiled against 0.13.x and loaded beside 0.14.0 fails to construct the
  record. The slot was already breaking-class.

**What did not move.** Every refusal token and the order refusals are reported in. `LeafOutcome`,
`BoundedOutcome`, `BoundedDiagnostic`, `HandlerArm` and every `ActionView` shape. The fold's prefix
semantics inside a composition under both readings (`sequence_homomorphism`, `each_is_lowering`,
`repeat_is_unrolling`, `traced_agrees` are unchanged in statement); the trace of a traced run. The
handler's atomicity (D8) and its outcome. The demanded document and its version (14). Two theorem
statements gained a hypothesis that reads the declaration — `fold_no_halting_shape_no_halt`
(`may_halt` now takes the witness) and `fold_no_require_no_halt` (`Continues`) — and `fold_total`
gained a clause; at a witness declaring `Continues` each says exactly what it said.

### Rides the draft: a journal store that survives a restart (Phase 2589)

**Class: additive.** Nothing existing changes shape: a new record, a new module and a new function on
an existing module, so it rides the draft without moving its class. `DECISIONS.md` D61 records what
was decided.

**What a consumer gains.**

- `JournalStore` in `Fuaran.Program.Server`: a journal's storage BY RUN — the `EffectJournal` a run
  appends to and a resume reads, keyed by the invocation id, and `Close`, which retires a COMPLETED
  run's record and refuses (`JournalStore.RunIncomplete`) one that has not completed.
- `JournalStore.file directory`: one append-only file per run under a directory the host names, each
  append on disk before it returns, a torn final line from a kill ignored and cut off, any other
  damaged line refused loudly. It claims `SurvivesRestart`, so `Durable.discipline` — and the
  placement declaration and facets derived from it — reach the restart-surviving reading for a run
  under it. `JournalStore.inMemory` is the same port in memory, claiming nothing.
- `DurableServices.withStore`: run against a store. A run killed after an effect, resumed in a fresh
  process under the same invocation id, is served what the dead process recorded — every host call's
  answer, every op stage's receipt, the plan's entry read (D39) — performs only what it had not, and
  is refused under `durable-replay-divergence` (or D39's `durable-entry-read-diverged`) where its plan
  would differ.
- `Journal.encode` / `render` / `decode`: one entry's canonical form, the line a text store writes.
- The conformance corpus's `kill-and-resume-toy` family (`PROGRAM_WIRE.md` §10.9), certified here at
  the toy witness through the file store.

It retires the shim a host had to write to get the tier's resume: a store of its own beside Program,
or an in-memory journal bound where a restart-surviving one was meant.

**What a consumer pays.** Nothing. `Journal.inMemory`, `Journal.none`, `DurableServices.withJournal`
and `Durable.runWith` behave as before for a caller that passes no store.

**What did not move.** `EffectJournal`, `JournalEntry` and `JournalPhase`. The interpreter: it reads and writes
the journal it is given, as before, and never closes a run. Every refusal token.
The demanded document and its version (14): a run's store is the host's binding, carried by the
journal's restart claim into the placement declaration, not a member of the program's demands.

### Rides the draft: a contract member leaves draft only with two witnesses (Phase 2590)

**Class: additive.** No package's surface moves; the change is to the record and the corpus.
`DECISIONS.md` D62 records the rule and the first sweep.

**What a consumer gains.**

- The "Contract members and their witnesses" table above: each member of the program wire with its
  witness count and families, a single-family member marked PROPOSED, derived from the corpus manifest
  by `tools/witness-coverage.fsx` and checked by the test suite against the manifest at every gate.
- The corpus's manifest names the witness families every vector, profile vector and scenario
  certifies under (`PROGRAM_WIRE.md` §10.10), so a host can read which members its own witness covers
  without counting fixtures.

**What a consumer pays.** Nothing. A host that reads the manifest and ignores its `witnesses` members
runs exactly the vectors it ran before; no vector's bytes or digest moved.

**What did not move.** Every package, refusal token, document and version. A PROPOSED member is
certifiable and may be claimed: the mark is a finding about the contract, not a refusal of the member.

### Rides the draft: a plan-phase act is journaled as an act, not a read (Phase 2222)

**Class: breaking, the draft's own.** `PerformerFacets` gains a field, which breaks a full record
literal (FS0764), and that is the class the `0.14.0` draft already carries (D58), so it rides the
draft without moving it. Everything else is new surface. `DECISIONS.md` D63 records what was decided.

**What a consumer gains.**

- `PlanActor` in `Fuaran.Program.Server`: how a plan PERFORMS AN ACT that is not a read (a wait
  between two peeks, a fold-first merge an entry read then reads), handed the act's name and the act.
  `PlanActor.live` performs it, and `PlanActor.Capability` is `PlanAct`.
- `PlanRecorders` (`Read`, `Derive`, `Act`; `PlanRecorders.live`) and `Durable.runPlanning`, which
  builds the witness over the run's three plan-phase recorders. An act through `Act` is journaled at
  its ordinal under `PlanAct`, the act's name as subject and its answer as the completed value. A
  resume is SERVED the answer and does not perform the act again. An entry read after the act, in the
  same invocation, sees what the act wrote.
- `DurableCode.PlanActDiverged` / `planActDiverged`: a resume whose plan would act differently at an
  act's ordinal, or read where the record holds an act, is refused `durable-plan-act-diverged:<act>`
  before it performs anything.
- `PerformerFacets.declarePlanAct` / `planActFacet` and `DurableServices.declaringPlanAct`: what
  repeating ONE act does, by its name. It decides only a window where a process died inside the act,
  and an undeclared act is refused there as `durable-indeterminate-step`.

It retires the shim a host had to keep to make an act replay-safe: an act routed through the entry
reader under a made-up subject, which the journal recorded as a `ReadEntry` that read nothing.

**What a consumer pays.**

- **`PerformerFacets` gains `PlanActs`.** A full record literal fails with FS0764; build from
  `PerformerFacets.none` (`{ none with … }`), which carries the empty map.

**What did not move.** `EntryReader`, `DerivationRecorder`, `Durable.runReading`, `Durable.runDeriving`
and `Durable.runWith`, in signature and behaviour; the journal port and its entry shape; every
existing refusal token; the static facet derivation; the program wire, the demanded document and its
version (14). A non-durable placement performs every act every time it plans, which is what a witness
built over `PlanActor.live` does.

### Rides the draft: a write receipt names an append and a delete (Phase 2223)

**Class: breaking, the draft's own.** `WriteReceipt`'s shape moves, so it rides the `0.14.0` draft
(D58's class) without moving it. `DECISIONS.md` D65 records what was decided.

**What a consumer gains.**

- `WriteKind` in `Fuaran.Program.Server` — `Replaced of content` | `Appended of addition` | `Deleted`
  — and `WriteKind.describe`. A write receipt is `{ Target; Kind }`.
- `WriteReceipt.appendedBytes`, `appendedText` and `deleted`, beside `ofBytes` / `ofText` (still a
  replace).
- `Receipts.final` answers what the invocation LEFT at each target: its last replace or delete and
  every append after it. `Receipts.accountAll` checks a commit stage's staged writes per target
  against it, so an appended file staged as its additions and a removed file staged as a delete are
  accounted on a fresh run and on a resume, and a foreign one of each is refused.
- The durable journal records an append as `{"target":…,"kind":"append","digest":…}` and a delete as
  `{"target":…,"kind":"delete"}`.

It retires the shim a writer of appends or deletes had to keep: receipts carried in the untyped
`Detail`, which `changed` and `account` never read.

**What a consumer pays.**

- **`WriteReceipt.Digest` is gone.** Read `Kind` (`WriteKind.Replaced content` is the old digest). A
  full record literal `{ Target = …; Digest = … }` fails; build with `WriteReceipt.ofText` /
  `ofBytes`, or write `Kind = WriteKind.Replaced …`.
- **`Receipts.final` returns `Map<string, WriteKind list>`**, not `Map<string, ContentDigest>`. A
  replace-only invocation's entry is `[WriteKind.Replaced last]`.
- **`ForeignWrite` carries `Staged: WriteKind list`** where it carried `Digest`, and
  **`ForeignCause.DigestDiffers of ContentDigest` is `ForeignCause.Differs of WriteKind list`**. A
  match on the cause, or a literal of either, is edited. `accountAll` reports one `ForeignWrite` per
  foreign TARGET in the order first staged; a stage that stages each target once, as every D43
  consumer did, sees the same list.
- **Recompile.** Nothing to migrate in a journal: a replace is written in the 0.9.0 form and a 0.9.0
  receipt decodes as replaces.

**What did not move.** `OpReceipt`, `OpReceipt.none` / `ofDetail` / `ofWrites`, `MalformedCode`,
`Receipts.writes` / `changed` / `account`'s signatures, `HandlerOutcome.changed` / `account`,
`ForeignWrite.refusal`'s code and its text for a replace-only refusal, byte for byte. The durable
interpreter, the journal port and every refusal token. The program wire, the demanded document and
its version (14): a receipt reaches no wire (D43).

### Rides the draft: the handler and outcome decoders refuse an empty `into`, an empty notification channel and an empty capability string (Phase 2620)

**Class: narrowed decode** — breaking for a caller that stored such a document, and the draft is
already of class breaking (D58), so this rides it without moving its class. No public type, member or
signature moves. `DECISIONS.md` D66 records what was decided.

**What a consumer pays: documents that decoded before are refused, on `missing-member`.**
`PROGRAM_WIRE.md` §2's table marks these non-empty, and the decoders read them with no such check:

- `HandlerWire.decodeEffect` (and so `decodeHandler` / `decodeHandlerJson`): a `HostCall` whose `into`
  is present and `""`, detail `member 'into' is empty`. Omitting `into` is still the one spelling of a
  call that lands nowhere.
- `HandlerWire.decodeReport` / `decodeReportJson`: a notification whose `channel` is `""` (`member
  'channel' is empty`); a `performed` entry that is `""` (`a performed entry is empty`); a denial, a
  `Failed` or a `PerformFailed` diagnostic whose `capability` is `""` (`member 'capability' is empty`).

A caller that stored such a document can no longer read it back. No conformant encoder writes one.

**What did not move:** every encoder, as D51 decided for the effect members: a typed value with one of
these members empty still encodes, and the document it encodes to is the one now refused. A
`Failed` / `PerformFailed` `reason` stays content and may be empty.

**Certified by** the specification's new toy-subject vectors `toy-server-effect/reject-empty-into` and
`toy-outcome/reject-empty-channel`, `reject-empty-performed`, `reject-empty-denial-capability`,
`reject-empty-failed-capability` and `reject-empty-perform-failed-capability`, which the corpus suite
runs, and by `NonEmptyMemberTests` at this suite's own witness.

### Rides the draft: the proof models ship as a release asset (Phase 2383)

**Class: additive, and not a package surface.** No package, type, member or wire document moves.
`DECISIONS.md` D67 records what was decided.

**What a consumer gains.** The `v0.14.0` release, and every `v*` release after it, carries
`proofs-program-0.14.0.tar` (`proofs-program-<version>.tar`): the five proof models, the runtime
floor and the five extractions, built reproducibly from `proofs/asset.json`, whose committed `sha256`
is the archive's. A repository whose proof leg re-checks a model here pins the asset's url and that
sha256 instead of copying files, opens the models read-only and holds its committed extractions to
the asset's bytes. Before the tag publishes it, `pwsh ./proofs/check.ps1 -AssetOnly -AssetOutDir <dir>`
builds the same bytes locally (`proofs/README.md`, "The release asset").

**What a consumer pays:** nothing at the packages.

## 0.13.1 — a typed read hashes its content only when a second read could use the memo (fuaran#2461)

**Class: no contract change.** `v0.13.0` is tagged, so this cannot ride it: the work lands for the
`0.13.1` slot. No public type or member moves; the rendered public surface of `Fuaran.Program.Server`
is identical to `v0.13.0`'s. `DECISIONS.md` D57 records the design and the measurements.

### What a consumer gains

- **A single typed read no longer hashes its content.** `Reads.Read` memoises a decode per codec name
  and subject, and computes a SHA-256 only once a slot's content has moved within the run. On a 21 MB
  store document the hash was about 190 ms of a read whose decode is about 830 ms; the bench
  (`tests/Fuaran.Program.Bench`) measured a single read at 990 ms before and 780–843 ms after, which is
  the decode alone within its noise.
- **A second read of unchanged content is served by an ordinal comparison**, about 1 ms on the same
  document where it was a 190 ms hash.

### What a consumer pays

- **Nothing in code.** One behaviour is observable through `Decodes` and only there: an equal content
  read under two DIFFERENT subjects now decodes once per subject, where 0.13.0 decoded it once for
  both. A host that reads the same bytes under two names and asserts on `Decodes` sees the count move.
- A slot's first read holds its content until the slot's content moves or the run ends; the decode the
  memo already held is usually larger.

### What did not move

What the memo may serve: a decode of a content equal to this read's, never a key over store metadata,
so a same-length rewrite inside one clock tick still decodes fresh. Each read is still its own
journaled answer recording the content (D39, D41), a resumed run still decodes the recorded content,
and every byte any encoder writes is unchanged. The journalled clock read (D52) is unchanged: measured
at about 4.5 µs of Program-side cost per invocation, clock read and one windowed decision together,
with four journal appends (D57 states why none of it is removable).

## 0.13.0 — argument policy gains a floor and an opt-in Required clause (Phase 2262)

**Class: breaking.** `v0.12.0` is tagged, so this cannot ride it: two closed DUs gain cases and the
demanded document's version moves, so the work lands for the `0.13.0` slot, which the version ledger
opened (`Directory.Build.props`), released as `v0.13.0`. The substrate does not move. `DECISIONS.md` D55 records the design, including why the clauses
are the policy's own rather than Core's `intRange` / `closed` decode shapes.

### What a consumer gains

- Two policy clauses on `ServerConstraintClause`: `AtLeast(argument, limit)` — every value under the
  argument must be a canonical integer no less than `limit`, on `AtMost`'s reading (a non-integer
  refused, an absent argument vacuously satisfied), refused `argument-not-allowed:<argument>`; and
  `Required(argument)` — the effect must name the argument, the one clause NOT vacuous over an absent
  argument, refused `argument-required:<argument>`. Declared with `constrain`, carried by
  `withConstraints`, decided by `ServerArgumentPolicy.check` in declaration order with the other
  stateless clauses.
- One defect on `ServerConstraintDefect`: `Missing argument`, rendered `argument-required:<argument>`.
- The demanded document's clause discriminators `atLeast` (`argument`, `limit`) and `required`
  (`argument`).

### What a consumer pays

- **Two closed DUs gain cases**: an exhaustive `match` over `ServerConstraintClause` (two new) or
  `ServerConstraintDefect` (one new) must take them.
- **The demanded document moves to version 14.** `Demanded.Version` and `decodableVersions` are `14`;
  a version-13 document is refused `UnknownVersion`, and an envelope signed under version 13 reports
  `Unreadable` drift until re-signed. A reader pinned to 13 refuses the two discriminators at the
  clause. A document for a host declaring neither clause differs from its version-13 bytes in the
  version alone.

### What did not move

Every existing clause's reading — `Required` is opt-in, and the vacuous reading of an absent argument
stands for every other clause — every denial and refusal token, every byte any encoder writes for a
host declaring neither clause (the demanded document's version excepted), the specification, and
every theorem in `proofs/EffectGate.fst`: the staging theorems quantify over an arbitrary argument
policy, and the two clauses are stateless.

## 0.12.0 — the program wire cites Core's JSON syntax and states its limits (Phase 2259), and what rode the draft (Phases 2213, 2260, 2436, 2261)

**Class: additive surface, narrowed decode.** `v0.11.0` is tagged, so this cannot ride it: the work
lands for the `0.12.0` slot, which the version ledger opened,
released as `v0.12.0`. The substrate does not move: `Fuaran.Core.*` 0.40.2 already carries the strict grammar
(fuaran-core#462) and the limits record (fuaran-core#465). DECISIONS.md D50 records the design.

### What a consumer gains

- **`RefusalClass.MalformedJson`** (`malformed-json`) and **`RefusalClass.LimitExceeded`**
  (`limit-exceeded`), two new `Literal`s.
- **`WireLimits`**: the nine values as `Literal`s, `WireLimits.json` (the `JsonLimits` record
  `parseDocument` reads under) and `WireLimits.readOptions`.
- **`ProgramWire.checkActionShape`**, **`ProgramWire.limitRefusal`** and **`ProgramWire.withinStage`**.

### What a consumer pays

- **A parse refusal changes class.** `ProgramWire.parseDocument` — and so `HandlerWire.decodeHandler`
  and `decodeReport` — refuses text the cited grammar refuses as `malformed-json`; it was
  `malformed-referenced-value`. A repeated member was already refused (Core 0.38 onward); only its
  class moves. The depth cap's breach is now `limit-exceeded` at 256 (it was a malformed text at
  Core's own 512). A caller matching on the old class for a syntax failure must match the new one.
- **Documents past a limit no longer decode.** A document past §2.10's five bounds, and a handler or
  action past §2.11's four (action depth 32, 1 024 actions per handler, a repeat bound or parameter
  `hi` above 1 024, an `Each` over more than 1 024 elements or under a larger ceiling), is refused
  `limit-exceeded` at `parseDocument`, `decodeActionIn` / `decodeAction` and `decodeHandlerJson`. An
  action built in memory and never decoded is unaffected: the bounds are the WIRE's, and the fold
  and budget read what they always read.

### What did not move

- Every byte any encoder writes, every round-trip vector, and every refusal of a document that parses
  and sits within the limits.
- `null-member`, `undeclared-member` and `$type` dispatch, exactly as before.

### Rides the draft: the handler decoder refuses an empty `RunQuery` name and an empty `Notify` channel (Phase 2213)

**Class: additive surface, narrowed decode** — the draft's own class, so it rides rather than advances
it. No public type, member or signature moves. `DECISIONS.md` D51 records what was decided.

**What a consumer pays: documents that decoded before are refused.** `PROGRAM_WIRE.md` §5.1 says `fn`,
`name`, `channel`, `code` and `severity` MUST be non-empty, and the decoder held only `fn`, `code` and
`severity` to it. Now `HandlerWire.decodeEffect` — and so `decodeHandler` / `decodeHandlerJson` —
refuses a `RunQuery` whose `name` is `""` and a `Notify` whose `channel` is `""`, on `missing-member`,
as it already refused an empty `fn`. A caller that stored such a document can no longer read it back.
No conformant encoder writes one.

**And one detail string changes.** An empty `fn` is refused with `member 'fn' is empty` (it read
`the host function name is empty`), the sentence the other four members carry. The class is unchanged.

**What did not move:** every encoder. A typed `RunQuery("", …)` or `Notify("", …)` still encodes; the
document it encodes to is the one now refused, so such a value round-trips only when non-empty.

### Rides the draft: effects are limited over time windows by the host (Phase 2260)

**Class: breaking** — the draft's own class, so it rides rather than advances it. `DECISIONS.md` D52
records what was decided; `proofs/EffectGate.fst` models the decision and proves it.

**What a consumer gains.**

- Three policy clauses on `ServerConstraintClause`: `PerWindow(count, window)` — at most `count`
  admissions of the capability per `window`; `QuantityPerWindow(argument, quantity, window)` — at
  most `quantity` of the named argument's integer value summed over the admissions of a `window`;
  `Dwell(window)` — at least `window` between admissions. Windows and dwells are in the HOST clock's
  unit; every number is a 32-bit integer like the document's others. Declared with `constrain`,
  carried by `withConstraints`, decided by `ServerArgumentPolicy.check` after the stateless clauses.
- `DurableServices.Clock` and `DurableServices.withClock`: the host clock the limits are judged
  against, read once per invocation and journaled under `ReadClock` so a replay is served it.
- `ServerEffectRegistry.Limiter` / `withLimiter` and the `WindowedLimiter` type; `WindowedLimit`
  (with `WindowedLimit.ofClauses` / `none`), `WindowCounter` (`fresh`, `key`, `encode`, `decode`),
  `WindowDecision`, and `WindowedLimits.decide` — the pure decision the model proves.
- Four defects on `ServerConstraintDefect` — `OverWindow`, `OverQuantity`, `WithinDwell`,
  `Unjudgeable` — plus `Recorded`, the shape a refusal served from the journal arrives in; their
  tokens `admissions-over-window:<count>/<window>`, `quantity-over-window:<argument>:<quantity>/<window>`,
  `within-dwell:<window>` and `limit-unjudgeable:<reason>`.
- Two journal capabilities, `Durable.ClockCapability` (`ReadClock`) and `Durable.LimitCapability`
  (`Limit`): a host reads admissions and refusals off the effect journal.
- `ServerArgumentPolicy.integerOf` is `internal` rather than `private` (the counter codec reads it).

**What a consumer pays.**

- **Two records gain a field.** A full-literal construction of `ServerEffectRegistry` (now
  `Limiter`) or `DurableServices` (now `Clock`) fails with FS0764 until it names the member;
  `denyAll` and `DurableServices.create` carry the defaults. **Two closed DUs gain cases**: an
  exhaustive `match` over `ServerConstraintClause` (three new) or `ServerConstraintDefect` (five new)
  must take them.
- **The demanded document moves to version 12.** `Demanded.Version` and `decodableVersions` are
  `12`; a version-11 document is refused `UnknownVersion`, and an envelope signed under version 11
  reports `Unreadable` drift until re-signed. The three clause discriminators `perWindow`,
  `quantityPerWindow` and `dwell` join the closed set; a reader pinned to 11 refuses them at the
  clause. A document for a host declaring no windowed limit differs from its version-11 bytes in the
  version alone.
- **A windowed clause under a placement with no clock refuses the capability.** `denyAll`'s limiter
  and the direct interpreter judge no window: a host that declares one and supplies no
  `DurableServices.Clock` has declared a bound nobody can read, and it refuses
  `limit-unjudgeable:no-clock` rather than admitting. A host that declared nothing windowed pays
  nothing: the limiter is reached only when a windowed clause exists.
- **An invocation under a windowed limit journals more.** One `ReadClock` ordinal, then one `Limit`
  ordinal per decision, interleaved with the plan's other reads in plan order; a journal written
  before this release holds none and replays as before. The outcome's store gains the capability's
  counters under `<reserved prefix>limit/<capability>` — whether or not the handler committed.

**What did not move.** Every stateless clause, every denial, every byte any encoder writes for a host
declaring no windowed clause (the demanded document's version excepted), and every theorem in
`proofs/EffectGate.fst` above the new section: the staging theorems quantify over the policy arrow
the decision is composed into.

### Rides the draft: the invocation decoder refuses an empty endpoint and an empty nodeId (Phase 2436)

**Class: additive surface, narrowed decode** — the draft's own class, so it rides rather than advances
it. One public member is added and nothing moves. `DECISIONS.md` D53 records what was decided.

**What a consumer pays: documents that decoded before are refused.** `PROGRAM_WIRE.md` §8.3 says an
invocation's `endpoint` and `nodeId` are non-empty strings, and `ProgramWire.decodeInvocation` read both
with a bare string check. Now it refuses an invocation whose `endpoint` is `""` or whose `nodeId` is
`""`, on `missing-member`, with the detail `member '<name>' is empty` — the class and sentence the
handler decoder gives `fn`, `name` and `channel`. A caller that stored such an invocation can no longer
read it back. No conformant encoder writes one.

**What a consumer gains: `ProgramWire.requireNonEmpty`.** The check Phase 2213 wrote as a private helper
in `HandlerWire` now lives once in `Fuaran.Program.Bounded`, beside `requireString`, and both decoders
call it. `HandlerWire`'s refusals are byte-for-byte unchanged.

**What did not move:** every encoder. A typed `InvocationRecord` with an empty `Endpoint` or `NodeId`
still encodes; the document it encodes to is the one now refused, so such a record round-trips only
when both members are non-empty. The idempotency key's two refusals, and their order after these, are
unchanged.

### Rides the draft: a domain declares a quantity per leaf, and the budget prices its worst case before the program runs (Phase 2261)

**Class: breaking** — the draft's own class, so it rides rather than advances it. `DECISIONS.md` D54
records what was decided; `proofs/Budget.fst` extends the Phase 1716 theorem to the declared quantity.

**What a consumer gains.**

- `QuantityDeclaration` (`Name`, `Unit: Fuaran.Core.UnitOfMeasure`, `Amount`) and
  `LeafDeclaration.Quantities`: a witness declares, per leaf, the named quantities the leaf spends at
  worst, typed by the Core unit algebra.
- `Budget.quantityCost witness name unit action` — D35's rules without the step, saturating — and
  `Budget.declaredQuantities`.
- `QuantityDemand` and `DemandedProjection.Quantities`: the worst case per (name, unit), the dearest
  handler's over a tree and the sum over a union; `QuantityCeiling`, `HostCoverage.QuantityCeilings`
  and `HostCoverage.withQuantityCeilings`; `CoverageFinding.QuantityOverCeiling` and
  `CoverageFinding.QuantityUnitMismatch`, with their `describe` sentences.
- The pin `Fuaran.Core.Unit` 0.40.2, referenced by `Fuaran.Program.Bounded`.

**What a consumer pays.**

- **Three records gain a field.** A full-literal construction of `LeafDeclaration` (now `Quantities`),
  `DemandedProjection` (now `Quantities`) or `HostCoverage` (now `QuantityCeilings`) fails with FS0764
  until it names the member; `LeafDeclaration.none`, `Demanded.empty` and `HostCoverage.nothing` carry
  the defaults, and every construction in this repository already builds from them. **One closed DU
  gains cases**: an exhaustive `match` over `CoverageFinding` must take the two.
- **The demanded document moves to version 13.** `Demanded.Version` and `decodableVersions` are `13`;
  a version-12 document is refused `UnknownVersion`, and an envelope signed under version 12 reports
  `Unreadable` drift until re-signed. The root gains `quantities`, present on every document (`[]`
  where the leaves declare none) and REQUIRED on read: a document without it is `MissingMember`, so a
  producer predating the member is told so rather than read as one that priced nothing. A document for
  a program declaring no quantity differs from its version-12 bytes in the version and the empty member.
- **A new transitive dependency.** `Fuaran.Program.Bounded` now references `Fuaran.Core.Unit`; a
  consumer restoring from nuget.org gains one package, Fable-clean and FSharp.Core-only.
- **A witness that declares a quantity is priced.** Nothing changes for a witness declaring none: its
  documents carry `[]` and no ceiling can ever refuse it.

**What did not move.** `Budget.actionCascadeCost`, `Budget.treeCost` and every cascade theorem (the
model's leaf gained an amount the cascade never reads); every byte of the handler and program wire;
every other member of the demanded document; `ServerSession.initStrict`'s shape — it already
consulted `checkProjection` before building a session, which is where the new finding is answered.

## 0.11.0 — the substrate raise to Fuaran.Core 0.40.2 (Phase 2228)

**Class: breaking**, by this file's first rule: the contract every package is BUILT against moved.
The substrate is `Fuaran.Core.*` 0.40.2 (was 0.38.1) and `Fuaran.Compute.DataFrame` 0.41.0 (was
0.40.0). `0.10.2` is published, so this cannot ride it: it opened the `0.11.0` slot, released as `v0.11.0`. The surface
guard, run over the packed `0.10.2` packages from nuget.org and this tree's packs, reports every
package's own surface unchanged; the class is the substrate's, exactly as at `0.10.0`.

### What changed shape

- **Nothing in this repository's own public surface.** Every type and member signature is as it was
  at 0.10.2.
- **What a consumer meets is Core's 0.39.0 and 0.40.0 releases, through this one.** Every canonical
  byte rule is a named `Rendering`, written through `Canonical.write` (`Canon` is gone: Core D188),
  and every JSON read goes through `Json.read` under a `ReadOptions` (`Json.parseDetailed` and the
  tolerant parses are gone; the depth cap is a limit breach rather than a malformed text). Core's
  `docs/releases/0.39.0.md` and `0.40.0.md` are the edit list.
- **Why it cannot stay at 0.10.2 for a consumer on the newer substrate:** 0.10.2's packages were
  compiled against Core 0.38.1 and call `Canon.render`, `Canon.typed` and `Json.parseDetailed`. A
  graph that resolves Core 0.39.0 or later restores 0.10.2 cleanly and then fails with
  `MissingMethodException` on any path that renders or parses a program document.

### What did not move

- **The program wire, byte for byte.** Each of the five renderers (`ProgramWire`, `BoundedActions`'
  reversal encoding, `EffectRegistry`'s denial, `HandlerWire` and the `Journal`'s control entries)
  writes under `Rendering.CrossHost`, which is the old `Canon.render` (Core's `EncodingProfileVectors`
  holds a column per rendering), and every scenario of the conformance corpus certifies unchanged.
- **Every refusal a document parse returns.** The depth cap's breach is lifted back to the classified
  error the parser gave before, with the same sentence and position, so a `WireRefusal` and a
  `DemandedDecodeFailure` read exactly as they did.
- The journal entries an existing run writes, every refusal class and every halt reason.

## 0.10.2 — a derived view computed once per input (Phase 2220); the relation primitives removed before release (Phase 2382)

**0.10.1 was never released.** It was a draft slot that was packed to a local feed while it still carried
`Fuaran.Program.Relation`, and one local consumer built against that pack. Its contents then changed, so the
release names the next patch instead. A released version names one contract. Nothing published carries 0.10.1.

**Class: additive** relative to `v0.10.0`, the last release. `v0.10.0` is TAGGED, so this advanced `<Version>`
rather than riding it. Every member below is new. No existing type gains a field or a case, and no existing function's
signature moves. The one signature that did change, `Durable.runGuarded`'s witness builder, is
`internal`. DECISIONS.md D47 records the design, and D49 the removal below.

### What was added

- **`Fuaran.Program.Server`**: `Derivation` (and its module), `DerivationRecorder` (`live`,
  `Capability = "Derive"`), `DerivedView<'T, 'V>` (`DerivedView.ofContent`), the per-run ledger
  `Derivations` (`Over`, `Of`, `OfRead`, `Derived`, `Computations`), and `Durable.runDeriving`,
  `Durable.derivations` and `Durable.DeriveCapability`.

### What was removed before release

- **`Fuaran.Program.Relation`** (Phase 2220 added it to this draft; Phase 2382 deleted it, D49). The
  graph questions have one home, `Fuaran.Core.Relation` (Core D205), which ported its law set. The
  module was never released, so its removal is no change relative to `v0.10.0`, and this draft stays
  additive. The `Fuaran.Program` package's surface is again exactly its `0.10.0` surface. A caller
  that compiled against the unreleased draft moves to `Fuaran.Core.Relation`: `Relation.ofMap` over
  the same map, then the same question; component members come in the pass's order, not ascending.

### What a consumer pays

Nothing. Adopting the derived view means building the witness through `Durable.runDeriving` in place
of `runReading`. A run that derives nothing journals nothing new.

### What did not move

- The program wire and the conformance corpus. Neither construct crosses the wire (D47).
- The journal entries an existing run writes. `Derive` appears only where a witness derives a view.

## 0.10.0 — RELEASED (tagged `v0.10.0`, 2026-10-17) — the substrate raise to Fuaran.Core 0.38.1

**Class: breaking**, by this file's first rule: the contract every package is BUILT against moved.
The substrate is `Fuaran.Core.*` 0.38.1 (was 0.34.0) and `Fuaran.Compute.DataFrame` 0.40.0 (was
0.37.0). `v0.9.0` is tagged, so this cannot ride it: it opens the `0.10.0` draft.

### What changed shape

- **Nothing in this repository's own public surface.** Every type and member signature is as it was
  at 0.9.0.
- **What a consumer meets is Core's 0.37.0 release, through this one.** A `Schema` is a `Field list`
  (`f.Name`, `f.Type`) rather than `(name, type)` pairs, a `Column` holds typed vectors (`Column.ofInts`,
  `Column.ofCells`, `Column.length`; `Cells` is gone), and a `Column`, `Table` or `DataSource` is equal
  but no longer comparable. Core's `docs/migrations/0.37.0-typed-column.md` is the edit list.
- **Why it cannot stay at 0.9.0 for a consumer on the newer substrate:** 0.9.0's `Server` package was
  compiled against Core 0.34.0 and calls `DataSource.CompareTo` and `Table.CompareTo`, and the
  evaluator it pulls in (`Fuaran.Compute.DataFrame` 0.37.0) calls `Column.Cells` and the nullary
  `TimestampType`. A graph that resolves Core 0.37.0 or later restores 0.9.0 cleanly and then fails
  with `MissingMethodException` on any path that reaches them.

### What was added

- `QueryFault.evalErrorKind` names the evaluator's new `UnitMismatch` refusal (a unit conversion
  across dimensions, `Fuaran.Compute.DataFrame` 0.40.0) as `"UnitMismatch"`.
- `Schema.readsOfExpr` reads through the evaluator's new `ColExpr.Convert` (its target unit reads no
  column).

### What did not move

- The program wire, the conformance corpus, every refusal class and every halt reason the 0.9.0
  evaluator could produce.

## 0.9.0 — RELEASED (tagged `v0.9.0`, 2026-10-10) — the value channel on the state axis (Phase 2186), and what rode the draft (Phases 2197, 2187, 2195)

**Class: breaking**, by this file's own rule, for every consumer that matches an `OpView<'Node, 'Op>`
exhaustively, constructs a `DemandedProjection` as a full record literal, reads a demanded document
with a pinned reader, or constructs the extracted staging model's `witness` as a full literal.
Additive for everyone else. `v0.8.0` is tagged, so this cannot ride it: it opens the `0.9.0` draft.
`DECISIONS.md` D42 records what was decided; this entry records what a consumer pays.

### What changed shape

- **`OpView<'Node, 'Op>` gains `Let of placeholder: string * value: StateValue<'Node> * body: 'Op
  list`** — the value channel on the state axis. A domain whose `View` never answers it is
  unaffected; a consumer that matches the view exhaustively (a performer, a walk of its own) adds the
  arm. `StateValue<'Node>` is `{ Name: string; Resolve: 'Node -> ExprResolution }`, equal by name on
  `StateCollection`'s terms.
- **`DemandedProjection` gains `Values: ValueDemand list`** (`{ Value: string; Targets: string list
  }`), distinct and sorted like every other list; `Demanded.empty` carries `[]`, and a full literal
  adds it. The signed envelope's drift report compares it.
- **The demanded document is at version 9**: the root gains `values` (an array of `{"value",
  "targets"}` objects, after `opaqueLeaves`, before `server`), `Demanded.Version` is `9` and
  `decodableVersions` is `[9]`. A reader pinned to version 8 refuses a version-9 document, as the
  document's rule says it must; `conformance/demanded-effect-projection.json` is re-cut at version 9,
  and the UI tier's emitter re-emits it when that tier adopts this release.
- **The extracted staging model's `witness` gains `w_resolve: string -> t -> resolution v`** and its
  `op_view` the arm `OLetOf name value body`; `Staging.resolution` is new. A differential host that
  builds the model witness as a full literal adds the member.

### What was added

- `OpView.values` and `StateWitness.values` (the value demands of an op sequence);
  `ExprWitness.valueName` and `ExprWitness.value` (a `StateValue` over a domain's expression witness
  instantiated at its state — the one new arrow, a constructor); `ValueDemand`.
- `OpView.beneath`, `OpView.scopeDefects` and `OpView.iterations` read through the new arm;
  `ProgramWire.replayDefectsOfOp` reports `non-literal-write` for it; `Undo.defectsOfOps` reads its
  body once with the placeholder standing; `Handler.planOps` resolves the value through the
  placement's `ExtentReader` (a one-element extent under the value's name — journaled under
  `ReadExtent`, served on replay) and plans the substituted body.
- `proofs/Staging.fst`: `let_of_plans_as_body_when_resolved`, `let_of_unresolved_plans_nothing`,
  `let_of_errored_plans_nothing`, `plan_view_let_of`, `trail_view_let_of`; `Undo.fst` and
  `EffectGate.fst` take the arm; `proofs.json` gains four rows.

### What did not move

- **Every handler that carries no `Let` plans, journals, classifies and projects byte-identically**,
  except that its demanded document now carries `"values":[]` at version 9. The program wire
  specification and its corpus do not change, and no wire codec was touched (D42, "Why the wire does
  not move").
- **`ExprResolution` and its three outcomes** are what the channel resolves to; no new resolution
  type on the .NET side.
- **The `ExtentReader` seam and the `ReadExtent` journal capability** carry the value's resolution;
  no new reader seam and no new capability, so a journal written before this release replays
  unchanged.

### Rides the draft: a performed write's receipt is its return value, typed (Phase 2197)

**Class: breaking.** `v0.8.0` is TAGGED, so this ADVANCES `<Version>` to `0.9.0` rather than riding
it; a later breaking or additive change rides this draft until it is tagged. A DU case's payload, a
record field's type and two records' members change, and every consumer that registers an op
performer, declares an op contract or constructs a `HandlerOutcome` or `HandlerTally` literal meets
it at compile time. `DECISIONS.md` D43 records what was decided; this entry records what a consumer
pays.

### What changed shape

- **An op performer RETURNS `OpReceipt`, not `JVal`.** `OpPerformance.Performed` carries
  `OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, string>`. `OpReceipt` is `{ Writes:
  WriteReceipt list; Detail: JVal }`: the writes performed, each `{ Target: string; Digest:
  ContentDigest }`, and the 0.8.0 receipt kept verbatim as the detail.
- **`OpPerformance.performedBy` takes a performer answering `OpReceipt`.** A 0.8.0 performer that
  answers a `JVal` moves to the new `performedWithDetail`, unchanged in body, and its receipt names no
  write. `performedWithPrefix` and `performedChecked` take `OpReceipt`-answering performers; a 0.8.0
  body maps its answer through `OpReceipt.ofDetail`. `performedWithoutReceipt` keeps its signature
  and answers `OpReceipt.none`.
- **`OpPrefix.Receipts` is `OpReceipt list`** (it was `JVal list`): 2165's untyped prefix is TYPED,
  not replaced. A performer that read a prior receipt's JVal reads its `.Detail`.
- **`OpContract.Holds` and `OpContract.at` take the `OpReceipt`.** A 0.8.0 contract over the JVal
  reads `receipt.Detail`.
- **`HandlerOutcome` and `HandlerTally` gain `Receipts: OpReceipt list`** (FS0764 on a full
  literal): the receipts the op stages answered, in perform order, and on an uncommitted outcome those
  of the stages that performed before the failure.
- **The durable journal records an op stage's completed value as `OpReceipt.encode`**:
  `{"writes":[{"target":…,"digest":…}],"detail":…}`. A journal written by 0.8.0 holds the bare
  receipt there and is REFUSED on resume as `op-receipt-malformed` — a run in flight across the
  upgrade is resumed under the version that started it, or abandoned. No wire byte and no
  specification document moves: the journal is a host's store, not the program wire.

### What was added

- `ContentDigest` (`ofBytes`, `ofText`, `parse`, `.Text`; private representation, SHA-256 over the
  exact bytes, `sha256:` + 64 lowercase hex), `WriteReceipt` (`ofBytes`, `ofText`), `OpReceipt`
  (`none`, `ofDetail`, `ofWrites`, `encode`, `decode`, `MalformedCode`).
- The union: `Receipts.writes`, `final`, `changed`, `account`, `accountAll`;
  `HandlerOutcome.changed` and `HandlerOutcome.account`; the refusal shape `ForeignWrite`,
  `ForeignCause` (`Unreceipted`, `DigestDiffers`), `ForeignWrite.describe`, `refusal` and `Code`
  (`foreign-write`).

### What did not move

- An in-memory placement is unchanged: it stages no op, so its outcome's `Receipts` is empty.
- The prefix's order, the contract composition and the perform fold are 2165's, unchanged; only the
  receipt's type moved.

### Rides the draft: the static postures name a staged query evaluator (Phase 2187)

**Class: breaking**, and it rides the untagged `0.9.0` draft, which D42 opened at that class. Two
closed DUs gain a case, which breaks every exhaustive match over them. Fifteen functions gain a
leading parameter, and every caller meets it at compile time. A pinned reader of the demanded
document refuses version 10. `DECISIONS.md` D44 records what was decided; this entry records what a
consumer pays.

### What changed shape

- **`ReplayDefect` gains `StagedQuery`** (wire token `staged-query`, grade `unsafe`), and **`UndoDefect`
  gains `StagedQuery`** (token `staged-query`, grade `one-way`). A consumer matching either
  exhaustively adds the arm.
- **Every posture derivation takes the host's `QueryPosture` as its first parameter:**
  `HandlerWire.replayReasons` and `replaySafety`; `Replay.admit`, `admitAll`, `postureOf`,
  `withPostures` and `ofTreeAndHandlers`; `Undo.defectsOfStage`, `reasons`, `posture`, `postureOf`,
  `withPostures` and `ofTreeAndHandlers`; `Harvest.ofProgram` and `ofRegistration`. A host passes
  `ServerEffectRegistry.queryPosture registry`. A caller with no registry in hand, and no evaluator,
  passes `QueryPosture.PureRead` and gets exactly the 0.8.0 answer.
- **`Replay.admit` refuses to resume a handler holding a read under a `Reaching` posture** under
  `Replay.strict`, as it refuses one holding a host call. Its derived safety is `unsafe`.
- **The demanded document is at version 10.** No member moves. `staged-query` may appear as a `defect`
  in both `server.replay[].reasons` and `server.undo[].reasons`. `Demanded.Version` is `10`,
  `decodableVersions` is `[10]`, and `conformance/demanded-effect-projection.json` is re-cut at
  version 10.
- **The program wire specification is at format version 3.** §7.5's vocabulary gains `staged-query`,
  §7.4 gains the host query posture, and a handler vector may carry `queryEvaluator`. No document's
  bytes move. A host certifying the referenced subject's handler vectors recomputes under the vector's
  `queryEvaluator`.

### What was added

- `QueryEvaluator.postureOf` (`None` is the in-memory fold, `PureRead`) and
  `ServerEffectRegistry.queryPosture`: the one place the host's declaration enters the static
  projection.

### What did not move

- **A host with no evaluator, or a pure-read one, publishes the same postures as 0.8.0**: a read
  contributes no reason. Its demanded document differs in the version alone.
- **The runtime**: staging, journaling and the undo's refusal at a `Reached` step are D34's,
  unchanged. This entry only makes the projection say them.
- **The extracted model and the oracle differential**, which run at `PureRead`.

### Rides the draft: a program reports a finding into its trace (Phase 2195)

**Class: breaking**, and it rides the untagged `0.9.0` draft, which D42 opened at that class. A closed
DU gains a case, which breaks every exhaustive match over it, and three records gain a field, which
breaks every full-literal construction of them. A pinned reader of the demanded document refuses
version 11. `DECISIONS.md` D45 records what was decided; this entry records what a consumer pays.

### What changed shape

- **`ServerEffect` gains `Report of Finding`** (wire `$type` `Report`; capability `Report`). A
  consumer matching `ServerEffect` exhaustively adds the arm. `ServerEffect.kinds` names six arms.
- **`HandlerOutcome` gains `Findings: Finding list`** (in program order; kept on an uncommitted
  outcome, as `Diagnostics` and `Flow` are), and **`HandlerTally` gains `Findings`**. A consumer that
  builds either as a full record literal adds the field; `[]` is the 0.8.0 meaning.
- **`ServerEffectRegistry` gains `RecordFinding: FindingRecorder`**, set to `FindingRecorder.live`
  by `denyAll`. A consumer building the registry from `denyAll` and the `with`/combinator forms pays
  nothing; one building it as a full literal adds the field.
- **The demanded document is at version 11.** No member moves. `Report` may appear in
  `server.effects` and `server.capabilities`, and a finding's `code` and `severity` appear in
  `server.reach` under the `Report` capability. `Demanded.Version` is `11`, `decodableVersions` is
  `[11]`, and `conformance/demanded-effect-projection.json` is re-cut at version 11.
- **The program wire specification widens §5.1 at format version 3**, beside `staged-query`: a
  sixth server-effect arm, `Report` (`code`, `message`, `severity`; `code` and `severity` non-empty,
  refused `missing-member` when empty). A version-2 reader refuses a `Report` document as
  `unknown-effect-arm`. No existing document's bytes move.
- **Removed: `ServerEffectRegistry.withExtentReader`.** Nothing in this repository or its known
  consumers called it, and its own comment said a host had no reason to; the durable interpreter sets
  the member directly. A consumer that called it writes `{ registry with ReadExtent = reader }`.

### What was added

- `Finding` — `{ Code; Severity; Message }`, the host's tokens, carried and never interpreted — with
  `Finding.encode`, `decode`, `subject` and the member names; `FindingRecorder` and
  `FindingRecorder.live`.
- `Durable.findings journal invocation`: an invocation's findings read off its journal alone, in
  program order. `Durable.FindingCapability` names the capability they are journaled under.
- A host declares its finding vocabulary as an allow-list on the `Report` capability's `code` and
  `severity` arguments (`ServerEffectRegistry.constrain "Report" …`); nothing new is needed for it.

### What did not move

- **A handler that reports nothing** runs, journals, derives its postures and publishes its demanded
  document exactly as before, the version number aside.
- **The outcome document** (`HandlerReport`) carries no finding: `Findings` is host-side, as `Flow`
  and `Receipts` are. A reached report appears in `Performed` as `Report`.
- **The replay and undo vocabularies**: a report contributes no reason to either.
- **The extracted staging model and the oracle differential**, which have no report arm (D45).

## 0.8.0 — RELEASED (tagged `v0.8.0`, 2026-10-09) — the query evaluator seam on `RunQuery` (Phase 1905), and what rode the draft (Phases 1991, 1993, 2018, 2019, 2130, 2165, 2175)

**Class: breaking**, by this file's own rule, for a consumer that constructs a
`ServerEffectRegistry` or a `PerformerFacets` as a full record literal (FS0764 names the missing
member). Additive for everyone else. `v0.7.1` is tagged, so this cannot ride it. `DECISIONS.md` D34
records what was decided; this entry records what a consumer pays.

### What changed shape

- **`ServerEffectRegistry` gains `QueryEvaluator: QueryEvaluator option`.** `None` is the in-memory
  fold, exactly as before, and it is what `ServerEffectRegistry.denyAll` carries. A registry built
  from `denyAll` and the `with`-style functions needs nothing. A full literal adds
  `QueryEvaluator = None`.
- **`PerformerFacets` gains `QueryEvaluator: IdempotencyFacet option`**, which declares what
  repeating a staged query evaluator does. `PerformerFacets.none` carries `None`, and a full literal
  adds `QueryEvaluator = None`. With `None`, the facets derive `RunQuery` exactly as before.

### What was added

- **The seam:** `QueryEvaluator` (the source, the pipeline and the named-source resolver, answered as
  a table), `QueryFault`, `QueryPosture`, and the `QueryEvaluator` module: `inMemory` (the fold, the
  reference), `reaching`, `pureRead`, `checkedAgainst` and `through`.
  `ServerEffectRegistry.withQueryEvaluator`, `ServerEffectRegistry.checkingQueries`,
  `ServerServices.withQueryEvaluator`, `ServerServices.effects`.
- **The law family:** `QueryFixture`, `QueryLawFinding`, `QueryEvaluatorLaws.certify`. A host runs
  these to hold its evaluator to the fold.
- **The durable and facet half:** `DurableServices.declaringQueryEvaluator`,
  `PerformerFacets.declareQueryEvaluator`, `isQueryEvaluatorDeclared`, `queryEvaluatorFacet`,
  `Facets.undeclaredQueryEvaluator`, and `Durable.QueryStageCapability`.

### What did not move

- **With no evaluator registered, behaviour is byte-identical**: the same fold, the same halt
  reasons, the same `Performed` order. The program wire specification and its corpus do not change,
  and no codec was touched.
- **What a host pays only if it opts in.** Under a staged evaluator, `RunQuery` is performed after the
  plan, like a `HostCall`. Its table lands then, so a `Compute` stage after it in the same handler
  does not see it; the existing `HostCall`-with-`into` arm already behaves this way. It is journaled at
  its own ordinal, and it is one-way for undo. A declared pure read keeps today's placement.
- **What the server placement now checks, only for a registered evaluator:** the answer's schema
  against the statically derived one. That check runs through `ServerServices.effects`, which is the
  registry every interpreter behind the placement's call actions now takes.

### Rides the draft: `Each` over a collection the store holds (Phase 1991)

**Class: breaking**, for every consumer that constructs or matches an `ActionView.Each` or an
`OpView.Each`, annotates an `OpView<'Op>`, constructs a `HandlerArm`, a `ServerEffectRegistry` or a
`DemandedProjection` as a full record literal, matches `Trace` exhaustively, or reads a demanded
document — the class this slot already carries (D34), so it rides rather than advancing. `v0.7.1` is
the newest tag and nothing public pins `0.8.0`. D29 foreclosed a collection the store holds; the
operator's ruling of 2026-10-02 admitted it under four conditions; `DECISIONS.md` D36 records what
was decided; this entry records what a consumer pays.

- **`ActionView.Each`'s collection is a `Collection<'Expr>`** — `Literal of elements: JVal list`
  (what the list was) or `Stored of source: 'Expr * ceiling: int`, an expression resolved against
  the binding store ONCE at entry, refused before the first element when its extent is over the
  ceiling. **`OpView<'Op>` becomes `OpView<'Node, 'Op>`**, and its `Each`'s collection is a
  `Collection<StateCollection<'Node>>`: `{ Name; Read: 'Node -> JVal list }`, the domain's own
  enumeration of the planned state, equal by name. Every match over either `Each` splits in two;
  every `OpView<X>` annotation gains the node type; `OpView.edits` still fills `View` unchanged.
- **`Trace` gains `EachOf of extent: JVal list * elements: Trace list`** — the extent the run READ,
  which `BoundedActions.reverse` lowers the body over; `FlowDecision.ofTrace` reads it as `Iterated`.
  A stored `Each` is IN the reversible fragment (the count is recorded, not re-read), where a
  parameter-bound `Repeat` is not.
- **`HandlerArm` gains `ReadExtent: ExtentReader`** (`HandlerArm.inert` reads live) and
  **`ServerEffectRegistry` gains `ReadExtent: ExtentReader`** (`denyAll` reads live;
  `withExtentReader`) — FS0764 on a full literal. `ExtentReader` is
  `string -> (unit -> Result<JVal list, string>) -> Result<JVal list, string>`: the subject and the
  live read. `Durable.runWith` journals the read at its ordinal under `ReadExtent`
  (`ExtentReader.Capability`), subject the collection's name (the binding keys the source reads, on
  the dispatch axis), the extent as the step's completed value, and SERVES it on replay. A journal
  with no such step replays exactly as before.
- **`DemandedProjection` gains `Iterations: IterationDemand list`** (`{ Collection; Ceiling }`), and
  the document gains `iterations` between `opaqueHandlers` and `server` and moves to **version 7**;
  `decodableVersions` is `[7]`. A program with no stored collection emits `"iterations":[]` and
  nothing else in its document moves — but its bytes do, so a signed envelope over a version-6
  document no longer verifies against a version-7 recomputation and is re-signed. This repository's
  `conformance/demanded-effect-projection.json` moved to version 7 by hand, to exactly the encoder's
  bytes; the UI tier's generator re-emits it at its raise.
- **The budget prices a stored `Each` at its ceiling without the store** — one step for the read
  plus the body at the ceiling, the parameter-bound repeat's rule — so the driver's gate refuses an
  over-size loop before its first element. **The argument policy sees the body's reach with the
  placeholder standing** (the addresses are not in the tree); an allow-list that binds addresses
  refuses a stored loop whose addresses it cannot see. **The replay classification** reads a stored
  `Each` as a parameter bound: undecidable, beside the body's defects.
- **Four new refusals, each before the first element**: `the collection's ceiling is negative`,
  `the collection's extent is over its declared ceiling`, and on the dispatch axis `the collection
  did not resolve to a list` / `… to a value`; on the op axis the plan's `Failed` carries the same
  two ceiling reasons and whatever the reader answered.
- **Public walks:** `OpView.iterations` / `StateWitness.iterations` (the iteration demands of an op
  sequence), `ExprWitness.collectionName` (the dispatch-axis collection's name, the journal's
  subject and the document's spelling in one).
- **The oracle differentials** map the shape to the model's `VEachOf` / `OEachOf` (the extent the
  start store answers, the body lowered over it through production's `Substitute`) and the budget
  oracle to the parameter-bound repeat at the ceiling; the toy corpus gains the stored cases.

**What did NOT change:** no wire member, fixture byte, refusal class or rule of the program wire
specification (D36 item 6: the collection source travels in the domain's codec; the demanded
document is deliberately ungoverned by the specification; the journal step is D23's
not-a-specification-act); no behaviour of any program that uses no stored collection, byte for byte
through the parity suite and the Fable leg, except the demanded document's version; the UI tier
views nothing as an `Each` and fills `ReadExtent` nowhere. Every earlier proof statement keeps its
form; the stored shape takes the literal's case in each once the extent is read.

**What a consumer does about it:** `docs/migrations/phase-1991.md` — one page, a diff per file.

### Rides the draft: a revoked op performer reads as absent in coverage (Phase 1993)

**Class: breaking**, which is the class the draft already carries, so it rides `0.8.0` rather than
advancing it (no `v0.8*` tag exists). `DECISIONS.md` D37 records what was decided, amending D28
item 2.

- **`ServerCoverage` gains `Withdrawn: Set<string>`** — the gate-facing capabilities whose performer
  the host has withdrawn. `ServerCoverage.nothing` carries the empty set, which means exactly what
  coverage meant before the member existed. A coverage built from `nothing` and the `with`-style
  functions needs nothing; a full record literal adds `Withdrawn = Set.empty` (FS0764 names it).
  Added: `ServerCoverage.withWithdrawn`.
- **`CoverageFinding` gains `ServerCapabilityWithdrawn of capability`**, declared between
  `UnregisteredServerFunction` and `ServerGateRefusesCapability`. An exhaustive `match` over
  `CoverageFinding` gains an arm; `Demanded.describe` reads it as "a handler this program can reach
  needs server capability '…', whose performer this host has withdrawn".
- **A behaviour a host can observe:** under `OpPerformance.Performed`, once the op performer is
  revoked, `Controls.coverage` / `DurableControls.coverage` carry `ApplyOps` in `Withdrawn` and leave
  the gate the registry's, so the demanded-effect check reports
  `CoverageFinding.ServerCapabilityWithdrawn "ApplyOps"` where 0.7.1's D28 reported
  `ServerGateRefusesCapability "ApplyOps"`, and `coverage.Gate "ApplyOps"` answers what the
  registry's gate answers instead of `false`. A withdrawn capability is reported before the gate is
  asked, so a session both suspended and revoked reports the op arm as withdrawn.

**What did not move:** a suspended session still reads as `ServerGateRefusesCapability`; a revoked
host performer still reads as `UnregisteredServerFunction`; with nothing revoked, and under
`OpPerformance.InMemory`, coverage and findings are what they were. Every signature, the control
stream and its monotonicity, the wire, every fixture and demanded-document byte, and every proof
statement are unchanged.

**What a consumer does about it:** add `Withdrawn = Set.empty` to a full `ServerCoverage` literal; add
an arm for `ServerCapabilityWithdrawn` to an exhaustive match over `CoverageFinding`; and a consumer
that branched on the op performer's withdrawal as `ServerGateRefusesCapability "ApplyOps"`, or read
`coverage.Gate "ApplyOps"` to detect it, reads `ServerCapabilityWithdrawn "ApplyOps"` /
`coverage.Withdrawn` instead.

### Rides the draft: the durable tier journals the plan's entry read; the op performer and its contracts see the run's prefix; a facet per effect kind; contracts compose (Phase 2165)

**Class: breaking**, which is the class the draft already carries, so it rides `0.8.0` rather than
advancing it (no `v0.8*` tag exists). The surface guard would class this breaking on its own: a DU
case changes its payload type and a record field its type, which every consumer that constructs or
reads them meets at compile time. `DECISIONS.md` D39 records what was decided; this entry records
what a consumer pays.

#### What changed shape

- **`OpPerformance.Performed` carries `OpPrefix<'Node> -> 'Node -> 'Op -> Result<JVal, string>`** —
  the run's PREFIX is handed first (F-RECEIPTS). `OpPrefix<'Node>` is new: `Before`, the planned
  state the op was applied to, and `Receipts`, the receipts of the op stages performed before it in
  the run, in perform order — under the durable interpreter a served stage's recorded receipt among
  them. `OpPerformance.performedBy` keeps its signature and lifts a prefix-blind performer;
  `performedWithoutReceipt` likewise; `performedWithPrefix` is the new form that reads it. A consumer
  that constructs `Performed` directly, or pattern-matches it to call the closure, adds the argument.
- **`OpContract.Holds` is `OpPrefix<'Node> -> 'Node -> 'Op -> JVal -> bool`**, so a contract can
  state what an op owed. `OpContract.at name holds` builds a contract over the planned state, the op
  and the receipt alone — the shape every contract had. `OpContract.check` takes and returns a
  prefix-aware performer.
- **`OpPerformance.performedChecked` takes a LIST of contracts** (F-CONTRACTS), composed by Program
  through the new `OpContract.checkAll`: checked in declaration order, the first that rejects names
  the refusal, the empty list being the performer unchecked. A consumer that passed one contract
  wraps it in a list; one that nested `OpContract.check` by hand lists them instead, first declared
  first.
- **`PerformerFacets` gains `OpKinds: Map<string, IdempotencyFacet>`** (F-FACET). `PerformerFacets.none`
  carries the empty map; a full record literal adds `OpKinds = Map.empty` (FS0764 names it).
  `PerformerFacets.isOpPerformerDeclared` is also true when any kind is declared, and
  `PerformerFacets.opPerformerFacet` — the ARM's static reading — is the meet over every kind
  declared and the whole-performer declaration where one was made, so a host that declares a
  non-idempotent kind reads the arm as non-idempotent for the derivation whatever the other kinds
  say.

#### What was added

- **The entry read (F-ENTRY):** `EntryReader` (`string -> (unit -> Result<JVal, string>) -> Result<JVal, string>`,
  the shape of `ExtentReader`), `EntryReader.live`, `EntryReader.Capability` = `"ReadEntry"`,
  `Durable.EntryReadCapability`, and **`Durable.runReading`** — `runWith` whose witness argument is a
  function of this run's `EntryReader`. A state witness whose `Apply` reads the world builds itself
  over the reader; the read is journaled at its ordinal in the one cursor sequence under `ReadEntry`
  with the read's name as subject and the host's answer as its completed value, and a re-entry of the
  same invocation is served it. **The journal port gains no case:** `JournalEntry` is unchanged and a
  journal written before this phase replays unchanged; what is new is a CAPABILITY value the entries
  carry, which is the same route `RunQuery` (1905) and `ReadExtent` (1991) took. `DurableCode.EntryReadDiverged`
  = `"durable-entry-read-diverged"` and `DurableCode.entryReadDiverged subject`: the refusal a resume
  meets when its plan would read another subject at a recorded read's ordinal, or reach a stage where
  the record holds a read — naming the read, before any stage. `runWith`, `run`, `arm`, `stepVia`
  and the controls-aware forms are `runReading` over a witness that ignores the reader, and are
  unchanged in signature and behaviour.
- **Per-kind facets:** `DurableServices.declaringOpKind`, `PerformerFacets.declareOpKind`,
  `PerformerFacets.opFacetOf kinds`, `PerformerFacets.meet`, `Durable.opKinds` (the argument names an
  op's reach declares, Program's `destination` aside). The durable wrapper reads each op stage's facet
  as `opFacetOf (opKinds state op)`, so a crash inside a write declared idempotent closes its window by
  re-invoking while one inside a push declared non-idempotent is refused, under one declaration. A host
  that declared the whole performer and no kinds is read exactly as before.
- **The prefix at the performer:** `OpPrefix`, `OpPrefix.atEntry`, `OpPerformance.performedWithPrefix`,
  `OpContract.at`, `OpContract.checkAll`.
- **Proofs:** `Staging.fst` gains `entry_read` and the theorems `entry_read_served`,
  `entry_read_diverged_refused`, `entry_read_unrun_is_live`, `resumed_plan_observes_entry`;
  `proofs/oracle/Staging.fs` is re-extracted (additive); `proofs.json` gains their rows and two stated
  model-bridge assumptions; `DurableInterpreterTests` is the host.

#### What did not move

- **A host whose plan reads nothing pays nothing at run time:** `runWith` journals no read, the
  ordinals are what they were, every recorded journal decodes and replays unchanged, and the wire —
  the program wire specification, its corpus, every handler-document and demanded-document byte — is
  untouched.
- **A host that re-supplied the dead run's entry read itself keeps working** and is no longer
  required to: under `runReading` the record is Program's.
- **The facet derivation (`Facets.ofEffect` and the declaration check) keeps its signatures.** With
  no kind declared it derives exactly as before.

#### What a consumer does about it

Add the prefix argument where `Performed` is constructed or its closure called; wrap a single
contract in a list at `performedChecked`; add `OpKinds = Map.empty` to a full `PerformerFacets`
literal; rewrite a contract literal as `OpContract.at`, or add the prefix argument to its `Holds`.
A host whose plan reads the world moves to `runReading`, builds its witness over the reader under a
name of its own for the read, and drops any re-supply of the dead run's read it did by hand; a host
whose op vocabulary mixes idempotent and non-idempotent effects declares them apart with
`declaringOpKind` and names each op's kinds in its reach.

### Rides the draft: a leaf can declare itself opaque (Phase 2130)

**Class: breaking**, the class the draft already carries, so it rides `0.8.0` rather than advancing it
(no `v0.8*` tag exists, and nothing public pins `0.8.0`). `DECISIONS.md` D40 records what was decided.

- **`LeafDeclaration` gains `Opaque: OpaqueLeaf option`** (`OpaqueLeaf` is `{ Reason; Name }`): a leaf
  that is an escape no walk can see into says so, with a reason class such as `in-process`. A full
  record literal adds `Opaque = None` (FS0764 names it). Added: `LeafDeclaration.none` (declares
  nothing) and `LeafDeclaration.opaque reason name` — build from these and the next member is not a
  compile break.
- **`DemandedProjection` gains `OpaqueLeaves: OpaqueLeaf list`**, which `ofTree`, `ofAction` and
  `union` fill, distinct and sorted by reason then name. The document gains
  `"opaqueLeaves":[{"reason":…,"name":…}]` between `iterations` and `server` and moves to
  **version 8**; `decodableVersions` is `[8]`. A program whose witness declares no opaque leaf emits
  `"opaqueLeaves":[]` and nothing else in its document moves — but its bytes do, so a version-7
  document is refused by version and a signed envelope over one is re-signed. This repository's
  `conformance/demanded-effect-projection.json` moved to version 8 by hand, to exactly the encoder's
  bytes, with five vectors for the member (carried, an unknown reason class carried, missing, out of
  order, an undeclared member inside an entry); the UI tier's generator re-emits it at its raise. The
  signed envelope's drift reports an opaque leaf on either side.
- **`HostCoverage` gains `Opaque: Set<string>`** — the reason classes the host accepts running, empty
  in `HostCoverage.nothing`. Added: `HostCoverage.acceptingOpaque`. **`CoverageFinding` gains
  `UnacceptedOpaqueLeaf of reason * name`**, declared after `UncoveredStateNamespace`: every opaque
  leaf whose class the host has not accepted is reported, and no effect policy lifts it. A full
  `HostCoverage` literal adds `Opaque = Set.empty`; an exhaustive match over `CoverageFinding` gains an
  arm.

**What did not move:** every program whose witness declares no opaque leaf folds, budgets, replays,
undoes and projects exactly as before, apart from the document's version and its one empty member; no
fold path reads the declaration; the program wire specification, its corpus and every proof statement
are unchanged (the demanded document is not governed by the specification).

**What a consumer does about it:** add `Opaque = None` to a full `LeafDeclaration` literal (or build
from `LeafDeclaration.none`), `Opaque = Set.empty` to a full `HostCoverage` literal and
`OpaqueLeaves = []` to a full `DemandedProjection` literal; add an arm for `UnacceptedOpaqueLeaf` to an
exhaustive match over `CoverageFinding`; re-emit stored demanded documents and re-sign envelopes over
them. **A witness that starts declaring a leaf opaque** changes what its hosts' coverage reports: each
host reports the escape until it calls `HostCoverage.acceptingOpaque` with the class — the adopting
change states that migration for its hosts.

### Rides the draft: a plan's read is typed `Unavailable`, decoded by the store's own codec, memoised by content, and visible to the commit step (Phase 2175)

**Class: additive.** Every member below is new; no existing type gains a field or a case, no
signature moves, and no behaviour of an existing call changes. The class is read off the diff by
hand — no existing type, member or case is touched — because the shipped gate carries no surface
differ. The draft is already breaking, so an additive change rides `0.8.0` and moves no number.
`DECISIONS.md` D41 records what was decided; this entry records what a consumer pays.

#### What was added

- **The vocabulary (`ServerEffect.fs`):** `Read<'T>` (`Available of 'T` | `Unavailable of
  ReadUnavailable`), `ReadUnavailable` (`Subject`, `Cause`), `ReadCause` (`NotRead of reason` — the
  store could not be read, in the host's words — | `Undecodable of codec * reason` — the store
  answered and its own codec refused it), `ReadCodec<'T>` (`Name`, `Decode: string -> Result<'T,
  string>`), and the modules `ReadCause.describe`, `ReadUnavailable.Code` = `"read-unavailable"`,
  `ReadUnavailable.describe`, `ReadUnavailable.refusal`, `Read.toOption`, `Read.map`.
- **The run's typed reads (`Durable.fs`):** `Reads`, built per run over the run's `EntryReader`
  (`Reads.Over reader`): `Read(codec, subject, read)` journals the raw read — the content, or the
  host's reason there was none — through the entry reader under `ReadEntry`, and answers the codec's
  decode as `Read.Available` or the cause as `Read.Unavailable`; `Degraded` enumerates the run's
  unavailable reads and `Refusal ()` is the refusal a plan returns for them; `Decodes` counts the
  decodes the codecs ran. `ReadRecord` is the journal record's shape (`ContentMember`,
  `UnavailableMember`, `Malformed`, `encode`, `decode`).

#### What did not move

- **`EntryReader` keeps its shape and its journal record**, so a host on 2165's raw entry read is
  unchanged; `Reads` is a layer over it. `RunQuery` and the store-bound extent read keep their
  fail-closed halts (D41 says why). The journal port gains no case and no capability: a typed read is
  an entry read whose completed value is a `ReadRecord`. The wire — the program wire specification,
  its corpus, every handler-document and demanded-document byte — is untouched, and so is every proof
  statement: a typed read is an entry read to the durable model.

**What a consumer does about it:** nothing, unless it adopts the typed read. A host whose plan reads a
store builds `Reads.Over reader` inside the `witnessOf` it hands `Durable.runReading`, names the
store's codec as a `ReadCodec`, reads through `Read(codec, subject, read)` — returning `Error reason`
from the raw read when the store could not be read, never a default — and refuses at the plan's
commit step on `Refusal ()`. A journal a host wrote with the raw entry reader at the same subject is
not a typed read, and a typed resume over it is refused with `ReadRecord.Malformed`.

## After 0.7.1 — the UI adapters leave this repository (fuaran#2012, DECISIONS.md D32) — BREAKING for the package set

**The package set loses two packages; the four that remain do not move.** `Fuaran.Program.UI` and
`Fuaran.Program.Server.UI` moved to the UI tier's repository, which publishes them under the SAME ids
in its own lockstep version line: their next version is that tier's (a jump from 0.7.1 to its line,
recorded in its own stability file), and **0.7.1 is the last version of either published from this
repository** — this repository's publish workflow no longer packs them. The four core packages'
sources and public surface are unchanged since `v0.7.1`, so nothing here rides a draft slot or
advances `<Version>`: the next cut of this repository is a release of those four alone, whatever it
carries by then.

**What a consumer pays.**

- **A consumer of the core only** (`Fuaran.Program.Bounded`, `.Runtime`, `.Server`): nothing.
- **A consumer of an adapter**: nothing at 0.7.1, which stays published and restorable. To move past
  it, take the adapter at the UI tier's version, which pins this core at its released 0.7.1 — the same
  core bytes, now consumed by package rather than by project reference. The ids, namespaces and
  surface the adapter shipped at 0.7.1 moved file for file.
- **A consumer that took `Fuaran.UI.*` transitively through this repository's packages**: none of the
  four core packages references the UI tier (D18), so there is nothing to lose here.

## 0.7.1 — RELEASED (tagged `v0.7.1`, 2026-10-03) — what the second witness found (Phase 1967)

**Released as 0.7.1, not 0.7.0.** `0.7.0` was this slot's draft number, and drafts of it were packed and resolved while its public surface was still moving (the Phase 1967 work, then the raise onto the newest released lines). A released version names one contract, so the release takes the next patch; `0.7.0` was never tagged and never published, and no consumer should pin it. Everything below describes `0.7.1`.

**Class: breaking**, for `Fuaran.Program.Bounded` and `Fuaran.Program.Server`, and for every
consumer that constructs a witness. `v0.6.0` is tagged, so this cannot ride it.

A second domain instantiated the generic tier: a handler that is a store-mutating VERB — read a
store, write and delete files, publish to a named target — run under the unmodified 0.6.0 fold with
its effects as the `'Op` of `ApplyOps`. It ran correctly and found four things it had to build beside
Program rather than get from it. `DECISIONS.md` D19 records what was decided about each; this entry
records what a consumer pays.

### What broke

- **The action view has a fifth shape.** `ActionView<'Action, 'Expr>` gains `Require of condition:
  'Expr`, the HALTING guard: the condition resolves against the store, the boolean `true` holds and
  changes nothing, and anything else halts the enclosing sequence with a refusal diagnostic. Every
  exhaustive `match` over the view in a consumer stops compiling until it names the shape; a witness's
  `View` need not produce it (the UI witness does not). A leaf's `Refuse` is unchanged and still does
  not halt.
- **`BoundedOutcome` gains `Halted: bool`.** Every full-literal construction of the outcome (FS0764)
  needs the member; `false` on every outcome the UI tier produces. `HandlerAnswer` is unchanged — an
  answered call never halts.
- **`OpWitness` gains `Reach: 'Op -> OpReach`** — the op's named arguments and its destination
  class — so every full-literal witness construction needs the member (FS0764). `OpReach.nothing` is
  the honest answer for an op that names nothing a policy can bound. The UI adapter's witness fills it
  with the nodes a tree op addresses.
- **The demanded document moves to version 5.** The server tier carries a `reach` member — present
  on every tier, `[]` where the reachable ops name nothing — and the reader reads version 5 ONLY, on
  the argument every earlier bump made. **Every signed envelope under version 4 reports `Unreadable`
  drift under this reader**, naming the version: verification is by recomputation, so a signature is
  bound to the document version as well as to the tree. Re-sign. (This repository's own K7 pin was
  re-signed; its tree-hash half is unchanged, byte for byte.)
- **`ServerArgumentPolicy.arguments` / `payloadBytes` / `check` take the op witness** as their first
  argument, because an op sequence now HAS arguments (its ops' reach) and a size (its ops' canonical
  bytes). An `AllowList` or a `Ceiling` declared on `ApplyOps` or `EmitPatch` binds, where before it
  passed vacuously. `DestinationArgument` (`"destination"`) is a reserved argument name: an op's
  destination class is allow-listed under it.
- **`Handler.run` keeps its signature; `Handler.runWith` sits beside it** and takes how the placement
  performs an op (`OpPerformance<'Op>`: `InMemory`, or `Performed of ('Op -> Result<unit, string>)`).
  `ServerServices` gains an `OpPerformance` member (`create` leaves it in memory) and the session's
  arm calls `runWith` with it. Under a registered op performer `ApplyOps` is a STAGED arm: its ops are
  applied in memory while planning and performed after the plan commits, one staged call per op in
  plan order beside the host calls; `Performed` names `ApplyOps` once per op PERFORMED, and a
  part-way failure is a `PerformFailed` under that capability with the prefix that ran reported. The
  durable interpreter runs in memory and does not journal a performed op; that is stated, not
  covered.
- **`ServerDemand` gains `Reach: OpReachDemand list`** (FS0764 on full-literal tiers), and
  `ServerDemanded.ofEffect` reads the witness.

### What did NOT change

- **The program wire.** No schema, no fixture byte and no rule of the program wire specification
  moved; the codec families and the `driver-semantics` scenarios pass byte for byte. The guard is a
  shape of the action algebra, which the specification references and does not spell. The one
  sentence of its §6.2 that a registered op performer reads past — "only `HostCall` is staged" —
  describes the in-memory placement every conformant host had and every UI host still has; carrying
  the performer case into the normative text is a specification act, deliberately not taken here
  (`docs/generic-tier.md` §6).
- **What a UI-tree program does.** Nothing at the UI witness halts (`ui_never_halts`, proved) and the
  UI adapter's ops are performed in memory, so every existing test asserts what it asserted. The UI
  demanded document moved for exactly one class of handler — one whose ops address a node — and
  moved deliberately: the reach rides the new member, at the new version.
- **The proofs.** `BoundedFold.fst` was restated over five shapes and re-proved BEFORE the port
  (D14): the four theorems keep their names and statements, the sequence homomorphism gains a halting
  clause that `fold_no_require_no_halt` makes vacuous for every view without a guard, and the UI
  corollaries are unconditional as before. `Staging.fst` models the op performer and re-proves every
  theorem over the same staged list.

### What a consumer does about it

- A consumer of UI trees takes the adapter as before; its signed envelopes are re-signed.
- A consumer with its own domain adds `Reach` to its op witness — `OpReach.nothing` is legal — names
  `ActionView.Require` in every match over the view (producing it is optional), and, if its ops reach
  the world, registers an `OpPerformance.Performed` and calls `Handler.runWith`. Its guards are
  expressions resolved against the state channel (K4); what a guard needs to read lives there.

### Rides the draft: a deny-list clause on the server argument policy (Phase 1975)

The third witness (a document pipeline under a server placement) found that a domain's LOCKED set had
no spelling in the argument policy except an allow-list over the names that existed before the run —
stale the moment a handler creates a block and then edits it. `docs/generic-tier.md` §3.5 records the
finding; this records what it costs.

- **`ServerConstraintClause` gains `DenyList of argument: string * refused: string list`** in
  `Fuaran.Program.Bounded`. An effect carrying a value under `argument` that the list names is refused
  as `ServerConstraintDefect.OffList argument` — the existing token, so `ServerArgumentPolicy.describe`
  and every refusal a host already reads are unchanged. Beside an `AllowList` on the same argument a
  name on both is refused, in either declaration order; clauses of different kinds are still checked
  in declaration order.
- **What a consumer pays.** Constructing and declaring clauses is additive: no existing clause,
  verdict or document byte moves. A consumer with an EXHAUSTIVE `match` over `ServerConstraintClause`
  stops compiling until it names the new case — a closed union gaining a case is a breaking change of
  its own, which is why this entry says so rather than calling the change additive. It rides this
  slot because the slot is already breaking and untagged: a change of no higher class than the draft
  carries does not advance it.
- **The demanded document carries it at version 5, without a move.** The clause encodes as
  `{"clause":"denyList","argument":…,"refused":[…]}` beside the others, with `refused` a sorted set. A
  move exists so a reader cannot take "predates the member" for "walked and empty"; no version-5
  producer before this clause could declare a deny-list, so a document's silence about one is true
  under every producer that wrote version 5, and a reader built before it refuses a document carrying
  one at the clause rather than misreading it. Envelopes signed under the draft need no re-sign.

### Rides the draft: the contract's three-way cut (Phase 1974)

**Class: breaking**, for every consumer that constructs a witness, registers an op performer, or
names the witness types — the same class this slot already carries, so it rides rather than
advancing. `v0.6.0` is the newest tag and nothing public pins `0.7.0`; a draft slot moves only for a
change of a HIGHER class than it carries. (The phase that filed this change expected `0.8.0`; the
draft-slot rule above is what decides, and it says ride.) The third witness (`docs/generic-tier.md`
§3.11) measured the contract and found its centre is a state with an op algebra over it, not the
tree; `DECISIONS.md` D20 records the cut.

- **`ProgramWitness` is `{ State; Walk; Dispatch }`, typed `ProgramWitness<'Node, 'Op, 'Walk,
  'Dispatch>`.** `StateWitness<'Node, 'Op>` (required — `Stream`, `Reach`, `AbsoluteTarget`,
  `Canonical`, `Diff`, `View`) replaces `OpWitness`; `WalkWitness<'Node>` (`Nodes`, `Traverse`,
  `Cost`, `QueryReaders`) and `DispatchWitness<'Node, 'Action, 'Expr, 'Store, 'Effect>` (`Handlers`,
  `Events`, `Resolve`, `Action`, `Expr`, `Store`, `Effect`) replace `TreeWitness` and the top-level
  sub-records. An unfilled position holds `Unfilled`. `FullWitness<…>` names the all-three shape.
  `TreeWitness` and `OpWitness` are gone.
- **Every core signature names the axes it reads.** The walk readers (`Budget.treeCost`,
  `QuerySchema.readersOfTree`) take a composition with a `WalkWitness`; the tree readers that also
  read handlers (`Demanded.ofTree` / `check`, `Resolve.resolveTree`, `ServerDemanded.ofTreeAndHandlers`
  and the signing/verifying wrappers, `Replay.ofTreeAndHandlers`, `Harvest.ofProgram`,
  `ServerServices.Witness`) take a `FullWitness`; the action and client-effect codecs, `HandlerWire`,
  `Replay.admit` / `postureOf` / `withPostures` and `Harvest.ofRegistration` take a composition with a
  `DispatchWitness`; `BoundedActions.run` / `runInert`, `Budget.actionCascadeCost`,
  `Demanded.ofAction`, `Handler.run` / `runWith`, `Durable.run` and `ServerDemanded.ofHandler` /
  `ofHandlers` run under every composition, reading the dispatch position through the new
  `IDispatchPosition` (`DispatchPosition.fold`). `SignedEnvelope.sign` / `verify` / `treeHash` take
  the `StateWitness`; `ServerArgumentPolicy.*` takes the `StateWitness`.
- **The op-channel guard.** `OpView` (`Edit | Require`) and `StateWitness.View`; a guard is resolved
  against the planned state, never staged or performed, and its refusal is the `ApplyOps` arm's
  `Failed` with the domain's reason verbatim. `OpView.edits` fills `View` for a domain with none.
- **The performer is handed the state.** `OpPerformance<'Node, 'Op>`; `Performed of ('Node -> 'Op ->
  Result<unit, string>)`; `performedBy` takes the same. The state is the planned state with the op
  applied. `Performed` and the `PerformFailed` prefix report are unchanged.
- **A dispatch-less composition** runs handlers of `Handler<Nothing, 'Op>` over `ServerStore<'Node,
  unit>`; a landing slot there is refused while planning as `Handler.NoBindingChannel`
  (`"no-binding-channel"`), the one new halt reason.
- **The UI adapter** exposes `UiWitness.state`, `.walk` and `.dispatch` in place of `.ops` and
  `.tree`; `UiProgramWitness` is a `FullWitness`.

**What did NOT change:** no wire member, no fixture byte, no demanded-document byte for any
composition that fills the dispatch axis, no proof statement (the staging model gained three
theorems and restated its arm; every earlier theorem keeps its statement), and the UI tier's
behaviour, byte for byte through the parity suite and the Fable leg. No envelope needs re-signing.

**What a consumer does about it:** `docs/migrations/phase-1974.md` — one page, a diff per file.

The slot stays a DRAFT: tagging `v0.7.0` is the release gesture, a separate recorded act.

### Rides the draft: selection and bounded iteration (Phase 1976)

**Class: breaking**, for every consumer that matches exhaustively on `ActionView` or `OpView`,
constructs a `StoreWitness`, or names `OpView` in a signature — the class this slot already carries,
so it rides rather than advancing. `v0.6.0` is the newest tag and nothing public pins `0.7.0`. The
second witness's re-run found the core had sequence and abort but neither the selection nor the
bounded iteration D1 and D2 charter, and `DECISIONS.md` D21 records what was decided; this entry
records what a consumer pays.

- **`ActionView` has two more shapes:** `Choose of entry: 'Expr * whenTrue: 'Action * whenFalse:
  'Action * exit: 'Expr option` and `Repeat of bound: Bound<'Expr> * body: 'Action`, with
  `Bound<'Expr> = Literal of count: int | Parameter of count: 'Expr * lo: int * hi: int`. Every
  exhaustive match over the view gains two arms (the fold, the budget, the demanded projection and
  the replay classification in this repository; any consumer's own walk).
- **`OpView` is `OpView<'Op>`** and has two more shapes: `Choose of entry: 'Op * whenTrue: 'Op list
  * whenFalse: 'Op list * exit: 'Op option` and `Repeat of count: int * body: 'Op list`.
  `StateWitness.View` is `'Op -> OpView<'Op>`; `OpView.edits` still fills it for a domain with none,
  and `OpView.beneath` enumerates the ops under a flow op.
- **`StoreWitness` gains `Read: string -> 'Store -> JVal option`** — the one member a reversible run
  uses, and the only reader of it. `Map.tryFind` for a map-shaped store; the UI adapter reads its
  `State` key back through the binding resolver.
- **The fold's new halt reasons**, each a `BoundedDiagnostic.Refused` carrying the branch's or the
  repeat's own description: `the branch condition did not resolve to a value`, an errored condition's
  own text, `the exit assertion did not hold after the true arm`, `the exit assertion held after the
  false arm`, `the exit assertion did not resolve to a value`, `the exit assertion errored: …`,
  `the repeat's bound is outside its declared range`, `… did not resolve to a count`, `… did not
  resolve to a value`, `the repeat's bound is negative`. On the op channel the `ApplyOps` arm's
  `Failed` carries `the exit assertion did not hold after the true arm: <the assertion's refusal>`,
  `the exit assertion held after the false arm`, and `the repeat's count is negative`.
- **The budget prices the shapes:** a branch at `1 + max(arms)`, a repeat at `1 + bound × body` (a
  parameter bound at the top of its range), in the saturating arithmetic the module already used.
  `Budget.satAdd` / `satMul` are unchanged in meaning and now sit above `actionCascadeCost`.
- **The argument policy reads beneath a flow op:** `ServerArgumentPolicy.reachOfOp` returns the
  reach of the op AND every op beneath it, so a branch whose untaken arm reaches an off-list path is
  refused, and the demanded document's `reach` carries both arms.
- **The reversible fragment is new API on `BoundedActions`:** `runTraced` (the fold with its
  `Trace`), `reversible` (decided from the tree), `reverse` (the inverse of a run, a `Reversed`
  program) and `runReversed`; `Trace` and `Trace.restorable` sit in `Witness.fs`. `run` and
  `runInert` are unchanged in signature and behaviour.
- **The oracle differentials** map the two shapes (`tests/*/ProofOracleTests.fs`) and the toy
  corpus covers every arm and halt of both; a consumer that mirrors those hosts gains the same arms.

**What did NOT change:** no wire member, no fixture byte, no demanded-document byte for any program
that uses neither shape (the document stays at version 5), no envelope needs re-signing, and the UI
tier's behaviour, byte for byte through the parity suite and the Fable leg — it views nothing as
either shape, proved (`ui_view_no_flow`) and tested over the arm-complete corpus. Every earlier proof
statement keeps its form except Phase 1967's "only a guard halts", which is kept as a corollary for
a view without the new shapes and generalised as `fold_no_halting_shape_no_halt`.

**What a consumer does about it:** `docs/migrations/phase-1976.md` — one page, a diff per file.

### Rides the draft: the undo posture (Phase 1977)

**Class: breaking**, for every consumer that constructs a `StateWitness` as a full literal, and
for every consumer that reads the demanded document or verifies a signed envelope — the class this
slot already carries, so it rides rather than advancing. `v0.6.0` is the newest tag and nothing
public pins `0.7.0`. `DECISIONS.md` D22 records what was decided; this entry records what a consumer
pays.

- **`StateWitness` gains `Undo: 'Op -> UndoClass<'Node, 'Op>`**, with `UndoClass = Inverse of
  ('Node -> 'Op list) | Compensate of ('Node -> 'Op list) | OneWay of reason: string`. A
  full-literal construction gains one line (`FS0764` names it). What to answer: an exact inverse
  computed from the pre-state for an edit that has one, a declared compensation for one that can
  be undone in effect only, and `OneWay` with the domain's reason for a push. The UI adapter
  answers every tree op an exact inverse through `TreeOpDiff.diff`; the obligation an `Inverse`
  carries is K9 (`docs/generic-tier.md` §3.7), and the undo run refuses a witness that breaks it.
- **The demanded document moves to version 6:** the server tier carries `undo`, one posture per
  reachable handler (`{"handler":…,"undo":"reversible"|"compensable"|"one-way"|"unknown",
  "reasons":[{"stage":n,"defect":…}]}`), present and empty where no handler contributed.
  `Demanded.decodableVersions` is `[6]`: a version-5 document is refused naming the version, never
  read through this lens. Every envelope signed under version 5 reports `Unreadable` drift naming
  the version; a re-sign is the remedy, and this repository's K7 pin was re-signed over the same
  tree.
- **`ServerDemand` gains `Undo: UndoPosture list`**, so a full-literal construction of a server
  tier gains one line; `UndoPosture` and `UndoReasonDemand` are new in `Demanded.fs`.
- **New API on the server placement:** `Handler.runPlanned` (the outcome beside the `UndoPlan` a
  run leaves — `UndoStep.Edit | Compute | Reached | Emitted`), `Undo.posture` / `reasons` /
  `postureOf` / `withPostures` / `ofTreeAndHandlers`, and `Undo.run` with its `UndoRefusal`
  (`undo-one-way-step`, `undo-undecidable-step`, `undo-inverse-drift`, `undo-uncommitted-plan`).
  `Harvest.ofProgram` and `ofRegistration` join the undo posture beside the replay posture.
- **`Handler.runWith` and `run` are unchanged in signature**; the compute stage now runs the fold
  traced, which `traced_agrees` and the parity suite say answers the same outcome.
- **The oracle project gains `Undo.fs`** (generated from `proofs/Undo.fst`) and the proof leg a
  fifth module; `Staging.fs` is re-extracted for the trail.

**What did NOT change:** no wire member of the program wire specification, no fixture byte, and
the UI tier's behaviour, byte for byte through the parity suite and the Fable leg. A demanded
document for a program with no server tier changes only its version number; one with a server tier
gains `"undo":[]` where no handler contributed. Every earlier proof statement keeps its form.

**What a consumer does about it:** `docs/migrations/phase-1977.md` — one page, a diff per file.

### Rides the draft: a performed op is journaled like a host call (Phase 1980)

**Class: breaking**, for a consumer that constructs a `JournalEntry` or a `PerformerFacets` as a
full literal (a host's persistent effect journal; nothing in this repository outside the two files
that define them), and for every caller of the facet derivation — the class this slot already
carries, so it rides rather than advancing. `v0.6.0` is the newest tag and nothing public pins
`0.7.0`. `DECISIONS.md` D23 records what was decided and why the specification does not move; this
entry records what a consumer pays.

- **`JournalEntry` gains `Subject: string option`** — `None` for a host call; for a performed op
  stage the content address (`sha256:` + digest) of the op's canonical form, off the state axis's
  `Stream.Encode`. A host whose journal persists entries stores and returns the member; `Journal.none`
  and `Journal.inMemory` already do. `Journal.subjectOf` reads it beside `capabilityOf`, and
  `Journal.describe` renders it between the capability and the phase tag for an op stage only, so
  every host-call line a reader pinned reads as it did.
- **`PerformerFacets` gains `OpPerformer: IdempotencyFacet option`**, with
  `PerformerFacets.declareOpPerformer` / `isOpPerformerDeclared` / `opPerformerFacet` and
  `DurableServices.declaringOpPerformer`. Undeclared reads `NonIdempotent`, as an undeclared host
  function does.
- **`Durable.runWith` sits beside `Durable.run`** and takes the placement's `OpPerformance` after its
  registry; `run` is `runWith` in memory, unchanged in signature and behaviour. Under a registered op
  performer every op stage is journaled under `ApplyOps` at its ordinal in the ONE sequence the host
  calls share — attempted before the performer, decided after — served on replay, refused undecided
  by default, re-invoked only under `acceptingIndeterminateReplay` (an `Overrides` record under
  `ApplyOps`) or a performer declared `Idempotent`, and refused as `durable-replay-divergence` where
  a recorded ordinal holds another op. `Durable.arm` passes the host's `ServerServices.OpPerformance`,
  so a session's durable step covers its ops with no change at the call site. `DurableControls.runWith`
  is the same beside `DurableControls.run`. `Durable.opSubject` and `Durable.OpStageCapability` are
  new and public, so a host can compute the subject it will find in its journal.
- **The facet derivation takes the performance:** `Facets.ofEffect` / `ofHandler` / `ofHandlers` /
  `declare` / `checkDeclaration` and `Durable.guarantees` / `declaration` / `checkDeclaration` gain
  an `OpPerformance<'Node, 'Op>` argument before the handler(s). Pass `OpPerformance.InMemory` to
  keep every answer a caller had; pass the registered performance and `ApplyOps` is derived on a host
  call's terms — strict may lose, accepting may duplicate, exactly-once only where the op performer
  is declared idempotent — with `checkDeclaration` reporting an undeclared op performer as
  `facet-undeclared-performer` under `ApplyOps`. `Facets.undeclaredOpPerformer` is new.

**What did NOT change:** no wire member, no fixture byte, no demanded-document byte, no envelope
needs re-signing, and the UI tier byte for byte through the parity suite and the Fable leg — in memory
nothing is performed and nothing new is journaled, which `DurableInterpreterTests` pins against the
journal's own rendering. The program wire specification is unchanged (D23 item 5: the journal is a
host port, not a wire artefact; §7.1 is checked and holds). Every earlier proof statement keeps its
form; `Staging.fst` gains the durable discipline — eight theorems over the same staged list — and its
extraction is re-emitted for them.

**What a consumer does about it:** a host with a persistent journal adds `Subject` to its entry
construction (`None` where it has only ever journaled host calls); a domain whose ops reach the world
calls `Durable.runWith` with the performance it already hands `Handler.runWith`, declares its op
performer's idempotency, and passes the same performance to the facet derivation; a UI-tier consumer
changes nothing.

### Rides the draft: an op performer's claim is checked (Phase 1981)

**Class: breaking**, for every consumer that registers an op performer — the payload of
`OpPerformance.Performed` changes type — which is the class this slot already carries, so it rides
rather than advancing. `v0.6.0` is the newest tag and nothing public pins `0.7.0`. `DECISIONS.md` D24
records what was decided and why the specification does not move; this entry records what a consumer
pays.

- **`OpPerformance.Performed` carries `'Node -> 'Op -> Result<Fuaran.Core.JVal, string>`** — the
  performer answers a RECEIPT, what it says it did, instead of `unit`. `OpPerformance.performedBy`
  takes the receipt-answering shape. A performer with nothing to say registers through the new
  `OpPerformance.performedWithoutReceipt`, whose receipt is the inert empty object the staged call
  always answered — the one-line migration for every existing caller.
- **`OpContract<'Node, 'Op>` is new** — `{ Name; Holds: 'Node -> 'Op -> JVal -> bool }` — with
  `OpContract.describe` (`return-contract:<name>`, the vocabulary `ReturnContract.describe` has) and
  `OpContract.check`. **`OpPerformance.performedChecked contract perform`** registers a performer with
  its contract composed, on `ServerEffectRegistry.registerChecked`'s terms: a receipt the contract
  rejects is `PerformFailed("ApplyOps", "return-contract:<name>")`, the handler rolled back and the op
  absent from `Performed`.
- **The durable journal records the receipt** as an op stage's `Completed` value, and a
  contract-rejected receipt as `Refused` at its ordinal; a host reading its journal's values for op
  stages sees the receipt where it saw `{}`. `Durable.runWith`'s signature is unchanged.
- **`Handler.runWith` / `Handler.run` / `Durable.run` / the facet derivation** are unchanged in
  signature; the facets read `Performed _` and are indifferent to the payload.

**What did NOT change:** no wire member, no fixture byte, no demanded-document byte, no envelope
needs re-signing, and the UI tier byte for byte through the parity suite and the Fable leg —
`InMemory` is untouched. The program wire specification is unchanged (D24 item 6). Every earlier proof
statement keeps its form; `EffectGate.fst` gains `op_contract` / `check_op` and the theorems
`check_op_is_check_return`, `op_token_checked`, `op_return_contract` and `uncontracted_is_direct`, and
its extraction is re-emitted for them.

**What a consumer does about it:** a domain whose op performer answered `Ok ()` wraps it in
`OpPerformance.performedWithoutReceipt` and changes nothing else; a domain whose policy is enforced
against reach has its performer answer what it touched and registers through `performedChecked` with
a contract that reads the receipt against the op's reach (the in-repo verb witness's
`Receipt.withinReach` is the pattern); a UI-tier consumer changes nothing.

### Rides the draft: the outcome names its arms, a state-only handler document, and a numeric ceiling (Phase 1982)

**Class: breaking**, the class this slot already carries, so it rides rather than advancing: `v0.6.0`
is the newest tag and nothing public pins `0.7.0`. `DECISIONS.md` D25 records what was decided and
why neither the specification nor any theorem statement moves.

- **`HandlerOutcome` gains `Flow: FlowDecision list`**, and `HandlerTally` gains the same member, so
  every full-literal construction of either needs it (FS0764). `[]` is the honest value for a
  handler that uses no branch and no repeat. `FlowDecision` (`Chose of bool` | `Repeated of int`) and
  `FlowDecision.ofTrace` are new.
- **`ServerConstraintClause` gains `AtMost of argument: string * limit: int`**, so every exhaustive
  match over the clause stops compiling until it names the case. The demanded document carries it as
  `{"clause":"atMost","argument":…,"limit":…}` at version 6 (no version move).
- **`ServerArgumentPolicy.arguments` reads a host call's integer members** as decimal text, beside its
  string members. An allow-list or deny-list declared on such a name now binds where it passed
  vacuously before.
- **`HandlerWire`'s codecs, `Replay`'s functions and `Harvest.ofRegistration` take the dispatch
  position at any composition** (`#IDispatchPosition`) where they took `DispatchWitness`. Every
  existing caller compiles unchanged.
- **New public members:**
  - `HandlerWire.contentAddress`;
  - `SignedEnvelope.signAddressed` / `verifyAddressed`;
  - `ProgramWire.decodeActionIn` / `replayDefectsOfActionIn`.
- **`SignedEnvelope.sign` / `verify`** keep their signatures and their bytes. `verify` now
  evaluates the walk before the key checks rather than after, which a pure walk cannot observe.

**What did NOT change:**
- no wire member, no fixture byte, and no outcome-document byte (`HandlerReport` does not carry
  `Flow`);
- no demanded-document byte for any registry that declares no `AtMost`;
- no envelope needs re-signing, and no proof statement moves;
- the UI tier, byte for byte through the parity suite and the Fable leg.

**What a consumer does about it:**
- A full-literal `HandlerOutcome` or `HandlerTally` gains `Flow = []`.
- An exhaustive match over `ServerConstraintClause` gains the `AtMost` arm.
- A domain that fills only the state axis can now encode, address and sign its handlers. It gives
  its `Stream.Decode` the inverse of `Stream.Encode` if it had none.
- A UI-tier consumer changes nothing.

### Rides the draft: the op performer is revocable (Phase 1983)

**Class: additive** — new members, and one refusal path that a session reaches only by recording a
revoke of the reserved key. It rides the draft rather than advancing it: `v0.6.0` is the newest tag
and nothing public pins `0.7.0`. `DECISIONS.md` D26 records what was decided and why.

- **`OpPerformance.RegistrationKey`** (`"ApplyOps"`) is new: the reserved key an operator's revoke
  names the op performer by — `Controls.revoke actor reason OpPerformance.RegistrationKey`. No
  registration shape changes; `performedBy` / `performedChecked` / `performedWithoutReceipt` and the
  `OpPerformance` cases are as Phase 1981 left them.
- **`Controls.opPerformerRevocation`, `Controls.opStageRefusal` and `Controls.performance`** are new.
  `Controls.performance record state performance` is the direct interpreter's half beside
  `Controls.apply`: a host running `Handler.runWith` under its own controls passes its op performance
  through it, as it passes its registry through `apply`.
- **`DurableControls.runWith` / `arm` / `stepVia` refuse an op stage once the op performer is
  revoked** — at the stage's ordinal, before it is attempted, as
  `PerformFailed("ApplyOps", "control-performer-revoked")` with the prefix that ran reported, and a
  `ControlRefusal.Revoked("ApplyOps", actor, reason)` in `Refusals`. A refused stage writes no
  effect-journal entry; a resumed run serves its recorded prefix and refuses the first unrecorded
  op stage. Their signatures are unchanged, and so are `Durable.runWith` / `run` / `arm`.
- **A behaviour a host already recording revokes can observe:** a session whose stream ALREADY holds
  a revoke of `"ApplyOps"` (a host function of that name, before this phase) now also has its op
  stages refused. One revoke withdraws both arms; that is the over-broad direction, deliberately.
- **`Controls.describeRefusal` renders a revocation as "'<capability>' refused — its performer was
  withdrawn by …"** where it said "reads as unregistered": true of a host call, false of an op stage,
  so the one rendering now says what holds of both. A log-safe string, not a wire member.

**What did NOT change:** no wire member, no fixture byte, no demanded-document byte, the control
stream's encoding, `Controls.step` (no arm removes a key from `Revoked`; monotonicity unchanged), no
proof statement, and the UI tier byte for byte — in memory there is no op performer to withdraw. A
session that records no revoke of the key runs byte-identically, in memory and durably, journal
entry for entry.

**What a consumer does about it:** nothing, unless it means to withdraw ops. An operator does so with
`Controls.revoke actor reason OpPerformance.RegistrationKey`. A host that drives the direct
interpreter under its own controls adds `Controls.performance` beside its `Controls.apply`.

### Rides the draft: coverage reads the op performer (Phase 1986)

**Class: breaking, for one member** — `Controls.coverage` gains a parameter. It rides the draft
rather than advancing it: the draft is already of the breaking class (see the head of this entry),
`v0.6.0` is the newest tag and nothing public pins `0.7.0`. `DECISIONS.md` D28 records what was
decided and why, including why the parameter was preferred to a second function.

- **`Controls.coverage state registry performance`** — the placement's `OpPerformance` is the new
  third argument. A call site that passed two arguments stops compiling until it names how its
  placement performs ops; `OpPerformance.InMemory` reproduces the old answer exactly.
- **`DurableControls.coverage controls host` keeps its signature** and reads `host.OpPerformance`
  from the host record it already took.
- **A behaviour a host can observe:** under `OpPerformance.Performed`, once the op performer is
  revoked (`Controls.revoke actor reason OpPerformance.RegistrationKey`), coverage's gate refuses
  `ApplyOps`, so a demanded-effect check over a handler that carries an op reports
  `CoverageFinding.ServerGateRefusesCapability "ApplyOps"` where it reported nothing. That is the
  revoke's effect being reported, not a new effect: the op stage was already refused at run time
  (Phase 1983). Under `OpPerformance.InMemory` nothing changes — the apply is the effect and there
  is nothing to withdraw.

**What did NOT change:** `ServerCoverage`, `CoverageFinding` and `Demanded.checkProjection` (no
member, no arm), no wire member, no fixture byte, no demanded-document byte, the control stream,
`Controls.step` and its monotonicity, no proof statement. With the op performer not revoked, coverage
is the registry's coverage under the controls exactly as before, whatever else is in force.

**What a consumer does about it:** a direct caller of `Controls.coverage` passes its placement's
op performance as the third argument (`OpPerformance.InMemory` if it performs none). A consumer that
branches on coverage findings should expect `ApplyOps` in a gate finding when an operator has
withdrawn the op performer; D28 says why it is a gate finding rather than an absence.

### Rides the draft: `Each` over a literal collection (Phase 1990)

**Class: breaking**, for every consumer that matches exhaustively on `ActionView`, `OpView`, `Trace`
or `FlowDecision`, constructs an `ActionWitness` or a `StateWitness`, or calls `OpView.beneath` — the
class this slot already carries, so it rides rather than advancing. `v0.6.0` is the newest tag and
nothing public pins `0.7.0`. A loop whose body depends on which iteration it is in could not be
written (D21 gave `Repeat` no index, for the reversal argument); `DECISIONS.md` D29 records what was
decided; this entry records what a consumer pays.

- **`ActionView` has an eighth shape:** `Each of collection: JVal list * placeholder: string * body:
  'Action` — per-element iteration over a LITERAL collection, lowered by substitution: the body runs
  once per element with that element written over the placeholder, as a sequence. Every exhaustive
  match over the view gains an arm (the fold, the budget, the demanded projection, the replay
  classification, the fragment and the inverse in this repository; any consumer's own walk).
- **`OpView<'Op>` has a fifth shape:** `Each of collection: JVal list * placeholder: string * body:
  'Op list`. `OpView.edits` still fills `View` for a domain with none.
- **`ActionWitness` gains `Substitute: string -> JVal -> 'Action -> 'Action` and `Placeholders:
  'Action -> string list`; `StateWitness` gains `Substitute: string -> JVal -> 'Op -> 'Op` and
  `Placeholders: 'Op -> string list`** (FS0764 on every full-literal construction). `Substitute`
  writes an element over a placeholder throughout the action or op — the domain's own recursion — and
  is called only when an `Each` is met; `Placeholders` answers the names a node's OWN operands read,
  for the scope check. A domain with no placeholders fills them with `fun _ _ x -> x` and `fun _ ->
  []`, which is what the UI adapter does. The obligation on `Substitute` — the substituted action or
  op views as the original does, shape for shape — is stated in `proofs/README.md` and tested at the
  toy witness.
- **`OpView.beneath` takes the substitution:** `beneath view substitute op`, because the ops beneath
  an `Each` are its SUBSTITUTED elements — the policy must see every address a placeholder stands for.
  `ServerArgumentPolicy.reachOfOp` passes the state witness's; a consumer calling `beneath` directly
  adds the argument. `OpView.lowered` / `StateWitness.lowered` / `ActionWitness.lowered` are the
  lowered forms, public.
- **`Trace` gains `Each of elements: Trace list`** — the elements that ran, under their own
  constructor; `Trace.restorable` reads it; the inverse of an `Each` run is a `Reversed.Sequence`.
  **`FlowDecision` gains `Iterated of count: int`**, reported from both axes.
- **Two new refusals, both at validation and never mid-run**, each a `BoundedDiagnostic.Refused` (the
  fold, carrying the program's description) or the `ApplyOps` arm's `Failed` (the handler): `placeholder
  '<name>' is read outside any Each that binds it` and `placeholder '<name>' is already bound by an
  enclosing Each`. `BoundedActions.run` / `runTraced` refuse at entry with nothing run; `Handler`'s
  op planning refuses before its first op. `ScopeDefect` and the static walks
  (`BoundedActions.scopeDefects`, `StateWitness.scopeDefects`, `OpView.scopeDefects`,
  `ActionWitness.scopeDefects`) are public, for a host that validates at registration.
- **The budget prices an `Each` as its lowered form** — the body's cost once per element, summed, no
  step for a bound — so the driver's gate refuses an over-size `Each` before its first element.
- **The oracle differentials** map the shape lowered (`tests/*/ProofOracleTests.fs`); the toy corpus
  covers it; the verb domain carries placeholders as `{name}` tokens in its paths and the toy's
  expressions as `Hole`.

**What did NOT change:** no wire member, no fixture byte, no refusal class of the program wire
specification (D29 item 6: the specification references the action and op algebras and does not
spell their shapes; a compute stage's action and an effect's ops travel in the DOMAIN's codec), no
demanded-document byte for any program that uses no `Each` (the document stays at version 6), no
envelope needs re-signing, and the UI tier's behaviour, byte for byte through the parity suite and
the Fable leg — it views nothing as an `Each` (`ui_view_no_flow`, proved and tested over the
arm-complete corpus) and never substitutes. Every earlier proof statement keeps its form; `Each`
takes the sequence's case in each.

**What a consumer does about it:** `docs/migrations/phase-1990.md` — one page, a diff per file.

### Rides the draft: the substrate and the UI tier at their newest releases (2026-10-03)

**Class: breaking, at the dependency floor.** The draft already carries that class, so this rides it.
A change to the contract a package was BUILT against counts here as a change to its own contract
(the versioning policy above). `v0.6.0` is the newest tag, and nothing public pins `0.7.0`.

**The pins move:**
- `Fuaran.UI.*`: `0.86.0` → `0.90.0`.
- `Fuaran.Core.*`: `0.32.0` → `0.34.0`.
- **The evaluator moves to its new id.** `Fuaran.Core.DataFrame` `0.34.0` becomes
  `Fuaran.Compute.DataFrame` `0.37.0`, the id and namespace Core-Compute took at `0.36.0` (its
  DECISIONS D4).

These are the newest released lines, and they agree with each other: `Fuaran.UI` `0.90.0` is built
on exactly `Fuaran.Core` `0.34.0` and `Fuaran.Compute.DataFrame` `0.37.0`.

**What a consumer meets:**
- **The evaluator's types live in `Fuaran.Compute`.** That covers `ColExpr`, `Transform`,
  `EvalError` and `Slot` with their cases, and the `DataFrame` module itself. `DataSource`,
  `Table`, `Cell` and the JSON types stay in `Fuaran.Core`. A file that names them adds
  `open Fuaran.Compute`, or writes `Fuaran.Compute.` where it wrote `Fuaran.Core.`.
- **`ServerEffect.RunQuery` takes the new types.** Its pipeline is `Fuaran.Compute.Transform list`,
  and a query's failure is a `Fuaran.Compute.EvalError`.
- **`ColExpr` gained `Quotient` and `Rounded`** (Core-Compute `0.36.0`). The static query-schema
  walk reads their operands' columns. A consumer's own exhaustive match over `ColExpr` names both.
- **A consumer of the UI adapters raises the UI tier to `0.90.0`**, since the adapters are built
  against it.

**What did NOT change:** no wire member, no fixture byte, no demanded-document byte, no proof
statement, and no envelope needs re-signing.

## 0.6.0 — RELEASED (tagged `v0.6.0`, 2026-09-28) — the core becomes domain-generic (Phase 1896)

**Class: breaking**, for `Fuaran.Program.Bounded`, `Fuaran.Program.Runtime` and
`Fuaran.Program.Server`. `v0.5.0` is tagged, so this cannot ride it.

### What broke

- **The public types gain type parameters.** The three core packages are rebuilt over the witness
  contract of `DECISIONS.md` D18 (`docs/generic-tier.md` §3): one record, `ProgramWitness<'Node,
  'Action, 'Expr, 'Store, 'Op, 'Effect>`, supplies what the algebra asks of a domain, and every type
  that used to name a UI-tier type names a type parameter instead — `BoundedOutcome<'Store,
  'Effect>`, `HandlerArm<'Store, 'Effect, 'Placement>`, `ServerEffect<'Op>`, `Handler<'Action,
  'Op>`, `ServerStore<'Node, 'Store>`, `ServerSession<…>`, `ServerStepOutput<…>`,
  `EffectRegistry<'Effect>` and the rest. The functions over them take the witness (or the part of
  it they read) as their first argument: `BoundedActions.run witness arm nodeId action store
  placement`.
- **The UI tier leaves the dependency graph.** None of the three packages references a
  `Fuaran.UI.*` package any more, declared or transitive, and a test fails if one returns. They name
  the substrate they use directly instead: `Fuaran.Core.Wire`, `.Column`, `.DataFrame`, `.Tree` and
  `.OpStream` — the evaluator at the Core-Compute release 0.34.0, the rest at the 0.32.0 it
  declares. That is the substrate the UI tier this repository now pins (0.86.0) was built on, and
  it is a raise from the 0.21.0 the packages received through the UI tier before: `RunQuery` runs
  the 0.34.0 evaluator, which is linear where 0.21.0 was badly super-linear
  (`docs/runquery-benchmark.md`). A consumer that pins `Fuaran.Core.*` itself meets the substrate's
  own changes at these versions — `Transform.Limit` / `Sort` take slots, `ColExpr` gained `Now`,
  `EvalError` gained `UnpinnedClock` (`docs/dataframe-0.34-surface-diff.md`).
- **The UI-typed transport leaves the core.** The bounded driver, its channel glue and the client
  runtime (`BoundedDriver`, `BoundedConnection`, `Program`), the client-effect destination map, the
  UI's URL floor in the egress classification, and the server session's and durable interpreter's
  EVENT step are UI transport rather than algebra (K8). The core session now starts at
  `ServerSession.dispatchWith` — an action already chosen — and the durable steps take the
  transport's step as a function (`Durable.stepVia`, `DurableControls.stepVia`).
- **The replay classification reads the view** (`ProgramWire.replayDefectsOfAction witness action`)
  instead of an encoded action's wire tags; for every action an encoder can produce, the verdicts
  are unchanged.
- `EffectDestination` is now declared in the core's contract file (same namespace,
  `Fuaran.Program.Runtime`); `EgressPolicy.classify` became `EgressPolicy.classifyWith floor`.

### What did NOT change

- **The program wire.** No schema, no fixture byte and no rule of the program wire specification
  moved: the conformance corpus's codec families and driver-semantics scenarios pass byte for byte,
  run through the generic core and the UI adapter.
- **What a UI-tree program does**, with ONE exception below that comes from the UI tier, not from
  this change. Every other existing test runs, unchanged in what it asserts, through the UI
  instantiation. The signed effect envelope's tree hash moved from the UI tier's SHA-256 to Core's;
  an envelope signed before the move is pinned as a test and still verifies (K7).

### A behaviour a consumer of UI trees inherits from the UI tier raise

The UI tier (0.86.0) resolves a state binding with NO declared default, at a slot nothing has
written, as UNRESOLVED; until then it resolved to the empty value. The adapter follows the tier. On
the bounded path that shows in two places a tree can observe: a `WriteToClipboard` whose payload is
such a binding is now REFUSED (nothing copied, one `Refused` diagnostic) where it copied `""`, and a
`SetState` taking its `valueFrom` from such a binding now performs no write and is diagnosed
("valueFrom did not resolve to a value") where it wrote the empty value. Both are pinned by tests.
**What to do:** give the binding a default — `Binding.State(key, Some default)`
resolves to the default at an unwritten slot, and is copied.

### What a consumer does about it

- **A consumer of UI trees** takes the UI adapter — `Fuaran.Program.UI` (Fable-clean) and
  `Fuaran.Program.Server.UI` (.NET) — and adds `open Fuaran.Program.UI` (and
  `open Fuaran.Program.Server.UI`) AFTER its `open Fuaran.Program.*` lines. The adapter keeps the
  pre-0.6.0 names as closed aliases and partially applied modules (`BoundedStore`,
  `BoundedActions.runBoundedAction`, `ServerSession.step`, …), so most call sites do not change.
- **A consumer with its own domain** builds a `ProgramWitness` for it and calls the core directly.
  What each member is assumed to be, and which proved law leans on it, is `proofs/README.md`'s
  "Every parameter of the model is an assumption".

### The core and its adapter release together

The UI adapter is new at `0.6.0` and ships in the same version as the core it instantiates: **no
`0.6.0` core is released without its adapter.** `0.6.0` is ONE version across all six packages —
`Fuaran.Program`, `.Bounded`, `.Runtime`, `.Server` and the two adapter packages
`Fuaran.Program.UI` and `Fuaran.Program.Server.UI` — single-sourced from `<Version>` like the rest,
packed by the same `-Pack` leg and published by the same tag.

**Class: additive**, for the two adapter packages (Phase 1897). Phase 1896 wrote their sources in
two non-packable projects under `tests/`; Phase 1897 moved them, file for file, to
`src/Fuaran.Program.UI/` and `src/Fuaran.Program.Server.UI/` and made them packable. Their public
surface is exactly what the existing suite, the scenario corpus and the sample already ran through,
so the move changes no behaviour; it rides this draft slot rather than advancing it. The core
boundary test covers the new neighbours: no core package may reference an adapter package, declared
or resolved, any more than it may reference the UI tier itself.

The slot was released as `v0.6.0` on 2026-09-28, all six packages at one version.

**Class: additive**, for `Fuaran.Program.Server` (Phase 1759). `ServerEffect.fs` gains a
`ReturnContract` record (`Name`, `Holds`) with `ReturnContract.describe` / `check`, and
`ServerEffectRegistry.registerChecked fn contract performer registry`, which registers
`ReturnContract.check contract performer` under `fn`. `ServerEffectRegistry` itself is unchanged —
no field, so every full-literal construction still compiles — and `register` is unchanged, so a
consumer that declares no contract sees no difference. It rides this draft slot. The behaviour it
adds is proved (`proofs/EffectGate.fst`, `return_contract`): a result the contract rejects reaches
the handler as `PerformFailed` naming the contract, never as a value.

