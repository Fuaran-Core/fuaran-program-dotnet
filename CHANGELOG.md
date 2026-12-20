# Fuaran.Program — Changelog

Historical release and draft-slot notes moved from `Directory.Build.props` (Phase 3042, `DECISIONS.md` D96). For API stability policy and detailed consumer migration tables from `0.6.0` onward, see [STABILITY.md](STABILITY.md).

## 0.21.0 (`v0.21.0`)

- **Phase 3031 (D103, breaking):** `ArgumentPolicy.ofObject` reads a host call's numbers in every JSON shape and names every member no clause can read (`EffectArguments`, with `ofPairs`); `ArgumentPolicy.check` takes the reading, and a clause naming an argument that holds such a member refuses it as `ServerConstraintDefect.UnexpectedArgType` (`argument-type-unexpected`); `quantityOf` saturates rather than wrapping; `underPrefix` refuses a NUL and two adjacent separators.
- **Phase 3032 (D104, behavioural + additive):** `Budget.actionCascadeCost` charges every node at least one step (an empty `Sequence`, and an `Each` over nothing, cost one) and prices an `Each` as its elements times its body without lowering it; `Budget.loweredSize` and `Budget.maxLoweredActions` (65 536) are new, and `ProgramWire.checkActionShape` refuses an action whose lowered form passes the ceiling as `limit-exceeded` (`loweredActions`); `quantityCost` / `declaredQuantities` price such an action at the bound without lowering it; `satAdd` / `satMul` read a negative operand as nothing.
- **D105 (behavioural):** `Undo.run` and `Undo.runChecked` check each exact inverse at its own recorded pre-state in a plan that also holds a compensation, and refuse the first that does not restore it as `undo-inverse-drift`, naming its step; before, the drift check ran only over a plan of exact inverses, so an inverse that answered nothing beside a compensation was reported undone. No signature moves.
- **Phase 3199 (D106, behavioural):** Every action-lowering walk (`Demanded.ofAction` / `ofTree` / `check`, `ProgramWire.replayDefectsOfActionIn`, `BoundedActions.run` / `runTraced` / `reversible` / `reverse`, and `Undo.firstRefused` / `run` / `runChecked` / `restoreBindings`) measures `Budget.loweredSize` before lowering and refuses an action built in process past `Budget.maxLoweredActions` (65 536) under the `limit-exceeded` / `loweredActions` class without expanding it, including cumulative store-bound `Each` expansions at run time. No signature or proof model moves.
- **Phase 3203 (D107, conformance):** Certify `ArgumentPolicy.check` and `ServerArgumentPolicy.check` against the program wire specification's new shared `wire-fixtures/argument-policy/vectors.json` family (`ArgumentPolicyConformanceTests`) beside the specification's named `loweredActions` (`65 536`) declared limit (§2.11, §10.11), and retire mirrored argument-policy parity tables from host test suites. No public surface moves.
- **Phase 3080 (D108, breaking):** Retire `Fuaran.Program`'s internal clause, destination, egress, and fixed-window evaluators (`ArgumentPolicy.fs`, `ServerConstraintClause`, `ServerConstraintDefect`, `EffectDestination`, `ServerConstraintDemand`, `EgressOrigin`, `EgressRule`, `EgressPolicy`, `WindowCounter`, `WindowDecision`, `WindowedLimits`, `ServerArgumentPolicy`, `ServerEffectRegistry.constrain` / `withLimiter`, `ServerDemanded.withConstraints`) onto `Fuaran.Core.Function` `0.48.0`'s context+grant registry seam (`Seam`, `PolicyGate`, three-way `Allow | NeedsApproval | Deny`, single-use `Grant`); retype `OpReach.Destination` and `EffectWitness.Destination` to `string option` and widen `EffectRegistry<'Ctx, 'Effect>`; advance `Demanded.Version` from `16` to `17` carrying opaque canonical policy documents by value in `ServerDemand.Policies : JVal list` (`ServerDemanded.withPolicy`) under `SignedEnvelope`'s existing signature; raise `Fuaran.Core.*` pins to `0.48.0` with zero `Fuaran.Policy` dependency in shipping packages, and certify all 226 §10.11 `argument-policy/vectors.json` vectors, `driver-semantics-toy`, egress, window/dwell, and 3-way `NeedsApproval` + `Grant` tests against host-installed `Fuaran.Policy` `0.1.0`.

## 0.20.0 (`v0.20.0`)

- **Phase 3018 (D99, additive):** A durable session checks its declared invariants through checked forms of its entry points (`Durable.armChecked` and `stepViaChecked`; `DurableControls.runWithChecked`, `armChecked` and `stepViaChecked`); the checked step's transport is handed the dispatch rather than an arm, and with nothing declared each checked form is its unchecked one.
- **Phase 3072 (D100, breaking):** `Reads.ReadMany` reads several independent requests (`ReadRequest<'T>`) at once, up to a degree, and journals them byte for byte as the reads one after another; `PlanRecorders` gains `ReadMany` (`EntryBatchReader`), and a read the journal holds is served on a resume and never read.
- **Phase 3089 (D101, additive):** `Durable.runGuardedAsync` and `runCheckedAsync` (with `runGuardedTask` and `runCheckedTask`) run a handler durably for a host bound by an `Async` or `Task` boundary, awaiting the seams built over the run's `DurableAwait` and journaling through an `AsyncEffectJournal` before each await; over the same answers the journal and the outcome are the synchronous run's, byte for byte, and the synchronous entry points do not move.
- **Phase 3117 (tests only):** The durable session's unchecked forms (`Durable.arm` and `stepVia`; `DurableControls.runWith`, `arm` and `stepVia`) are tested as the subject at the toy witness: the step journals and commits, a second step of the invocation replays and performs nothing, a rejected event leaves the session as it arrived, the controls refuse a suspension, a spent throttle window and a withdrawn performer, and each arm handed to `ServerSession.dispatchWith` is its step. No public surface moves.

## 0.19.0 (`v0.19.0`)

- **Phase 2904 (D76, breaking):** `JournalPhase` gains `Reconciled`, an indeterminate step the host reconciles through `Journal.reconcile`, and a run that stops on an undecided step writes no invocation marker, so it stays resumable; `Reconciliation`, `Journal.indeterminate` and the four refusal codes are additive.
- **Phase 2905 (D77, breaking):** A signed pair may bind an audience and a validity interval (`EnvelopeBinding`, record version 2); `SignedEnvelope` and `VerifiedEnvelope` gain `Binding`, every `sign` takes a binding and every `verify` a `BindingCheck`, `SignRefusal` gains `BindingUnusable` and `VerifyRefusal` five cases; an unbound pair is byte-for-byte as before.
- **Phase 2906 (D78, breaking):** A bound pair may name the pair it replaces (`EnvelopeBinding` gains `Predecessor`, the digest of that pair's preimage); `SignedEnvelope.digest`, `SignedEnvelope.lineage` and `LineageRefusal` are additive; every pair signed before is byte-for-byte as before.
- **Phase 2829 (D79, breaking):** `OpView` gains `Load`, an op that moves the plan and is never staged, so a registered performer is never handed it and `Performed` and `Receipts` name only what reached the world; declared last, so no other case's tag moves.
- **Phase 2830 (D80, breaking):** `ServerConstraintClause` gains `AllowPrefix`, a path bounded by its prefix, and `Demanded.Version` moves from 15 to 16.
- **Phase 2831 (D81, additive):** `StateWitness.simple` and `ProgramWitness.stateOnly` build a state-only witness from its short form.
- **Phase 2832 (D82, additive):** `ProgramWire.steps`, `embedded`, `classOf`, `refusalOf`, `encodeWith`, `decodeWith`, `encodeText` and `decodeText` declare a closed step vocabulary's codec once on Core's `Codec` combinators.
- **Phase 2834 (D83, additive):** `HandlerWire.outline` and `HandlerOutline` read a handler document as an outline.
- **Phase 2579 (D86, breaking):** A read that refreshes is journaled once under `ReadRefreshed`, its target beside its answer, and served on a resume without refreshing; `PlanRecorders` gains `Refresh` (`RefreshingReader`), `Reads` gains `Refreshing` and a two-reader `Over`, and `Durable.tally` counts reads, refreshes and effects apart.
- **Phase 2852 (D87, breaking):** A plan declares a compensation once an act has taken something, and every exit of the run that did not reach its discharge performs it, last declared first, journaled under `Compensate`; `PlanRecorders` gains `Compensate`, `DurableServices` gains `Compensators` and `DurableOutcome` gains `Compensated` and `Uncompensated`.
- **Phase 2853 (D88, breaking):** `JournalStore` gains `Release`, a live process giving up its hold on an incomplete run, recorded at `Journal.ReleaseStep`; an append to a released run before a read is refused `JournalStore.RunReleased`; the file store's lock files leave with the hold.
- **Phase 2924 (D89, behavioural):** A retry that dies inside its performer reads as undecided, so a resume refuses it, or re-invokes it by name, or serves its reconciliation, rather than performing it again.
- **Phase 2970 (D90, additive):** A program's declared invariants are checked at every unit's boundary through checked entry points (`BoundedActions.runChecked`, `Handler.runPlannedChecked` and `runWithChecked`, `Durable.runChecked`, `Undo.runChecked`, `ServerSession.initChecked` and `dispatchChecked`); a breach rolls the unit back and performs nothing.
- **Phase 2973 (D92, additive):** `HandlerWire.invariantsOf` and `HandlerOutline.renderWithInvariants` list a program's declared invariants after its outline (`OutlineInvariant`, `OutlineInvariantCondition`); with none the text is `HandlerOutline.render`, byte for byte.
- **D93 (behavioural):** A replay of a completed run reaches no performer for an undecided step, whatever the host declared: the step answers `durable-indeterminate-step` and nothing is appended to the sealed journal.
- **D94 (behavioural):** A replay of a completed run refuses, as the replay's divergence, a step its journal holds no record for, rather than performing it after the invocation marker.
- **Phase 3039 (D95, additive + fail-closed hardening):** Wider-width/saturating windowed-limit arithmetic and non-negative counters; `JDoc` AST null erasure in `Demanded.parseDocument`; `WireLimits` enforced on `ProgramWire.embedded`; permanently-refused compensations preserved in `Uncompensated`; bounded `JournalStore.file` caches with SHA-256 hash-chained lines; lock-synchronised `DenialDetector.watching`.
- **Phase 3042 (D96, non-breaking refactor/perf):** `O(E)` indexed durable replay and compensation/journal scans; `Demanded.fs`, `Durable.fs` and `Journal.fs` decomposed into cohesive modules (`ArgumentPolicy.fs`, `DemandedParser.fs`, `DurableReplay.fs`, `DurableCompensation.fs`, `JournalStore.fs`) with zero public API breakage; `Directory.Build.props` trimmed below 80 lines.
- **Phase 3070 (D97, additive):** `EffectJournal.AppendBatch` appends a batch of journal entries in order, on `JournalStore.file` under one hold, one open, one write and one `Flush(true)`; `Journal.withAppendBatch` attaches a native batch writer, and a journal without one appends each entry in turn.
- **Phase 3071 (D98, additive):** `ReadRef`, `RecordedRead` and the `ReadRecord` digest-ref members journal a claim-check reference in place of the payload; `Reads.ReadByDigest` and `Reads.ReadBytesByDigest` read through it, and a resume verifies the source's digest and length or answers `Read.Unavailable` (`moved-since-read`).

## 0.18.0 (`v0.18.0`)

- **fuaran#2878 (D75, breaking):** The query-schema check, argument policy and halt reason delegate to the evaluator package (`SchemaWalk`, `Transform.verbName`/`sourcesOf`, `EvalError.kind`) and name no case of its pipeline or error; Program's `ColumnKnowledge`, `SchemaKnowledge` and `Schema` module are removed; `UnionColumnMismatch` becomes `PeerColumnMismatch`; `QueryFault.evalErrorKind` is removed; substrate pins rise to `Fuaran.Core` `0.46.0` and `Fuaran.Compute.DataFrame` `0.49.0`.

## 0.17.0 (`v0.17.0`)

- **Phase 2449 (D74, breaking in behaviour):** Outcome, invocation and logic-tree reference readers refuse a root `$type` naming another document, or none, as `missing-member`, and all four document readers read the root before any other member; `ProgramWire.requireDocument` is additive.
- **Phase 2828 (D73, additive, originally drafted as 0.16.1):** Structured `OpRefusal` (`refused` / `malformed` / `unavailable`, `code`, `detail`); op-channel branch halts on an unevaluable condition or exit assertion; report carries the structured refusal discriminator only.

## 0.16.0 (`v0.16.0`)

- **Phase 2446 (D71, breaking):** `Demanded` moves to version 15 with `ClosureShare` (`inside`, `exits`, `shareBasisPoints`) per tier.
- **Phase 2797 (D72, additive):** File journal store holds a run for one live process (`JournalStoreRefusedException`, `JournalStore.RunHeld` / `HoldUnavailable`).

## 0.15.0 (`v0.15.0`)

- **Phase 2224 (D68, breaking):** Op performers fail with `OpFailure` (reason beside partial `OpReceipt`), moving `OpPerformance.Performed`, `OpContract.check`/`checkAll`, `JournalPhase.Refused` and `JournaledStep.Refusal`.

## 0.14.0 (`v0.14.0` / `v0.14.1`)

- **Phase 2438 (D58, breaking):** `ServerEffectRegistry` gains `Quantities` (`spends`, `quantitiesFor`); `Budget.quantityCostThrough` and `CalledStage` price calls through handlers.
- **Phase 2589 (D61, additive):** `JournalStore` (`inMemory`, `file`) and `DurableServices.withStore`.
- **Phase 2223 (D65, breaking):** `WriteReceipt` carries `WriteKind` (`replace` / `append` / `delete`) in place of `WriteReceipt.Digest`.

## 0.13.1 (`v0.13.1`)

- **fuaran#2461 (D57, patch):** Typed reads hash content only when a second read of the same codec and subject can reuse the memo; no public surface change.

## 0.13.0 (`v0.13.0`)

- **Phase 2262 (D55, breaking):** `ServerConstraintClause` gains `AtLeast` and `Required`; `Demanded` moves to version 14.
- **Phase 2263:** Profile-scoped conformance leg; no surface change.

## 0.12.0 (`v0.12.0`)

- **Phase 2259 (D50, breaking):** Program wire cites Core's JSON-syntax layer and limits; `RefusalClass` gains `MalformedJson` and `LimitExceeded`.
- **Phase 2260 (D52):** Windowed limits over time; `Demanded` moves to version 12.
- **Phase 2261 (D54):** Declared leaf quantities and `Fuaran.Core.Unit` pin; `Demanded` moves to version 13.
- **Phases 2213 & 2436 (D51, D53):** Non-empty handler and invocation members.

## 0.11.0 (`v0.11.0`)

- **Phase 2228 (substrate raise):** Raised pins to `Fuaran.Core` `0.40.2` and `Fuaran.Compute.DataFrame` `0.41.0` across Core `0.39.0`'s breaking release (`Fuaran.Core.Canon` and `Json.parseDetailed` removed).

## 0.10.2 (`v0.10.2`, superseding unpublished local draft `0.10.1`)

- **Phase 2220 (D47, additive):** `DerivedView`, `Derivations`, `Durable.runDeriving`. Relation primitives initially drafted in `0.10.1` were moved to `Fuaran.Core.Relation` by Phase 2382 (D49), so `0.10.2` is the released slot.

## 0.10.0 (`v0.10.0`)

- **Substrate raise:** Raised pins to `Fuaran.Core` `0.38.1` and `Fuaran.Compute.DataFrame` `0.40.0` across Core `0.37.0`'s breaking release (`Field` schema entries, typed non-comparable `Column` vectors).

## 0.9.0 (`v0.9.0`)

- **Phase 2197 (D43, breaking):** Typed `OpReceipt` on op performers, `OpPrefix.Receipts`, `OpContract`, `HandlerOutcome.Receipts` and `HandlerTally.Receipts`.

## 0.8.0 (`v0.8.0`)

- **Phase 1905 (D34, breaking):** `ServerEffectRegistry` and `PerformerFacets` gain `QueryEvaluator`; query-evaluator seam and law family added.

## 0.7.0 (`v0.7.0` / `v0.7.1`)

- **Phase 1967 (D19, breaking):** Action view gains `Require` halting guard; fold outcome gains `Halted`; op witness gains `Reach`; `Demanded` moves to version 5; argument policy takes op witness; `Handler.runWith` added beside `Handler.run`.

## 0.6.0 (`v0.6.0`)

- **Phase 1896 (D18, breaking):** The three core packages become domain-generic (public types gain domain type parameters) and the UI tier leaves their dependency graph.

## 0.5.0 (`v0.5.0`)

- **Phase 1689 (breaking):** Program wire moves to format version 2 (`decodeClientEffect` covers eight arms including `Print` and `Confirm`; `Confirm` remains a documented no-op on the bounded path).
- **Phase 1744 (additive, rode 0.5.0):** `SignedEnvelope` module beside `Demanded` and two functions on `ServerDemanded`.
- **Phase 1742 (additive, rode 0.5.0):** `DenialDetector` module and shared demanded-capability enumeration on `ServerDemanded`.

## 0.4.0 (`v0.4.0`)

- **Breaking:** UI-tier action union widened (`Navigate` route becomes a text source with browsing-context target; two new cases including `Focus`); UI-tier floor raised to `0.78.1`; `Confirm` remains a documented no-op on the bounded path.

## 0.2.0 (`v0.2.0`)

- **Additive + substrate floor raise:** `Fuaran.Program.Bounded` gained channel connection and out-of-band apply entry point; UI-tier floor moved from `0.46.0` to `0.70.0` (clipboard payload widened to `TextSource`).
