# DECISIONS.md — fuaran-program

Standing design decisions for the program domain. Each is binding until explicitly superseded
here. (Decision provenance beyond this repo's scope is recorded at the maintainers' workspace
level.)

## D1 — Pipeline core; richer control structure is vocabulary, not evaluator (2026-07-31)

The algebra's core is minimal and fixed: **sequencing + typed branching + named effects**.
Statecharts (states / transitions / guards), workflows, and other control-structure idioms are
expressed as *vocabulary atop the core* — node kinds that lower to it — never as alternative
evaluators. Rationale: the core matches the handler decomposition every host actually performs
(validate → read → compute → mutate → respond); a second evaluator would fork the totality and
safety analysis. Deciding statechart-primary later would force a rewrite of every interpreter;
deciding pipeline-primary later would not, which is why the pipeline wins now.

## D2 — Total, not Turing-complete (2026-07-31)

The program language is **total**: structural recursion over finite data and bounded iteration
(a repeat whose count is a literal or a validated-range parameter) are permitted; general
(non-structural) recursion is forbidden. Genuinely unbounded computation exits through the
explicitly-effecting host-function tier (D3), which the effect signature segregates. Rationale:
totality is what makes a program tree checkable *before* execution, safe for machine emission,
and hostable on shared infrastructure — bounded code + bounded cost. Losing it would forfeit the
domain's reason to exist; no expressiveness argument outranks that.

## D3 — Closed per-placement effect vocabularies; host-seam extension only (2026-07-31)

Each placement of the program loop (a browser client, a server session, any future host) carries a
**closed DU** of effects its interpreter can emit. Extensibility comes from **registered,
policy-gated host performers** behind a default-deny gate — never from widening the wire
vocabulary ad hoc. Rationale: a closed vocabulary is what keeps the effect signature auditable, a
program's capability envelope declarable, and the default-deny gate meaningful. A program can
*name* only effects its host registered; a genuinely novel capability is a host act, and the
program's reach extends only after registration.

## D5 — The dependency runs one way: this domain consumes the UI tier, never the reverse (2026-08-15)

> **Amended by D18 (2026-09-27) — the direction clause.** Only the closing sentence, "the direction
> is re-examined at the D4 generic-tier cut", is superseded; D18 is that re-examination. Everything
> else in this entry stands as written, including "no `Fuaran.UI.*` package references
> `Fuaran.Program.*`".

The bounded interpreter moved here **whole**: the interpreter, the binding re-resolution pass, and
the server placement of the loop that drives them all live in `Fuaran.Program.Bounded`. The
alternative — leaving the server loop in the UI tier's server-driven package and having that package
consume this one — was considered and **refused**.

The reason is not taste. The interpreter needs the UI tier's types, so it must depend on the UI tier
(D4). Had the UI tier's server-driven package then depended back on this one, that package would
carry, in a single compilation, a project reference to the UI types *and* a transitive package
reference to a differently-built copy of the same types — the version-skew class that surfaces as a
cast failure at runtime rather than an error at build time. It would also make every change to the
UI types a two-repo round trip (pack the UI tier, rebuild and pack this repo, rebuild the UI tier)
on the more actively developed of the two.

So: **`Fuaran.Program.*` consumes published `Fuaran.UI.*` packages; no `Fuaran.UI.*` package
references `Fuaran.Program.*`.** This repo stays buildable from a cold clone against published
packages alone, and the package graph stays acyclic.

The consequence is recorded honestly: the UI tier's server-driven package **no longer ships the
bounded interpreter or the bounded loop**. That is a removal from its public surface, taken as a
pre-1.0 minor bump, and consumers of the bounded path take a reference to this package instead. The
direction is re-examined at the D4 generic-tier cut, when the witness-generic contract may remove the
UI-type dependency altogether.

## D4 — First instantiation is UI-typed; the generic tier waits for a second domain (2026-07-31)

> **Amended by D18 (2026-09-27) — the timing clause.** "cut only when a second domain instantiation
> materialises" is superseded: the cut is taken now, as a design decision. Everything else in this
> entry stands, including its warning, which D18 answers by naming each assumption it keeps.
>
> **Standing note, 2026-10-01 (Phase 1967).** A second domain instantiation now EXISTS, privately: a
> domain whose handler is a store-mutating verb, run under the unmodified 0.6.0 core. The contract
> admitted it without change and the run was correct, which is the half of this entry's warning that
> did not come true. The other half did: 25 of the contract's 31 members were vacuous or unfillable
> at those types, and three gaps forced the domain to build machinery beside Program that belongs in
> it — no member projected an op's reach, no shape of the view halted, and Program performed nothing
> of an op. D19 is the answer to each; `docs/generic-tier.md` §3.10 is the finding written out.

The domain is chartered now, as a design decision — its identity, name, wire-family destiny, and
package surface are sovereign from birth. Its **first instantiation is UI-typed**: the bounded
interpreter proven in the UI tier's server-driven packages moves here and is consumed against the
UI tier's types. The **witness-generic contract** (the abstraction that lets any Fuaran domain
instantiate the algebra over its own types) is cut only when a second domain instantiation
materialises — a single-witness abstraction bakes its witness's assumptions in, so generalisation
is timed empirically even though the domain's existence is not. Consequence: `Fuaran.Program.*`
packages may reference published `Fuaran.UI.*` packages during this stage; the dependency
direction is re-examined at the generic-tier cut.

## D6 — `fuaran.program/logic-tree` is the by-id reference vocabulary for placing a program tree (2026-08-22)

A composition surface that carries a program tree holds it in an **opaque slot under the namespaced
id `fuaran.program/logic-tree`** and refers to it by that id rather than by structural position, so
the two sides agree on a name without either taking a type dependency on the other.

## D7 — Call recognition is an arm of the shared fold, and a placement supplies only the answer (2026-08-22)

A **call action is recognised by the shared interpreter**, at whatever depth it appears, and the
placement supplies only what a call *means* there — through a `HandlerArm` the fold consults. The
server-logic placement's earlier shape, where the loop matched the top-level action itself and looked
up an endpoint before reaching the fold, is retired.

The reason is D1, read the other way round. Recognising a call nested inside a chain requires knowing
where in the chain it sits, and only the fold knows that; a placement that reached into the action
tree to find one would be matching on `Action` a second time, which is a second evaluator in
everything but name. So the choice was never "top-level or nested" — it was "one evaluator with a
seam, or two evaluators". Moving the arm into the fold also makes the property checkable rather than
asserted: exactly one site in the domain *interprets* an action, and the server package matches on an
`Action` nowhere at all — a test greps for it, so restoring a special case there means deleting an
assertion that says not to. (Two other walks match the same closed DU without interpreting it: the
resource budget's cost accounting and the demanded-effect projection's static enumeration. Neither
performs, mutates or resolves anything, which is the distinction D1 actually draws.)

The consequence to state plainly is that a nested call is now **spliced in place**: it sees the writes
declared before it and is seen by the writes after it, because the fold threads one store through
them all. That is the behaviour a reader would have assumed; before this decision it was silently a
no-op, which is the worse of the two failures because nothing announced it.

**What it forecloses.** A placement can no longer give a call action a meaning that depends on where
it sits — the fold decides *when* the arm is consulted, and hands it a store, a node id and an
endpoint, nothing else. A placement wanting "only the outermost call counts" would have to argue for
it here rather than implement it locally.

**The one boundary drawn deliberately:** a call action *inside a handler stage* runs against the
INERT arm, so it is the documented no-op. A handler's stages are host-registered data whose
capability envelope is fixed before any untrusted tree arrives, and handler composition is therefore
a host act — registering the stages you want — not something a call buried in a stage may smuggle in.
It is also what keeps D2 true structurally: were a stage's call to re-enter the registry, a handler
naming itself would not terminate, and totality would rest on a resource budget instead of on the
shape of the thing.

## D8 — Host-effect atomicity is TWO-PHASE STAGING (2026-08-22)

The design note left three ways to close the gap between the handler's total domain-state atomicity
and its non-total host-effect atomicity: compensation, constrained host calls, or two-phase staging.
**Two-phase staging is chosen.** A handler run is a PLAN phase, in which every stage executes and each
`HostCall` is gated, resolved to a performer and checked for a legal landing slot but **not invoked**,
followed by a PERFORM phase, reached only if the plan completed, in which the staged calls are invoked
in declaration order.

It is chosen on the note's own arguments. Compensation doubles the authoring burden and makes a
handler's correctness depend on an author writing a correct inverse, which is the failure mode
compensating transactions are known for. Constraining `HostCall` to reads forecloses the case the
escape hatch exists for (D2's genuinely unbounded computation), which frequently *is* a write —
paying for atomicity by deleting the capability. Staging needs no new authoring vocabulary at all: a
handler that was correct before this decision is correct after it, and the property arrives for free
at every existing handler rather than at the ones someone remembers to annotate.

**Only the arm that commits outside is staged, and that is the honest boundary.** Of the five server
effects, `RunQuery` reads, `ApplyOps` edits an in-memory tree the caller may discard, and `EmitPatch`
and `Notify` accumulate as values the host performs after the handler returns — none of them can be
"performed too early" because none of them is performed by the handler at all. `HostCall` is the only
arm that reaches outside, so it is the only one deferred. Deferring the reads as well would have been
a purer reading of the note's wording and a worse decision: it would break the read → compute → mutate
shape that is the entire reason a handler is a stage list.

**What it forecloses, and what it does not close.**

- **A later stage cannot read an earlier host call's result.** This is the cost the note named, and it
  is now structural rather than discouraged: at planning time there is no result to read. A handler
  needing that shape is two handlers, or a host function that does both halves.
- **A performer that fails in the PERFORM phase leaves its predecessors run.** Staging moves the
  boundary; it does not abolish it, and no fold can. What changed is the size and the reporting: the
  residual is now at most a prefix of the declared host calls, it can no longer be triggered by a
  domain failure, and the outcome names it — `Committed = false` with `Performed` listing exactly the
  calls that happened, plus a `PerformFailed` diagnostic distinct from the planning-phase `Failed`.
  An uncommitted handler reporting a non-empty `Performed` is that case and only that case.
- **`Performed` is execution order, not stage order.** A host call declared first appears last,
  because that is when it ran. Reading it as a stage list would be reading it as a declaration, and it
  is an audit trail.

The handler-as-atomicity-unit guarantee is unchanged: `Committed` still says which of the two
outcomes a caller got, a halt still discards the store, ops, patches, notifications and effects in
favour of the entry state, and the op sink is still called once, after the handler, never per stage.

**Mechanism reference (Phase 1717).** The three clauses above are machine-checked in
`proofs/Staging.fst` — `plan_pure` (nothing external runs in the plan phase),
`residual_is_prefix` (on failure at position k the outcome is the entry state and `Performed` is
exactly the first k staged calls), `performed_in_order` and `commit_is_total_prefix` — over every
staged sequence and every point of failure, with the performer abstract; the differential host in
`tests/Fuaran.Program.Server.Tests/ProofOracleTests.fs` runs the extraction beside `Handler.run`.
The claims ladder in `proofs/README.md` says what that does and does not cover.

## D9 — The HANDLER declares where its results land; a tree-declared result target is refused (2026-08-22)

A program tree's call action can carry a result target, and a handler's stages name their own landing
slots. Two mechanisms for one job is one too many. **The handler's wins**, and the tree's is not
merely ignored — the shared fold **refuses** a call action that declares one, at every placement, with
a log-safe diagnostic naming neither the endpoint nor the target. The demanded-effect projection stops
projecting it for the same reason.

The note framed the trade as the reader's view (the tree says where the answer goes, keeping the
handler reusable) against the writer's view (the handler says, keeping the contract in one place).
Two things decide it here, and neither is about taste.

**The tree is untrusted; the handler is not.** This whole placement rests on a session's capability
envelope being fixed before any generated tree arrives — the host registers the handlers, the tree can
only name one. A tree-declared landing slot punctures exactly that: it lets an emitted tree choose
where a privileged handler's answer is written, including into a slot some other part of the tree
reads. The host-reserved-namespace check would then be guarding a wire-carried string rather than a
host-declared one, which is a materially weaker position for the same code.

**And it is under-expressive besides.** A handler has several stages that land results — a query
names its slot, each host call names its own — so one target on the call action cannot address them.
The mechanism that lost could not have done the job even if it were safe.

The reusability the reader's view buys is recoverable and cheap: a host registers the same stage list
under two endpoints with different landing slots. That is a host act, which is where every other
capability decision in this domain already sits.

**What it forecloses.** A tree can no longer parameterise a handler at all — not its landing slot, and
by the same argument not anything else it might later have carried. A future case for tree-supplied
parameters is a case for a declared, validated parameter vocabulary with a host-side schema, and it
has to be made here; it cannot arrive as a field the fold quietly starts honouring.

**Refusal rather than silence is the load-bearing half.** Ignoring the target would leave an author
believing an answer lands somewhere it never does, and would leave the retired mechanism looking alive
to anyone reading the wire vocabulary. This costs nothing today, because no bounded placement ever
honoured the target: it has been inert since the interpreter was written, and refusing it merely says
so out loud.

## D10 — The reader's expectation is DECLARED, and the declaration already exists (2026-08-22)

A query lands a table in a named slot and some node reads it. To check the two against each other
before anything runs, the check needs an expectation to compare the derived output schema against.
The design note left two ways to get one: the reading slot gains a **declared schema** (typed,
checkable, more to author), or the expectation is **inferred from the accessor** (no authoring cost,
and inference across a wire boundary is where inference stops being cheap). **Neither of those two
ships**, and the reason is worth more than the answer.

**Inference from the accessor is not expensive across the wire; it is EMPTY across the wire.** A
query binding's accessor is a closure, and a closure does not survive decoding — the decoder
substitutes an identity projection, so on a decoded tree the accessor says nothing whatsoever about
columns. Inference would work only on a hand-authored tree, which is precisely the tree that does not
need this check: the check exists because a *generated* tree arrived and the host would like to know,
before running it, whether its own queries can serve it.

**A declared slot schema was refused for D9's reason: the tree already declares this.** A chart names
its `xField` and its `yFields`; a grid column names its `field`; a grid names its `rowKeyField`. Those
are ordinary wire-carried strings, not closures, and they are the whole of what the render vocabulary
reads from a row. Minting a second declaration beside them would be two mechanisms for one job — and
the new one would be the one free to drift, because nothing renders it.

**So the expectation is DECLARED, by the reading node's existing fields, and the walk HARVESTS that
declaration rather than inferring one.** The distinction is not pedantry: reading a string an author
wrote is a different act from deducing what an author meant, and only the first has a defined answer
when it is wrong. Where a reader's projection *is* closure-held — a grid column with no `field`, whose
content is the closure; a closure row key — the harvested expectation is a **lower bound**, reported as
such and never completed by a guess.

**The `Ref` half is the same shape one layer down: the host declares, at registration, beside the
resolver that serves the rows.** The tempting alternative was to *resolve* the source and read the
schema off the table. It is refused: this family exists to answer a question before anything external
runs, and a check that calls a host's data resolver to decide whether a handler may run has already run
half the handler. An undeclared source degrades to "unknown" — reported, never guessed, and never a
refusal, because refusing a handler over a schema nobody declared would punish a host for not answering
a question it was never asked.

**Only a PROOF is a finding.** The walk refuses on what it can demonstrate — a column the query
provably does not produce, a step reading a column its input provably lacks, a union whose two sides
provably disagree — and everything it merely cannot decide is DATA on the report: a query whose output
is not statically closed (a pivot names its value columns from the data; an undeclared `Ref` names
nothing), and a reader whose projection is closure-held. That is `OpaqueHandlers`' choice, taken again
for its reason: a finding that fires on ordinary correct trees is one people learn to scroll past, and
then the real ones go with it.

**The runtime posture is untouched.** The dispatch-time diagnostic still carries the evaluation error's
discriminator and nothing else, because it is still the thing that runs while a wire-carried pipeline is
in scope. What changed is that the detailed error now exists *somewhere* — before the untrusted tree is
involved, where names cost nothing.

**What it forecloses.** A reader can only ever state a column expectation the RENDER vocabulary spells.
A node that needs a column for something other than display has no way to say so, and giving it one is
the declared-slot-schema option arriving by another door — it has to be argued here, not added as a
field the walk quietly starts reading. Recorded as an open gap rather than a limitation resolved: a
binding that TRANSFORMS a query slot client-side is a reader whose expectation is this walk composed
with its own pipeline, and that composition is not attempted.

## D11 — The evaluation suite lives outside this repository

**2026-08-22.**

A companion **evaluation suite** for this domain exists: a corpus of
program-emission tasks put to a model, whose emissions are gated by this
repository's own shipped machinery — the handler wire decoder, the
demanded-coverage check, the replay classification — with the refusal class each
produces carried through unedited. It does **not** live here, and the reason is
worth recording rather than leaving a reader to wonder where the tests went.

An evaluation suite names things this repository cannot. It pins model
identifiers and provider vocabulary; it consumes packages that are not published;
its corpus and its stored result cells carry both freely. This repository is
Apache-2.0 and written for an outside reader, and none of that belongs beside a
licence that invites the world to read it. So the suite sits in a **sibling
repository**, and what crosses the boundary is one-way: it consumes the
`Fuaran.Program.*` packages, and nothing here references it. Its location is a
maintainers' workspace concern, like the other cross-repo conventions this file
declines to ship.

**What this repository owes it is a forward-coupling obligation, not a
dependency.** The suite's whole design rests on the gate being *this* domain's:
its corpus's repair tier hands a model whatever the shipped decoder says about a
broken emission, its census clusters on the specification's own refusal classes,
and its provenance stamps name the codec assembly's version. So a change to the
refusal vocabulary, to the closed effect vocabularies, or to what a coverage
finding says is a change to what that suite measures — visible to it immediately
and to nobody here. That is the correct direction (a measured thing should not
have to know about its instrument), and it is why the obligation is recorded as a
decision rather than assumed.

**Why the boundary is drawn at the repository and not at a folder.** The
structured-document domain in this family reached the same conclusion and could
implement it as a folder, because its parent directory already held several
repositories with room beside them. This repository *is* its directory:
there is nowhere inside it that is not inside the publishable artefact. A sibling
is therefore the only shape that satisfies the boundary, not merely the tidiest.

## D12 — The durable interpreter journals the ONE arm that reaches outside, and the indeterminate window is DECLARED rather than closed (2026-08-25)

A second interpreter of the same server-placement algebra runs handlers under **deterministic replay
over an effect journal**. Three things about it are decisions rather than implementation detail, and
each forecloses something.

**It calls the stage fold; it does not fork it.** `Durable.run` supplies a registry whose performers
consult the journal and then invokes `Handler.run`. The alternative — a second fold that journals as
it goes — was refused for D1's reason read one level up: two folds over one stage vocabulary is a
second evaluator of the handler algebra, kept in step by hand, and the parity claim between the two
interpreters would then be a coincidence somebody has to maintain rather than a property of the code.
The consequence is that the durable interpreter cannot change *when* a stage runs, only what a host
call means the second time round. A discipline needing a different phase order would have to argue for
it here.

**Only `HostCall` is journaled, and that follows from D8 rather than from convenience.** Of the five
arms, four never leave the interpreter: a query reads, an op edits an in-memory tree the caller may
discard, and a patch and a notification accumulate as values the caller performs after the handler
returns. A re-run cannot perform any of them twice because it does not perform them at all — it
RECOMPUTES them, from the entry state, which is what makes deterministic replay worth having rather
than an extra ledger to keep. So the exactly-once claim this placement makes is about **what it
performs**; what a caller does with a returned notification is the caller's own delivery posture, and
the composition joins the two rather than this package asserting it.

**The indeterminate window is not closed, and no configuration hides it.** A step is journaled twice —
attempted before the effect, decided after — so a crash leaves three readable states, and the third is
"attempted, no result": the effect may have happened and may not. It cannot be resolved here, because
the effect commits in a system this host does not own and the journal is a second system, and no
ordering of two writes to two systems is one transaction. **The default is to REFUSE the replay of such
a step**, on the same argument `Replay.strict` makes; `acceptingIndeterminateReplay` is the named
opt-in that re-invokes instead, and it returns an override record so a resume that overrode is
afterwards distinguishable from one that never needed to.

What that buys is the honest facet. A host call reaches `ExactlyOnceEffective` only where the host has
DECLARED the performer idempotent (or deduplicated by a store, and configured re-invocation); an
undeclared performer reaches it under no configuration, because strict refusal may lose the call and
re-invocation may duplicate it and neither of those is exactly-once. **The conjunction is stated over
the delivery HAZARD** — may lose, may duplicate — rather than over the three named facets, because the
named set is not closed under combination: a registration can prove both hazards, and the honest answer
there is that no facet says it, not whichever of the two reads better. A declaration may promise less
than the derivation; a declaration that promises more is refused, per axis. That asymmetry is the rule,
not an omission — a conservative promise costs only the promise.

**What it forecloses.** The step ordinal is derived from the fold, so a journal entry addresses a
position and not a name. A replay whose recomputation stages a different call list therefore REFUSES at
the first ordinal whose capability disagrees, rather than serving one call's recorded answer to another.
Making replay robust to a genuinely divergent recomputation would need steps to carry stable identities
of their own, which is a wire question and has to be argued rather than added.

## D13 — An out-of-band tree edit is a SEPARATE, default-closed entry point, and its refusal is a type of its own (2026-09-02)

**2026-09-02.**

`BoundedConnection` makes a bounded session servable, and with a servable session comes a question
the loop had not had to answer: may a tool *outside* the interaction loop — a tree inspector or
editor — submit a `TreeOp` against the session's tree? Four sub-decisions, each of which had an
obvious alternative that is wrong for a stated reason.

**It is a separate entry point, not a widened event.** The inbound event type is a closed
*interaction* vocabulary whose meaning is "the user interacted with node X", which the loop resolves
to an action and folds over the store. A tree op is categorically different: it mutates structure
directly, bypassing that fold. Carrying it as an event would have meant either a payload that can
encode arbitrary structure — collapsing the closure-free portable subset the whole inbound seam rests
on — or a second meaning smuggled into one type. `ApplyOutOfBand` is a distinct member, so nothing
about the interaction path changes shape.

**It exists on THIS loop and must not be added to a model-projection loop.** The bounded session's
`BaseTree` is fixed structural state, so an op applied to it re-resolves, diffs and lowers through
the ordinary path, and later interactions resolve against the edited tree. Where the tree is a
projection of a model, the next step's diff *reverts* the edit — so the same entry point there would
apply, appear to work, and silently snap back on the user's next click. That is a property of the two
loops rather than a gap in one, and the correct expression of an edit that must survive there is a
model change, which a tree op cannot express.

**Its refusal is its own type, not a case on `BoundedReject`.** The tempting move is to add a case,
and it is wrong twice. `BoundedReject` documents itself as the EVENT-level refusal and nothing else,
and an out-of-band edit is not an event; and it is a closed DU that a host matches exhaustively, so
widening it breaks every such match — a breaking change, taken to model something the type says it
does not model. `OutOfBandRefusal` is additive, and the two vocabularies stay legible as the
different facts they are.

**Its gate is a connection-level opt-in that fails closed, not a widened services record.** The
existing dispatch gate is typed over the interaction action and cannot express an attributed tree op,
so it could not have served; and adding a field to the services record would break every full-literal
construction of a public type. Installing a grant policy is therefore a member on the connection, and
an absent policy refuses everything — the same default `BoundedServices.create` takes for dispatch,
and for the same reason: this loop runs trees it does not trust, on infrastructure it shares.

**Attribution is carried and never believed.** The submitter's actor string is a claim made over a
channel the session did not authenticate. It is handed to the grant policy and echoed on the refusal
so a host can record it *beside* the principal it did authenticate, never in place of it. Anything
stronger would be the loop asserting an identity nothing established.

**What this forecloses, deliberately.** The refusal is returned to the caller rather than pushed to
the client, because the transport seam is push-frames outbound and fire-and-forget inbound: there is
no correlation id and no response envelope, so a refusal routed into a patch frame would be a
response smuggled through a broadcast. Delivering one to a *remote* submitter needs a correlated
response leg on the seam, which is the UI tier's to add and a wire change when it comes.

## D14 — When the witness-generic tier is cut, the model is written first; the evaluator is hand-written against it, and nothing extracted ships (2026-09-14)

**2026-09-14.**

D4 defers the witness-generic tier until a second domain instantiates the algebra. Phase 1715
brings this repository a `proofs/` kernel on the precedent the Core repository established — a
pinned F\* release, a model captioned clause for clause against the F#, the model extracted to F# and
run as a differential oracle beside production, and a README whose claims ladder is the only place
"formally verified" appears. That kernel is model-after-code, because the bounded fold it models
already exists. The generic tier is the one kernel in this domain that does not exist yet, so the
order of authorship is genuinely open, and it is decided here, before anyone writes a line of either.

**The model is written first.** When the generic tier is cut, its F\* model is authored from the
program wire specification's execution semantics and schemas before any evaluator code, and its
totality, its no-closure-invocation law and the `Chain` homomorphism are proved before the evaluator
is started. An algebra that is not total is cheapest to discover at that moment: the Core repository
found a validator hole with a machine-checked counterexample only after the code had shipped, and
had to file the fix as a separate phase. Here the theorem is the specification the evaluator is
written to meet.

**Nothing extracted ships, and the reason is performance, not purity.** The extracted model is the
oracle and only the oracle, exactly as the Core repository holds it. A model is shaped for the
prover: sets are lists walked by membership, recursion is fuelled by a list so termination is
manifest, there is no early exit and no tuned structure anywhere. That is right for a differential
host and wrong for this domain's evaluator, which is the inner loop of every server handler and every
client interaction, and which must also Fable-compile and run in the browser. Shipping it would also
delete the differential — with production equal to the extraction there is nothing left to compare,
and the F\* code generator, a second-class backend upstream, would join the product's trusted base
rather than the proof leg's. So the evaluator is hand-written against the model, the model is
extracted as the oracle, and the differential is what holds the two together.

**What this forecloses, deliberately.** No file under `proofs/oracle/` reaches a packed assembly; a
change that adds a reference from any `src/` package to the oracle project is refused on that ground
alone, whatever else it does. And the proof programme adds no cost on a production path: a theorem
whose closing would require restructuring the evaluator halts with the obstruction recorded in the
claims ladder, rather than reshaping the code it is about. The proofs exist to show the algebra is
robust, not to make the interpreter a chore to implement or slower to run.

## D15 — The signed effect envelope is verified by RECOMPUTATION; the signature attests the pairing, never the effects; the signer is the host's, by shape (2026-09-15)

**2026-09-15, Phase 1744.**

`Demanded.ofTree` and the server placement's `ofTreeAndHandlers` already answer "what can this
program ever ask for" as a document that can be stored where the tree never travels. Nothing signed
it, so a deployer handed a tree and an envelope held a claim, not evidence. `SignedEnvelope.sign`
signs the pair (canonical tree hash, demanded document bytes); `SignedEnvelope.verify` checks it.
Three choices in how, each made against the obvious alternative.

**The envelope is recomputed, never trusted from the signature.** A verifier decodes the tree,
re-derives the envelope through the same total walk, compares, and only then checks the signature —
over the preimage it just recomputed, never over the bytes it was handed. The alternative — check
the signature over the carried bytes and, if it holds, believe them — is what a signature usually
buys, and it is refused here because it would make the envelope's contents a matter of trust in the
signer's reading of the tree. They need not be: the walk is total and the vocabulary closed, so a
verifier can produce the envelope itself, and a document the verifier can produce is proof-carrying
data rather than testimony. The consequence is stated in the type: `verify` returns the RECOMPUTED
projection, and a consumer checking coverage afterwards does so against that, not against the
carried bytes.

**The signature attests pairing, not effect-safety.** What recomputation cannot give is that a named
key vouched for THIS tree paired with THIS envelope, and that is all the signature adds. It says
nothing about whether the demanded effects are acceptable; that remains `Demanded.check`'s question,
asked of a host's coverage, afterwards. A signed envelope naming a dangerous effect verifies
perfectly — the point is that the effect is NAMED, in a document the host can refuse on, rather than
discovered at dispatch. The three failures are therefore three facts: `EnvelopeDrift` (the document
does not describe this tree; a tree whose effects exceed its envelope is this, with the excess
enumerated), `BadSignature` (the document is exact, but the pair is not the one the signer made —
both tree hashes are carried so "the tree moved without moving a demand" reads differently from
"the bytes are forged"), and `ForeignKey` (the record names a key the verifier was not offered). A
verify with NO key is a fourth refusal, `NoKey`, and not a skip: a check that quietly degrades to
"the envelope matches" when no key is supplied is the check an operator believes they ran and did
not.

**The signer is the host's, consumed by shape, and no cryptography enters this repository.** Signing
goes through `Fuaran.Core.IAttestationSink`, the synchronous attestation seam the substrate already
carries — it signs an opaque string and answers with a key id and a signature, and the key never
crosses it. Verification takes the public key as the UI tier's `KeyDirectoryEntry` and the crypto
as its `IClaimSignatureVerifier`, whose ECDSA P-256 instance already exists there for .NET hosts.
The tree hash is the tier's Fable-clean SHA-256 over the tier's canonical encoding, so the preimage
is the same bytes on every runtime the interpreter runs on and `Fuaran.Program.Bounded` stays
Fable-clean with no gate. A new sink interface, a hash function of this repository's own, or a
`System.Security.Cryptography` reference were each the nearer thing to write and each a second
spelling of a seam that exists.

**Two smaller choices, recorded because each will be re-proposed.** The signed record carries the
demanded document's bytes VERBATIM as a string beside the signature, rather than splicing it in as a
nested object: the wire is unchanged, a consumer that ignores the signature hands `Envelope` to
`Demanded.decode` and reads what it read before, and the bytes the signature covers are the bytes in
the record with nothing re-rendered between. And drift is decided on DOCUMENTS rather than bytes: a
re-serialised copy that still says the same thing is the same document, and the signature — which is
over the recomputed bytes regardless — decides whether the pair was signed.

**What this forecloses, deliberately.** No trust decision about the KEY is made here. Whether the
offered key is one to believe — its lifecycle, its revocation, whose it is — is the host's key
directory's question, answered before the key is handed to `verify`; this repository checks a
signature under a key it was given, and nothing more. And the operator command that runs the check
lives with the tooling that has a tree and a key directory in hand, not here: this repository
delivers the two library functions it calls.

---

## D16 — The operator's controls are RECORDED OPS on a session stream, not imperative calls; a machine raiser and a person raise the same op (2026-09-19)

Suspend, throttle, revoke and resume are the three acts an operator reaches for first and the fourth
that undoes one of them. `InteractionBudget` refuses one costly interaction and D12's journal records
the one arm that reaches outside; neither can halt a session that is already running, slow one effect
kind, or withdraw a performer while a handler is live. This decision is how those four acts are
carried, and four things about it are decisions rather than implementation detail.

**The act is a record, and the state is a FOLD of it.** `Controls.fold` is a total function of the
entry list and of nothing else, so the state a resume reaches is the state any reader of the same
prefix reaches. The alternative — a flag on a session object, set by a method — was refused for the
reason D1 refuses a richer evaluator, read one level up: an imperative control cannot be replayed, so
a resumed session does not know it was ever stopped; it cannot be audited, so "what did the AI do"
omits the part where somebody stopped it; and it cannot be shown monotone, because there is no record
to be monotone over. Recording the act buys all three from one mechanism, and the cost is one port
and one fold. The consequence is that a control takes effect at the NEXT consultation and never
mid-effect: there is no way to express "stop this call", only "perform no more", which is what a
bounded, staged handler can actually honour.

**A machine-raised suspend and an operator-raised one are the SAME OP.** The raiser is a
`ControlActor` on the entry — `operator` or `machine` — and no rule below the record reads it. Two
op families would have meant two fold rules, two audit vocabularies, and two places for a fifth
control to be added to only one of; and the automated raiser is not a lesser authority, it is the
same authority with a different hand on it. So an automated detector that suspends a session (the
denial-pattern case) produces an entry indistinguishable to the fold from an operator's, and
distinguishable to an auditor, which is the only reader that should care.

**Each act is expressed in a vocabulary that already exists.** A suspend closes the session's own G1
dispatch gate, so a suspended step is refused through the same path and with the same
`ServerReject.Gate` shape as any other policy refusal; a throttle closes the effect gate over one
capability, so a breach is the ordinary structured `GateRefused` denial — which HALTS the handler in
the plan phase, and because every host call is staged to the perform phase (D8), a breach therefore
performs **none** of that handler's calls rather than some of them; and a revocation REMOVES the
performer, so it reads as `Unregistered` — the arm that says "the capability is absent from this
host" — which carries the withdrawal through `ServerCoverage` to the demanded-effect check with
nothing new to teach it. A new denial arm per control would have been the obvious design and would
have left every existing consumer of the two-arm distinction unable to see any of them.

**A `Resume` lifts the suspend and NOTHING else, and a revocation is never lifted at all.** The
monotonicity is a property of six lines — no arm of `Controls.step` removes a key from `Revoked` — and
not a promise about a lifetime, which is what makes it checkable over every prefix of a stream rather
than assertable in prose. Re-registering a withdrawn performer is a host act on a fresh session, and
that ceremony is the point. A resume that also cleared throttles and revocations would read as tidier
and would make the mildest word in the vocabulary the most consequential one.

**What this forecloses.** A throttle window is COUNTED, never timed: it is a per-invocation budget of
attempts, because a rate over wall-clock time folds to a different answer on every re-read and the
whole value of recording these acts is that it does not. A host that wants a time-based rate limit
owns that above this placement, where a clock is legitimate. The control stream is also keyed by
SESSION rather than by invocation, and is a second port beside `EffectJournal` rather than a field
added to it — the shapes agree, the keys do not, and filing a suspend under one invocation id would
make it invisible to the next one.

And the wire form is **deliberately a host document, not a specified one.** The program wire
specifies what a handler declares, what it may reach and what it reports; the control stream is what
a host's operator did to a session. Specifying it now would pin an encoding before a second host had
ever read one — the same posture the demanded-effect projection takes, for the same reason. It
round-trips canonically here so the acts are portable between this host's own stores in the meantime,
and a fifth control arm is refused at decode rather than admitted, so the closure is enforced and not
merely intended.

## D17 — The gate decides on ARGUMENTS as well as on the capability name; the policy is declared DATA, carried in the envelope, and refused through the vocabulary that already exists (2026-09-19)

**Decision.** A host declares an argument policy beside an effect registration — a closed set of
three clauses: an **allow-list** over one named argument, a **ceiling** on the declarative payload's
canonical bytes, and a **label** that is carried and decides nothing. `Handler.runEffect` checks the
effect's actual arguments against the clauses declared for its capability in the gate's own
position: after the capability is admitted by name, and still before a pipeline is evaluated, an op
reaches the apply engine, or a performer is looked up. A capability nobody constrained is
UNCONSTRAINED. The declared policy is joined onto the demanded document
(`ServerDemanded.ofTreeHandlersAndRegistry`) and is part of what `verifyWithRegistry` recomputes.

**Why the gate was not enough.** It decides about a NAME derived from the effect's own
discriminator, which is the whole decision for an effect whose arguments a host authored and not the
whole decision for one whose arguments carry a value that came off the wire. "`HostCall` allowed" is
not "`HostCall` to `api.example.com` allowed", and a permitted capability reaching an endpoint nobody
permitted is the confused deputy the escape-hatch inventory records as the residual on the host-call
hatch. The two halves compose in one direction only: a bound can narrow a capability the gate
admitted and can never widen one it refused, and a capability refused by name never has its arguments
examined at all.

**Why DATA rather than a second predicate.** `Gate` is a closure: it can be asked and it cannot be
read. A bound written down can be read back, carried in the demanded document, and put in front of a
deployer before anything runs — which is the difference between a record that says "HTTP" and one
that says "HTTP to api.example.com, ≤ 64 KB". It is also what makes the bound VERIFIABLE rather than
merely attestable: because the policy is recomputed from the registry, a host that has since widened
an allow-list, raised a ceiling or dropped a clause presents as drift. Signing the demand without the
policy would have left a verifier able to read what a host once claimed and unable to tell whether it
still held.

**Why the refusal reuses `Failed(capability, reason)` and adds NO denial arm.** The denial DU is
wire-specified — `Unregistered` and `GateRefused` are a closed `oneOf` in the program wire's outcome
schema — and neither is true here: the capability exists and the gate admitted it. A third arm would
have been a five-artefact change across two repositories (normative text, schemas, resident emitter,
manifest, host codec) to say something the existing halt already says exactly: the landing-slot
refusal beside it is the same class of check — a declarative bound on a declared argument, applied
while planning — and reports the same way. The `reason` member is an unconstrained string in the
schema, so `argument-not-allowed:<argument>` and `payload-over-ceiling:<limit>` are conformant bytes
on the day they ship.

**What a refusal may say.** The host's own DECLARATION and nothing measured from the payload: the
argument the host constrained, never the value found there, and the host's limit, never the size that
met it. A measured size is not the payload, but it is a fact about it, and an argument check is the
one place in this placement that reads a wire-supplied string — the seam to hold that line at, not the
one to concede it at.

**The document version moved to 4**, on the argument versions 2 and 3 already made rather than by
analogy to it. `constraints` is present on EVERY server tier from here on, `[]` where nothing was
constrained, so an ABSENT key says "this producer predates the policy" and an EMPTY one says "this was
read and nothing bounds these capabilities". For this member the collapse is not merely lossy: it
turns "I cannot see the bounds" into "there are none", which is the opposite of the safe reading.

**Two limits, stated rather than assumed.** A host call's arguments are read ONE LEVEL DEEP and
string-valued only, so a host whose performer reads a nested member cannot express an allow-list over
it — the bound belongs on the top-level argument the performer takes, or the performer belongs behind
a narrower registration. And a ceiling bounds a DECLARATIVE payload — a host call's arguments, a
notification's payload — never an op sequence: those are not a `JVal` at that point in compile order,
and a ceiling that silently meant one thing for three arms and another for two would be worse than one
that names the two it does not cover.

**An allow-list an effect names nothing under is VACUOUSLY satisfied**, and that is the correct
reading rather than a lenient one: a bound says what may be reached under that name, and an effect
naming nothing there reaches nothing there. A host wanting the argument to be mandatory is asking for
a clause it did not declare.

## D18 — The generic tier is cut now, as a decision; the core is parameterised by a witness whose centre is an ACTION VIEW; the UI binding becomes an adapter (2026-09-27)

**2026-09-27. Amends D4 (the timing clause) and D5 (the direction clause). Both entries stand
otherwise.** The evidence is in [`docs/generic-tier.md`](docs/generic-tier.md): the per-member
inventory, the contract written out as types, the two adapter homes, and the consumer measurement.
This entry records only what binds.

**The cut is taken without waiting for its trigger.** D4 said the generic tier would wait for a
second domain to instantiate the algebra. That has not happened. The dependency is being cut anyway,
because this domain and the UI tier are separate sovereignties, and D4's own opening paragraph
already made them so "from birth". A trigger that has not fired does not make the coupling right; it
only makes it cheaper to leave in place. D4's warning still holds: an abstraction with one witness
bakes that witness's assumptions in. The answer is not to wait. It is to **name every assumption the
contract keeps, with the evidence that would falsify it** (K1–K8 in the note), so none of them ends
up in the contract without a record.

**The contract.** `Fuaran.Program.Bounded`, `.Runtime` and `.Server` are parameterised by one record
of functions, `ProgramWitness`, in the style Core already uses for `NodeWitness` and `StreamWitness`.
It has six parts:

1. **tree**: Core's `NodeWitness<'Node, string>`, reused unchanged, plus per-node handlers,
   re-resolution, cost, query readers, binding uses, and a canonical encoding.
2. **action**: a total `View` onto four shapes: `Sequence`, `Assign`, `Call`, and `Leaf`.
3. **expression**: resolution against the store, with three outcomes.
4. **store**: assign a state key, land a query result, and a reserved-namespace predicate.
5. **op**: Core's `StreamWitness<'Op, 'Node, _>`, reused unchanged, plus `Diff` and `AbsoluteTarget`.
6. **effect and claim**: the effect's kind, destination and codec, and a claim verifier that is
   generic in the key.

Nothing is added to `Fuaran.Core.*`. Each of the three things Core lacks (a state store, expression
resolution, a claim verifier) has exactly one witness today. Promoting any of them into Core would
repeat D4's error one layer down.

**The fold interprets the view, and only the view.** It owns sequencing, the one store write, the
reserved-namespace refusal, D9's refusal of a declared result target, and D7's handler-effect arm. It
never recurses into a `Leaf`. A leaf lowers to **at most one** effect, or is refused, or is declined,
and it **never writes the store**. That is D1 exactly: control structure is the evaluator's, and
vocabulary lowers to it. Those constraints also keep `run_total`'s "at most one effect, at most one
key" true as stated. The budget, the demanded projection and the replay classification move from wire
tags onto the view, which removes their string coupling to `"Call"`, `"Chain"` and `"SetState"`. The
UI's fourteen-case totality check, together with its `#nowarn "44"` scope, moves into the adapter's
`View`, where the compiler still checks it.

**D14 applies to the new part.** The cut re-types an evaluator that already exists, so the model that
has to come first is the model of the view. Phase 1896 re-states `BoundedFold.fst` over the four view
shapes and re-proves totality, no-closure-invocation and the `Chain` homomorphism **before** it ports
`BoundedActions.fs`. No-closure-invocation becomes an obligation on the witness: the core holds no
closures, so only a witness's `View` or `Lower` could reach one. The differential oracle runs through
the UI adapter.

**D5's direction clause is resolved: no core package references `Fuaran.UI.*`, and a test enforces
that.** The three core packages take direct `Fuaran.Core.*` references in its place. They currently
reach `Fuaran.Core.Wire`, `.Column`, `.DataFrame` and `.OpStream` only transitively, through the UI
packages. The remainder of D5 holds unchanged: **no `Fuaran.UI.*` package references
`Fuaran.Program.*`.** An application in the UI tier that consumes this domain is a consumer, not a
package, and D5 never ruled that out.

**The adapter's home — A, ratified by the operator on 2026-09-27.** The adapter is two packages, split
along the core's own Fable/.NET line. One is Fable-clean and holds the UI witness plus the UI
transport loop (event validation, `DomPatch` lowering, the live connection, the client runtime). The
other is .NET-only and holds the server placement's UI event step. There are two candidate homes:

- **A, this repository** (`Fuaran.Program.UI`, `Fuaran.Program.Server.UI`). This keeps D5's direction.
  It releases core and adapter as one version in one commit. The existing suite and the scenario
  corpus stay here, run by project reference, so no skew is possible.
- **B, the UI tier** (an adapter package there that references this repository's core). This
  repository then names no UI package at all. But it reverses the surviving half of D5, ties the UI
  tier's lockstep releases to this domain's cadence, and forces the UI-typed half of this
  repository's suite and the client-effect family's certification to move out of the repository
  that owns the behaviour. Keeping them here beside a UI-tier adapter would compile the core twice,
  which is D5's skew class.

**Recommended, and ratified: A.** It is the smaller correct change, and moving later from A to B moves two leaf
packages, while moving from B back to A would move tests and a certified wire family. The
recommendation flips to B if "separate" means this repository names no UI package *at all*, rather
than only that its core does not. That was the operator's judgement; the operator ratified A on
2026-09-27 (the core must not reference UI; two leaf adapter packages here may). **Phase 1896 does not depend on the choice.** It needs only a test
witness. Phase 1897 builds the adapter wherever this clause lands.

**Consequences.**

- **Version.** All packages move to `0.6.0`, a pre-1.0 minor. It is breaking for the three core
  packages, whose public types gain type parameters. The adapter packages are new, and core and
  adapter release together. The adapter re-exposes today's names as closed aliases and partially
  applied modules, so for most consumers migration means changing one reference and one `open`.
- **Migration set.** It was measured across the consumers, not taken from the plan, and it is
  **five, not three**:
  - a composition consumer's effect-envelope verifier and its generated-application template
    (`Bounded`, and `Server` for the template). Its verifier opens UI namespaces it never declares,
    and this contract lets that verifier go UI-free, since the claim verifier is generic in the key
    and the tree walk arrives as a witness. Its composition root then declares the adapter;
  - the out-of-repository evaluation suite (D11) (`Bounded`, `Server`). It opens no UI namespace and
    needs the server adapter only because its corpus is UI trees;
  - a downstream application with a server placement (`Bounded`, `Server`). It raises as its own act;
  - two applications in the UI tier (`Runtime`; `Bounded` and `Runtime`).

  The consumers' current pins already disagree (`0.1.0-alpha.1`, `0.4.0`, `0.5.0`). Raising each one
  is that consumer's own act.
- **The program wire specification does not change.** No schema, fixture byte or rule changes. Its
  §3 already treats the action and tree-op algebras as referenced vocabularies "specified elsewhere",
  spliced byte-stably by their own canonical encoders. The envelopes around them are this domain's own
  and are UI-free today. The UI witness fills each referenced position with the same encoder as today.
  The evidence is the codec families passing byte-identically through the core and the adapter, and
  the twelve driver scenarios passing through the adapter's loop. **Any difference in a fixture byte
  falsifies this clause**, and it means the refactor changed behaviour, not only where the types
  live.

## D19 — The second witness's findings land IN Program: a halting guard in the view, an op's reach on the op witness, a registered op performer in the perform phase, and the op channel's rejection stays `string` (2026-10-01)

**2026-10-01. Phase 1967. Amends K2 of `docs/generic-tier.md` §3.7 and the D8 reading of which arm
is staged; D4's standing note records the instantiation this answers.**

The first second-domain instantiation of the generic tier — a handler that is a VERB, with store
reads, file writes and deletes, a commit and a push as the `'Op` of `ApplyOps` — ran under the
unmodified 0.6.0 `Handler.run` and was correct, and built three things beside Program to be so: its
own walk over its ops to say what the handler reaches, guards that rode the op channel as apply
errors so a refusal could halt, and a two-phase discipline of its own so a refused plan performed
nothing. Each is the drift D4 warned about, pointed the other way: a second demanded projection and
policy growing in parallel to Program's. This entry moves all three into Program, and records the
one thing it leaves as it was.

**1. The halting refusal is a shape of the view, `Require of condition: 'Expr` — option (a).**
Halting is control structure: "nothing after this runs" is a statement about the sequence, and D1
puts control structure in the evaluator and vocabulary beneath it. A handler-stage guard (option b)
would have halted too, but at the placement rather than in the algebra — a browser placement would
have had no guard at all — and it would have been a THIRD stage kind, which the program wire
specification's §4.2 closes at two and whose widening is a specification act across five artefacts.
A view shape is the action algebra's, which the specification references and does not spell; no
wire moves. The guard's condition resolves through `ExprWitness.Resolve` exactly as an `Assign`'s
`from` does: the boolean `true` holds, any other value, an unresolved condition and an errored one
halt, and an errored one's text is the halt's reason verbatim — so a domain's typed refusal reaches
the diagnostic through the arrow the contract already had. **A guard reads the state channel** (K4):
what a guard needs to see is where a verb's arguments and read results land, and a domain that keeps
its model in the tree exposes what its guards read through the channel. The fold's outcome says
`Halted`; the fold does not roll back — the store is the store as of the halt, and the placement that
rolls back is the handler, whose atomicity unit it is (D8). A leaf's `Refuse` keeps its non-halting
behaviour; nothing at the UI witness views as a guard, and `ui_never_halts` proves the UI tier
unchanged. K2 now reads: control structure is sequence + assign + call + require, and everything else
is a leaf. **D14 applied: `BoundedFold.fst` was restated over five shapes and re-proved before the
port** — the sequence homomorphism is the one law the shape changes, gaining a halting clause that is
vacuous for every view without a guard.

**2. An op's reach is a member of the op witness, `Reach: 'Op -> OpReach`, read by the argument
policy and the demanded projection.** `OpReach` is the op's named arguments — the `(argument, value)`
pairs `ServerArgumentPolicy.arguments` already returned for a host call — and its destination class
in the client effects' own `EffectDestination` vocabulary (W4: the reach-describing member sat on the
wrong channel; it now sits on both). `ServerArgumentPolicy.arguments` reads it for `ApplyOps` and
`EmitPatch`, so an `AllowList` on either arm binds, and the destination class is allow-listed under
the reserved `destination` argument, so a policy can bound WHERE an op may reach without knowing how
a domain names it. `payloadBytes` measures an op sequence as its ops' canonical bytes, so a `Ceiling`
binds too. The demanded document carries the reach as a server-tier member at **version 5** —
present and empty where the ops name nothing, on the argument versions 2, 3 and 4 each made — and
`ServerDemanded.ofEffect` reads it through the policy's own extraction, so the document and the
enforcement are one enumeration. The reach is DESCRIPTIVE, like the replay posture and the declared
policy: no coverage finding is computed from it; the argument policy is the enforcement. The UI
witness's reach is the nodes a tree op addresses, under the op's own member names, and deliberately
not every string member: a prop path, a binding slot and a prop value are what an op writes, and a
reach the document carries must never be a payload. A consequence stated rather than discovered: a
signed envelope is verified by recomputation, so every envelope signed under version 4 reports
`Unreadable` drift under this reader, naming the version — the honest refusal — and is re-signed.

**3. Program performs an op through a REGISTERED op performer, in the perform phase — the hook, not
the stated plan-only contract.** `OpPerformance<'Op>` is `InMemory` — the apply is the effect, the UI
tier's placement and every placement's default — or `Performed of ('Op -> Result<unit, string>)`.
Under a performer `ApplyOps` is a staged arm: its ops are applied in memory while planning, as always,
so a later stage reads the planned tree, and each op is staged as a call of its own — the registered
performer closed over the op, in the shape a staged host call carries — and performed after the plan
commits, in plan order beside the host calls. D8's law then covers ops with no new vocabulary:
`Performed` names `ApplyOps` once per op PERFORMED in execution order, a part-way failure is a
`PerformFailed` under that capability with the prefix that ran reported, and `Staging.fst` proves it
over the same staged list, its `plan_pure` gaining the one clause that matters — the plan phase reads
only whether a performer is registered and what it stages, never what it answers. The hook was
chosen over the documented plan-only contract because the contract would have widened `PerformFailed`
to describe a host-performed plan, which is an outcome-wire vocabulary change the specification
spells, while the hook changes no wire at all; and because that domain's placement had already written
the hook once, beside Program, which is the measure of where it belongs. The one specification
sentence a registered performer reads past — §6.2's "only `HostCall` is staged" — describes the
in-memory placement, which every conformant host had and every UI host still has; carrying the
performer case into the normative text is a specification act and is not taken here. The durable
interpreter (D12) runs in memory and journals no performed op; a verb under the durable tier is
stated as not covered rather than half-covered. `Handler.run` keeps its signature as `runWith` at
`InMemory`; `ServerServices` carries the performance and the session's arm passes it.

**4. The op channel's rejection stays `string` (W5).** A seventh type parameter for the rejection
would reach every public type that names the witness, the handler's halt vocabulary, the outcome wire
— where a reason is a string by specification — and the journal, to carry a type that crosses a
process boundary as text in every one of those places anyway. What a typed refusal does instead is
what the first second witness did: render it canonically (`Canon.render` over its own JSON) into the
string the op channel or the guard's `Errored` carries, and parse it back on the far side. The
in-repo second witness pins that crossing (`tests/Fuaran.Program.Tests/VerbWitnessTests.fs`, W5).

**What this forecloses.** A guard that recurses — a conditional with two non-refusal arms — is still
a new view case plus a model change under D14, never a leaf that threads the store (K2's falsifier
stands). An op performer is trusted on the terms a host function is; the gate and the policy decide
what reaches it, and nothing here says what it does when invoked. A reach that could carry a payload
is a witness defect, not a vocabulary one.

**The regression test is the second witness itself.** The first second witness's differential and adversaries
are the test for whether its parallel machinery can now be deleted; re-running it against 0.7.0 is
that domain's act. The in-repo second witness — a verb over an in-memory file map, with an adversary
per finding — is this repository's own, and runs in the ordinary gate.

## D20 — The contract is cut THREE ways: a required state axis, an optional walk axis, an optional dispatch axis; the guard and the performer move onto the state (2026-10-01)

**2026-10-01. Phase 1974. Supersedes D18's single `ProgramWitness` record and amends D19 decisions 1
and 3; rereads K4 of `docs/generic-tier.md` §3.7.**

Three witnesses have now measured the contract: the UI tier, which fills every member; a verb
(D19), which filled six of thirty-one meaningfully; and a document pipeline under a server placement
— a domain whose state is its tree — which filled fourteen of thirty-two. The members vacuous for
both non-UI witnesses are the same set. This entry cuts the contract along it.

**1. Three records, composed; the composition's type says which are filled.** `StateWitness<'Node,
'Op>` is REQUIRED — `Stream`, `Reach`, `AbsoluteTarget`, `Canonical`, `Diff`, `View`: the state the
ops apply to, what an op reaches, its canonical form, how a refusal crosses (D19 decision 4,
unchanged), and which ops are guards. `WalkWitness<'Node>` is OPTIONAL — `Nodes`, `Traverse`,
`Cost`, `QueryReaders`: the read-only walks, independent of dispatch, which is why it is an axis and
not half of the next one. `DispatchWitness<'Node, 'Action, 'Expr, 'Store, 'Effect>` is OPTIONAL —
`Handlers`, `Events`, `Resolve` and the `Action`, `Expr`, `Store` and `Effect` sub-records: what an
event-driven fold over a tree needs, so a domain that fills it is saying it has events.
`ProgramWitness<'Node, 'Op, 'Walk, 'Dispatch>` composes them, an unfilled position holding
`Unfilled`. A core path names the axes it reads in its signature, so a path that reads an axis a
composition does not fill is a COMPILE error, never a runtime default standing in for a member nobody
wrote. The paths that must run under every composition — the fold, the server handler, the server
demanded projection — read the dispatch position through `IDispatchPosition`, which `Unfilled`
answers at action and effect types that have no values (`Nothing`) and a `unit` store: a handler
there cannot hold a compute stage, because there is nothing to put in one, and a landing slot has no
binding channel to land in, so it is refused while planning (`no-binding-channel`).

**2. Why the two-axis proposal was wrong, on two data points.** The verb suggested "tree optional,
ops required" because the verb had no tree. The document has a tree and fills six of its eleven tree
members faithfully — and nothing on its path reads them to any effect but the walk and the hash: no
handler is reached from a document node, nothing budgets one by its handlers, nothing re-resolves one
from a store. (a) That cut would have had the document fill a whole axis for nothing, because the
members it lacks — handlers, events, the action view, the store, the effects — are not the tree; they
are DISPATCH. (b) It would have left both capabilities the document actually lacked where they were:
the guard, which resolved against the store and could not see the tree, and the performer, which was
handed the op and never the state. Both are about the STATE, and the cut that puts them there is the
one that names a state axis.

**3. The guard moves onto the state: `OpView.Require` (F-GUARD; amends D19 decision 1).** D19 put the
halting refusal in the action view and had it read the state channel, saying a domain that keeps its
model in the tree exposes what its guards read through the channel. The document showed what that
costs: nothing moves the planned tree into the store, so a handler that planned a banned edit and then
required the pack committed and published it, while the same check as an op refused it. The op
channel now has a guard shape: an op the state witness views as `Require` is resolved through the
op's own apply against the state AS OF ITS POSITION IN THE PLAN — `Ok` holds and the state does not
move (the answer is discarded, so a guard cannot write), `Error reason` halts with `reason` verbatim as
the `ApplyOps` arm's existing `Failed`, the same W5 crossing — and it is never staged and never
performed. Its demanded-projection contribution is its reach under `ApplyOps`, as an edit's is, so
the argument policy binds a guard on the same terms. The fold's `Require` stays: it is the right guard
for a domain whose guards are over the binding store. No view shape, stage kind, effect arm or
diagnostic was added. `guard_holds_moves_nothing` and `guard_refusal_halts` in `Staging.fst`.

**4. The performer is handed the state (F-PERFORM; amends D19 decision 3).**
`OpPerformance.Performed` is `'Node -> 'Op -> Result<unit, string>`: each edit is staged with the
planned state with that edit applied. For a verb whose op is the act this is unused; for a tail that
persists what the plan produced — render the document, commit the ops — it is the difference between
being handed the plan and folding the ops again from the entry state in the trusted base, which is
the plan phase run twice, once inside Program and once outside it. `Performed`, the `PerformFailed`
prefix report and the two-phase discipline are unchanged; `performer_handed_the_plan` proves the last
edit's state is the plan's final state, and `plan_pure` still holds because the plan reads only what
the registered performer STAGES.

**5. K4 is a dispatch-axis fact.** One mutable state channel beside the tree is what an event-driven
fold writes; the verb has no such channel and the document keeps its bound values inside itself. The
channel lives on the dispatch axis and nowhere else.

**What a fourth domain reads, per axis.**

- **State — always.** Six members, every one meaningful for any domain with ops: apply / encode /
  decode, reach, absolute target (replay), canonical form (the signed envelope's hash), diff (the
  session loop's; an empty diff is legal and stated), and which ops are guards (`OpView.edits` if
  none). Obligations: the apply is total and pure; the encoder is canonical (K6); a typed refusal
  renders canonically into the reason and parses back (W5); a reach value is a name the op reaches,
  never what it writes (D19).
- **Walk — if the state is a tree you want priced, walked or projected.** Obligations: `Children` and
  `ReplaceChildren` invert each other; ids have a faithful string form (K1); `Cost` is the node's own
  data cost, and the saturating arithmetic is the core's.
- **Dispatch — only if nodes carry handlers that events dispatch.** Obligations: the view unfolds a
  finite tree and its laws are the fold's (K2, K3, K5, K8); a leaf writes no store; the reserved
  namespace is the witness's predicate. A domain without events fills `Unfilled`: its reads and
  guards are ops, and its tail is a performer handed the plan.

**D14 applied a third time:** `proofs/README.md` gained "The three axes" — each theorem's members and
so the axes it needs — before a `.fs` file moved; `Staging.fst` restated its `ApplyOps` arm as one
fold and gained the three theorems above, every earlier statement unchanged; `EffectGate.fst`
followed.

**What this forecloses.** A member added to the contract names its axis, and a new core path names
the axes it reads; a path that reads dispatch "if present" is the defect this entry removes. A guard
that must thread a store through sub-actions is still a view shape and a model change under D14 (K2's
falsifier stands), on the dispatch axis.

**Version.** Rides the `0.7.0` draft: the slot is untagged, publicly unpinned and already breaking,
and a draft moves only for a change of a higher class (`STABILITY.md`). No wire member moved
(`docs/generic-tier.md` §6). The in-repo witnesses are the regression test: the UI adapter
byte-identical through the parity suite, the verb filling the state axis only, and a document
pipeline filling state and walk, with the third instantiation's two guard tests inverted and its
performer's re-fold removed (`tests/Fuaran.Program.Tests/`).

## D21 — The core algebra gains selection and bounded iteration on BOTH axes, designed for reversal; the reversible fragment is decided from the tree and undone by trace (2026-10-01)

**2026-10-01. Phase 1976. Fulfils D1 and D2; takes the route D19 named for a conditional ("a new
view case … under D14"), for selection and bounded iteration together; amends K2 of
`docs/generic-tier.md` §3.7 a second time; leaves B2 (`OpReach.Destination`) single-valued, with the
reason below.**

D1 fixes the core as sequencing + typed branching + named effects and D2 permits bounded iteration,
yet the generic tier's view had sequence, a store write, a call, a halting guard and the domain's
leaves — one structured-programming construct, plus abort. It went unnoticed because the only
witness was the UI tier, which branches in the TREE and repeats through data binding. The second
witness's re-run — a domain whose handler is a store-mutating verb — met the gap at its first verb
with an arm that does not refuse, and had to carry its own two-arm construct beside Program: the
parallel-machinery drift D19 existed to remove. This entry closes it, under D14 (the model first,
`proofs/BoundedFold.fst` and `proofs/Staging.fst` restated and re-proved before a `.fs` moved), and
records what the model argued for.

**1. Two shapes, on both axes, MIRRORED rather than shared.** `ActionView` gains `Choose(entry,
whenTrue, whenFalse, exit)` and `Repeat(bound, body)`; `OpView<'Op>` gains `Choose(entry, whenTrue,
whenFalse, exit)` over ops and `Repeat(count, body)`. The phase's default was the op axis alone, so
a state-only domain reaches them; the model argued for both, because the second witness's branch is
over OPS while the reversal theorem the phase charters is about the STORE the dispatch fold writes
(`Assign` is the one destructive step, and the one that needs a trace). One shared definition was
considered and rejected: the condition channel differs per axis — an expression resolved against the
binding store to a value, versus a guard op applied for its answer — and the state axis has no value
channel a parameter bound could be read from, so a shared shape would offer a case one axis must
refuse. D20 set the precedent with two guards, one per axis, "the guards of two different states";
the two selections and the two repeats are the same thing. D1's "one core algebra" is kept where it
matters: one evaluator per axis, one law set, and `repeat_is_unrolling` / `repeat_plans_as_unrolling`
tie each repeat to the sequence of its body so no sequence law is restated.

**2. Conditions, and the exit assertion.** On the dispatch axis the entry condition resolves exactly
as a guard's: the boolean `true` takes the true arm, any other value the false arm, and an unresolved
or errored condition HALTS before either arm (a branch that cannot decide is a defect, not a default;
the phase's "argue against halting" was argued and lost — the alternative, a default arm, silently
turns a resolver fault into a chosen branch). On the op axis the channel has two answers and no
third: `Ok` is true, `Error` is false, so a domain's typed refusal is the false value and never a halt
— the shape the verb's "already migrated / not yet" arms want, and the one a guard's protocol already
reads. The EXIT assertion (Janus; Lutz and Yokoyama) is optional, resolves against the store the arm
left, and must hold after the true arm and fail after the false arm; violated, unresolved or errored
it halts AFTER the arm with the assertion named in the reason — the arm's writes and effects stand as
of the halt, the handler rolls back (D8). Forwards it costs a program nothing to omit; omitted, the
branch is outside the reversible fragment, because nothing then says which arm to undo.

**3. The bound, and no index.** On the dispatch axis `Bound<'Expr>` is a literal count or a
parameter resolved ONCE at entry to a `JInt` and checked against `[lo, hi]`, outside which the repeat
halts before its first iteration — the over-bound refusal — so the budget can price it at `hi`
without the store. On the op axis the count is a literal the view produces: D2's range check is the
domain's, at its codec, and a deployer's ceiling is the argument policy's, through a `count` argument
on the repeat's reach (the verb witness does exactly this, and an off-list count is refused before
anything performs). The body sees no index: its one channel to state is the store it writes, and an
index it could overwrite would not be a function of the bound alone, which running the inverse the
same number of times rests on. A negative count is refused on both axes — the one guard the model,
whose count is a `nat`, cannot express, so it is the code's and is said to be.

**4. The budget.** A branch is priced at one step (its condition) plus the MORE EXPENSIVE arm; a
repeat at one step (its bound) plus its body times the bound, a parameter bound at the top of its
range. `fold_steps_within_cost` proves a run never takes more steps than this prices, so the price
computed from the tree before the run bounds the work the run does — "safe to run untrusted" extended
to the two shapes.

**5. The demanded union, the policy, and B2.** A branch demands the union of its entry, BOTH arms
and its exit; a repeat its bound and its body once. `OpView.beneath` enumerates the ops under a flow
op, and `ServerArgumentPolicy.reachOfOp` reads an op's reach over itself and those, so an untaken
arm's reach is still reach and a sequence that reaches an off-list path in either arm is refused.
B2 — whether `OpReach.Destination` becomes a set because a branch's arms may reach two destinations
— is answered NO: a branch reaches nothing of its own, each op beneath it names one destination, and
the policy reads them one by one; a set on the branch would be a second enumeration of what the arms
already say. The verb's `Branch` reaches `OpReach.nothing`.

**6. Reversibility, designed in; `Assign` by trace.** The reversible fragment is SYNTACTIC —
`reversible` reads the tree and nothing else: sequence, assign, the guard (its own inverse), a branch
WITH an exit assertion, a repeat with a LITERAL bound; never a call or a leaf (effects are a property
of the op and a later phase's). `Assign` destroys the old value, so it joins the fragment BY TRACE
rather than by construction (the Bennett embedding): a reversible run records, at each write, the
value it overwrote, and the inverse restores it with an ordinary assignment. This is the one place
trace is preferred over construction, and the reason is that the alternative — a reversible
assignment, `x += e` — is a different store algebra than K4's keyed channel, which every witness
already fills. WHERE the trace lives: beside the outcome of `BoundedActions.runTraced`, which the
plan phase holds exactly as it holds the pre-state; the forward `run` records nothing and reads
nothing, because the two are ONE fold with a tracing flag (D1's one evaluating `match` is kept; the
model has `fold` and `fold_traced` and proves them equal in outcome). WHAT it costs the contract:
`StoreWitness.Read`, the one new member, called by the reversible run alone, with K4's
read-after-write law as the witness's obligation. WHAT it refuses: a key that was absent before the
run cannot be restored by an assignment (the store has no delete), so the trace says so and
`Trace.restorable` refuses the inverse rather than building it wrong — `reverse_run` is conditional
on it, and named as such in the ladder. The inverse of a run is a program the core folds through the
same evaluator (`Reversed`, `runReversed`): a sequence inverts to its members' inverses in reverse
order; a branch to the branch whose entry is the exit assertion and whose exit is the entry
condition, the arm that ran inverted and the other EMPTY (nothing was recorded for it, and the exit
assertion is what guarantees the inverse never takes it); a repeat to the SEQUENCE of its
iterations' inverses, because each iteration overwrote different values.

**7. What halts.** Three shapes now halt — a guard, a branch (an undecided condition, a violated
exit assertion), a repeat (an unreadable or over-bound count) — so Phase 1967's "only a guard halts"
is false over the widened view. `fold_no_halting_shape_no_halt` is the general statement and
`fold_no_require_no_halt` keeps its name as the corollary for a view without the new shapes, which
is every view the UI witness produces (`ui_view_no_flow`, proved; tested over the arm-complete
corpus) — so every UI theorem keeps its unconditional form and the UI tier is byte-identical through
the parity suite and the Fable leg.

**8. D14 applied a fourth time, and two findings for the next restatement.** The op view in
`Staging.fst` is now taken to exhaustion, as the action view has been since Phase 1898, so planning
terminates structurally and the finite-unfolding obligation sits on the witness's `View`. Two things
the restatement found about the prover, recorded so they are not re-found: inside a RECURSIVE lemma,
an application with many implicit type arguments (`plan_view w cap stage x tree staged`) does not get
its result's inversion — a `match` on it fails as "patterns are incomplete" — and a let-binding with
an explicit type repairs it; and an extractable definition keeps its tuple patterns (`ROk (tree',
staged')`) because `fst`/`snd` would extract to a runtime name the `Prims` shim deliberately does not
carry, while the lemma bodies that reason about it project with `fst`/`snd`.

**Version.** Rides the `0.7.0` draft: the slot is untagged, publicly unpinned and already breaking,
and this is breaking of the same class — every exhaustive match over `ActionView` or `OpView`,
`OpView` becoming `OpView<'Op>`, `StoreWitness` gaining `Read`. No wire member moved (`docs/
generic-tier.md` §6); the demanded document stays at version 5, carrying both arms' reach only when
a program uses a branch. `STABILITY.md` has the consumer's account and `docs/migrations/phase-1976.md`
the diff.

**What this forecloses, and what it leaves.** Whether an OP can be undone is a property of the op,
declared on the state witness by the phase that owns the undo posture; this entry gives the flow
algebra its inverse and nothing else. An op-axis parameter bound would be a value channel on the
state axis — a D20-class change, not a view case. The UI adapter adopts neither shape; a UI handler
that would genuinely benefit lands as a finding against `ui_view_no_flow`'s test, never as an
adoption here.


## D22 — The undo posture: a handler is classed reversible, compensable or one-way from its declared form before it runs, every edit's inverse is computed from the pre-state the plan holds, and the undo is a handler run through the same gate and performers (2026-10-01)

**2026-10-01. Phase 1977. Follows D21: 1976 gave the flow algebra its inverse and left whether an
OP can be undone "a property of the op, declared on the state witness by the phase that owns the
undo posture". This is that phase. Adds the seventh member of `StateWitness`, the trail a run
leaves for its undo, the classifier and the undo run; moves the demanded document to version 6;
adds K9 to `docs/generic-tier.md` §3.7.**

Program already answers one question of this shape before a handler runs: `Replay.fs` classes
each handler `safe | unsafe | unknown` from its declared form, and the demanded document carries
it, so a host decides whether a session may be RESUMED without running anything. The other
question a deployer asks of a verb that writes files and pushes a branch is "if it runs, can it be
undone — and up to where?", and nothing answered it: an undo was a rollback someone wrote by hand
against each domain's store, or nothing. This entry answers it on the replay posture's terms —
read before the run, carried in the document, enforced at the placement — and records what the
model (`proofs/Undo.fst`, D14 applied a fifth time: restated and proved before a `.fs` moved)
argued for.

**1. The member, and the shape the model argued for.** The phase's shape to argue against was
`Undo: 'Op -> 'Node -> UndoClass<'Op>` with `Inverse of 'Op | Compensate of 'Op | OneWay of
reason`, the class computed against the pre-state. The model argues for the CLASS as a function
of the op alone and the INVERSE as a function of the pre-state: `Undo: 'Op -> UndoClass<'Node,
'Op>` with `Inverse of ('Node -> 'Op list)`, `Compensate of ('Node -> 'Op list)`, `OneWay of
reason`. The reason is what `undo_run_restores` makes exact: the posture is read BEFORE the run,
from the declared form, where no pre-state exists — a document computed from a registration has
no state to compute a class against — and the theorem ties that static reading to the dynamic
trail only because the class the posture read of an op is the class the undo meets for the same
op whatever state it was applied to. A member whose case could depend on the state would need a
coherence assumption ("the class answered at the entry state is the class answered at every
intermediate state") that the type now carries for free. The inverse is a LIST because the UI
witness's inverse is a diff (`TreeOpDiff.diff` from the post-state back to the pre-state), and a
diff is a list; a domain whose inverse is one op answers a singleton. Only an op the witness
views as an EDIT is asked.

**2. Reversible versus compensable is the line that matters, and the reason is a LAW.** Both can
be undone. An exact inverse obeys K9 — applied to the state the op produced, the ops the member
answers for the state the op was applied to restore that state, byte for byte through
`Canonical` — and a compensation obeys nothing: a retraction after a publish undoes it in effect
and not in history. Two consequences, both mechanised. A reversible plan can be CHECKED before
anything performs: the undo run folds the inverses against the recorded entry state through
`Stream.Apply` alone and refuses a witness whose inverse breaks the law (`undo-inverse-drift`)
rather than performing it — the one place a broken law can be caught, and the verb's tests pin it
with a lying inverse. A compensable plan reaches whatever its compensations reach
(`undo_run_reaches_compensated`), and the posture says so by its name. So a deployer who reads
`reversible` is being told the undo is verifiable, and one who reads `compensable` that it is
declared. The verdict lattice is `one-way > unknown > compensable > reversible`: a proof that a
step cannot be undone outranks a place the walk could not decide, and either outranks a declared
compensation — the replay classification's rule that only a proof is a finding, applied to a
four-valued answer.

**3. The vocabulary.** Six defects, each a derived fact and never a string a document supplied:
`compensated-op`, `one-way-op` (the member's answer for an edit, both arms of a branch counted
because which arm runs is not decided from the form, a repeat's body once); `opaque-host-call` and
`outbound-notification` (the step reached the world and no inverse vocabulary exists for it);
`emitted-patch` (the host applies it after return, and the host's to undo); and
`compute-outside-fragment` (D21's reversible fragment, read through `BoundedActions.reversible` —
this is where 1976's check composes in, on the dispatch axis, whose inverse is a PROGRAM built
from the form and so needs the exit assertion). A read contributes nothing: it lands a table in
the binding store's query slot, which is the host's cache and which a restored tree's
re-resolution still reads; the undo leaves it, and the ladder says so.

**4. The trail, and where the pre-state lives.** The plan phase records, in plan order, every
EDIT with the state it was applied TO, every compute stage with the trace the fold recorded,
every host call and notification as a step that REACHED, every patch as a step EMITTED. The
pre-state is recorded because an inverse of a write needs the old bytes and the plan phase is the
one place that holds them — the same reason D20 handed the performer the planned state.
`Handler.runPlanned` answers the plan beside the outcome; `runWith` is it without the plan, so no
caller changes. The compute stage now runs the fold TRACED (`runTraced` with the inert arm):
`traced_agrees` says the outcome is the one `runInert` answered, and the UI tier's behaviour is
byte-identical through the parity suite and the Fable leg. In the model the trail is a second walk
over the same views (`trail_views`) and `trail_agrees` says the two walks reach one tree and refuse
alike; production threads it through its one fold, and the undo differential is where the two are
seen to coincide. `run` is unchanged; `run_is_run_planned` ties it to `run_planned`.

**5. The undo run is a handler run, and that is a theorem.** The inverse plan — every edit's
inverse or compensation computed from its recorded pre-state, in reverse plan order — runs as ONE
`ApplyOps` effect through `Handler.runWith` against the store the run left, under the same
registry, performance and resolver: the gate decides `ApplyOps`, the argument policy bounds every
inverse's reach (a deployer's allow-list binds the undo as it bound the run), the registered
performers perform them, and two-phase staging holds. `undo_residual_is_prefix` is
`residual_is_prefix` read for the undo, which is why a failed undo step reports how far it got in
the `PerformFailed` vocabulary rather than in a vocabulary of its own. Then the compute stages'
binding writes are reversed by D21's inverse (`reverse` over each stage's trace, `runReversed`) in
reverse stage order — the tree and the bindings are independent stores, so the two halves compose
exactly. Before any of it: a plan that rolled back is refused (nothing to undo); the FIRST step the
undo cannot perform is refused and NAMED by its ordinal, before anything is undone
(`one_way_position_exact`, `refused_before_anything`) — a one-way op with the domain's reason, a
reached step with its capability, an emitted patch, a compute stage outside the fragment or whose
trace is not restorable (D21's `Trace.restorable`, a run-time fact the static posture cannot see,
so a `reversible` posture is a claim about the form and `undo_run_restores` adds the restorer as
its one run-time hypothesis).

**6. What the phase premised, checked.** The phase as filed composed "1976's reversible-fragment check for
the flow structure" into the classifier "so an unasserted branch is `unknown`, not `reversible`".
Checked against the model: the op-channel branch needs no exit assertion to be undone, because the
undo of this phase is by TRAIL — the plan records the edits the taken arm applied, and the inverse
plan inverts those; D21's exit assertion is what lets an inverse PROGRAM pick the arm to undo
without a trace, which the dispatch axis's reversal does and the op undo does not. So an
op-channel branch without an exit assertion is classed by its arms (both, as reach and replay
count both), `undo_run_restores` carries no hypothesis about exits, and the premise holds exactly
where it was true all along: the DISPATCH axis, where a compute stage outside the fragment —
which includes an unasserted branch — reads `compute-outside-fragment`.

**7. The document.** Version 6 adds `undo`, per handler, beside `replay`, on the argument version
3 made and for the same member shape: present on every server tier, empty where no handler
contributed, so "this producer predates the posture" and "nothing here needs undoing" never share
a spelling. Every envelope signed under version 5 reports `Unreadable` drift naming the version;
the K7 pin was re-signed over the same tree with a fresh key, its tree-hash half still the pre-cut
value. `Harvest.ofProgram` and `ofRegistration` carry both postures from one reachability.

**8. D14 applied a fifth time, and one finding for the next restatement.** A quantified hypothesis
with four bound variables and an antecedent on a projection (`forall op pre post f. apply op pre
== ROk post /\ cls op == Inverse f ==> …`) is not reliably instantiated by the solver inside a
recursive lemma; the law was restated as a LEMMA-TYPED parameter (`inverse_law w cls` is an arrow
to `Lemma`, and `undo_run_restores` takes `law: inverse_law w cls`) and called explicitly at the
one step that needs it. This is the shape to reach for first when a theorem is conditional on a
witness obligation: the hypothesis is named in the signature, no pattern is guessed, and the
ladder's "conditional on" is literally the argument list. The module checks in ten seconds under
the pinned flags, alone and in context, with `--quake 3`.

**Version.** Rides the `0.7.0` draft: the slot is untagged, publicly unpinned and already breaking
of this class — `StateWitness` gains a member, every full-literal witness construction gains a
line; `Demanded.Version` is 6. `STABILITY.md` has the consumer's account and
`docs/migrations/phase-1977.md` the diff.

**What this forecloses, and what it leaves.** The undo of a run that ROLLED BACK after a
perform-phase failure — undoing the prefix `residual_is_prefix` reports — is not offered; the
record exists (the plan carries `Committed`) and a later phase that wants it has the trail. A
landed read is not undone, by decision (item 3), until the store has a member that forgets a
slot, which no witness has asked for. The class of an op is a function of the op; a domain whose
undoability genuinely depends on the state answers `Compensate` with a compensation that reads
the state, and reads `compensable` — the honest word for an inverse that cannot be checked
against a law.

## D23 — The durable interpreter journals EVERY arm that reaches outside: a performed op stage is a journaled step at its ordinal, its subject is the op's content address, the op performer is declared like a host performer, and the journal extension is not a specification act (2026-10-02)

D12 journaled "the ONE arm that reaches outside" and gave D8's reason: a query reads, an op edits an
in-memory tree the caller may discard, a patch and a notification accumulate as values the caller
performs after the handler returns — none performed by the handler, so none performable twice. D19
then gave ops a registered performer (`OpPerformance.Performed`): every op of a committed plan is
staged as a call of its own and performed in the perform phase beside the host calls. From that
commit D12's premise was false for any domain that registers one — a performed op reaches outside
exactly as a host call does — and D19 chose to say so ("the durable interpreter runs in memory and
journals no performed op; a verb under the durable tier is stated as not covered") rather than extend
the journal. This decision extends it, and restates D12's premise: **what is journaled is every arm
that reaches outside** — the host call, and the op stage where a performer is registered. Under
`InMemory` nothing is performed and nothing new is journaled, byte for byte.

**1. An op stage is a journaled step, through the same wrapper and the same cursor.** `Durable.runWith`
takes the placement's `OpPerformance` beside its registry and wraps the op performer exactly as it
wraps a host function: ONE `wrapAt`, one ordinal cursor, so an op stage and a host call take their
ordinals from the one sequence in perform order — the plan phase is deterministic, so a replay reaches
ordinal *n* holding the same staged call the recorded run held there, whichever arm it is. The
attempt / invoke / record order is unchanged: `Attempted` before the performer, `Completed` or
`Refused` after, the third readable state ("attempted, no result") declared rather than closed, its
replay refused by default, `acceptingIndeterminateReplay` the named opt-in with its override record,
and a performer declared `Idempotent` closing the window by its own shape. The alternative — a
second journal keyed by op, or a second cursor for op stages — was refused for D12's own reason read
once more: two ledgers over one perform phase is a second account of what ran, kept in step by hand.
`Durable.run` keeps its signature as `runWith` at `InMemory`, on the terms `Handler.run` kept its
(D19); `Durable.arm` passes the host's performance, so a session whose ops reach the world is covered
without a second arm. `DurableControls` gains the same `runWith` beside its `run`.

**2. The entry is filed under `ApplyOps` with the op's CONTENT ADDRESS as its subject.** A host call's
capability names its function; two ops share a capability, so the capability alone cannot say which
op a step was about, and the divergence check — the one thing that stands between a replay and
serving one call's answer to another — would pass on any op at a recorded op ordinal. `JournalEntry`
therefore gains `Subject: string option`: `None` for a host call, and for an op stage
`sha256:` + the digest of the op's canonical form, read off the state axis's own codec
(`StateWitness.Stream.Encode`, K6 — the shard named `StateWitness.Canonical`, which canonicalises the
STATE, and that is exactly the member this must not read: the state handed beside an op is the planned
state, recomputed on replay, not the thing performed). A hash rather than the form itself, for the
reason `Journal.describe` renders no value: an op can carry a payload, and the journal's identity for a
step must stay log-safe and fixed-size — the same shape, for the same reason, as the tree hash a
signed envelope binds. The divergence check compares the subject beside the capability; a replay that
reaches a recorded ordinal holding another op refuses with `durable-replay-divergence`, as it always
did for another arm.

**3. The op performer is DECLARED like a host performer, and the facet derivation reads the
registration as a fact.** `PerformerFacets` gains `OpPerformer: IdempotencyFacet option`
(`declareOpPerformer`; `DurableServices.declaringOpPerformer`): a domain whose op is a
content-addressed write declares it `Idempotent` and reaches `ExactlyOnceEffective`, one whose op is a
push cannot claim it without saying so, and undeclared reads `NonIdempotent` on the terms an
undeclared host function always has. The derivation (`Facets.ofEffect` and everything above it, and
`Durable.guarantees` / `declaration` / `checkDeclaration`) now takes the placement's `OpPerformance`:
under a registered performer `ApplyOps` is derived on a host call's terms — strict may LOSE, accepting
may DUPLICATE, exactly-once only where declared — and in memory it is the recomputed arm it always
was. The registration is PASSED rather than declared on the facets, deliberately: a host that
registers a performer and declares nothing about it must read as an undeclared performer (reported
under `ApplyOps` by `checkDeclaration`), never as the recomputed arm it no longer is. A declaration
that also asserted the registration would be a second source of the same fact, free to disagree.

**4. The discipline is PROVED before the code moved (D14), in the staging model.** `Staging.fst`
gains the durable discipline beside the handler it wraps, over the same staged list: the journal as a
SNAPSHOT read once at entry (`journal`), the wrapper's decision per ordinal (`decide`), the perform
phase through it (`replay`) and `durable_run`. Eight theorems: a completed prefix is served and only
the rest is performed (`replay_serves_completed`, `replay_unrun_is_perform`,
`resume_performs_only_the_rest`, and `durable_resume` at the handler); an undecided step under an
undeclared performer with the opt-in off is refused before it and everything after it
(`indeterminate_refused_by_default`); it is re-invoked in exactly the two named cases and nowhere
else (`indeterminate_reinvoked_only_by_name`); a recorded ordinal holding another identity is refused
(`divergence_refused` — the subject's reason, as a theorem); and with nothing recorded the durable
run's outcome IS the direct run's (`empty_journal_is_direct`). `plan_pure` and the prefix theorems
re-prove unchanged, because the wrapper changes `r_perf`'s behaviour and nothing the plan phase reads.
The journal's WRITES and its storage stay the host's port and out of the theorem. The differential
host (`DurableInterpreterTests`, "the proved durable replay as oracle") runs the extraction beside
`Durable.runWith` over every journal shape the crash fixtures leave — nothing recorded, interrupted
between stages, a crash inside a stage under each policy, a served refusal, a diverging op — and it
went red first, on a model staged list a comprehension had shortened to two calls, before it went
green.

**5. The specification act is DECIDED: the journal extension needs no specification change.** PROGRAM
WIRE §6.2 ("only `HostCall` is staged") and §6.4 (`PerformFailed` over host calls) describe the
in-memory placement, which every conformant host had and every UI host still has; D19 left carrying
the performer case into the normative text as a specification act, and this phase does not take it,
for three reasons that are each sufficient. (a) **The effect journal is not a wire artefact.** It is
a host-internal port (`EffectJournal`: append, read, a restart claim) with no document, no schema, no
fixture and no refusal class in the specification — the host-call steps it has journaled since D12
were never specified either, and an op stage's entry is the same record with one more member. (b)
**No specified member moves.** The outcome document is unchanged: `performed` carried `ApplyOps` once
per performed op from D19 on, under the hook that "changes no wire at all", and this phase changes
what is RECORDED about those stages, not what is reported. (c) **§7.1 is checked and holds.** "A
conformant host MUST NOT journal a handler invocation as a replayable record" — and nothing here
journals an invocation. A journaled op stage is a step record keyed to an ordinal within an
invocation, served so the step is not performed twice; it is not an artefact from which a host
re-issues the invocation, and the invocation-level marker this interpreter already writes is an
audit fact a replay never short-circuits on. §7.1's own words are "ops, not invocations", and an op
stage's entry is, to the letter, an op. The one thing this decision records for the specification's
own follow-on is unchanged from D19: carrying the performer case into §6.2 remains a specification
act across five artefacts, and the sentence a registered performer reads past is still §6.2's, not
§7's.

**Version.** Rides the `0.7.0` draft: the slot is untagged, publicly unpinned and already breaking of
this class. `JournalEntry` and `PerformerFacets` each gain a member (FS0764 on a full-literal
construction — a host's persistent journal that constructs entries, and nothing else in this
repository), and `Facets.ofEffect` / `ofHandler` / `ofHandlers` / `declare` / `checkDeclaration` and
`Durable.guarantees` / `declaration` / `checkDeclaration` take the performance. No wire member, no
fixture byte, and the UI tier byte for byte: `Durable.run` is unchanged in signature and behaviour.
`STABILITY.md` has the consumer's account.

**What this forecloses, and what it leaves.** A performed op's receipt — what the performer can say it
did, and a return contract over it — is Phase 1981's, and this decision assumes nothing about it: the
journaled value for an op stage is the inert object the staged call already answers, and a receipt
rides there when it exists. The operator controls (`Controls.revoke`) still name a host performer by
function and cannot withdraw the op performer, which has no name; that is a finding, not a decision.
The journal's writes are two acts to two systems and the indeterminate window stays declared, not
closed, exactly as D12 left it — what this decision adds is that the window is now the same window
for an op stage, read, refused and overridden by the same code.

## D24 — An op performer's claim is CHECKED: it answers a receipt, a contract over (planned state, op, receipt) is declared at registration in the `registerChecked` shape, the reach obligation runs both ways, and no specification act is taken (2026-10-02)

Phase 1759 gave host functions a checked return — `ReturnContract`, composed with a performer by
`ServerEffectRegistry.registerChecked`, proved by `return_contract` — and D19 (Phase 1967), landing
the same day, gave ops a registered performer and said it is "trusted on the terms a host function
is". It was trusted on weaker ones: `OpPerformance.Performed` answered `Result<unit, string>`, so a
performer could say only that it succeeded, and no contract could check what it did. D19 decision 2
stated the reach obligation in one direction only — a reach must never be a payload — and nothing
stated the other: that the reach covers what the performer touches, which is the direction a policy
enforced against reach (a lease, a deny-list, a worker grant — the use a second instantiation that
performs ops has planned, roadmap-engine#703) actually depends on. This decision amends both. **The op performer is
constrained on the terms a host function is**, and **the reach obligation is stated both ways and is
checkable through the receipt where the domain can say how.**

**1. The performer answers a RECEIPT, and `Performed` is widened rather than doubled.**
`OpPerformance.Performed` carries `'Node -> 'Op -> Result<Fuaran.Core.JVal, string>`: the value a host
call's contract already reads, so one contract vocabulary serves both arms. The receipt is what the
performer says it did — the paths it wrote, the sha it committed, the blocks it rendered — in the
domain's own shape; it lands in no slot (`Into = None`, as an op always has), reaches no wire, and is
recorded by the durable journal as the step's completed value (D23: "a receipt rides there when it
exists"). A second `OpPerformance` case was refused for the reason D23 refused a second journal: the
contract is a WRAPPER over the performer, and composing it at registration — `performedChecked
contract perform = Performed (OpContract.check contract perform)` — is exactly the `registerChecked`
shape, so every match site (the handler's plan fold, the durable wrapper, the facet derivation, the
oracle bridge) keeps ONE arm and ONE perform loop, where a second case would have put the same
wrapper into each of them by hand. A performer with nothing to say registers through
`performedWithoutReceipt`, whose receipt is the inert empty object the staged call always answered.

**2. The contract is over (planned state, op, receipt), and is a return contract AT the op.**
`OpContract<'Node, 'Op>` is `{ Name; Holds: 'Node -> 'Op -> JVal -> bool }`; `OpContract.describe` is
`return-contract:<name>`, the ONE refusal vocabulary a return contract has — the op axis coins no
second prefix, so a reader of a `PerformFailed` reason learns which contract and not which arm, which
is what a denial has always told them. `OpContract.check` is `ReturnContract.check` with the state and
the op in hand, clause for clause: a raw refusal through unchanged, a receipt that holds through, a
receipt that does not become the contract's name and never the receipt. The three arguments are the
whole point: a contract that could not see the op could not know its reach, and one that could not
see the state could not check a receipt against what the plan produced.

**3. Proved first (D14), as a reading of `return_contract` made visible, plus the identity for the
uncontracted case.** `EffectGate.fst` gains `op_contract`, `check_op` (production's wrapper),
`op_at` (the return contract an op contract IS at one state and op), and the bridge
`op_contract_keyed`: in production the contract is composed INTO the closure the plan phase stages
as the op's token, and in the model that is the hypothesis that the token staged for (state, op)
carries the contract at (state, op). Four theorems: `check_op_is_check_return` (one check, two
keyings); `op_token_checked` (under the keying, the behaviour the perform phase sees for an op token
IS `check_op` over the raw behaviour); **`op_return_contract`** — the three clauses of
`return_contract` and two more in the op's own vocabulary: every landed receipt of an op stage
honours the contract at the state and the op it was staged from (`op_receipts_honour`), and when the
first rejected result is an op stage's, `PerformFailed` at that position names THIS contract, the
handler is rolled back and `Performed` is exactly the stages before it; and
**`uncontracted_is_direct`** — the handler's outcome under the wrapper that declares nothing is its
outcome under the raw registry, as an equation, which is "a performer with no contract behaves
exactly as today" as a theorem rather than a reading, and is why the staging and gate theorems
re-prove unchanged for it. The model identifies an op stage by its TOKEN, not by its capability
string, because the prover reasons about neither string content nor `strcat` inequalities
(`strcat "host:" fn =!= "ApplyOps"` is unprovable there), and a token is what the staged call
carries anyway. A go-red mutant — `check_op` accepting a rejected receipt — fails `op_token_checked`
as it should. The differential host runs the extracted `check_op` beside `OpContract.check` over 48
(state, op, behaviour, verdict) cases, with the (state, op) handed to the contract recorded and
compared on both sides.

**4. The reach obligation, both ways.** D19's direction stands: a reach is a NAME and never a payload.
The new direction is on the witness beside it: **an op's reach covers what its performer touches when
handed the op** (`docs/generic-tier.md` §3.5). The receipt is the domain's route to checking it — the
in-repo verb witness answers the paths and targets it touched and `Receipt.withinReach` checks each
against the reach's `path` and `target` arguments; its `Escaping` adversary, which writes a path the
op's reach does not name and says so, is refused with `return-contract:within-reach`, the op absent
from `Performed`, the escaped path in no diagnostic. What is checked is the performer's ACCOUNT, and
`docs/performer-boundary.md` says so: a performer that overreached and reported only what was within
reach passes, exactly as a host function whose result satisfies its contract passes whatever else it
did — which is why the obligation is stated on the witness and the theorem claims the check, not the
coverage. The document witness is unchanged: `Fuaran.Doc`'s sink has nothing to say beyond success,
and registers through `performedWithoutReceipt`.

**5. The durable tier records a refusal, never a false completion.** `Durable.runWith`'s wrapper
hands the op stage's performer through unchanged — the contract is inside the performer as registered
— so a receipt the contract rejects reaches the wrapper as `Error "return-contract:<name>"` and is
journaled as `Refused` at its ordinal: a decided step, served on replay as the same refusal, never a
`Completed` value and never the indeterminate window. `DurableInterpreterTests` pins the journal's
rendering for both the receipt (the completed value IS the receipt) and the refusal.

**6. The specification act is DECIDED: none.** Return contracts are host-declared and never specified
(Phase 1759 added none). A receipt reaches no wire member — it lands in no binding, appears in no
outcome document, and the journal that records it is the host-internal port D23 item 5(a) already
found outside the specification. Its contract's refusal rides PROGRAM WIRE §6.4's `PerformFailed`
`reason`, which already carries "the performer's own text": `return-contract:<name>` has been that
text for a host call since Phase 1759, and an op stage's `PerformFailed` under `ApplyOps` has been D19's
since Phase 1967. No specified member moves, no fixture byte moves, and the one sentence a registered
performer reads past is still §6.2's, on D19's and D23's terms.

**Version.** Rides the `0.7.0` draft: the slot is untagged, publicly unpinned and already breaking of
this class. `OpPerformance.Performed`'s payload type changes (every registered performer and every
`performedBy` caller — in this repository the two witnesses and three test suites); `OpContract`,
`OpPerformance.performedChecked` and `performedWithoutReceipt` are new. No wire member, no fixture
byte, and the UI tier byte for byte: `InMemory` is untouched and `Handler.run` unchanged.
`STABILITY.md` has the consumer's account.

**What this forecloses, and what it leaves.** A receipt that lands in a binding slot — the op arm
gaining an `Into` — is NOT taken: it would make `ApplyOps` a dispatch-axis consumer, and a domain that
wants a receipt in its state can write it as an op. The operator controls' inability to withdraw the
op performer (D23's finding) stands. A contract keyed by capability STRING in the model is foreclosed
by the prover (item 3); a model that distinguishes op tokens from host tokens by a token-side
predicate is the shape a stronger statement would take, and nothing yet needs it.

## D25 — The outcome names the arms it took, a state-only composition has a handler document, and a ceiling clause bounds a number; no specification act and no theorem statement moves (2026-10-02)

The second witness's third run (roadmap-engine#703) placed two store-mutating verbs on this domain
against the Phase 1976 build. It found three gaps that are generic to any domain rather than that
domain's own vocabulary, and so this repository's under D18. The run worked round each one. None of them should
need working round.

**1. B3: the handler outcome carries its flow decisions, host-side.** `HandlerOutcome` gains
`Flow: FlowDecision list`, where `FlowDecision` is `Chose of tookTrue` or `Repeated of count`.
- **Order:** plan order and pre-order, so a branch's or a repeat's own decision comes before the
  decisions inside it.
- **Both axes feed it.** The op axis (`OpView.Choose` / `OpView.Repeat`) is threaded through
  `planOps` beside the undo trail. A compute stage's fold is read off the trace it already records
  (`FlowDecision.ofTrace`). There is one fold and no second walk.
- **The event tally carries it too.** `HandlerTally.Flow` holds the flows of the handlers an event
  invoked, in invocation order, so the session placement can report them.
- **On a rolled-back outcome** it names the decisions taken before the effect that halted, on the
  terms `Diagnostics` survives a rollback. An op effect whose plan was refused contributes nothing of
  its own, because its plan was refused whole.
- **Why the run needed it.** It mapped a verb's arm onto an exit code by reading the conditions a
  second time. That is sound only while no arm writes what a condition reads, and the outcome is now
  the reading.

Two things were decided rather than defaulted:
- **Host-side, not on the wire.** `HandlerReport` does not carry `Flow`, so the outcome document the
  specification describes is byte-identical, and the UI tier's outcomes are byte-identical because no
  UI handler uses either shape. Putting the arm trace on the wire would be a specification act
  across all five artefacts. The one consumer so far reads the outcome in-process, so nothing yet
  pays for that act.
- **No theorem statement moves.** The flow is an observation threaded beside the plan; it changes
  neither the store, the staged list, `Performed` nor a halt. `Staging.fst` and `BoundedFold.fst`
  say nothing about it, and the oracle bridge fills it empty and does not compare it. Its claim (it
  names the arms the plan took) is tested, not proved: the verb domain covers both arms, a nested
  repeat and a halt, and the toy domain covers a compute stage. Disabling the op-axis push turns
  three of those tests red. A model of it would be `trail_views`' shape, a second walk proved to
  agree with the fold, and it waits for a consumer that needs the claim proved.

**2. H1: the handler codecs run under every composition.** `HandlerWire` was typed at a full dispatch
axis, so a domain that fills only the state axis could not encode a handler as a Program document,
and so could not bind a signed envelope to one (D15).
- `HandlerWire`, `Replay` and `Harvest.ofRegistration` now read the dispatch position through
  `IDispatchPosition`, as the handler loop and the demand walk already did.
- `ProgramWire` gains `decodeActionIn` and `replayDefectsOfActionIn` over the action witness alone,
  and the full-axis functions delegate to them.
- **A compute stage decoded at such a composition** is refused on `malformed-referenced-value`: the
  action is a referenced value and there is no vocabulary to decode it. That class is the
  specification's own, so no refusal class is added.
- **A landing slot decodes**, because a composition without a binding channel has no reserved
  namespace to check it against. The handler refuses it while planning (`no-binding-channel`), which
  is still before anything external runs.
- `HandlerWire.contentAddress` is the specification's `sha256:` form over the canonical handler
  document.
- `SignedEnvelope.signAddressed` / `verifyAddressed` sign and verify a content address paired with a
  demanded projection. `sign` / `verify` are now those with the tree's hash and its walk, byte for
  byte as before.
- Verification stays recomputation: the caller recomputes the address and the projection from the
  registration it holds, and the carried bytes have no say. A changed handler whose demand did not
  move is a bad signature, and a relaxed policy is drift.

The in-repo verb domain gained an op decoder, `encodeOp`'s inverse, so its handlers round-trip.

**3. R2: `ServerConstraintClause.AtMost(argument, limit)`.** Every value under the argument must read
as an integer no greater than the limit.
- **What counts as an integer.** Only the canonical decimal spelling: an optional minus sign, no
  sign on zero, no leading zero, no whitespace, at most eighteen digits. Anything else is refused,
  because a second spelling of one number would pass the bound under one reading and reach the
  performer under another.
- **Refusal token:** `OffList argument`, the allow-list's, which names the argument and never the
  value. The clause is vacuously true where the effect names nothing under the argument, on the
  allow-list's reading.
- **Integer members are now arguments.** A host call's top-level integer members join its string
  members, as decimal text. Without that, an `AtMost` on a numeric argument would pass vacuously
  over exactly the value it bounds. It also tightens an existing allow-list on such a name, which
  used to pass over the number unseen and now sees it.
  This reverses a limit this repository had stated, "a top-level member whose value is a string",
  in the policy module's header and in an `EffectConstraintTests` case that pinned it. Both are
  amended. The limit was a statement of scope rather than an argument for it, and nesting stays
  out of scope.
- **Rides document version 6** on the argument `denyList` rode version 5: no producer of a version-6
  document before it could declare one, a reader built before it refuses a document that carries
  one at the clause, and the version belongs to an unreleased draft.
- **No proof moves.** `EffectGate.fst` takes the argument policy as an arbitrary function, and its
  theorems hold for every policy (the `plan_effect` congruence over `r_policy`).
- The demanded corpus (`conformance/demanded-effect-projection.json`, Phase 1978) carries the clause
  in its policy vector and is regenerated.

**What this does not do.** It records no flow on the wire, as item 1 says. It models no flow, also
item 1. It adds no `AtMost` for non-integer quantities: a byte size is `Ceiling`'s, and no other
quantity has a consumer.

## D26 — The op performer is revocable: a fixed reserved key names it, and a revoke of that key refuses every op stage at its ordinal, before the stage is attempted, in both interpreters (2026-10-02)

D23 closed with a finding, not a decision: "the operator controls (`Controls.revoke`) still name a
host performer by function and cannot withdraw the op performer, which has no name". A revoke is a
registry edit (`Controls.apply` removes the named function), the op performer is not a registry
member — it is the placement's `OpPerformance`, handed to the interpreter beside the registry — and
so an operator who revoked every host performer still had ops performed. `Durable.fs`'s controls
header claimed the opposite: that wrapping the registry left "no arm of the vocabulary a control can
be forgotten for". It was true of every arm but this one. This decision closes the finding.

**1. The identity is a FIXED, RESERVED key — `OpPerformance.RegistrationKey`, which is `"ApplyOps"` —
not a name the host declares at registration.** The phase left both open. A declared name was
weighed and refused on three grounds. (a) **It has nothing to distinguish.** A placement registers at
most one op performer, which is why `PerformerFacets.OpPerformer` is one slot rather than a key
(D23 §3), and a control stream is scoped to one session, so the key need only be told apart from the
host's own function names in that session — never from a second op performer. (b) **It would be a
second identity for an arm that already has one.** The op stage is gated, throttled
(`ThrottleWindow.Capability = "ApplyOps"` already throttles it), journaled (`Durable.OpStageCapability`)
and reported (`checkDeclaration`'s undeclared-performer line) under `ApplyOps`. A declared name
would be the one place the arm is called something else, free to drift from the rest. (c) **It costs
a breaking change for no capability.** Every registration function and every match on
`OpPerformance.Performed` would change — across the server package, the verb and document
witnesses, and the extraction tests — to carry a string nothing else reads. The rule in `Journal.fs`
("what a control record may carry") holds: the key is vocabulary, never a payload. **The cost, stated
rather than hidden:** a host function the host has itself registered under the name `ApplyOps` shares
the key, so one revoke withdraws both arms. That is the over-broad direction, which is the safe one for
a kill switch, and the alternative — a revoke of the key that skips the like-named host function —
would leave that function unrevocable. A future host with two op performers in one session (none
exists, and the type admits one) is the trigger to revisit, and the revisit is a declared name.

**2. A revoked op performer refuses at the op STAGE — at the stage's ordinal, in the perform phase,
before the performer is invoked — and not while planning.** A revoked host performer is refused while
planning: removed from the registry, its call reads as `Unregistered` and the handler performs
nothing. The op stage cannot be refused at that point, and should not be. The plan phase never looks
the op performer up (an edit is applied in memory and STAGED whatever is registered), so the stage is
the first point the performer would be reached; and refusing there is what lets a resumed durable run
SERVE the stages its journal recorded and refuse the first it did not, which a plan-time refusal
would deny — it would report a run whose recorded prefix reached the world as one that performed
nothing. The consequence is D8's residual, unchanged in shape: a host call staged BEFORE the op stage
has performed and is named in `Performed`, and the op stage fails as
`PerformFailed("ApplyOps", "control-performer-revoked")`. The control record is
`ControlRefusal.Revoked("ApplyOps", actor, reason)`, the shape a revoked host call's has; and
`describeRefusal` now renders a revocation as "refused — its performer was withdrawn by …", because
its old text ("reads as unregistered") was false of an op stage.

**3. Both interpreters, through one decision.** `Controls.opPerformerRevocation` reads the key out of
the folded `Revoked` map, and `Controls.opStageRefusal` turns it into the stage's refusal, recording
the `ControlRefusal` as it answers. The DIRECT interpreter takes it through
`Controls.performance`, beside `Controls.apply` for the registry: a withdrawn op performer is replaced
by one that answers the refusal, so the registered performer is never invoked. The DURABLE interpreter
takes it through a hook rather than through a replaced performer, and the difference is deliberate:
the hook is asked only for a stage the journal has NOT served, and before the `Attempted` record, so a
refused stage leaves the effect journal untouched. A replaced performer would have been invoked inside
the journal's attempt / invoke / record order, writing `Attempted` and `Refused` for a step that
reached nothing — and a later run would then SERVE that refusal from the effect journal instead of
re-deciding it from the control stream, which is where the act lives. `Durable.runGuarded` /
`armGuarded` are the uncontrolled interpreter with that one hook exposed (internal);
`Durable.runWith` / `run` / `arm` pass the refusal that never refuses and are unchanged in signature
and behaviour, and `DurableControls.runWith` / `arm` / `stepVia` pass the controls' refusal.

**4. Monotonicity is unchanged.** `Controls.step` gains no arm and no arm removes a key from
`Revoked`, so a withdrawn op performer stays withdrawn across every prefix of the stream; a `Resume`
lifts the suspend and nothing else; and because the refusal is re-decided from the control stream on
every run rather than journaled, a resumed run is refused exactly as the first was.

**5. In memory there is nothing to withdraw.** Under `OpPerformance.InMemory` the apply is the effect,
performed while planning, and nothing reaches outside; a revoke of the key changes nothing there, and
`Controls.performance` returns the value it was handed.

**6. The facets name the op performer by its key.** `checkDeclaration`'s undeclared-performer line
for the op performer is filed under `OpPerformance.RegistrationKey` and its detail names it, so a
finding names every performer by the key a revoke would use — `host:<key>` for a host function, the
key itself for the op performer. No member is added to the facet vocabulary: the key IS the
capability the line was already filed under, which is item 1's point (b) read from the other side.

**Version.** Rides the `0.7.0` draft as an additive change: new members
(`OpPerformance.RegistrationKey`, `Controls.opPerformerRevocation` / `opStageRefusal` / `performance`)
and a refusal path a session reaches only by recording a revoke of the key. No wire member, no fixture
byte, no control-stream byte and no proof statement moves; a session that revokes nothing runs byte
for byte as before, in memory and durably, journal entry for entry. `STABILITY.md` has the consumer's
account, including the one behaviour a host already recording revokes can observe.

**What this forecloses, and what it leaves.** It forecloses an op performer with a host-chosen name;
item 1 names the trigger to reopen it. It leaves the demanded-effect COVERAGE check unaware of a
withdrawn op performer: `Controls.coverage` reads the registry, which never held the op performer, so
a host whose op performer is revoked is still reported as covering `ApplyOps`. Coverage asks whether
the host HAS a capability, and in-memory ops are covered whatever is revoked, so the honest answer
needs the placement's performance beside the registry; that is a change to the coverage question,
not to the controls, and is left for the phase that asks it. And the staging model
(`proofs/Staging.fst`) is untouched: to the model a refused stage is a performer that answers a
refusal at its ordinal, which `r_perf` already quantifies over, and the journal's WRITES — the one
thing the hook does differently from such a performer — are outside the theorem (D23 §4), so nothing a
theorem states moves.

## D27 — The proof hosts stage an op token that CARRIES the planned state and the op, so `op_return_contract` runs differentially at the handler and `op_contract_keyed` is tested rather than assumed; production's types are unchanged (2026-10-02)

D24 proved `op_return_contract` for a whole handler run, conditional on the bridge `op_contract_keyed`:
the token the plan phase stages for (state, op) carries the op contract AT (state, op). Its
differential evidence stopped one level below the statement. The staging and effect-gate hosts in
`tests/Fuaran.Program.Server.Tests/ProofOracleTests.fs` instantiate the model's performer token as
production's own closure — `GateToken = string * Performer` for a host call, and for an op the
closure over the state as of the op — and the model's `checked_by` keys a contract on a token, which a
closure cannot be inspected for. So what ran was the wrapper (`OpContract.check` beside the extracted
`check_op`, 48 cases) and the verb witness end to end; the bridge was true by construction in
production and never exercised against the model. This decision records why the host's token now
differs from production's, and what that buys.

**1. The host's op token is `OpToken (state, op)` — test typing, not a production change.** The
op-contract host's `r_op_perform` answers, for each (state, op) the plan phase stages, a token that
carries that planned state and that op, beside a `HostToken (fn, performer)` for host calls; the
model's per-token contract keys `OpToken (s, o)` to `op_at contract s o`, which is the keying
`op_contract_keyed` states, and the raw behaviour applies the host's own op performer to the
token's (s, o). Production keeps its closure: `OpPerformance`, `OpContract`, `Handler.stagedOp` and
`Durable.runWith` are untouched, and nothing in `src/` moves. The two tokens differ ON PURPOSE. A
closure is what production needs — the contract composed into the performer before the plan phase
splits it, so every match site keeps one arm — and it is exactly what makes the bridge true by
construction and therefore untestable. Data is what the model needs: a contract can be keyed on it,
and a keying that is wrong can be written down and shown to lose. The host is where the two meet, so
the host is where the token is chosen, and it is chosen to carry what the hypothesis quantifies over.
Carrying the canonical forms instead (a state hash and the op's content address) was considered and
not taken: the model's contract is handed whatever the token holds, and the state itself is what
production's contract is handed, so carrying the value keeps the two contracts one predicate.

**2. What the differential compares, and how it can lose.** Forty cases — five plans (an op alone,
two ops in one stage, an op then a checked host call, a host call then an op, host call / op / host
call / op) at four op-performer behaviours (honest, foreign, honest then foreign, a raw refusal),
contracted and uncontracted — run the extracted `Staging.run` with the extracted `checked_by` beside
`Handler.runWith` under `OpPerformance.performedChecked`, comparing the outcome and the one
performer log on which host calls and every op's handed (state, op) are recorded. The honest receipt
names the planned state's hash and the op's content address, so a contract keyed on the wrong state
or the wrong op rejects it. The go-red keying is the right contract on the right op at the ENTRY
state: run against the main differential while the host was authored it lost ten of the forty
cases, and the committed GO RED case pins the loss. The durable reading runs the same cases under
`Durable.runWith` beside the extracted `durable_run`, comparing the ordinals and the decided steps —
production's journal records against the model's invoked ordinals with the staged call's capability,
subject (read off the token's op) and wrapped answer — and resumes both over the journal production
left. A contract-rejected receipt journals as `Refused` at its ordinal on both sides and is served
on resume without invoking.

**3. The ladder moves; no theorem does.** `proofs/README.md` moves `op_contract_keyed` from the
assumed rung to the differentially tested one and cites the host for `op_return_contract` at the
handler level; `proofs.json` gains `op-contract-keyed-agrees-at-the-handler` (tested);
`proofs/check.ps1` names the host under the effect-gate module's `HostSubject` and raises that list's
`HostMinCases` from 7 to 12. The hypothesis stays a hypothesis in `EffectGate.fst` — the token is
opaque in the model, which is the point of the model — and no `.fst`, no extraction, no wire member
and no fixture byte changes. The parity host (`tests/Fuaran.Program.Parity.Tests/ProofOracleTests.fs`)
stages no op token and is unchanged.

**What this forecloses, and what it leaves.** It forecloses reading "true by construction" as
evidence: a bridge hypothesis whose production side is a closure is now tested by a host that stages
data, and a later bridge of that shape should be tested the same way. It leaves the per-token
distinction in the model as D24 left it — op tokens and host tokens are told apart by the host's
keying, not by a token-side predicate in the model — and the host-call contract keyed by function
NAME (`effect-gate-bridge-assumed`) on the assumed rung, since `registerChecked` keys it that way and
no closure stands between the two.

## D28 — Control coverage reads the op performer: a revoked op performer closes coverage's gate over `ApplyOps`, `Controls.coverage` takes the placement's performance, and the durable form reads it from the host record (2026-10-02)

D26 closed with a clause it left open: "it leaves the demanded-effect COVERAGE check unaware of a
withdrawn op performer". `Controls.coverage` and `DurableControls.coverage` read the registry, the op
performer was never a member of it, and so a placement whose operator had revoked
`OpPerformance.RegistrationKey` refused every op stage at run time while its coverage still reported
`ApplyOps` covered. The revoke worked and the report said it had not. This decision closes the clause
(Phase 1986).

**1. Coverage reads the placement's `OpPerformance` beside the registry.** Under
`OpPerformance.Performed`, with the key in `Revoked`, coverage's gate refuses `ApplyOps`; in every
other case coverage is exactly the registry's under the controls, as before. The rule is the one
`Controls.performance` already applies to the run, so the report and the effect are decided from the
same two facts — the folded control state and the placement's performance — and cannot disagree.

**2. The withdrawal is carried by the GATE, so the finding is
`CoverageFinding.ServerGateRefusesCapability "ApplyOps"`, not an absence.** This is the call that
needed deciding, and it is decided against the reading that looks more natural. A withdrawn HOST
performer reads as `UnregisteredServerFunction` because the coverage vocabulary has a registration
fact for host functions (`ServerCoverage.HostFunctions`) and a revoke removes the function from it.
It has NO registration fact for the op arm: `ApplyOps` is one of the arms that need no performer and
"only ever meet the gate" (`Demanded.fs`, `ServerCoverage`), so the gate is the one fact coverage
holds about it, and a withdrawal of the arm can only be said there. Saying it as an absence would
need a new `ServerCoverage` member (an op-performer slot) and a new `CoverageFinding` arm — a record
gaining a field breaks every full-literal construction and a closed DU gaining a case breaks every
exhaustive match, both in `Fuaran.Program.Bounded`, whose coverage model is placement-generic and
knows nothing of an op performer. That is a larger change to a different package for a distinction
no consumer branches on today. **The cost, stated rather than hidden:** `CoverageFinding`'s note says
only the gate arm "is resolved by changing policy", and a revoke is monotone — no `Resume` lifts it.
The suspend already reports through this arm (a suspended session has the capability and refuses
it), so the gate finding already means "refused by policy OR by an operator's control", and the
op-performer revoke joins the suspend there. **The trigger to revisit** is a consumer that must tell
a revoked op performer from a policy refusal from the coverage report alone; the revisit is an
op-performer slot on `ServerCoverage` with its own finding, filed against `Fuaran.Program.Bounded`.

> **Amended by D37 (2026-10-08, Phase 1993):** the operator ruled the revisit on 2026-10-02 — a
> revoke is permanent, so a revoked op performer reads as an absence. `ServerCoverage.Withdrawn` is
> the slot and `CoverageFinding.ServerCapabilityWithdrawn` the finding; this item's gate reading is
> superseded. Items 1 and 3–6 stand.

**3. Coverage carries no actor and no reason, for either kind of performer — the phase's premise
that a withdrawn host capability is reported "naming the actor and reason" was checked and is false
of coverage.** `ServerCoverage` is a vocabulary and a gate; a withdrawn host function's finding names
the function and nothing else. The actor and reason live in the control state coverage was read from
— `Controls.opPerformerRevocation` for the op performer, `ControlState.Revoked` for both — and on the
`ControlRefusal.Revoked` record a run produces. The tests assert both from one fold: the finding names
the key the revoke used, and the state it was computed from names who and why. Putting the actor into
`ServerCoverage` would be item 2's breaking change to `Fuaran.Program.Bounded` again, and for a host
function as much as for the op performer — a widening of the coverage question beyond this phase,
not a gap in its answer.

**4. `Controls.coverage` gains the performance as a parameter; `DurableControls.coverage` keeps its
signature and reads `host.OpPerformance`.** For the durable form the host record already carries the
performance, so the input arrives through a value the caller passes today and nothing breaks. For
`Controls.coverage` a second function beside the old one was weighed and refused: the old one's
contract is "coverage with the controls in force", and left registry-only it would go on answering
that question wrongly for every performing placement — a function that lies by omission is debt, and
this side's doctrine forbids it. Its one in-repository caller is `DurableControls.coverage`; a direct
caller passes `OpPerformance.InMemory` to reproduce the old answer exactly. The change rides the
`0.7.0` draft, which is already of the breaking class; `STABILITY.md` has the consumer's account.

**5. In memory there is nothing to withdraw, and coverage says so by covering `ApplyOps`.** Under
`OpPerformance.InMemory` the apply is the effect, performed while planning, and nothing reaches
outside (D26 §5); a revoke of the key changes nothing at run time, so coverage reports the arm
covered. The phase's wording ("coverage says so rather than claiming `ApplyOps`") is read in that
sense — coverage does not claim a withdrawal that did not happen — because reporting `ApplyOps`
withdrawn in memory would contradict the run, which is the defect this decision exists to remove.

**6. Monotonicity is inherited, not re-implemented.** The rule reads `Revoked`, which no
`Controls.step` arm shrinks, so a withdrawn op performer is reported withdrawn on every prefix of the
stream after the revoke, a `Resume` included; the tests assert it prefix by prefix. With the op
performer not revoked, coverage is the registry-only formula, compared capability by capability under
an empty stream, a host revoke, a suspend and a throttle of `ApplyOps`, for both performances.

**What this forecloses, and what it leaves.** It forecloses reporting the op performer's withdrawal
as an absence without a change to `Fuaran.Program.Bounded`; item 2 names the trigger. It leaves the
uncontrolled host coverage (`ServerSession`, read off the registry with no controls) as it was — with
no controls there is nothing withdrawn to report. No wire member, fixture byte, demanded-document
byte, control-stream byte or proof statement moves.

## D29 — `Each` over a literal collection is vocabulary that lowers to the core by SUBSTITUTION, on both axes; the substitution is the witness's and the fold runs the sequence; a placeholder is bound lexically by one `Each` and refused at validation; the specification does not move (2026-10-02)

**2026-10-02. Phase 1990. Fulfils the per-element case D1 and D2 charter and D21 could not express;
the first of three phases on per-element iteration (1991 extends the collection to one the store
holds, 1992 is the grid-shaped witness that exercises both). Under D14: `proofs/BoundedFold.fst`,
`proofs/Staging.fst`, `proofs/Undo.fst` and `proofs/EffectGate.fst` were restated and re-proved
before a `.fs` moved. Amends K2 of `docs/generic-tier.md` §3.7 a third time.**

D21 gave the core `Repeat(bound, body)` and deliberately gave its body no index: an index the body
could overwrite would not be a function of the bound alone, which running the inverse the same number
of times rests on. The consequence is that a loop whose body depends on WHICH iteration it is in
cannot be written. The first domain to need one is a spreadsheet's automation, whose importer resolves
`For i = 2 To 100: Cells(i, 3)` into a fixed array of cell identities; today that array can only be
run unrolled — one copy of the body per element, total, and growing the wire with the data. This
entry adds `Each(collection, placeholder, body)`, where the collection is a LITERAL list in the tree
and the body reads the current element through a placeholder, and records what the model argued for.

**1. The shape, on both axes, mirrored.** `ActionView` gains `Each of collection: JVal list *
placeholder: string * body: 'Action`; `OpView<'Op>` gains `Each of collection: JVal list *
placeholder: string * body: 'Op list`. Mirrored rather than shared, as D21 item 1 mirrored `Choose`
and `Repeat`, because what the placeholder stands in differs per axis: on the dispatch axis an
EXPRESSION of the domain's that reads the placeholder by name, resolved like any expression once the
element has been written over it; on the state axis an OPERAND of the domain's op — a path, a target,
an address. The collection is a list of `JVal`, the one value vocabulary the core owns, and a literal:
its length is the bound, fixed by the tree (D2), and no store is consulted to read it.

**2. It lowers by substitution, and the SUBSTITUTION IS THE WITNESS'S.** D1 says richer control
structure is vocabulary that lowers to the core, never a second evaluator. The core cannot see
inside an action or an op — that is the whole of D18 — so it cannot write an element over a
placeholder in one. What it can do is ask: `ActionWitness.Substitute: string -> JVal -> 'Action ->
'Action` and `StateWitness.Substitute: string -> JVal -> 'Op -> 'Op` are the two new arrows, each the
domain's own recursion over its own type, and each is called ONLY when an `Each` is met — a domain
with none fills them with the identity (the UI adapter does, and the toy's one op). The fold lowers
an `Each` to the body with each element substituted, in collection order, and folds the results as
it folds a `Sequence`'s members: the store threaded, the lists concatenated, the first halt the whole
answer. The handler plans an op-channel `Each` the same way, element by element. There is no new
evaluator, no new channel to state and no new case for anything downstream to price: the budget sums
the lowered elements' costs (no step for a bound, because a literal collection is not read), the
demanded projection and the replay classification read the lowered form, `OpView.beneath` lists the
substituted ops so the argument policy sees every address a placeholder stands for, the undo defects
read the substituted ops' classes (which the unsubstituted body cannot show — a publish to `{t}` is
compensable for one element and one-way for another), the trace records the elements that ran under
`Trace.Each` so a reader sees how many (`FlowDecision.Iterated`), and the inverse of an `Each` run
is the SEQUENCE of its elements' inverses in reverse order — each element overwrote different values,
exactly as D21 said of a repeat's iterations. Reversal is inherited, not re-proved.

**3. What the model owns, and what the witness does.** The model's `VEach act elements` and `OEach
elements` carry the elements ALREADY LOWERED — the body once per element, substituted — because the
model's action and op types are abstract and substitution into them is not a thing the model can
define; the witness's `View`, applied to exhaustion, is where the element meets the body, exactly as
it is where an action meets its shape. Over that view `each_is_lowering` (`BoundedFold.fst`) is an
EQUATION: an `Each` folds to the same outcome and placement as the sequence of its elements, traces
the same steps under its own constructor, is in the reversible fragment exactly when the sequence is,
and is priced as the sequence is; `each_reverse_is_sequence_reverse` says its inverse is the
sequence's; on the op axis `each_plans_as_lowered` (`Staging.fst`) says it plans as its elements
concatenated. Every existing theorem — totality, blindness, the reserved-key invariant, the halting
clause, `traced_agrees`, `reverse_run`, `fold_steps_within_cost`, the staging, gate and undo ladders
— extends over the shape as over a sequence, with no new lemma beyond the mechanical `_each` cases
that mirror the `_repeat` ones. **The obligation this leaves on the witness, stated rather than
assumed away:** `Substitute` preserves the body's SHAPE — the substituted action or op views as the
original does, with the placeholder replaced in every operand and nothing else moved; a nested `Each`
keeps its own collection and placeholder. It sits beside the obligation that `View` unfolds finitely,
and it is TESTED where the model cannot prove it: the differential hosts hand the model the elements
substituted through the production `Substitute` and run production, which substitutes as it folds,
beside it, over a toy corpus that covers an empty collection, one element, several, a halt inside an
element, nested iterations with distinct placeholders, and an `Each` inside the other two flow shapes;
a `Substitute` that moved the shape would show as a divergence there. A property the ladder also
records: on a tree containing no `Each` the lowering is never invoked — a witness whose `Substitute`
throws runs the Each-free corpus to the same answers through every walk.

**4. The element cannot be overwritten, so the case D21 refused an index for does not arise.** The
element is a value in the TREE — written over the placeholder before the body runs — and not a cell
in the store the body writes. A body that assigns to a key cannot change what the placeholder stood
for in its own or any later element; the inverse runs the elements' inverses in reverse order against
exactly the elements the forward run saw, because the elements are the collection's, fixed by the
tree. This is what D21's reversal argument required of an index and could not have from one.

**5. The binding rule, and where it is enforced.** An `Each` binds exactly ONE placeholder,
LEXICALLY, over its body. An `Each` nested inside another names its OWN placeholder, and a name an
enclosing `Each` already binds is REFUSED rather than shadowed — so no body ever reads a placeholder
two binders could mean, and the substitution order of nested lowerings (the inner lowered first, the
outer written over the result) can never change what an element stands for. A body that reads a
placeholder no enclosing `Each` binds is refused. Both are decided from the TREE alone: the core walks
the view with the set of bound names, and asks the witness only which placeholders a node's OWN
operands read (`ActionWitness.Placeholders`, `StateWitness.Placeholders` — the two other new arrows;
`[]` for a domain with none). The refusal is at VALIDATION, never at run time: `BoundedActions.run`
and `runTraced` refuse an ill-scoped program at entry, before its first step, as a halt naming the
placeholder with nothing run, written or emitted; `Handler.planOps` refuses an `ApplyOps` effect
before its first op plans, naming the placeholder as the arm's `Failed`. The static walks are public
(`BoundedActions.scopeDefects`, `StateWitness.scopeDefects`) so a host that validates a program at
registration reads the same answer. The run-time fallback — a placeholder reaching a resolver
unsubstituted — is a domain error the scope check exists to make unreachable, and the toy's resolver
says so if it ever is. Not modelled: the model's expressions and ops are abstract and read no names;
the ladder carries the refusal as tested.

**6. The specification does NOT move, and the phase's wire task is answered rather than performed.**
The phase as filed asked for `ProgramWire` and `HandlerWire` to encode `Each`, with the
specification's normative text, schemas, emitter, manifest and new fixtures in the same change-set.
Checked against `docs/generic-tier.md` §6: the program wire specification never spells a shape of the
action algebra — its §3 names the action and op vocabularies as referenced, "specified elsewhere", and
its rule 2 forbids restating their cases; a compute stage's `action` and an `ApplyOps` effect's ops are
carried by the DOMAIN's own codec (`ActionWitness.Encode`, `Stream.Encode`), spliced verbatim (K6).
`Choose` and `Repeat` moved no wire member for the same reason (D21: "no wire member moved"), and so
`Each` moves none: where the wire carries an `Each` compactly, it is the domain's codec that carries it
— the toy's and the verb's test codecs gain a case and round-trip it; the UI adapter's codec is the UI
specification's and the UI tier adopts no `Each`. `ProgramWire`'s one touch is the replay
classification, which is a walk over the view and not an encoding. No schema, fixture byte, refusal
class or rule of the specification moves, the five-artefact forward coupling is not engaged, and the
codec families and the driver scenarios pass byte for byte. A refusal class for the scope defect was
weighed — it would make the scope check a decode-time refusal across the specification's vocabulary —
and declined as a specification act this phase has no need of: the refusal lands at the fold's entry
and the handler's plan, through vocabularies that exist.

**7. D14 applied a sixth time, and what the restatement found.** The model's `VEach` and `OEach`
fold, trace, plan and walk as a sequence does — their cases in every lemma call the list lemma that
already exists — so termination stays structural (an element is a subterm of the list of elements)
and the four modules re-check in their usual time with no change to any `decreases` clause and no new
proof technique. The finding worth recording is the one that shaped item 3: a model that substituted
itself — a witness whose `w_resolve` pre-substitutes, or a syntactic `subst` over the view — was
designed first and set aside. Both need the fold's `VEach` case to recurse into a term that is not a
subterm (the substituted body), which costs either a size measure on every lemma in the module or a
commutation law for nested placeholders stated as a hypothesis; and both put into the model a
substitution the model's abstract `e` and `a` cannot define, so the obligation on the witness would
have been the same law under a longer proof. Carrying the lowered elements in the view puts the
obligation where D18 already puts `View`'s, and leaves the proofs saying exactly what they say.

**Version.** Rides the `0.7.0` draft: the slot is untagged, publicly unpinned and already breaking,
and this is breaking of the same class — a case on `ActionView` and on `OpView<'Op>`, two members on
`ActionWitness` and two on `StateWitness`, a case on `Trace` and on `FlowDecision`, and
`OpView.beneath` taking the substitution. No wire member, fixture byte or demanded-document byte
moves for any program that uses no `Each`; the demanded document stays at version 6. `STABILITY.md`
has the consumer's account and `docs/migrations/phase-1990.md` the diff.

**What this forecloses, and what it leaves.** The collection is LITERAL: a collection the store
holds — a region's extent read once, recorded in the trace, replayed from the record — is Phase 1991's,
under the operator's four conditions, and nothing here presumes its shape. A placeholder stands for a
VALUE: a placeholder in a key of the dispatch axis's store (`Assign`'s key is a string the view
carries) is not expressible, by design — on that axis an address-dependent write is a leaf or an op,
and the op axis carries it. Shadowing is refused rather than defined; a later need for it is a change
to item 5, with the substitution order then load-bearing. The UI adapter adopts neither shape; a UI
handler that would genuinely benefit lands as a finding against `ui_view_no_flow`'s test.

## D30 — Program certifies its wire format over a non-UI witness: the toy is a specification subject with a scenario family of its own, a second obligation lets a trace record a handler run, and a family selection says which families a run certifies (2026-10-03)

**2026-10-03. fuaran#2011, the first of the phases that move the UI adapters out of this repository
(fuaran#2012 moved them: D32). Specification side: `PROGRAM_WIRE.md` §10.6, the four `toy-*` schemas, the
`driver-semantics-toy` scenarios and the checker's toy branch. No package moves: everything on this
side is in `tests/`, so `STABILITY.md` is untouched and no version advances.**

Until this phase Program could certify its own wire format only through the UI witness. The
specification's `driver-semantics` family records UI trees; the parity suite, the Fable leg, the
server suite and the proof host's corpus all ran them through UI-tier types. Moving the adapters
would have taken half of this repository's conformance evidence with them, and left a gate that
could not go green on its own format.

**1. The toy witness is a specification subject, and its vocabulary is OWNED there.** The toy of
D18 (`tests/Fuaran.Program.Tests/ToyDomain.fs`) fills all three axes and names every shape the fold
distinguishes, so it is the witness the specification now states in full: a tree (node, label
expression, handlers by event, children), the nine actions and five expressions, the `Relabel` op,
the state and the `Sound` effect (§10.6). Unlike the UI tree it is not a referenced vocabulary, so
the specification's §2 governs it without exception, a scenario's `tree.json` is its canonical
bytes, and a recorded tree is compared as an owned document — decoded, re-encoded, compared. The
effect alone adopts §5.2's envelope (a `kind` discriminator, the emitter's member order), because a
trace compares effects as emitted.

**2. The wire codec is written BESIDE the witness, not into it.** `ToyWire.fs` encodes and decodes
every toy document; the witness's own `Encode` members are left exactly as they were. Those members
are what the core hashes and the replay classification reads — an action's canonical form names only
what that classification needs — and widening them would have moved digests the genericity suite and
the proof hosts pin, for a reason that has nothing to do with either. Two encoders of one action is
the cost, and it is bounded: the op's two spellings are pinned equal by a test, and the action's are
two different documents for two different readers. A decoded `Ring` carries a closure that FAILS if
invoked, so a fold that recovered behaviour from the slot would be caught rather than read as inert.

**3. A trace can now record a handler run, through a second OBLIGATION rather than a new shape.**
The shard listed the argument-policy gate, staged perform and the op channel among the vocabulary the
family covers. Checked against the corpus, the premise did not hold for the UI family it named as the
model: no UI scenario records a handler run — the server suite registers a handler against
`server-handler-call` and asserts the outcome in F#, so that reading was never in the corpus. Nor
does the UI family reach `Choose`, `Repeat`, `Each` or `Require`: the UI witness views no action as
any of them. So the toy family covers the listed vocabulary by adding what was missing rather than
by mirroring the UI family. §10.2 already records the obligation a scenario presumes "so that a
scenario presuming something else enumerates rather than renumbers"; this phase is the first to use
that, with `handler-loop`. A handler-loop scenario names its handlers as `hostHandlers` — named,
never carried, on §10.3's reasoning about policies — and §10.6 registers one set, `toy-relabel`,
whose three handlers pin the op channel committing an edit, the argument policy refusing a plan, and
a staged host call declining after a complete plan. A placement with no handler registry is out of
scope for those scenarios, and the client legs say so by name.

**4. The legs.** The conformance leg is `ToyFamilyTests.fs` in `Fuaran.Program.Tests`, which
references no UI-tier package (`CoreBoundaryTests` names the harness files and reads the project's
declared, resolved and built references): every scenario at the client placement and at the generic
`ServerSession` under the handler set it names, the no-handler server reading against the client,
the count, and a mutated trace going red at the first step it touches. The Fable leg compiles the
same shared runner (`ToyScenarios.fs`) to JavaScript. The proof host folds every scripted action of
every toy scenario through the extraction and the ported core (`proofs.json`,
`toy-family-model-agrees-with-shipped-code`); a handler-loop scenario's call is compared unanswered
there, since answering it is the staging oracle's subject. Each leg prints the family's scenario
count. The seeds that generate the corpus are `ToySeeds.fs`, emitted by
`Fuaran.Program.Tests --emit-toy-scenarios`, which records a trace only when every placement in
scope agrees, and a test holds the corpus and the seeds equal.

**5. A family selection, and a record of who certifies what.** `FUARAN_PROGRAM_FAMILIES` (or
`run.ps1 -Families`) selects the families a run certifies; an undeclared name fails the run. Every
suite that reads a family consults it and skips a deselected family by name — except the server
suite, whose two UI-family legs read the parity loader unconditionally and are UI-typed, so they
left with the adapters in fuaran#2012 (D32). That exception is RECORDED, not hidden: `ToyFamilyTests`
holds the table of which families each suite certifies and which suite ignores the selection, and
checks both against the suites' own sources, so a suite that starts or stops reading a family, or
consulting the selection, without the table saying so goes red. On a toy-alone run the gate is green,
the parity suite, the proof host's UI corpus and the Fable leg's UI half skip by name, and the server
suite still exercises the UI family — which is the one sense in which "the toy family alone" is not
yet the whole gate, and the one fuaran#2012 closed (D32: the server suite left, and the table's
exception with it). (Amended by D31, fuaran#2017: those legs, and the
proof hosts and codec certification beside them, are no longer the only certification of anything this
repository keeps — the core's evidence is re-hosted at the toy witness, so what fuaran#2012 moved is the
UI adapter's own evidence and nothing Program must keep.)

**6. The UI family's loader reads its own family only.** `FixtureIo.scenarios` and the Fable leg's
`loadScenarios` took every manifest scenario; with a second family in the manifest they would have
handed a toy tree to the UI decoder. Both now filter by family, which is also what lets the server
suite stay unedited here.

**What this forecloses, and what it leaves.** It does not make the toy a product or a second
implementation of the loop (§11.3's deferral stands: one host still records both families). It does
not specify the toy's `exit` assertion, which no scenario exercises, nor a host policy for the toy,
whose one effect names no destination. The UI family is untouched, byte for byte, and moves to the UI
tier's repository with the adapters.

## D31 — The core's proof differentials and its codec certification are re-hosted at the toy witness, in the project that reaches no UI type; what stays behind the UI tier is evidence ABOUT the UI tier (2026-10-03)

**2026-10-03. fuaran#2017, between fuaran#2011 and fuaran#2012. Specification side: `PROGRAM_WIRE.md`
§10.7, four `toy-*` vector families with a `subject` member, `vocabularyFreeDocuments` in the manifest,
and toy models in all three emitters. No package moves and no `src/` file changes: everything on this
side is in `tests/`, `proofs.json` and `proofs/check.ps1`, so `STABILITY.md` is untouched and no
version advances. No `.fst` model and no proved statement changed.**

**Why.** fuaran#2012 was dispatched to move the UI adapters and their suites out, and stopped before
moving anything: eleven of the ladder's twelve tested claims, and the only certification of
`ProgramWire`/`HandlerWire` against the specification's vectors, were hosted in suites that reach the UI
tier. Their hosts compile `proofs/oracle`, which is not a package; moved, they would have left the core
uncompared with its models on any gate of its own, with both gates green (re-homing D7). The guard it
landed (`CoreBoundaryTests`, `uiHostedEvidence`) is what this decision shrinks.

**1. Every differential about the CORE runs at the toy witness, in `Fuaran.Program.Tests`.** That
project now references the oracle project (FSharp.Core-only, unpacked). New hosts, each a port of its
UI original with at least its case count and every go-red case kept:
`ToyStagingOracleTests.fs` (staging 8, effect gate 12 — including the op-contract wrapper and the keyed
handler host with its durable reading — and undo 6), `ToyDurableReplayTests.fs` (durable replay 13),
`ToyBoundedFoldOracleTests.fs` (the generic fold with the flow-shape, each and toy-family claims, 7).
The toy's apply is total and its witness has no guard, so the hosts COMPOSE what the UI corpus reached:
a strict apply refusing a relabel of an absent node, a view making check relabels `Require`, an `Undo`
classing them one-way and one relabel a declared compensation. The toy witness itself is unchanged —
its `Encode` shapes are digests other tests pin. Each claim in `proofs.json` names its toy host; the
UI copies ran where they were until fuaran#2012 moved them (D32), and were no longer any claim's host.

**2. The proof leg runs several hosts per module.** `proofs/check.ps1` gives each module a list of
hosts, the toy host first; a module whose model also describes UI-adapter code keeps its UI host
second, and that entry leaves with the adapters.

**3. The codec is certified at a second subject the specification owns.** The vectors in the UI
vocabulary stay exactly as they were. The specification adds toy-subject vectors for every codec path
the UI vectors cover that the toy can reach — handler, server effect, the toy's one client effect, and
outcome — with their derived replay classification, reproduced by all three emitters; invocation and
logic-tree-ref documents carry no vocabulary and are certified by a host of either subject as they
stand. `ToyWireConformanceTests.fs` certifies the GENERIC codecs at a toy witness composed with the
toy's wire codec (`ToyWire`), with the same five properties as the UI host; the UI host now certifies
the vectors with no `subject`, and checks that the two subjects partition the manifest.

**4. What stays behind the UI tier, and why it may.** `uiHostedEvidence` is now the bounded fold over
the UI witness's fourteen arms, the budget's UI weighing and the UI BoundedDriver's G2 gate, and the
UI-typed codec certification — evidence about the UI adapter's code, which leaves with it. The core's
half of the budget claim is a new tested claim, `budget-generic-model-agrees-at-the-toy-witness`. A new
boundary test moves a re-hosted claim back onto a UI-reaching suite, directly and through a project
reference, and requires the guard to see it.

**Findings recorded, not fixed here.**
- **The budget model has no flow shapes.** `Budget.fst`'s `act` is `ALeaf | AChain`, so the model prices
  `Choose`, `Repeat` and `Each` as leaves, while `Budget.actionCascadeCost` prices them by their arms,
  bounds and elements. Invisible at the UI witness (no UI action views as a flow shape); real at the
  core. A named case in the toy budget host holds it and goes red when the model gains the shapes.
  Closing it is a model change.
- **§9.5's refusal is keyed on the referenced vocabulary.** `ProgramWire.refuseResultTarget` refuses a
  `Call` carrying `into`; a toy handler whose `Ring` is `targeted` decodes and is refused only by the
  fold (§10.6). The specification records that no toy vector pins the codec's reading; deciding it needs
  either a witness-level rule in the codec or a ruling in the text.
- **The text names no refusal class for a `Sound` with an extra member.** `ToyWire.decodeEffect`
  answers `missing-member`; §5.2's arms answer `undeclared-member`. §10.7 records it as open; no vector
  pins it.
- **A count in the ladder was wrong.** `flow-shapes-model-agrees-with-shipped-code` said nineteen flow
  cases; the corpus carries eighteen, now asserted by label.

**What this forecloses, and what it leaves.** It does not move anything out of the repository; that is
fuaran#2012's, and its precondition is now met for the core's evidence. The UI-witness claims above
still compile `proofs/oracle`, so moving their hosts is a decision fuaran#2012 has to take about the
UI half of the models; this decision does not take it. (fuaran#2012 took it, D32: the two claims moved
with the adapters, over byte copies of the models and their extractions, and this repository's leg still
checks the models.)

## D32 — The UI adapters live in the UI tier's repository, which depends on this core's released packages; this repository pins, declares and names no UI-tier package; supersedes `docs/generic-tier.md` §4's option A (2026-10-04)

**2026-10-04. fuaran#2012, after fuaran#2011 (D30) and fuaran#2017 (D31). Supersedes the ratification of
option A recorded in `docs/generic-tier.md` §4 (2026-09-27). Breaking for this repository's package set:
two packages leave it. The four core packages are unchanged and keep 0.7.1.**

**What moved.** `Fuaran.Program.UI` and `Fuaran.Program.Server.UI` — the UI witness, the pre-0.6.0
aliases over the generic core, the UI transport loop and the server placement's UI instantiation —
moved to the UI tier's repository, file for file, under the same package ids (re-homing D6). So did
every suite that was UI-typed: the bounded, runtime, server and parity suites, the parity project, the
RunQuery benchmark, the UI-vocabulary family's Fable leg and the `client-program` sample. They take
that repository's lockstep version from their first release there, so the version line jumps from
0.7.1 to that tier's; 0.7.1 is the last version of either published from this repository. They consume
this core by PACKAGE, at its released 0.7.1, and never by project reference.

**Why the dependency now runs this way.** D5 put the adapter here because a UI package referencing a
Program that carried UI types reproduced its version-skew class. D18 removed the UI types from the
core, so a UI-tier package depending on this core depends on a core that contains none of them: there
is no cycle and no skew class left for option A to avoid. What option B's "against" column named —
the UI-typed suites and the UI-tree scenarios leaving the repository that owned the behaviour — was
answered before the move rather than by it: D30 made the toy a specification subject and D31
re-hosted every differential and the codec certification that is about the CORE at the toy witness,
so nothing this repository keeps is certified only through the UI tier. What left is evidence ABOUT
the UI adapter, and it now runs beside the adapter.

**The rule, enforced.** This repository pins no `Fuaran.UI.*` package, and no project in it declares
one or one of the two adapter ids. `CoreBoundaryTests` reads the central package file and EVERY
project file in the tree and fails on either; it was made to fail once with a pin added to
`Directory.Packages.props` and once with a reference added to a project, then reverted. The probes
that used to be shown red on the adapter are now shown red on synthetic inputs, because the one real
subject that referenced the tier has left.

**The evidence, and where each piece lives now.**

1. **No evidence this repository claims is certified only through the UI tier.** `uiHostedEvidence`
   is EMPTY and the guard asserts it stays empty; it is still shown able to go red, over two synthetic
   suites — one declaring a UI-tier reference, one reaching it only through a project reference —
   to which a claim's host is pointed.
2. **The two claims ABOUT the adapter moved with it** (`model-agrees-with-shipped-code`,
   `budget-model-agrees-with-shipped-code`). Their rows stay on this ladder as pointers, carrying the
   ladder's `repo` field and that repository's paths, not deleted. The UI tier's repository holds
   byte copies of `proofs/BoundedFold.fst`, `proofs/Budget.fst` and their extractions, declared in its
   `copies.json` with this repository's files as canonical, re-checks the copied models on the same
   pin, byte-diffs their extractions and runs the two differentials, case for case. This repository's
   proof leg still checks every model and byte-diffs every extraction; its hosts are the toy-witness
   lists alone.
3. **The UI-vocabulary wire vectors** are certified there by the server UI suite; this repository
   certifies the codec against the toy-subject vectors (D31).
4. **The demanded corpus stays here**, beside the codec that is its authority. Two of its vectors are
   real harvests of a UI program, so its EMITTER moved with the server UI suite, which writes a byte
   copy (declared in that repository's `copies.json`, canonical here) and compares its emission with
   it. Here, `DemandedCorpusReadTests` re-derives every vector's recorded reading from this
   repository's own `Demanded.decode` with no UI type in reach, so a codec change that moves a reading
   is red here first. The corpus's `generator` member names the emitter's new home.
5. **Three structural guards stayed.** The scans of `src/Fuaran.Program.Server` and
   `src/Fuaran.Program.Bounded` that lived in the server suite (no second stage fold, no engine named
   on the durable contract surface, no second evaluator) are about THIS repository's sources, so they
   were re-homed verbatim to `CoreSourceGuardTests`.

**What it costs, stated.** A change to the core that an adapter must follow is now a release here and
a pin raise there — the cross-repository ordering option B's "against" column named. That is the
normal posture of a substrate and its consumers, and it is what the rest of the re-homing plan needs:
this repository's core moves to a neutral substrate organisation next, and could not while it pinned a
UI tier. The Trusted Publishing policy for the two ids on the UI tier's repository is an operator act
on the registry, recorded in the phase's outcome rather than here.

## D33 — The substrate neutrality sweep: the tree names no private project, product, repository or workspace artefact, and the history finding is recorded rather than rewritten (2026-10-04)

**2026-10-04. fuaran#2013.** This repository is moving to a neutral substrate organisation, and a
repository there references neither of the organisations it serves' private content. Program grew up
in one of them and then served the other, so before the move its tree and its history were swept
against that rule. This entry records the sweep so that it can be re-run, what it changed, and what it
deliberately left.

**The pattern set.** One case-insensitive extended regular expression in five classes: (1) private
repository, product and organisation-internal names; (2) the maintainers' planning-command names and
their workspace tooling and script names; (3) workspace instruction and planning-document file names;
(4) framing that implies a private ecosystem around this repository, and the vocabulary of the
coordination layer that consumes it; (5) the planning engine's name anywhere but a bare citation. An
allow-list admits the copyright line and `NOTICE`'s attribution; bare phase citations
(`roadmap-engine#703`, `fuaran#1967`, `Phase 1967`); the specification repository's current
organisation slug where a workflow locates it, which the re-home retires; this repository's own pack
script naming itself; the Unicode term "Basic Multilingual Plane"; and the workflow comment stating the
specification's present visibility, which its public flip retires. The literal set names the private
things it looks for, so it cannot be published in a file whose claim is that it names none. It is held
on the maintainers' private side as a two-line file (the pattern, then the allow-list, each
LF-terminated) whose SHA-256 is
`e94be5417fdfb713d2d2ea99e22c90227b99d78c99f23fe1194e1dbac836f193`, and it re-runs from the repository
root as:

```powershell
$banned, $allowed = Get-Content <the recorded pattern file>
git grep -n -I -i -E $banned | Select-String -NotMatch -Pattern $allowed
```

An empty result is the pass. The history form is the same pattern over every commit's added lines
(`git log --all -p`) and over every message (`git log --all --format=%B`).

**What the tree sweep changed.** No behaviour moved; every change is prose or a test message.
- **D24 and D25.** D24 explained the both-ways reach obligation by the planned use of the instantiation
  that performs ops, naming the layer it belongs to; it now says "a second instantiation that performs
  ops", with `roadmap-engine#703` kept. D25 said its three gaps were generic "rather than" that layer's
  vocabulary; it now says rather than that domain's own. The re-homing plan expected the citation in
  D19 and D25; D19 cites nothing private, and the second one sat in D24.
- **D11** described the structured-document domain's parent folder in workspace terms; it now says its
  parent directory. D11's unnamed statement of where the evaluation suite lives stays: it names
  nothing, and it is the boundary's reasoning.
- **`proofs/README.md`** cited a consumer's trust-ledger plan by name, twice; it is now "a consumer's
  trust ledger".
- **`docs/performer-boundary.md`** named the host SDK and gave a path into a private planning tree for
  the escape-hatch inventory; it now says "a host SDK" and "the UI tier's escape-hatch inventory",
  with `fuaran#900` kept.
- **The verb witness.** `VerbDomain.fs` names nothing specific to the layer that consumes it. Its
  tests' comments and two assertion messages called the file the verb moves a "shard", a planning
  word; they now call it a note, which is what its path (`notes/x.md`) already said.

**Deliberately not swept.** Generic nouns that name no artefact: "workspace", "estate", "vertical",
"operator", "driver" and "dispatch" (both program vocabulary), and "shard" where a decision cites the
plan a phase was written against. The public repositories this tier cites — the UI tier's
`fuaran-dotnet`, `fuaran-core`'s proof kit — and the local folder-feed convention are public, so
citing them is not a reference to private content. Revisit any of these when an outside reader is
misled by one.

**History.** 135 commits on every ref. Added lines: 14 in 9 commits (`2554a4f` 4, `aa8f9c6` 3, and
one each in `f6a4a34`, `dd85868`, `cbeded1`, `54a4333`, `5042dbf`, `3c2a07b`, `2c73705`). Messages: 10
lines in 5 commits (`607515f` 4, `f6a4a34` 2, `cbeded1` 2, `e7e1156`, `e7c58f8`). Most are the
bootstrap-era instruction file and pack-script header that `607515f` removed at the public flip, and
the citations this entry rewords. This repository is already public, so its history is not rewritten
here: the finding is recorded, and any remedy is the maintainers' act, not this repository's.

## D34 — `RunQuery` gains a generic evaluator seam: the host's evaluator receives the source, the pipeline and the named-source resolver together, beside the host functions on the effect registry; the in-memory fold is the absent case and the reference; a host that cannot declare its evaluator a pure read is staged like a host call (2026-10-08)

**2026-10-08. Phase 1905.** `ServerEffect.RunQuery` carries a `DataSource` and a `Transform list`
behind the gate and the argument policy, but until this entry its evaluation was fixed: the handler
resolved the source BY NAME into a whole table and folded the pipeline in memory. A host that could
answer the pipeline more cheaply (from a database, a file with predicate pushdown, a remote service)
was handed the name and never the pipeline, so it had to materialise everything. D18 kept that shape
deliberately; this entry adds the one seam D18 left out, and adds it generically. Nothing in it says
what the host does.

**Where the seam lives: on `ServerEffectRegistry`, beside `HostFunctions`, not on `ProgramWitness`.**
D18's witness parameterises a DOMAIN: its tree, its actions, its store, its ops. The query's types are
not the domain's. `DataSource`, `Transform` and `Table` are the substrate's, the same for every
witness, so a witness member would be generic in nothing. And an evaluator is not a property of a
domain: two hosts of the same domain can answer the same query from different places. It is a host
act, like registering a performer, and the registry is where this placement keeps host acts that sit
behind the gate. Placing it there also means every interpreter that takes a registry, direct and
durable, reaches it without a signature change, and the gate and the argument policy decide before it
is ever asked: a refused capability never reaches an evaluator.

**The signature is `source -> pipeline -> resolver -> Result<Table, QueryFault>`, synchronous.** The
phase was written against `Deferred<Result<Table, _>>`. Checked against the tree, that premise does
not hold here. Every host seam of this placement is a synchronous `Result`: the host functions, the
op performer, and the named-source resolver the fold already used. The handler is a two-phase fold
that decides before it performs, so it has no point at which a pending answer could be awaited. A
`Pending` could only become a halt, and a host can say that with an `Error`. The substrate's
`Deferred` also lives in a package this repository does not reference. The "bound environment" is the
named-source resolver (`ServerServices.Sources`), the only environment the fold resolves against. A
host that needs an asynchronous evaluator blocks inside it, exactly as a host function does today.

**Absent is the fold, byte for byte.** `ServerEffectRegistry.denyAll` carries `QueryEvaluator =
None`, and `None` runs `QueryEvaluator.inMemory`, which is today's evaluation moved, with the same
halt reasons (`QueryFault.describe` on an `Eval` fault is the discriminator the handler always
reported). No codec moved, and the program wire specification and its corpus do not change. The
existing suites run unchanged against the absent case.

**The static query-schema checks run unchanged; a host answer they refute halts, naming both.** The
seam changes where a table comes from, not what shape it has. `QueryEvaluator.checkedAgainst`
composes the walk the pre-execution check already runs (`Schema.ofPipeline` over the host's declared
`SourceSchemas`) onto the evaluator's answer. A disagreement is `QueryFault.SchemaMismatch`, whose
halt reason is `query-schema-mismatch: expected <derived>, answered <answered>`. Both renderings name
only columns and types, which come from the host's own declarations and the host's own answer, never
a row. A derived column must be answered, with its derived type where one is stated, and a closed
derivation admits no column it does not name. Column ORDER is not compared, because readers address
columns by name. The server placement composes the check through `ServerServices.effects`, which is
the registry both the direct and the durable arm now take. With no evaluator it changes nothing,
since the fold is the reference the derivation is checked against, not something to check. A
pure-read answer that is refuted halts while planning (`Failed`); a staged one halts while performing
(`PerformFailed`).

**Staged is the default. Unstaged and `Idempotent` only where the host declares a pure read.**
`QueryEvaluator.reaching` (staged) and `QueryEvaluator.pureRead` are the two constructors, and the
posture is the host's declaration, which nothing here checks. A pure read keeps today's placement: it
is evaluated while planning, recomputed on replay, and repeats freely. A host that cannot say its
evaluator is a pure read gets D8's answer for anything that may reach outside, the same as a
`HostCall`: the query is admitted while planning, asked only after the plan completes (so a halted
plan asked nothing), its table lands then, and the run's trail records `Reached` (one-way for undo).
The default is staged because staging fails closed. A host that wrongly declares a pure read can
re-run a side effect; a host that wrongly leaves an evaluator staged pays only placement. The
durability doctrine prefers that trade, and it is the same reason every other default here is closed.

**What a staged query costs, stated.** Its table lands after the plan, so a `Compute` stage later in
the same handler does not see it. `HostCall` with `into` already behaves this way. The durable
interpreter journals the staged answer at its ordinal under capability `RunQuery`, with the table in
the column codec's canonical form (`QueryEvaluator.through`), and a replay serves it without asking
again. The repeat facet is declared with `DurableServices.declaringQueryEvaluator`, and
`NonIdempotent` is the default for an undeclared facet, on `facetOf`'s terms. Unlike the op
performer's registration, the evaluator's registration is not visible to the facet derivation (it is
on the registry, which the derivation is not given). So the DECLARATION is what tells the derivation
that `RunQuery` reaches outside, and `Facets.undeclaredQueryEvaluator` is the check that catches a
staged evaluator the facets were not told about.

**What this entry does not reach, recorded rather than papered over.** Two published STATIC postures
read only the handler's declared form, which names no evaluator: the demanded projection's replay
reasons (`HandlerWire.replayReasons`) and its undo posture (`Undo.postureOf`). So for a host with a
staged evaluator they say what they have always said about a `RunQuery`, which is a read. The runtime
fails closed in both places: the undo run refuses at the `Reached` step (`OneWayStep`, naming
`RunQuery`), and the durable interpreter journals the step. Making the static postures say it would
need a new defect tag in the demanded document, and that is a wire change this phase is bound not to
make. It is left to a successor that can move the specification.

**The law family is what a host runs to certify its own evaluator.** `QueryEvaluatorLaws.certify`
takes an evaluator and the fixtures the host declares. Each fixture is a source, a pipeline, and the
named tables both evaluators resolve against. On every fixture the evaluator must answer what the
fold answers: the same table, byte for byte in the column codec's canonical form, rows in the fold's
order (a reader may depend on it), or a fault with the same halt reason. Each disagreement is reported
with the fixture's name and both answers. The fold passes trivially, and a filter pushed down to the
source passes because it answers the same table. The family certifies agreement on the declared
fixtures and nothing beyond them. The posture declaration is likewise the host's claim and is not
tested.

**What the seam does not claim.** Anything about what the host's evaluator does: where it reads, what
else it touches, or how it arrives at the table. What crosses is a source and a pipeline (with the
resolver). What mediates is the gate, the argument policy, the schema check on the answer, and, under
the default posture, D8's staging. The core still references no database or any other domain: the
boundary test now refuses every `Fuaran.*` name outside the substrate and this domain's own packages,
written as the complement of what is allowed so that a domain nobody has named yet is refused too.
The suite `QueryEvaluatorTests` pins the rest of this entry at the toy witness.

**Version.** `0.8.0`, advancing from the tagged `0.7.1`. `ServerEffectRegistry` and `PerformerFacets`
each gain a member, which is FS0764 on a full-literal construction and therefore breaking by
`STABILITY.md`'s own rule, even though everything else is additive.

## D35 — The budget model prices the three flow shapes as the shipped code does — a selection by its dearer arm, a repeat by the top of its bound, an iteration by its lowered elements, all saturating — and the code's rule is taken for every shape, none corrected (2026-10-08)

**2026-10-08. fuaran#2018.** `proofs/Budget.fst` was written against an `actionCascadeCost` that made
one distinction — is this a chain, and what does it hold — and summed with an unsaturated `+`. Phase
1976 gave the shipped function `Choose` and `Repeat` and made it saturate; Phase 1990 gave it `Each`.
The model did not move, so its `act` priced every flow shape as a leaf and its G2 theorem described
a gate over a figure the core no longer computed. fuaran#2017 recorded the gap (D31) and held it open
with a named case at the toy witness. This entry closes it, and records the decision the phase asked
for first: for each shape, is the code's rule the one the model takes, or is the code wrong?

**The rule the code computes, shape by shape, and the decision.**

- **`Choose(condition, whenTrue, whenFalse, exit)` → `satAdd 1 (max (cost whenTrue) (cost whenFalse))`.**
  One step for the condition, plus the DEARER arm; the exit expression is not priced. TAKEN. The price
  must bound the run whichever arm the condition picks, and the condition is read once; the exit is
  read only by the reversal, which runs as its own handler through the same gate (D22) and is priced
  there. Pricing both arms (the sum) would be a correct bound and a bad one — it would refuse a tree
  whose run can never cost that much — and pricing the cheaper arm is the defect the new go-red case
  commits. The model's `AChoose` carries the two arms and nothing else, because nothing else is read.
- **`Repeat(Literal n, body)` → `satAdd 1 (satMul (max n 0) (cost body))`.** One step for the bound,
  plus the body `n` times; a negative literal runs nothing and is priced as nothing but its step.
  TAKEN. It is the unrolling the fold performs (`repeat_is_unrolling`), and `max n 0` is the clause
  that keeps a negative count from pricing NEGATIVE — which would read as cheap — rather than a
  validation the price is standing in for. The model spells the clamp out (`clamp_nat`).
- **`Repeat(Parameter(count, lo, hi), body)` → `satAdd 1 (satMul (max hi 0) (cost body))`.** Priced
  at the TOP of the range, with the count expression never resolved and `lo` never read. TAKEN. The
  price is computed from the tree before the run and must need no store; the top of the range is
  the most the fold will run before it halts on an out-of-range count (`fold`'s `VRepeat` arm in `BoundedFold.fst`),
  so it is the least price that bounds every admitted run. The model's `BParameter` carries the
  range and drops the expression, which is the honest statement that the price cannot see it.
- **`Each(collection, placeholder, body)` → the lowered elements' costs summed, with no step for a
  bound.** TAKEN. An `Each` IS the sequence of its lowered elements (D29, `each_is_lowering`), and a
  sequence has no bound step because a literal collection is not read — an `Each` over nothing costs
  zero exactly as an empty sequence does. The model's `AEach` carries the lowered elements, as
  `BoundedFold.fst`'s `VEach` does: what the lowering IS belongs to the witness's `Substitute` and
  is that theorem's subject, and the model is exact over whatever the witness lowers by construction.
- **Saturation.** Every add and multiply above is `satAdd` / `satMul`. TAKEN, and the model's
  cascade now saturates under the same parameter `mx` the walk uses — which is the drift the shard
  did not name: the file's "NOT saturating, deliberately" was true of the function in Phase 1716 and
  false since 1976. Nothing in model or production is now unsaturated, and `proofs.json`'s
  `int32-bound-assumed` says so instead of the reverse.

No code changed. The shipped rules are the ones a reader would arrive at from the fold's own laws,
and each has a theorem behind it now rather than a comment.

**What is proved, and in whose terms.** The one theorem about the figure is `cascade_saturates_exact`:
the cascade cost of every shape the core accepts is the EXACT price — `view_cost`'s rule, restated
over the budget model's own `act` because the two models deliberately share no type (D31's
`resource-bounds` posture) — clipped at the bound. So the gate never reads a figure below the exact
one, which is what lets `fold_steps_within_cost`'s bound on a run carry across to the number the
gate compares, and a figure under the bound is the exact price, usable as a number. Beside it, one
law per flow shape stated for the gate's caller — what an ADMITTED price says of the parts that will
run: `choose_covers_either_arm` (either arm admitted under the cap less one), `repeat_literal_is_unrolling`
and `repeat_parameter_covers_every_count` (the unrolling is priced, and every count in the range is
covered), `each_is_elements` with `each_member_within` / `chain_member_within` (every element
admitted). Every per-shape law carries `cap < mx`, because a price AT the bound says only "at least
this much" — `InteractionBudget.unlimited`'s case, and nobody's gate.

**The model's `step` names the bound.** Since the cascade saturates, `step` and `breached` take the
saturation bound as their first argument. The UI tier's repository holds byte copies of this model
and its extraction (declared in its `copies.json` with these files as canonical, D32) and its host
calls `step`; the next re-copy carries the new signature and that host passes the bound it already
supplies for the walk. That is the declared copy mechanism working, not a coupling this entry adds.

**The host states the lowering rather than reading it.** The toy differential translates an `Each`
as the body once per element of the collection, not as whatever `ActionWitness.lowered` answers.
Taking the elements from production would hand the oracle production's answer to the one question
the `Each` arm asks; stating the toy's lowering — substitution writes the element over the
placeholder in expressions only and never changes an action's shape — means a toy whose
substitution ever did change a shape shows as a divergence. Every flow case carries the core's price
as a literal beside it, so the agreement is with a figure a reader checks by hand and not with
whatever production said, and a saturating corpus asserts each of its prices reaches the bound
before comparing.

**Not claimed.** That the shipped prices are the RIGHT prices for any placement's policy
(`budget-ceilings-are-policy`); that a `seq`-backed payload is finite (`lazy-payload-cap-assumed`);
and anything about the UI tier's data-bearing weighing or its driver's G2 stage, which are that
repository's evidence (D32).

## D36 — `Each` over a collection the STORE holds: the extent is read ONCE at entry under a ceiling the tree declares, recorded in the trace and the journal, and is the only extent ever used again; amends D21, and D2 already permitted it (2026-10-08)

**2026-10-08. Phase 1991. Records the operator's ruling of 2026-10-02 (yes, under four conditions);
amends D21 (the bound of an iteration may now come from the store, its LIMIT stays in the tree) and
extends D29 (the collection may be the store's, not only the tree's). Under D14: `proofs/BoundedFold.fst`
and `proofs/Staging.fst` were restated and re-proved, with `Undo.fst` and `EffectGate.fst` taking the
new shape through their list lemmas, before a `.fs` moved. Written before any `.fs` change, as the
phase asked.**

D29 gave both axes `Each` over a LITERAL collection, and said what it foreclosed: "a collection the
store holds — a region's extent read once, recorded in the trace, replayed from the record — is Phase
1991's, under the operator's four conditions". The commoner intent is "every row of this data" — a
spreadsheet macro walking `End(xlDown)` or `UsedRange`, the verifiable-data-agent plan's class B — and
the fourth witness measured the gap as finding G2 (`docs/generic-tier.md` §3.12): a region resolved
at import is a literal, so a row appended after the import is invisible to every later run.

**0. D2 already permitted this.** D2 permits "structural recursion over finite data and bounded
iteration (a repeat whose count is a literal or a validated-range parameter)". Iteration over a
finite collection the state holds IS structural recursion over finite data; what D2 asks is that the
WORST-CASE cost remain a function of the tree, which is what the ceiling below keeps. Nothing in D2
moves. What moves is D21's "the bound is fixed by the tree": the actual COUNT may now come from the
store; its LIMIT stays in the tree.

**The operator's ruling, 2026-10-02 — YES, under four conditions, recorded here in substance:**

1. **Finite, and enumerable through the state witness.** The collection is one the domain can
   enumerate. A domain that cannot does not offer the case, and a core path that would need it is a
   compile error (D20's axis rule), never a runtime default.
2. **A ceiling in the tree.** Every store-bound `Each` declares a ceiling, a literal in the tree (or
   a range-validated parameter, which is the same thing: the top of the range). The budget prices at
   the ceiling, and an extent over it is refused BEFORE the first element. The worst-case cost
   therefore remains a function of the tree, which is D2's purpose.
3. **Snapshot at entry, recorded, and the only extent ever used again.** The extent is read ONCE,
   when the loop is entered, and recorded. The body cannot change which elements are walked — a row
   it appends to the region does not extend the running loop, which is what keeps a store-bound loop
   TOTAL — though it may read and write the current values of the elements it is given. Reversal
   and replay read the recorded extent, never the live store.
4. **The envelope states both.** The demanded projection names the collection and the ceiling, so
   the signed effect envelope (D15) reads "iterates THIS collection, at most N".

**1. The shape: the collection gains a SOURCE, beside the literal, on both axes.** `Collection<'Source>`
is `Literal of elements: JVal list | Stored of source: 'Source * ceiling: int`, and `Each` carries one
where it carried a `JVal list`. What the source IS differs per axis, as what the placeholder stands in
does (D29 item 1):

- On the DISPATCH axis `'Source` is `'Expr`: the collection is an expression resolved against the
  binding store at entry, through the same `ExprWitness.Resolve` a parameter bound resolves through,
  and must resolve to a `JArr` — the elements. A domain with no dispatch axis has no `'Expr` value to
  put there (condition 1, by typing).
- On the STATE axis `'Source` is `StateCollection<'Node>`: a NAME, which the demanded projection and
  the journal use, and a READ, `'Node -> JVal list`, the domain's own enumeration of the state it
  holds — reached through the state the plan holds at the op's position, which is the state axis
  (D20). A domain that cannot enumerate a collection never constructs the case; no member of the
  state witness was added, so no domain fills anything vacuously. Two collections are the same
  collection when they are the same NAME: the name is the identity the projection states and the
  journal subjects, and a domain that gives two reads one name has misnamed one of them.

**2. Read once, at entry; the ceiling first; then lowered exactly as a literal.** The fold
(`BoundedActions`) and the plan (`Handler.planOps`) read the extent ONCE, before the first element,
and refuse: a NEGATIVE ceiling (as a negative literal bound is refused); an extent over the ceiling
("the collection's extent is over its declared ceiling"), with nothing run, written, staged or emitted;
on the dispatch axis a source that does not resolve, resolves to something other than a list, or
errors, each with its own reason, as a parameter bound's are. Past the check, the extent is the
collection, and the lowering is D29's — `ActionWitness.lowered` / `StateWitness.lowered` over the
extent — so what runs is the SEQUENCE of the substituted bodies and nothing downstream learns a new
shape. The model's `each_of_is_each_over_extent` (`BoundedFold.fst`) and `each_of_plans_as_each_over_extent`
(`Staging.fst`) are the equations; `each_of_over_ceiling_runs_nothing` / `..._plans_nothing` are the
refusals. A placeholder's scope is unchanged: the body is walked once, unsubstituted (D29 item 5).

**3. Recorded in the trace; the inverse reads the record.** `Trace` gains `EachOf of extent: JVal list *
elements: Trace list`: a reversible run records the extent it READ beside the elements that ran. The
inverse of a store-bound `Each` run lowers the body over the RECORDED extent and inverts the result as
a sequence — `BoundedActions.reverse` never consults the store for it, and the type says so: `reverse`
takes a program and a trace and no store. This is why a store-bound `Each` is IN the reversible
fragment where a parameter-bound `Repeat` is not (D21: "a parameter bound is read from the store the
body may have overwritten"): the count is not re-read, it is recorded. The element is still a value
written over the placeholder, not a cell the body can overwrite (D29 item 4), so D21's reversal
argument carries over unchanged. `each_of_reverse_is_sequence_reverse` in the model. On the op axis
the undo trail already records every lowered edit with its pre-state (D22), so an undo runs exactly the
recorded number of inverses; nothing there re-reads the region.

**4. Journaled; the replay serves the record.** D23 journals every arm that reaches OUTSIDE. The
state a handler plans over is the host's, handed in at each run, and a replay of an earlier invocation
is handed the host's CURRENT state — so a region that grew since the recorded run would, re-read,
change the replay, which condition 3 forbids. The extent read is therefore a journaled step: one seam,
`ExtentReader` — `string -> (unit -> Result<JVal list, string>) -> Result<JVal list, string>`, the
subject and the live read — carried on the `ServerEffectRegistry` (`ReadExtent`; `denyAll` reads live)
and handed to the compute stage's fold through the `HandlerArm` (`ReadExtent`; `inert` reads live).
The durable interpreter wraps it exactly as it wraps a host call and an op performer (`wrapAt`, under
the capability `ReadExtent`, the subject the collection's name on the state axis and the binding keys
the source reads on the dispatch axis), so an extent read takes its ordinal from the same cursor, is
journaled as the step's completed value (the extent as a `JArr`), and on replay is SERVED from the
record: the live state is not consulted, a replay whose recomputation reaches a different collection
at that ordinal diverges (`durable-replay-divergence`), and a journal written before this phase —
which holds no `ReadExtent` step — replays unchanged, because a handler with no store-bound `Each`
reaches the seam never. This is the journal extension D23 declared is not a specification act: §7.1
of the wire specification journals ops and names no step vocabulary. Not modelled: the model's extent
arrow reads the state; that the durable interpreter serves the recorded value is tested
(`GridWitnessTests` class B, `ToyDurableReplayTests`).

**5. Priced at the ceiling; the envelope names both.** `Budget.actionCascadeCost` prices a store-bound
`Each` as ONE step (the read) plus the body's cost times the ceiling — the parameter-bound repeat's
rule at the top of its range, D35's "a repeat by the top of its bound" — so the price needs no store,
and the budget oracle maps the shape to exactly that repeat (`ARepeat (BParameter 0 ceiling)`), which
is the law `repeat_priced_at_top` already covers; no shape was added to `Budget.fst`. The demanded
projection gains `Iterations: IterationDemand list` — `{ Collection: string; Ceiling: int }` — on both
tiers: the dispatch axis names what the source expression reads (its `BindingUse` keys), the state
axis names the collection; the document gains the member `iterations` and moves to **version 7**.
The argument policy sees the body's reach with the placeholder STANDING, because the addresses a
run-time extent will supply are not in the tree: an allow-list that binds addresses therefore refuses
a store-bound loop whose addresses it cannot see, which is condition 2 doing its work, and a deployer
that wants the loop admits the collection by its name in the demanded document. The replay
classification reads a store-bound `Each` as it reads a parameter bound — resolved at dispatch,
undecidable from the declared form — beside the body's own defects.

**6. The specification does not move, for the reason D29 item 6 gave.** The wire never spells a view
shape; the collection source travels in the DOMAIN's codec (the toy's and the grid's test codecs gain a
case). The demanded document is deliberately ungoverned by the specification (§11.2, "the
demanded-effect projection") and its version is this repository's; the journal step is D23's
not-a-specification-act. No schema, fixture byte, refusal class or rule moves; the codec families and
the driver scenarios pass byte for byte, with `FUARAN_PROGRAM_SPEC` naming the specification clone the
gate certified against.

**7. What the model owns, and what it does not.** The model keeps D29's posture: it sees the
collection only through the elements the witness hands it, already lowered — `VEachOf act source
ceiling extent elements` on the dispatch axis, `OEachOf collection ceiling extent elements` on the op
axis — because substitution into its abstract action and op types is not a thing it can define. What
it ADDS is the read: a witness arrow (`w_as_elements` over a resolved value; `w_read_extent` over the
state), called once at entry, and the ceiling check against what it answers, so `each_of_is_each_over_extent`
is conditional on the store holding the extent the view was lowered over, and `each_of_over_ceiling_runs_nothing`
is unconditional. The obligation this puts on the differential host, stated: it lowers over the
extent the same store answers, through production's `Substitute` (the `each-substitution-preserves-shape`
row), and a host that lowered over another extent would show as a divergence. The trace's `TEachOf`
records what the arrow ANSWERED, not the view's field, which is how the model says "recorded".

**Version.** Rides the `0.8.0` draft: the slot is untagged, publicly unpinned and already breaking
(D34), and this is breaking of the same class — the `collection` field of `ActionView.Each` and
`OpView.Each` changes type, `Trace` gains a case, `HandlerArm` and `ServerEffectRegistry` gain a
member, `DemandedProjection` gains a field and the demanded document a version. `STABILITY.md` has
the consumer's account and `docs/migrations/phase-1991.md` the diff.

**What this forecloses, and what it leaves.** The ceiling is in the TREE; a store-bound `Each` with no
ceiling is not expressible, by design. The body cannot extend the running loop. The collection's
elements are VALUES; what an op does with an element it reads is still the op's own literal operand
(fuaran#2186 — an op operand resolved against the plan — builds beside this and is not foreclosed:
nothing here fixes what an operand may be, only what the collection is). A store-bound `Each` on the
dispatch axis reads the BINDING store; a collection in the tree a dispatch-axis fold cannot see stays
an op-axis construct, which is where a grid's regions live.

## D37 — A revoked op performer reads as ABSENT in coverage: `ServerCoverage` gains a withdrawn-arm slot consulted before the gate, and a new finding `ServerCapabilityWithdrawn` says so; amends D28 item 2 (2026-10-08)

**2026-10-08. Phase 1993. Amends D28 item 2 on the operator's ruling of 2026-10-02 (the fuaran#1986
close-out): a revoke is permanent, so coverage reports it as an absence, not a policy refusal.**

D28 carried a revoked op performer on coverage's GATE, so the demanded-effect check reported
`ServerGateRefusesCapability "ApplyOps"`, and named the cost: the coverage vocabulary splits
absences ("no policy makes it reachable") from policy refusals ("only this one is resolved by
changing policy"), the controls already follow that split for a host performer and a suspend, and
the op-performer revoke was the one revoke that read as policy — telling an operator that a policy
change would fix something no `Controls.step` arm can lift. D28 named the revisit and the operator
took it.

**1. `ServerCoverage` gains `Withdrawn: Set<string>` — the gate-facing capabilities whose performer
the host has withdrawn.** It is the registration fact the arms that need no host function lacked
(`HostFunctions` is that fact for the host-function arm). Empty by default: `ServerCoverage.nothing`
and every builder carry the empty set, and empty means exactly what coverage meant before the member
existed. A set of capability names rather than an op-performer flag, because `Fuaran.Program.Bounded`'s
coverage model is placement-generic and knows nothing of an op performer — the placement says WHICH
arm it withdrew, in the vocabulary the check already speaks.

**2. The check consults it BEFORE the gate.** For each demanded capability: withdrawn → an absence;
else the gate as before. That is the order the server-tier check already states for host functions —
"registration before policy … the fact policy cannot fix, first" — applied to the other half of the
split. So a session both revoked and suspended reports the op arm as withdrawn: no resume restores it,
and a finding that let the suspend speak for it would again send the operator to policy.

**3. The finding is a NEW case, `CoverageFinding.ServerCapabilityWithdrawn of capability` — the
shard's form (2), chosen over the operator's preferred form (1), reuse of
`UnregisteredServerFunction "ApplyOps"`, because form (1)'s text cannot be made true without
contortion.** Three facts decided it:

- `UnregisteredServerFunction`'s meaning, in its own documentation and in `describe`, is "a handler
  calls host function '…', for which this host registered no performer". An op stage calls no host
  function; read for `ApplyOps` that sentence is false, and it sends a host looking for a function
  registration it was never asked to make.
- `describe` sees only the finding, and the finding carries only the string. A host function MAY be
  registered under the name `ApplyOps` (`ServerEffectRegistry.register` does not refuse it; 1983
  accepted that one revoke withdraws both), so special-casing the wording on the string would
  describe a genuine host function named `ApplyOps` as the op stage, and would put the Server
  placement's reserved key into the placement-generic `Bounded` package.
- The only general rewording ("a handler needs the performer registered as '…'") changes the text of
  every host-function finding a consumer reads today, including the repair messages a sibling
  evaluation suite builds from `describe`.

The new case costs every EXHAUSTIVE match over `CoverageFinding` an arm. In this repository there is
one, `describe`; the consumers found outside it match with a wildcard. It is declared between
`UnregisteredServerFunction` and `ServerGateRefusesCapability`, keeping the absences before the
policy finding in declaration order. Its text names the capability and says the performer was
withdrawn, and says nothing about policy.

**4. `Controls.coverage` carries a revoked op performer in the slot and leaves the gate the
registry's under the controls.** The condition is D28 item 1's, unchanged — `OpPerformance.Performed`
with the key in `Revoked` — so the report and the run are still decided from the same two facts.
`DurableControls.coverage` keeps its signature and follows. `coverage.Gate "ApplyOps"` now answers
what the registry's gate answers; the withdrawal is read from `coverage.Withdrawn`.

**5. What did not move.** A suspended session reads as `ServerGateRefusesCapability` (a suspend is
lifted by `Resume`: the policy class). A revoked host performer reads as
`UnregisteredServerFunction`. Nothing revoked, and `OpPerformance.InMemory` (D26 §5, D28 item 5), give
the registry's coverage and the same findings: the tests compare host functions, channels, the
withdrawn set, the gate capability by capability, and the findings, under an empty stream, a host
revoke, a suspend and a throttle, for both performances. Monotonicity is D28 item 6's, read off the
same `Revoked`. No signature, wire member, fixture byte, demanded-document byte, control-stream byte
or proof statement moves; coverage is not part of any proof.

**Version.** Rides the `0.8.0` draft: untagged, publicly unpinned and already breaking (D34, D36), and
this is breaking of the same class — `ServerCoverage` gains a field (FS0764 on a full literal) and
`CoverageFinding` a case. `STABILITY.md` has the consumer's account.

**What this forecloses, and what it leaves.** The slot names withdrawn arms by capability, so a future
withdrawal of another gate-only arm (none exists today) reports through it without a new member.
Coverage still carries no actor or reason (D28 item 3 stands). A consumer that read the op performer's
withdrawal as `ServerGateRefusesCapability "ApplyOps"`, or as `coverage.Gate "ApplyOps" = false`,
reads `ServerCapabilityWithdrawn "ApplyOps"` / `coverage.Withdrawn` once it adopts this draft.

## D38 — A declared result target is refused by the CODEC at every subject, read through the subject's own call in the witness's view; a program's stays the fold's; amends D9 and closes D31's second finding (2026-10-08)

D9 refused a call that declares its own result target, and the specification's §9.5 says a host MUST
refuse it at every placement. The codec kept that promise at one subject only. `ProgramWire`'s check
reads the DOCUMENT for a `Call` carrying `into`, which is the referenced subject's spelling; a toy
handler document whose `Ring` is `targeted` decoded, and only the fold refused it, later and as a
diagnostic rather than a refusal of the document. So the refusal a host met depended on the subject's
vocabulary, which §9.5 does not allow. D31 recorded this as a finding.

**The choice.** Two routes were open: the generic codec recognises a target through the subject's
witness, or §9.5 is restated so the refusal point is the fold wherever a subject declares no such
reading. The first is taken, because the reading already exists. `ActionView.Call` carries
`declaresTarget`, every witness fills it, and the fold refuses through it today. Nothing new is asked
of a domain, and the codec and the fold now read one declaration of what a target is, so they cannot
disagree about it. The second route would have made §9.5 weaker for every subject other than the one
the codec happens to spell, and would have left a handler document that names a target accepted by
the codec of a host whose fold never runs it.

**The mechanism.** `decodeActionIn` decodes through the witness as before, then walks the DECODED
action through `View`: a `Call` whose `declaresTarget` is true, at any depth the composition shapes
reach (a sequence's members, a selection's arms, a repeat's body, an iteration's body), is refused as
`tree-declared-result-target`, with the same log-safe detail. Nothing past the decoder is constructed
and nothing runs. `HandlerWire` needs no change: its compute stage already decodes through
`decodeActionIn`.

**The document check stays, beside the view walk.** The view does not decompose a leaf, and the
referenced subject views some actions that hold continuations as leaves (its confirm round trip), so a
`Call` with `into` inside one of those is reachable by the document check and not by the view. Removing
the document check would have weakened the referenced subject's refusal to buy tidiness. It is the
referenced subject's spelling in the generic codec, and that is now stated beside it. Moving it into
that subject's own decoder is the clean end state, and it is that subject's repository's act, not
this one's.

**What the specification says now.** §9.5 states that the rule is read through the subject's own call.
In a handler document the codec refuses, at every subject. In a program the tree's own codec belongs
to another specification and may admit the shape, so the fold refuses, at every subject, as before.
§10.7 lists the toy's refusal as its fourth owned-subject refusal. The corpus gains
`toy-handler/reject-result-target`, a targeted `Ring` inside a sequence, refused for the referenced
vector's class. `toy-handler/reject-ring-into` keeps `undeclared-member`, and the text now says why:
`into` is not the toy's spelling of a target, and §2.9 refuses the member before any reading of the
action is made. No referenced vector's bytes or class moved.

**Version.** No public signature moves: the new walk is private, and `decodeActionIn` keeps its type.
A toy-subject handler document that decoded before is refused now, which is the conformance
correction §9.5 already required; the `0.8.0` draft carries no entry for it.

**What this forecloses, and what it leaves.** A domain cannot make its call's target invisible to the
codec while the fold refuses it: the two read one view. A domain that hides a call inside a leaf hides
it from both, as it always did. The document check's referenced spelling remains in the generic codec
until that subject's decoder carries it.

## D39 — The durable tier journals the plan's ENTRY READ through the run's `EntryReader`, so a re-entry plans against what the dead run saw and a resume that would plan differently is refused naming the read; the op performer and its contracts see the run's prefix; a facet is declared per effect kind; contracts compose (2026-10-09)

**Context.** D12 made the durable interpreter journal the arms that reach outside, and D23 extended
that to a performed op stage, on one premise both state: the plan phase is a function of the entry
state, so a re-run recomputes the same staged list and the journaled stages are served at the same
ordinals. A verb whose plan READS THE WORLD breaks the premise the moment its own perform phase moves
what it read. The first consumer to run a mutating verb on `Durable.runWith` — a verb whose plan reads
a store inside its state witness's `Apply` before deciding what to perform, performs an op that
retires what it read, and is interrupted after the op and before the stage after it — found that the
re-entry re-planned against the moved store, was refused by the domain's own "nothing matched" before
any journaled stage, and the stage after the op stayed undone. The resume held only because that
consumer's test host re-supplied the dead run's read by hand, which is machinery beside Program that
Program's claim was supposed to make unnecessary. Until this, no verb whose plan reads what it later
moves was durable on Program, which is every verb that reads its store before writing it. Three
smaller findings travelled with it from the same consumer: the op performer and its contract were
handed the state as of the op and the op, but not the state before it nor the receipts of the earlier
op stages, so a stage whose act is "the receipts before me" read them back from the host's journal;
one idempotency facet covered the whole op performer, so idempotent writes and a non-idempotent push
could not be declared apart; and `performedChecked` took one contract, so several were nested by hand.

**Premises checked against the tree first.** The finding reproduces at the toy witness without any
consumer: a witness whose `Apply` reads a slot of a world, an op performer that retires the slot, a
journal that dies at the host call's attempt, and a re-entry under a live-reading witness — refused
`Failed("ApplyOps", "no-match: …")` from the plan phase, nothing served, the host call never run
(`DurableInterpreterTests`, the first case). 1905 and 1991 had already journaled two plan-phase reads
(a staged query, a store-bound `Each`'s extent) through the one wrapper at their ordinals; the entry
read is the third of that family, not a new mechanism. The durable model's parameters the theorems
assume: the journal snapshot is read once at entry (`durable-journal-read-once`), the read's subject is
the host's name for it, the read and the staged calls take their ordinals from one cursor in
plan-then-perform order (stated as a model-bridge assumption, pinned by the host), and what the plan
does with the served value is the host's `Apply`, opaque as `w_apply` already is.

**The choice — (a) a journaled plan-phase read, through a reader the run hands the witness.** The
shard named two routes. (b), an entry-state record on the journal port — the invocation records the
world it planned against and a re-entry plans against the record — is not available to Program as it
stands: the state witness has `Canonical` and `Diff` but no decoder, so a recorded entry state could be
compared with but never reconstructed, and the read the finding is about happens inside `Apply`, not
at the store handed to the run, so recording the entry store would have recorded the wrong thing.
(a) is taken, in the shape 1991 already cut for the extent: `EntryReader` is `ExtentReader`'s shape
over one `JVal` — handed the read's NAME and the live read, answering what the plan should see.
`Durable.runReading` takes the witness as a FUNCTION of this run's reader, so a domain closes its
`Apply` over it and nothing is asked of Program's core or of the witness types; the read goes through
`wrapAt` at an ordinal of its own under `ReadEntry`, the subject the read's name, the completed value
the host's answer, declared idempotent (a read repeats freely; an undecided read at a plan-phase
ordinal has performed nothing yet, so re-reading is a first read) and asked no operator refusal. On
re-entry the read is served, the plan stages the same calls, and the op stages are served at the
ordinals they were recorded at. `runWith`, `run`, `arm`, `stepVia` and the controls-aware forms are
`runReading` over a witness that ignores the reader, unchanged. **Two alternatives to the reader's
delivery were rejected:** a mutable handle the run installs into (a read outside a run would have to
be refused at run time, and the cursor it shares is already the one mutable cell this file apologises
for) and a reader on the effect registry (the witness is built before the run wraps the registry, so
it would close over the unwrapped reader).

**The refusal is typed and names the read.** With the read served, a resume cannot plan differently
by reading the world; it can plan differently only by reaching, at the read's ordinal, a different
read or a stage, or by reaching a stage where the record holds a read — the resumed program is not
the recorded one, or the entry store handed in differs. That is the wrapper's divergence check, and
where either side of it is an entry read the refusal is `durable-entry-read-diverged:<subject>`
rather than `durable-replay-divergence`, so the halt a caller reads says which read moved rather
than the domain's "nothing matched". An op-stage or host-call divergence keeps its code, so the
Phase 1980 differential is untouched.

**The three smaller findings, in the same vocabulary.** (F-RECEIPTS) `OpPerformance.Performed` is
handed `OpPrefix` first — the planned state the op was applied TO and the receipts of the op stages
performed before it, in perform order; the handler's perform fold threads the receipts, so under the
durable interpreter a served stage's RECORDED receipt is in the next performer's prefix exactly as a
performed one's would be, which is what makes a resumed commit see the dead run's receipts without
the host reading them back. `OpContract.Holds` takes the prefix too, so a contract can state what an
op owed; `OpContract.at` is the prefix-blind shape every contract had. (F-FACET) `PerformerFacets`
gains `OpKinds`, a facet per effect KIND, a kind being an argument name the op's reach declares — the
vocabulary a domain already declares per op for the policy, so no second classification is asked of
it. What repeating one op does is the MEET over its kinds, a kind nobody declared reading as the
whole-performer declaration; the durable wrapper reads it per op. The static derivation, which is
handed no witness, reads the arm as the meet over everything declared — sound, coarser than the
wrapper's per-op reading, and a deliberate choice over threading the witness through
`Facets.ofEffect` and every caller: the derivation is a handler-level lower bound and the wrapper is
where the decision is taken. Revisit if a host needs a write-only handler to derive idempotent
beside a declared push. (F-CONTRACTS) `performedChecked` takes a list, composed by
`OpContract.checkAll` with the first declared innermost, so the first that rejects names the refusal
and a host that nested by hand reads the same one.

**What this phase deliberately did not do — the finding effect.** The shard's fifth item, a typed
"report a finding" effect journaled into the trace so a host derives an invocation's outcome from it,
widens the closed `ServerEffect` vocabulary D3 says is widened by host act and not by a new arm, puts
a case on the handler document's wire form and so on the program wire specification and its corpus,
and reaches `HandlerWire`, `ServerDemanded` and the undo classification. That is a design with a
specification act in it, held by other work this tier, and it is deferred to a phase of its own rather
than half-cut here; nothing in this entry forecloses it, and the `Notify` arm is the obvious first
candidate for its shape.

**Version.** Rides the `0.8.0` draft, which is already breaking: a DU case's payload and a record
field's type change (`STABILITY.md` says what a consumer pays). The journal port gains no case — a
capability value, as 1905 and 1991 — so no recorded journal and no wire byte moves.

**What this forecloses, and what it leaves.** A plan's read of the world is now something Program
records, so a host that persists the entry read beside the journal is building what Program provides.
A read a domain performs OUTSIDE the reader — a witness that ignores it and reads live — is not
journaled and is exactly as durable as before, which is the host's choice and is visible in the
journal's capabilities. The one-cursor assumption (the read's ordinal precedes the staged list's) is
a property of `wrapAt` the model states and the host pins rather than proves; a second plan-phase
arm through the wrapper inherits it as the two before it did.

## D40 — A leaf can declare itself OPAQUE, with a reason class; the demanded document names every opaque leaf at version 8, and coverage REFUSES one by default until the host accepts its reason class (2026-10-09)

**2026-10-09. Phase 2130.** A leaf declaration said what the leaf may demand — its effect kinds and its
host calls — and nothing else. A leaf that declared nothing therefore read, in the demanded document,
exactly like an act that does nothing. That is true of most such leaves and false of one kind: an act the
host performs in its own process, which no walk can see into because nothing the tree carries describes
it. The first instantiation has one (its in-process message arm). A deployer reading a signed envelope
could not tell "harmless" from "unanalysable", which is the one distinction the envelope exists to make.

**1. `LeafDeclaration` gains `Opaque: OpaqueLeaf option`; `OpaqueLeaf` is `{ Reason; Name }`.** `None`
is the claim that the two lists are the whole of what the leaf can do; `Some` says they are not, names
the act and gives the reason CLASS — `in-process` is the one this repository knows of. Both are names the
witness writes, never payload, so the record is log-safe on `HostCallDemand`'s terms. An opaque leaf may
still declare effect kinds and host calls; the mark says there is something besides them, not that they
are void. `LeafDeclaration.none` and `LeafDeclaration.opaque reason name` are the constructors, so a
witness built from them does not break the next time the declaration gains a member.

**2. The reason class is a string, not a closed union.** The core is domain-generic and has one class in
view. A closed union with one case would pretend to an enumeration nobody has made, and every domain that
met a second reason would need this package to move before it could say so. What a host does with a class
is accept it or not (item 4), and a class it has never heard of is one it has not accepted — the same
fail-closed reading an unregistered effect name gets. The document carries the class as written, as it
carries an unknown effect arm.

**3. `Demanded.ofTree` and `ofAction` carry it, as `DemandedProjection.OpaqueLeaves`, through every
composition shape** — a sequence's members, both arms of a selection, a repeat's body once, a literal
`Each`'s lowered bodies and a stored `Each`'s body — distinct and sorted by reason then name. It is a
separate member from `OpaqueHandlers` and must stay one: those are NODES whose action the wire could not
carry; these are actions the wire did carry, whose behaviour lives in the host. The document gains
`"opaqueLeaves":[{"reason":…,"name":…}]` between `iterations` and `server` and moves to **version 8**;
`decodableVersions` is `[8]`. The reader refuses a version-8 document without the member (absent is "the
producer predates it", empty is "it looked and found no escape", and only the second is a claim about the
program), refuses an undeclared member inside an entry, and refuses an out-of-order list, on the terms of
every other client-tier member. The signed envelope's drift names an opaque leaf on either side.

**4. Coverage REFUSES an opaque leaf by default: `HostCoverage.Opaque: Set<string>` is the set of reason
classes the host accepts running, empty in `HostCoverage.nothing`, and every opaque leaf whose class is
not in it is the new finding `CoverageFinding.UnacceptedOpaqueLeaf (reason, name)`.** The phase asked
whether a host's check should refuse an opaque leaf or only report it. Report-only was the precedent
`OpaqueHandlers` set, and it was set for a reason that does not transfer: on a decoded tree an opaque
handler is INERT — the wire carried no action, so nothing runs — and flagging it would fire on every tree
carrying such a node until the check was ignored. An opaque leaf is the opposite case: the wire carried
the action and the host will perform it, with nothing in the tree saying what that does. The host-call
surface's "unconstrained by default" (`HostCalls = None`) does not transfer either: it rests on those
calls being no-ops on the bounded path, which an opaque leaf is not. What remains is the posture every
other seam here takes — a host that declares nothing covers nothing — so running an escape is a statement
the host makes (`HostCoverage.acceptingOpaque [ "in-process" ]`), not one it is spared. No effect policy
lifts the finding: a permissive gate accepts effects, and an opaque leaf is not one. The finding is
declared after `UncoveredStateNamespace` and before the server-tier findings, and `checkProjection`
returns it in that position. Its text says the leaf is opaque and names the class.

**5. What this costs a consumer.** A full record literal of `LeafDeclaration`, `DemandedProjection` or
`HostCoverage` meets FS0764; an exhaustive match over `CoverageFinding` meets a new case; a stored or
signed version-7 document is refused by version and is re-emitted or re-signed. When a witness first
declares a leaf opaque, every host checked against its trees reports the escape until it accepts the
class — which is the point, and is the adopting phase's migration to state, not this one's to hide.

**Version.** Rides the `0.8.0` draft: untagged, publicly unpinned and already breaking (D34, D36, D37),
and this is breaking of the same class. No wire member, fixture byte, refusal class or rule of the program
wire specification moves: the demanded document is deliberately ungoverned by the specification (its
§11.2), as D36 item 6 recorded for `iterations`. This repository's `conformance/demanded-effect-projection.json`
moved to version 8 by hand, to exactly the encoder's bytes, with five vectors for the member; the
emitter that writes it lives with the first instantiation's adapter and re-emits it when that tier
adopts this draft.

**What this forecloses, and what it leaves.** A witness can no longer make an escape read as a no-op in
the document without saying so falsely: the declaration is the witness author's, and NOTHING checks it —
a witness that views an in-process act as an ordinary empty leaf still projects nothing, exactly as
before. This decision gives an honest witness a way to disclose; it does not detect a dishonest one.
The first instantiation does not declare any leaf opaque yet: its in-process message arm adopts this in
fuaran#2194, after this draft is released and that tier's pin is raised. Until then no shipped tree's
document carries an opaque leaf, and the disclosure exists in the core only.

## D41 — A plan's read of the world is TYPED: `Read.Available` decoded by the store's own named codec, or `Read.Unavailable` naming the read and why; the run's unavailable reads are enumerable before its first performed op; a read's decode is memoised by the CONTENT read; builds on D39 and changes no existing read arm (2026-10-09)

**Context.** The first consumer to move a store-reading verb family toward Program reported two
findings about the reads such a verb makes. First, a read that could not answer had no type of its
own. A consumer whose guards turned a load error into "no finding" silently dropped what it could not
read. The sharpest instance was a protective record that failed to parse and was read as ABSENT, so a
protection disappeared with nothing raised. A second instance of the same class: three readers of one
store went through a generic JSON reader instead of the store's own codec. Every well-formed record
carrying a `null` member, which the wire value model cannot represent, was refused by the generic
reader and read as nothing, with no error. Second, a verb that reads the same store several times in
one invocation should decode it once, and the obvious memo key, (path, length, write time), is
unsound. On a coarse file clock a same-length rewrite inside one tick reads as unchanged, and the memo
serves the old decode.

**Premises checked against the tree first.** No read in Program carried a typed unavailable case,
and no handler memoised a read. But the shard's framing, "Program's read effects return a value or
fail", describes the RIGHT behaviour for the arms Program owns, not the defect. Each existing read arm
is fail-closed. A `RunQuery` the evaluator cannot answer halts the handler with a `QueryFault` (D34),
and a store-bound extent that cannot be read halts the fold before its first element (D36). An empty
table and an empty extent are answers of their own, so neither arm can confuse "could not read" with
"read nothing". The conversion the finding describes happens in exactly one place: the read a domain
makes INSIDE its plan, through D39's `EntryReader`, whose answer is a `Result<JVal, string>` the
host's own `Apply` decodes and is free to default. That is where this decision acts, and nowhere else.
The toy witness's 2165 fixture shows the class in miniature: its world answers a slot it does not hold
with the empty object, and its `Apply` reads the empty object as `no-match`.

**The choice — a typed, codec-named layer over the entry reader (`Reads`), not a change to any arm.**

- *The type.* `Read<'T> = Available of 'T | Unavailable of ReadUnavailable`. `ReadUnavailable` names
  the read's SUBJECT (the journal's, the host's own name for it) and its `ReadCause`: `NotRead reason`
  (the store could not be read, in the host's words) or `Undecodable(codec, reason)` (the store
  answered and its own codec refused). The two causes are kept apart because their remedies differ.
  There is no third case: "could not read" has no spelling as an empty value.
- *The codec.* A read NAMES the codec that decodes its answer: `ReadCodec<'T>`, a name and a pure
  `Decode: string -> Result<'T, string>` over the content read. It answers the codec's value, or
  `Unavailable` carrying the codec's name and the codec's own reason. "Parsed some JSON and found
  nothing" is not an answer the type can give. The tests pin the recorded instance with the real
  generic reader: `Json.parse` refuses a record whose `note` member is `null`, and a codec that knows the
  store's shape reads it.
- *The journal record.* `Reads.Read` performs the raw read (the store's content, or the host's reason
  there was none) and journals THAT through the run's entry reader as a `ReadRecord` (`{"content": …}`
  or `{"unavailable": …}`), under D39's `ReadEntry` capability with the read's subject. An unavailable
  read is therefore a COMPLETED answer, journaled like any other. A resume meets the same
  unavailability rather than re-reading a world that has since moved, and a run that refused on it
  replays the same refusal. The decode is not journaled: the codec is a pure function of the content,
  so a resume decodes the recorded content and gets the recorded value. An `Error` from `Read` is the
  TIER's, never the store's: D39's `durable-entry-read-diverged`, or a served record that is not a
  `ReadRecord` (`ReadRecord.Malformed`). The plan halts on it.
- *Degraded reads before the first op.* `Reads` keeps the run's unavailable reads, distinct, in read
  order (`Degraded`), and `Refusal ()` is the refusal a plan returns for them:
  `read-unavailable: <subject> (<cause>); …`. Every op is performed after the plan completes (D8), so
  any `Apply` of the plan phase precedes the first performed op. A plan whose commit step refuses on
  `Refusal ()` halts with nothing performed, naming each read it could not make, and the durable tier
  records the run as uncommitted like any other refusal.
- *Content-keyed memoisation.* (Its cost amended by D57: the hash is computed only once a slot's content
  moves.) The DECODE is memoised for the run, keyed by the codec's name and a
  SHA-256 over the content read. A second read of an unchanged store decodes nothing; a same-length
  rewrite inside one tick decodes the new content. The falsifier test holds the store's (length, write
  time) equal across the rewrite and asserts the answer moved; changing the key to the content's
  length turns that test red. The raw read is never memoised: each read is its own journaled answer at
  its own ordinal, so the memo can only ever serve a decode of the bytes THIS read answered. On a
  resume those are the journaled bytes, never the live world's, and never a memo of different content.

**How each existing read arm takes the shape.**

- `ReadEntry` (D39): unchanged in type and record. `Reads` is a layer over it, so a host on the raw
  reader keeps working, and a typed read is an entry read whose completed value is a `ReadRecord`.
- `ReadExtent` (D36): unchanged. Its `Error` halts the fold before the first element and an empty
  extent is `Ok []`, so the bounded tier already carries the distinction, and an `Each` body has no
  branch at which an unavailable extent could be met as a value.
- `RunQuery` (D34): unchanged. A `QueryFault` halts the handler, and an empty table is a table.
- `HostCall` with `into`: a performed effect whose refusal halts the handler, not a plan-phase read.

Turning either fail-closed halt into a value a plan may carry past would WEAKEN the default for every
host, to offer a choice no consumer has asked for.

**Alternatives considered and rejected.**

- *Change `EntryReader`'s signature to answer `Read<JVal>`.* Rejected: it moves a draft seam every 2165
  host already builds over, and the raw reader is still the right primitive for a read whose answer
  the host encodes itself. A layer costs no one anything.
- *Type `RunQuery` and the extent read too.* Rejected above: both are fail-closed by construction.
- *A Program-run gate that refuses before the perform phase whenever any read was unavailable* (the
  first consumer's own host-side shape: one refusal per verb before its first write). Rejected as the
  default. Whether a degraded read is fatal is the plan's call, since a plan may read an optional store
  and carry on without it. The gate would also have to sit inside the handler's plan-to-perform seam,
  which the durable interpreter deliberately does not fork. The ledger plus `Refusal ()` gives a plan
  that gate in one line, at its own commit step.
- *Decode into a generic `JVal` and let the host decode that.* Rejected: it is the generic-reader
  defect itself, because the wire value model cannot represent every well-formed record a store holds.
- *Memoise the raw read, or key the memo on metadata.* Rejected: a raw-read memo would serve a content
  different from the one the read journaled, and a metadata key is refuted by the falsifier above.
- *No memo, leaving it to the host.* Rejected because the content key is cheap and sound here. The
  content is already in hand (it is what the journal records), and a host memo beside Program is the
  machinery this phase exists to remove.

**Version.** Additive: new types, modules and one class; no existing type, member or case moves. It
rides the `0.8.0` draft, which is already breaking (`STABILITY.md`).

**What this forecloses, and what it leaves.** A plan's read is typed when the host reads through
`Reads`. A host that reads through the raw entry reader, or live, is exactly as before, and the choice
is visible in its code. The journal records the content read, so a host whose reads are large pays the
journal for them, as it already did for a raw entry read's answer; a digest-only record would be
smaller and could not be served on a resume. The typed WRITE side (a performed op's receipt as a typed
value) and a typed finding effect are separate phases (fuaran#2197, fuaran#2195); nothing here
forecloses either. The memo's scope is one run: a host that wants decodes shared across invocations
keys its own cache the same way, by content.

## D42 — The VALUE CHANNEL on the state axis is Program's: an op's operand may be a value the planned state holds, resolved ONCE at the op's position through the expression arrow the contract already had, bound to a placeholder by a `Let` in the view and substituted into the ops beneath it; closes `docs/generic-tier.md` §3.12 G1 (2026-10-09)

**2026-10-09. Phase 2186. Records the operator's ruling of 2026-10-08 on fuaran#1992's finding G1
("the value channel is Program's, on the D18/D19 precedent, not each domain's"); the worker's
suggested disposition — one witness needs it, so the rule of three says the domain's for now — is
NOT taken, and this entry does not re-open it. Cites D1, D4, D18, D19 and §3.12 G1. Under D14:
`proofs/Staging.fst` was restated and re-proved, with `Undo.fst` and `EffectGate.fst` taking the new
shape through their list lemmas, before a `.fs` moved; `BoundedFold.fst` is untouched, because the
fold's laws are the dispatch axis's and this phase changes none of them.**

**The finding.** The grid witness (§3.12) found that an op's operands are literals of the tree and
the placeholder's element: nothing carries a value one op READ to a later op that WRITES it, and the
dispatch axis's `ExprWitness` resolves against the binding store, never the planned state. The grid
covered a copy with one fused domain op, `Copy(source, target)`; a computed write — the loop a
spreadsheet's automation writes constantly, `Cells(i, 4) = Cells(i, 3) * 2` — would have needed each
domain to carry an expression inside its own op and evaluate it in `Apply`. That is the drift D4
warned about and D19 reversed: an expression hidden inside a domain's op is invisible to the demanded
projection (the op's reach is no longer a literal), to the replay classifier (`non-literal-write` is
already a `ReplayDefect` arm, and it would never fire), and to the argument policy — so every domain
would rebuild those analyses beside Program. Data flow between ops is control structure in D1's
terms: the evaluator's, not vocabulary.

**The decision.** The state axis gains a value channel in the VIEW, not in a member:

1. **`OpView.Let of placeholder * value: StateValue<'Node> * body`** — a sixth shape beside the
   edit, the guard, the branch, the repeat and the per-element iteration. `StateValue<'Node>` is
   `{ Name: string; Resolve: 'Node -> ExprResolution }`, the exact analogue of Phase 1991's
   `StateCollection<'Node>` (`{ Name; Read }`): a name the projection states and the journal subjects
   the read with, and the domain's own read of the planned state at the op's position. Equality is by
   name, on `StateCollection`'s terms.
2. **Resolution goes through `ExprWitness.Resolve`, instantiated at the state.** `ExprWitness.value
   (expr: ExprWitness<'Expr, 'Node>) source` builds the `StateValue`: its `Resolve` is `expr.Resolve`
   with the planned state as the store, its `Name` is `ExprWitness.valueName` — the state keys
   `Uses` names under one spelling, `state:<k1>,<k2>` — so the name spells the reads. The three
   outcomes are `ExprResolution`'s: `Resolved v` binds, `NotResolved` refuses with the value named,
   `Errored reason` refuses with the domain's message verbatim (D19's route for a typed refusal).
   An operand that cannot be read is a defect, never a default.
3. **The plan resolves ONCE, at the op's position, and substitutes.** `Handler.planOps` resolves
   the value against the state the ops before it produced, substitutes it for the placeholder in
   every op of the body through the state witness's `Substitute` (D29's lowering), and plans the
   body as a sequence from the same state. What plans is the substituted body: nothing downstream
   learns a new shape, and every sequence law reaches it (`let_of_plans_as_body_when_resolved`).
4. **The resolution is journaled and served on replay**, through the placement's `ExtentReader` — a
   one-element extent under the value's name — so the durable tier journals it at its ordinal under
   `ReadExtent` exactly as a store-bound extent, and a replay is SERVED the recorded value: the live
   plan is not consulted a second time, which is D36's third condition applied to a value. No new
   reader seam, no new journal capability.
5. **Every analysis sees it.** `OpView.beneath` lists the body with the placeholder STANDING (as it
   lists a store-bound loop's), so the argument policy's `reachOfOp` and the demanded projection's
   `Reach` read every address the body writes; the value's READS are the binding op's own `Reach`,
   which the domain answers as it answers a guard's (the grid names the cells its expression reads
   under `cell`), so an allow-list over cells bounds what a computed write reads as surely as what
   it writes. `OpView.scopeDefects` binds the placeholder lexically, as an `Each` does, and refuses a
   read outside the binding and a rebinding of an enclosing name. `ProgramWire.replayDefectsOfOp`
   reports `non-literal-write` for a `Let` exactly as for an `Assign` with `from`: undecidable, not
   unsafe. `Undo.defectsOfOps` reads the body once with the placeholder standing; the binding is not
   an edit, so a grid handler's undo posture stays `reversible` and the trail records every
   substituted edit the run planned. And the demanded document gains **`values`** at **version 9**:
   `ValueDemand = { Value: string; Targets: string list }` — the value by name and the absolute
   targets of every op beneath the binding — so a reader tells a computed write from a literal one;
   "writes THESE from THIS" is what the signed envelope then says. State axis only: a dispatch-axis
   derived write already names its reads and its key under `stateNamespaces`.

**Why no new witness member.** The shard asked for the smallest change to the contract that works
and, if a member proved unavoidable, why an existing arrow does not fit. None was needed: `View` is
the arrow that already exposes everything the core reads of an op's shape, and Phase 1991 had
already shown how a read of the planned state rides it without a type parameter — a named record
with a `'Node -> …` closure, built by the domain in its own `View`. `StateWitness<'Node, 'Op>` has no
`'Expr`, and adding one would ripple through every signature in three packages to carry a type the
core never inspects; `ExprWitness<'Expr, 'Node>` instantiated at the state carries it inside the
domain instead, and `ExprWitness.value` is the only new arrow — a constructor, not an obligation.
The alternative read of the shard — an `Operands: 'Op -> StateValue<'Node> list` member on the state
witness, each edit op resolving its own operands — was rejected: it puts the expression INSIDE the
write op (the acceptance says "with no expression carried inside a domain op"), it needs the scope
check to subtract operand-bound names from `Placeholders`, and it gives the trail an op whose
recorded form differs from its declared form.

**Why the wire does not move.** An op is the domain's, encoded by its own `Stream.Encode`; the
program wire specification references the view's shapes and spells none of them (D19's argument for
the guard), and the `ReplayDefect` vocabulary already carries `non-literal-write`. The demanded
document is Program's own conformance artefact (`conformance/demanded-effect-projection.json`, read
at its authority by `DemandedCorpusReadTests`), not a program-wire artefact; its version moves here as
version 8 did (Phase 2130), and the UI tier's emitter re-emits it when that tier adopts this release.
So the five-artefact forward-coupling rule is not engaged, and the specification's text, schemas,
emitter and manifest are unchanged.

**A premise the shard carried that is false, recorded rather than built against.** The shard says
"the budget prices the expression at the existing `MaxExprNodes` bound". There is no such bound in
Program: `MaxExprNodes` is a bound of the UI tier's own budget, and Program's `InteractionBudget`
prices actions and tree nodes — the op channel has never been priced, and a dispatch-axis `from`
expression is not priced either. A `Let` is one step plus its body, as the model prices every
binding, and an expression's own cost is the domain's, as a repeat's count range is the domain's
codec's (D2 on the op axis). No mechanism was built for a bound that does not exist; a budget over
expressions on either axis is a separate decision if a witness ever pays for its absence.

**What stays.** The grid's fused `Copy(source, target)` is NOT retired. Its empty-source case is a
DEFAULT — an empty source clears the target, as a spreadsheet's copy does — and the channel refuses
an unresolved value by design; a copy through the channel is a `LetValue` under a `WhenFilled`, the
same act spelled without the default, and the test "a copy through the channel is Copy without its
default" pins the difference. The fused op remains the baseline G1 described, beside the channel that
closes it.

**Assumptions kept, with the evidence that would falsify each (D18's discipline).**

- *The planned state at the op's position is the right store.* A value is resolved against the state
  the ops BEFORE it produced, never the entry state. Falsified by a witness that needs a value read
  from a state the plan has not reached — a lookahead — which no spreadsheet loop does; that witness
  would be asking for a different construct, not a different resolution.
- *One resolution per binding is enough.* A `Let` binds one name to one value over one body; a body
  that needs two values nests two bindings, and the scope check keeps the names apart. Falsified by a
  domain whose expressions must be resolved TOGETHER (a simultaneous assignment); none is known.
- *The resolved value is a `JVal` and substitution is total.* The value crosses into the op through
  `Substitute`, so a domain whose operands cannot be filled from a `JVal` cannot use the channel.
  That is D29's assumption, inherited and unchanged; the grid fills a cell identity or a cell's
  content from a string or an integer's canonical rendering.
- *A one-element extent is an honest journal record for a value.* The journal stores the resolution
  as `[v]` under `ReadExtent`, subject the value's name; the plan refuses a recorded extent that is
  not one element. Falsified if a reader of the journal must tell a value read from an extent read by
  capability alone — then a `ReadValue` capability is one line in the durable tier and this entry's
  item 4 is amended; nothing recorded today would be unreadable.
- *The policy's static read of the body with the placeholder standing bounds what the body writes.*
  A value substituted into an ADDRESS is bounded by the standing shape, exactly as a store-bound
  element is (D36); the policy does not re-check the substituted ops at plan time. Falsified by a
  deployer whose allow-list must bind a computed address by its VALUE; the remedy is a plan-time
  re-check in `planOps`, which this entry does not build because no witness asked for it.
- *`values` with the placeholder standing is the right demand under a literal loop.* The demand
  names `state:r{i}c3` once, not three lowered values, on `iterations`'s terms rather than
  `beneath`'s. Falsified by a consumer of the demanded document that must enumerate every lowered
  value; the lowering is one `List.collect` in `OpView.values`, and the document's version would move.

**Version.** Breaking, by `STABILITY.md`'s rule: `OpView<'Node, 'Op>` gains a case (an exhaustive
match over it breaks), `DemandedProjection` gains `Values` (a full literal breaks), the demanded
document is at version 9 (a pinned reader refuses it), and `Staging.witness` gains `w_resolve` (the
oracle's model witness is a full literal). `v0.8.0` is tagged, so this advances `<Version>` to
`0.9.0` and opens its draft.

## D43 — A performed write's receipt is the performer's RETURN VALUE, typed: `OpReceipt` names each write's target and a SHA-256 digest of the bytes written; D39's prefix receipts are TYPED, not replaced; an invocation's changed set is the union of its receipts, and a commit stage refuses a write no receipt accounts for (2026-10-09)

**2026-10-09. Phase 2197.** D39 (Phase 2165) gave an op performer and its contracts the run's
PREFIX: the pre-op state and the receipts of the op stages before it. A stage whose act is "the
receipts before me" therefore stopped reading them back from the host's journal. Those receipts were
an untyped `JVal list` (`OpPrefix.Receipts`), because the receipt itself was a `JVal` (Phase 1981):
the paths a performer wrote, a sha it committed, or the empty object. An amendment to 2165's
F-RECEIPTS, written while 2165 was in flight, asked for more than what shipped. A consumer that
commits only what an invocation wrote has to know WHAT it wrote. With an untyped receipt, the only way
to know is a per-invocation receipt book that each writer records into BESIDE the effect. This
decision exists to make that book deletable.

**Premises checked against the tree first.** The prefix works as D39 describes. The handler's perform
fold threads the receipts its staged calls answer. Under the durable interpreter, a served op stage's
journaled completed value stands in for the performer's answer at the same ordinal. A resumed run
therefore already hands the next performer the dead run's receipts. Nothing typed them, though.
Program could not tell a performer answering `JObj []` from one answering a list of paths. No outcome
reported the receipts (they lived only inside the fold), and no Program function could say what an
invocation changed. The F* models (`proofs/Staging.fst`, `proofs/EffectGate.fst`) take the receipt
as an abstract value `v` and are untouched. At the toy witness, the oracle bridges production's typed
receipt to the model's value through the receipt's detail. The durable oracle states the remaining
gap: production journals `encode (ofDetail v)` where the model journals `v`.

**1. The receipt type.** `OpReceipt = { Writes: WriteReceipt list; Detail: JVal }`, and
`WriteReceipt = { Target: string; Digest: ContentDigest }`.

- *The target* is the host's own name for the place written (a path, a key), compared ordinally.
  Program gives it no structure, just as it gives a read's subject none (D39).
- *The digest* is SHA-256 over the EXACT BYTES written, rendered `sha256:` + 64 lowercase hex. This is
  the estate's one digest convention, already used by the content address (D9) and the typed read's
  memo (D41). Text is digested as its UTF-8 bytes, with no byte-order mark and no newline or Unicode
  normalisation: the digest covers the bytes the store holds, not a reading of them.
  `ContentDigest.ofText` equals `"sha256:" + Hash.sha256Hex`, and a test pins that equality. The
  representation is private. A digest is computed from content (`ofBytes`, `ofText`) or parsed from
  its rendering (`parse`), never spelled by hand. `parse` refuses uppercase, an abbreviation and any
  other algorithm.
- *The detail* is the 0.8.0 receipt, kept verbatim: anything else the performer says it did, such as
  a commit's sha or an id the store assigned. Nothing in Program reads it; a contract may.

**2. A performer returns the receipt as its RETURN VALUE.** `OpPerformance.Performed` carries
`OpPrefix -> 'Node -> 'Op -> Result<OpReceipt, string>`. `performedBy`, `performedWithPrefix` and
`performedChecked` take performers that answer `OpReceipt`. `performedWithDetail` is the 0.8.0
shape: a performer answering a `JVal`, lifted to a receipt that names no write.
`performedWithoutReceipt` answers `OpReceipt.none`. The detail-only form gets its own name, rather
than staying `performedBy`, so that the obvious registration is the typed one. If the easy name
produced write-less receipts, a writing performer registered the obvious way would contribute nothing
to the changed set. That fails closed (the commit refuses its writes), but the failure would surface
at a commit rather than at registration.

**3. 2165's `OpPrefix.Receipts` is TYPED, not replaced.** It becomes `OpReceipt list`. Its order
(perform order), its population (the op stages performed before this one) and its durable reading (a
served stage's recorded receipt counts among them) are unchanged. Replacing it would have added a
second channel beside the prefix, when the prefix is already how a later stage sees what the run did.
The typed receipt rides it instead. `OpContract.Holds` and `OpContract.at` take the typed receipt; a
0.8.0 contract reads `.Detail`.

**4. The union, and the refusal shape.**

- *What the outcome carries.* `HandlerOutcome` and `HandlerTally` gain `Receipts: OpReceipt list`,
  the receipts the op stages answered, in perform order. On an uncommitted outcome these are the
  receipts of the stages that performed before the failure: the writes `Performed` already says were
  not rolled back. Like `Flow` (D25), they are host-side only, and no outcome document carries them.
- *The union.* `Receipts.changed` (and `HandlerOutcome.changed`) is the set of targets the receipts
  name. `Receipts.final` maps each target to its LAST receipted digest, so a target written twice
  holds what was written last.
- *The check.* `Receipts.account` and `accountAll` (and `HandlerOutcome.account`) check a write a
  commit stage would stage against the receipts. A write that fails answers
  `ForeignWrite { Target; Digest; Cause }`. `Cause` is `Unreceipted` when no receipt names the target,
  and `DigestDiffers receipted` when one does but the content differs. The causes stay apart because
  their remedies differ: the first is a write the invocation never made, the second is content that
  moved since.
- *The refusal text.* `ForeignWrite.refusal` is what a commit stage's performer answers:
  `foreign-write: <target> (<cause>); …`. It names targets and digests, never content.
- *Where the check runs.* A commit stage that is itself an op stage reads the receipts before it from
  its prefix, so the check needs nothing kept beside the run. A host that commits after the run reads
  the outcome.

**Not built: a Program-run gate that refuses a commit on its own.** What a commit stages is the
host's act, and Program sees only what the host returns. The refusal is therefore a shape a commit
stage applies, as D41's `Refusal ()` is a shape a plan applies.

**5. The journal.** The durable wrapper journals an op stage's receipt as `OpReceipt.encode`:
`{"writes":[{"target":…,"digest":…},…],"detail":…}`, with the writes in perform order. The record
sits at the stage's ordinal, under `ApplyOps`, with the op's content address as its subject, which is
how D23 already identified the stage. The wrapper DECODES the value whether it was just performed or
served from the journal. A resumed run therefore gets the dead run's receipts (the same writes, the
same digests) in the next performer's prefix and in its outcome, with nothing re-performed.

A served value that is not an encoded receipt is refused as `op-receipt-malformed`. It is never read
as a receipt with no writes. A journal written by 0.8.0 holds a bare receipt in that position, and
reading it as "wrote nothing" would make a resumed commit refuse the dead run's writes as foreign, or
worse, stage nothing.

The journal port gains no case and no capability; only the shape of the completed value moves. A
journal is a host's store, not the program wire, so this involves no specification act.

**Alternatives considered and rejected.**

- *Replace the `JVal` receipt with `WriteReceipt list` and drop the detail.* A commit's sha or an
  assigned id is not a write a commit stage stages. Forcing it into a fake write would make the
  changed set lie, and dropping it would break every contract over today's receipts with nothing to
  migrate to.
- *Keep `JVal` and add a typed reading of it (a codec for `{"writes":…}`).* The type would be a
  convention nothing enforces. A performer could answer anything, and a misspelled member would read
  as "no writes".
- *One receipt per performed op stage, naming a single target.* A stage that renders a document or
  commits several files writes more than one target. Splitting it into ops to fit the receipt would
  let the receipt's shape dictate the domain's ops.
- *Digest a canonical JSON rendering of the content.* A write leaves bytes, and canonicalising them
  would let two different files that read the same share a digest.

**Version.** This is breaking, and `v0.8.0` is tagged, so it ADVANCES `<Version>` to `0.9.0`. Later
changes ride that draft (`STABILITY.md`).

**What this forecloses, and what it leaves.**

- A host that keeps a receipt book beside its performers is now building what Program provides. The
  book can be deleted once its writers return receipts.
- A performer registered through `performedWithDetail` contributes nothing to the changed set, and
  its registration shows that.
- NOTHING checks that a receipt is TRUE. A performer that writes one file and receipts another is
  believed. The receipt is the performer's own account, as D24 says of a host function's result. The
  route to checking that the receipted targets lie within what the op declared is an `OpContract`
  over the op's reach (D19).
- The typed finding effect belongs to fuaran#2195, and nothing here forecloses it.
- The first instantiation's server tests (the UI tier's `Fuaran.UI.Program.Server.Tests`) register op
  performers and contracts over `JVal` receipts. They adopt this draft when that tier raises its pin.
  The migration is mechanical (`performedWithDetail`, `.Detail`) and belongs to the adopting phase.

## D44 — The static postures read the HOST's query posture: a read under an evaluator its host could not declare a pure read is `staged-query` in both closed defect vocabularies, read off the registry by `ServerEffectRegistry.queryPosture`; the program wire specification widens §7.5 at format version 3 and the demanded document moves to version 10; closes D34's "What this entry does not reach" (2026-10-09)

**2026-10-09. Phase 2187.** D34 staged a `RunQuery` whose evaluator its host could not declare a pure
read: admitted while planning, asked after the plan, journaled by the durable interpreter, recorded
on the trail as `Reached` so the undo refuses there. The runtime failed closed. The two STATIC
postures did not say so. `HandlerWire.replayReasons` and `Undo.postureOf` read only the handler's
declared form, which names no evaluator, so the demanded document (the signed envelope's subject,
D15) told a reader that a handler replays and reverses cleanly when the host it runs on would refuse
both. This entry makes the static postures say what the runtime does.

**The shape: a new arm in each closed defect vocabulary, not a reach-class on the query member.** The
shard offered both and asked for the one the documents can carry with the smallest specification
change. A reach-class on `RunQuery` would put a property of the HOST in the handler DOCUMENT. The
document's author does not know which host will run it, the same handler runs under the fold on one
host and a staged evaluator on another (D34: an evaluator is a host act, not a domain's), and an
untrusted tree could declare its own read pure. It would also move every `RunQuery` document's bytes,
or add a member whose absence a reader must interpret. A new token moves no document at all.
`ReplayDefect.StagedQuery` and `UndoDefect.StagedQuery` are the arms, both spelled `staged-query`.

**Where the host's declaration enters the static projection.** Through one value,
`ServerEffectRegistry.queryPosture registry`, which is `QueryEvaluator.postureOf registry.QueryEvaluator`:
the registered evaluator's declared `Posture`, and `QueryEvaluator.inMemory`'s (`PureRead`) when none
is registered. That is the same member the handler's own staging decision reads
(`registry.QueryEvaluator`, then `QueryEvaluator.isStaged`), so the projection and the run consult one
fact. The `QueryPosture` is a REQUIRED parameter of every posture derivation:
`HandlerWire.replayReasons` and `replaySafety`; `Replay.admit`, `admitAll`, `postureOf`,
`withPostures` and `ofTreeAndHandlers`; `Undo.defectsOfStage`, `reasons`, `posture`, `postureOf`,
`withPostures` and `ofTreeAndHandlers`; `Harvest.ofProgram` and `ofRegistration`. Required, not
defaulted, because a default is the gap this entry closes: a posture computed without the host's
declaration is the posture that silently reads as the fold.

**The grades: `unsafe` for replay, `one-way` for undo.** Both are the grades the runtime already
enforces, and both are the grades of `opaque-host-call`, which is the arm D8 stages the query like.
`unsafe` is a PROOF in §7.5's sense on the terms `opaque-host-call` is: what is proved is the host's
own declaration that the stage reaches somewhere the host does not own, read together with the
document. `unknown` was considered and rejected. Resume-replay re-evaluates reads (§7.2), so an
`unknown` staged read would be resumed and its evaluator asked again by a strict host. That is the
re-run D34's staging exists to prevent. `Replay.admit` therefore now refuses to resume such a
handler under `Replay.strict`, as it refuses one holding a host call. Under `PureRead`, which is
absent or declared, a read contributes nothing to either posture, exactly as before. A host with no
evaluator publishes its demanded document byte-identically except for the version.

**Static agrees with runtime, and a test fails if they diverge.** `StagedQueryPostureTests` runs one
read under each posture (absent, `pureRead`, `reaching`) and compares the two sides. The static side
reads the replay reasons and the undo posture under `ServerEffectRegistry.queryPosture` of the
registry the run is given. The run side runs `Durable.run` twice (did the first run journal the read
at its ordinal, and did the second serve it from the journal?) and runs `Undo.run` over
`Handler.runPlanned`'s plan (was it refused `undo-one-way-step` naming `RunQuery`?). The predicate is
that the projection calls the read staged exactly when the run journals it, and one-way exactly when
the undo is refused at it. The test also pins which way each side lands, so agreement on a wrong
answer cannot pass. It shows the predicate can go red by reading the projection under the posture the
registry does NOT declare. A probe removed the undo arm from `Undo.defectsOfStage` alone and the
reaching case went red.

**The specification moves, in one change-set across both repositories.** `staged-query` is a seventh
token in §7.5's closed vocabulary. By §11.1's own rule, adding an arm to a closed vocabulary is
breaking and takes a format version, so the specification is at **format version 3**. No document
moves. §7.4 gains the host query posture: a two-row table (`pure-read`, `reaching`) and the rule that
a host derives a handler's replay safety under the posture it actually runs it under. §7.2's
resume-replay bullet says a staged read is not a read for its purpose. §10.1 point 3 gives a handler
vector an optional `queryEvaluator` member naming the posture its derived values are read under. It
is an INPUT a reader recomputes under and never writes, and absent means `pure-read`, so every
existing vector's expectation is unchanged. §10.7 makes the token reachable at the toy subject, since
a `RunQuery`'s source and pipeline are the substrate's at both subjects.

The resident emitter and both independent emitters take the posture from the vector. The manifest
carries `handler/staged-query` and `toy-handler/staged-query`, one read each under `reaching`, each
discriminating the token. `check-manifest.mjs` holds both subjects to discriminating it, admits only
the two postures, and checks the JOIN no emitter can make for a reader: a vector names `staged-query`
at exactly its read stages under `reaching`, and nowhere otherwise. **The schemas do not move.** They
describe documents, no document changes, and the manifest has no schema.

**The demanded document moves to version 10.** No member moves. A reason's `defect` is a token from a
closed vocabulary, though, and a reader pinned to version 9 holds a vocabulary that cannot name
`staged-query`. The number is what tells a reader which vocabulary it holds. Riding version 9 was
considered, since version 9 belongs to this unreleased draft and the atMost clause rode version 6 on
that argument. It was rejected because that argument rested on a pinned reader REFUSING the new
member. A version-9 reader reads `defect` as an open string, so it would carry the token without
refusing it, and nothing would tell it the vocabulary had grown. `conformance/demanded-effect-projection.json`
is re-cut at version 10, on the terms version 9's re-cut was (D42). The UI tier's emitter re-emits it
when that tier adopts this release.

**The extracted model is the `PureRead` case, and it is not extended here.** `proofs/Undo.fst`'s
`stage_defects` answers `[]` for a read, and the model has no staged evaluator. Neither did D34's
runtime staging reach the model, which still plans every read while planning. The oracle differential
therefore runs production at `QueryPosture.PureRead` and stays exact. The staged path, at runtime
(D34) and in the posture (here), is pinned by the suites and not by a theorem. A model of it would
give `w_query` a posture and stage a reaching read as `plan_stage` stages a host call. This entry
records the gap rather than closing it, because it predates the entry and the entry does not widen
it. _(Closed by D48, Phase 2212: the model stages a reaching read and both postures name it.)_

**Assumptions kept, with the evidence that would falsify each.**

- *A host runs every handler of a registration under ONE query posture.* The posture is read off the
  registry, and a registry carries one evaluator. Falsified by a host that routes different reads to
  different evaluators. That host would need a posture per source, and `QueryPosture` would become a
  function of the `DataSource`.
- *The posture is the host's declaration, and nothing checks it.* This is D34's assumption,
  inherited. A host that declares a reaching evaluator a pure read publishes `reversible` and
  `safe`, exactly as its run will treat the read. The static posture and the run agree on the lie.
  Falsified by a deployer who needs the declaration attested. That is a claim about the evaluator,
  and its route is `QueryEvaluatorLaws`, not this projection.
- *A version-2 reader is a version behind, not wrong.* The UI tier's server suites certify the
  referenced subject's handler vectors at the released `0.8.0`, which has no posture to recompute
  under. Its first `reaching` vector reads there as a mismatch, by §11.1's own account of a widened
  closed vocabulary. The specification commit is therefore pushed beside the codec but lands on its
  `main` only with the UI tier's adoption of this release. Program's toy suite discriminates the arm
  from a host-declared case as well as from the corpus, so its gate holds against either revision of
  the corpus.

**What the UI tier pays when it adopts this draft.** It passes `ServerEffectRegistry.queryPosture` (or
`QueryPosture.PureRead` where no registry is in hand) at every call above. Its corpus suite reads
`queryEvaluator` from the manifest and recomputes under it. It re-emits the demanded conformance
corpus at version 10.

**Version.** Breaking, by `STABILITY.md`'s rule: two closed DUs gain a case, fifteen functions gain a
leading parameter, and the demanded document is at version 10. `0.9.0` is an untagged draft already
of the breaking class (D42, D43), so this rides it.

## D45 — A program reports a FINDING through a sixth arm of the closed server-effect vocabulary: `Report` carries the host's code and severity as tokens the host bounds with its argument policy and types with its own decoder; it is recorded in program order while planning, journaled at its ordinal and read off the journal alone; it is replay-safe and has no inverse; the outcome document does not carry it; the specification widens §5.1 at format version 3 and the demanded document moves to version 11; closes D39's deferred fifth item (2026-10-10)

**2026-10-10. Phase 2195.** D39 deferred a typed way for a program to report a finding: a code, a
severity and a message, as the host's own vocabulary types them. Without one, a host derived an
invocation's outcome from a record it kept BESIDE the program. This entry gives Program the effect.
The program reports, the run's trace carries it, the durable tier journals it, and a host derives the
outcome from the trace alone.

**Premises checked against the tree first.** (1) *No existing arm can carry a finding honestly.*
`Notify` is the only arm with a payload, and it is an outbound act: `outbound-notification` makes its
handler `unsafe` for replay and `one-way` for undo, its facet is non-idempotent, and a halt discards it.
A finding sent through it would class every reporting verb as unsafe and irreversible for the act of
reporting, and would lose the finding exactly when a refusal makes it most useful. (2) *A handler's
effect stages are unconditional.* The stage list has no branch, so a `Report` stage is reached whenever
the plan reaches it. A finding that depends on what the plan found is reported by the handler that
reaches it, or after the guard that admits it. Flow on the op axis cannot emit an effect, and widening
it to do so is a different and larger act, not taken here. (3) *A finding is a value the plan
recomputes.* Journaling it is not needed for a resume to be correct. It is needed for the journal to BE
the trace a host reads the outcome from without re-running anything, which is the phase's claim.

**The shape: a new arm, `Report`, not a reserved use of an existing one.** The alternative was a
reserved `Notify` channel. It moves no vocabulary, but it changes the meaning of every existing
document that happens to use the channel. It conflates two capabilities a gate must be able to tell
apart, and it needs a string test in every derivation that today matches the arm. A new arm is what
D3's closed vocabulary is for: the gate, the policy, the projection and both postures each name it
once, and the compiler finds every match that must. The specification carries it as a sixth row of
§5.1 with three string members.

**The host's vocabulary: tokens the host bounds and types, never a vocabulary Program fixes.** A
`Finding` is `{ Code; Severity; Message }`, all strings. Program carries them and never interprets
them. The HOST declares which codes and severities it has as an allow-list on the `Report`
capability's `code` and `severity` arguments. That is the argument policy every capability already
has, so a finding outside the host's vocabulary is refused while planning, before anything is
performed. The refusal names the argument, never the token. The host reads the tokens back through its
own types, and the allow-list is what makes that decoder total over everything a trace can hold.
`ReportTests` does exactly this with a host DU. Two other routes were considered and rejected. A type
parameter on `ServerEffect` would thread a finding type through the registry, the handler, the durable
interpreter and every caller, to buy the totality the allow-list already buys. A codec registered on
the registry would be a second declaration of the vocabulary beside the constraints, and the demanded
document already carries the constraints.

**Trace and journal.** A `Report` is gated (default-deny, capability `Report`) and checked against the
argument policy. It is then recorded, in program order, through the registry's `RecordFinding`, a
recorder of `ExtentReader`'s and `EntryReader`'s shape. Outside a durable run it answers the finding.
`Durable.runGuarded` replaces it with one that journals the finding through the wrapper every other
journaled step uses: capability `Report`, subject the finding's content address, completed value the
finding, declared idempotent. A resume is SERVED the record. A resume that would report a different
finding at that ordinal fails the wrapper's divergence check and is refused `durable-replay-divergence`.
A report is recorded while planning, so its ordinal precedes every staged call's. That is D39's
one-cursor assumption, inherited and pinned by the tests rather than proved. `Durable.findings` reads
an invocation's findings off the journal ALONE, in ordinal order, which is program order, with nothing
re-run. The outcome carries them as `HandlerOutcome.Findings`. **A finding survives the rollback**, as
`Diagnostics` and `Flow` do: it is the record of what the program found on its way to a refusal, not
work the halt undoes. A refusal is where a host most needs it.

**The undo posture: no inverse to run, so no defect.** A report moved no state and reached nothing. The
plan records no step for it, `Undo.defectsOfStage` answers `[]`, and a handler's undo posture is what
it would be without its reports. Two alternatives were rejected. `one-way` would make every reporting
verb irreversible for the act of reporting. A `Reached` step would make the undo refuse at it. An undo
leaves the original run's findings standing in that run's trace and reports nothing of its own.

**The static postures.** The demanded projection names the arm in `effects` and `capabilities`, and a
finding's `code` and `severity` in `reach` under the `Report` capability. They come from the same
argument-policy extraction the enforcement reads, so the document and the bound cannot be two
enumerations. The message is payload and is never demanded. A host's declared vocabulary joins as the
capability's constraints through `withConstraints`, so "this handler reports these codes, on a host
that has these" is in the signed subject. Replay classification gives a report no reason, so it is
replay-safe: a second run records the same finding, and the durable tier serves it. Its facet is
`Idempotent`, and `ExactlyOnceEffective` under a surviving journal: a pure read's posture.

**The demanded document moves to version 11**, on version 10's argument (D44). No member moves, but the
server tier's `effects` are D3's closed vocabulary read as strings. A reader pinned to version 10 would
carry `Report` without being told the vocabulary grew. `conformance/demanded-effect-projection.json` is
re-cut at version 11 on the terms version 10's re-cut was. The UI tier's emitter re-emits it when that
tier adopts this release.

**The outcome document does not carry findings.** That follows D25's precedent for `Flow`. The outcome
document is the projection a CALLER receives, and a finding is in the HOST's vocabulary. The host
derives the outcome from it and decides what its caller is told. A required member would move every
outcome document's bytes, and an optional one would give "no findings" two spellings. A reached report
appears in `Performed` as `Report`, so the audit trail says that the program reported.
`ServerStepOutput`, which carries neither `Flow` nor `Receipts`, does not carry findings either.
`HandlerTally` does.

**The specification, one change-set across both repositories.** §5.1 gains the arm, its capability and
the rule that `code` and `severity` are non-empty (`missing-member` when empty, as Appendix A now
says), with a paragraph on whose vocabulary the tokens are. §6.1, §6.2 and §6.3 say a report is
recorded and not staged, and that the outcome document does not carry it. §7.4 lists a report as
provably re-runnable. The schema gains the arm. The three emitters reproduce four new round-trip
vectors: the arm at both subjects, and a STATE-ONLY handler document carrying a finding at both
subjects. The manifest gains them and two reject vectors, and its coverage check holds both subjects
to the arm. **It rides format version 3** rather than opening 4. Version 3 is the unreleased cut that
D44's `staged-query` opened, held off the specification's main line until the UI tier adopts this
release. A reader of the version-3 cut without `Report` refuses a `Report` document as
`unknown-effect-arm`, which is §11.1's refusal for a widened closed vocabulary. §11.1's version-3
paragraph names both additions. Program's toy suite is manifest-driven, so its gate holds against the
specification's main line as well as against this branch: there it simply meets no `Report` vector.

**What this does not reach.**

- *The extracted staging model has no report arm.* Unlike D44's gap, this one is WIDENED by this entry.
  The oracle differential draws no reporting program, and its effect mapping refuses the arm by name.
  The arm stages nothing, trails nothing and moves no state, so the model's theorems are not
  contradicted. But production's `Report` is pinned by `ReportTests`, not by a theorem. Closing that
  gap is a proof-leg act with its own prover run, and it is recorded here rather than claimed.
  _(Closed by D48, Phase 2212: the model carries the arm, and the journaled finding is a theorem.)_
- *A finding cannot carry a value the plan computed.* Its members are literals in the handler, and the
  value channel (D42) binds op operands, not effect members.

**Assumptions kept, with the evidence that would falsify each.**

- *A host's finding vocabulary is a finite list of codes and severities.* Falsified by a host whose
  codes are open (a namespace, a pattern). An allow-list cannot bound that, and the host would then type
  the tokens with a decoder that can refuse, at read time.
- *Recording a finding is idempotent.* It records a value. Falsified by a recorder that delivers. That
  is `Notify`, and a host wanting delivery reports and notifies.

**Tidied in the same landing.** `ServerEffectRegistry.withExtentReader` is removed. Nothing in this
repository or in its known consumers called it, its own comment said a host had no reason to, and the
durable interpreter sets the member directly. Considered and kept: `ServerEffect.kinds`, which has no
caller in this repository but is documented host introspection over the closed vocabulary.

**Version.** Breaking, by `STABILITY.md`'s rule: a closed DU gains a case, three records gain a field,
a public function is removed, and the demanded document is at version 11. `0.9.0` is an untagged
draft already of the breaking class (D42, D43, D44), so this rides it.

## D46 — A write whose key only the TREE holds and whose value only the EVENT carries is resolved by the domain's loop BEFORE the fold and viewed as an `Assign` with a literal; the core gains no arm, member or function, and the demanded projection names the write's namespace as it names any write's (2026-10-10)

**2026-10-10. Phase 2198.** Phase 2130 refused to view the UI tier's `CommitLocal`, the explicit
"Apply" of a buffered form field, as an `Assign`. The action carries only the id of the field it
commits. The key it writes is the `commitTo` of that field's buffer, found by a tree lookup the
per-action view cannot make. The value is the event's flush payload, which an `Assign` cannot read.
So a commit was a leaf that demanded nothing in the demanded document, although on a server-driven
channel it writes.

**Premises checked against the tree first.** (1) *The view is per-action.* `ActionWitness.View` takes
the action and nothing else: no node, no event. (2) *The fold reads an `Assign`'s value from its
literal, or from `from` resolved against the store.* `BoundedActions`' `Assign` arm reads nothing from
the event. (3) *The demanded projection reaches actions only through `Dispatch.Handlers`*, a function
of one node (`Demanded.ofTree`). (4) *A domain may build its witness per tree.* The witness is a record
of functions, so a domain can close `Handlers` over the root it projects. All four held, and the design
below rests on the fourth.

**Decided.** The key is resolved at LOWERING, by the domain, where the tree is in view. The value is
read by the domain's LOOP from the admitted event, after its trust boundary and before the fold. The
resolved write is an ordinary `Assign(key, Some literal, None)`: the core already folds a literal
write correctly, and what is new is only where the literal comes from, which is a domain's transport
rather than the algebra. The UI tier's record of the same decision is its D15.

**Rejected: a new `ActionView` arm for a flush**, carrying a key and an event member. It would add a
case to a closed union every domain matches, and move the fold, the budget, the scope check, the
projection and the proof model's view, for a fact no core consumer needs. It would also need a Program
release before the domain that wanted it could build.

**Rejected: an event channel on `Assign`**, a `from` resolved against the event. It would put
untrusted payload into the expression arrow, which is defined against the store. D42's value channel
resolves against planned state, never input. The trust boundary is the domain's, so the read belongs
after it, in the domain.

**Rejected: a tree argument on `View`.** Every domain would pay for one domain's need, and the view's
finiteness obligation (`w_view`) would gain an input it does not need.

**A consequence for the gate.** The write is resolved before the fold, so a domain can put it to its
dispatch gate on its own before anything folds. The UI tier does. Otherwise a host that admits a
commit but not a write to its key would be bypassed by the key the tree declares.

**What this changes here.** Documentation only. `ActionView.Assign`'s comment says the literal may
come from the loop. `StateNamespaceDemand.Written` no longer names the UI tier's `SetState` as the only
write a tree has, which was a domain's arm named in the generic core. No type, member, function or
document version moves. The demanded document stays at version 11, `STABILITY.md` is untouched, and no
version advances.

**Assumptions kept, with the evidence that would falsify each.**

- *A domain resolves a tree-keyed write against the same tree at lowering and at dispatch.* Falsified
  by a domain whose fold reads a tree that moved after its demanded document was computed. The
  document would then name a key the fold does not write. The UI tier lowers and dispatches against
  the same fixed base tree.
- *A value read from an event is one the store can hold.* Falsified by a domain whose flushed values
  need a conversion the store does not make. The arm carries any `JVal`, so the conversion would be the
  domain's, before the fold, and nothing here would move.

**Also in this landing: the demanded corpus is re-copied.** `conformance/demanded-effect-projection.json`
is replaced, byte for byte, by the generator's copy in the UI tier, in the direction its copy
declaration states. Two vectors had drifted when the version-9 member was inserted by hand.
`missing-root-member` omitted four members where its description names one, and `missing-opaque-leaves`
lacked `values`. Each still read to the same refusal, which is why nothing failed. The copy now says
what the descriptions say.

**Tidied in the same landing.** Reviewed: `Witness.fs`, `Demanded.fs` and this record. Removed: the
stale claim in `StateNamespaceDemand.Written`, above. Considered and kept: nothing else in either file
is made dead or duplicate by this entry.

## D47 — Recursive questions over a finite relation are total FUNCTIONS in `Fuaran.Program`, bounded by the input and never by a fuel; a DERIVED VIEW is computed once per input content and journaled under `Derive` as derived, never as a read; neither crosses the wire (2026-10-20)

**2026-10-20. Phase 2220.** A consumer's change, roadmap-engine#752, rebuilt "which phases are ready" and "is
there a cycle" as one index per tree, one strongly-connected-components pass and one readiness
predicate, and reported that a Program slice of those verbs needs two constructs Program did not
offer: a pure view derived once from a value already read, and a fixpoint or SCC primitive over a
finite relation, because cycle membership is a recursive question that one bounded pass of the
algebra cannot state. This entry builds both.

**Premises checked against the tree first.** (1) *Neither construct existed.* No source under `src/`
computed a strongly-connected component, a closure or a fixpoint; the two "fixpoint" mentions
(`Demanded.fs`, `Schema.fs`) say there is none to reach. The only memo was D41's, and it memoises a
read's DECODE, keyed by the content read. A projection over the decoded value had no home: each step
would re-derive it, or the host would cache it where the journal cannot see it. (2) *The algebra never
states a recursive question itself, and does not need to.* Its expressions are the DOMAIN's: an
`ExprWitness` resolves a domain's own `'Expr` against the store, and a state witness's `Apply` is the
domain's code. A recursive question is therefore asked by a witness, in the host language, of a value
it holds. What it lacked was a total, bounded answer it did not have to write itself. (3) *752's
shapes.* `Index.cyclesAmong` is the set of nodes in a component with more than one member or with a
self-edge; `Index.survivorsAmong` is, per node, the carriers its chains end at, or `None` when one
reaches a loop; readiness over redirects is "every survivor shipped, or the dependant itself". All
three are stated below on Program, by a test.

> **Amended by D49 (2026-10-21, Phase 2382) — the relation half moved to Core D205.** The relation
> primitives below are DELETED from `Fuaran.Program` before `0.10.1` was tagged: the graph questions have one
> home estate-wide, `Fuaran.Core.Relation` (fuaran-core Phase 552, Core D205), which ported this entry's law
> set. The paragraphs on the relation primitives, their totality, their order and their home are kept as the
> record of what was decided and why; they no longer describe this repository. The derived-view half of this
> entry is unchanged and still ships in `0.10.1`.

**Decided: the relation primitives (`Fuaran.Program.Relation`).** A relation is
`Map<'N, 'N list>` (`'N: comparison`), that consumer's own shape, so its callers move without
conversion. Five functions, each one traversal:

- `components : Map<'N,'N list> -> 'N list list`: every strongly-connected component, singletons
  included, members ascending, components in reverse topological order (each after every component
  it reaches).
- `cycles : Map<'N,'N list> -> 'N list list`: the components that are cycles, in the same order.
- `cyclesAmong : Map<'N,'N list> -> Set<'N>`: every node on a cycle. This is that consumer's
  `cyclesAmong`, node for node.
- `reachable : Map<'N,'N list> -> 'N seq -> Set<'N>`: the reflexive-transitive closure from a set of
  sources.
- `terminals : Map<'N,'N list> -> ('N -> Set<'N> option)`: per node, the successor-less nodes its
  chains end at, or `None` when it reaches a cycle. This is that consumer's `survivorsAmong` as a set, and
  readiness over redirects is a one-line predicate over it.

**Totality is the design, and the bound is the input's.** Each function is Tarjan's pass or a plain
traversal, written with an explicit frame stack. It finishes each node once and examines each distinct
edge once, so it terminates on every finite relation. No function takes a bound, a depth or a fuel:
a fuel the author picks is general recursion with a guess attached, which D1 rules out, and a pass
bounded by the relation needs none. The call stack is not used for depth, so a chain 200,000 long is
answered (a test pins it). The pass counts its own work (nodes finished plus edges examined), and the
linearity law asserts that count is exactly N + E on every relation. That is a falsifiable claim,
where a timing is not. That consumer's dense diamond (200 layers by 4, 4^200 paths) is the regression:
N + E work, the same cycle set as 752's test with and without the back edge, under a generous clock.
**What "linear" does not cover, stated rather than hidden:** the canonical order costs a sort of each
successor list and of each component's members, and node lookup is a dictionary. The traversal is
linear; the canonicalisation adds an `E log E` sort.

**The order is a function of the edge SET.** Nodes are visited ascending and successors examined
ascending with repeats merged. Reordering or repeating a successor list moves no answer, so an answer
can be journaled, goldened or compared across hosts. A law pins it over 400 seeded relations.

**Laws, each against a reference that follows the definition, not the algorithm.** Over 400 seeded
random relations with self-edges, repeated edges and target-only nodes: every edge on a cycle has both
ends in `cyclesAmong` (every cycle is found); `cyclesAmong` equals the nodes that reach themselves by
one edge or more; two nodes share a component exactly when each reaches the other, and the components
partition the nodes; the order is reverse topological; `reachable` and `terminals` equal their
brute-force definitions. Probe run in both directions: breaking the pass's low-link propagation turned
seven of the relation tests red, and restoring it turned them green.

**Home: `Fuaran.Program`, not `Fuaran.Program.Bounded`.** The functions are pure and FSharp.Core-only,
which is that package's whole dependency set, so every tier and every domain can reach them without
taking Core. `Bounded` has no reader of them, and its first reader adds the reference (the rule of
three applies to abstractions, not to a caller). The linearity law reads the pass's counted work
through `Relation.work`, which is `internal`, visible to the test assembly only.

**Decided: the derived view (`DerivedView`, `Derivations`, server tier).** A view is
`{ Name; Key: 'T -> string; Derive: 'T -> 'V }`. The key is the input's CONTENT key, and
`DerivedView.ofContent` makes it a SHA-256 over a canonical rendering, the content address an op's or
a finding's journal subject uses. `Derivations` is one run's ledger, built per run beside the run's
`Reads`, as D41 builds those:

- `Of(view, input)` computes the view only the first time the run asks for that view over an input
  with that content key. The first computation is recorded through the run's `DerivationRecorder`
  before it runs.
- `OfRead(view, read)` is the same over a typed read. An UNAVAILABLE read derives nothing and answers
  `Read.Unavailable` with the read's own reason, so the commit step's refusal still names the read that
  could not answer (D41's shape, unchanged). Nothing is computed over nothing.
- The input's content key is computed once per input OBJECT. The run remembers by reference the key of
  an input it has already keyed, because hashing a tree at every consult is the walk 752 removed. The
  reference only caches the key: the memo and the journal see the content key alone, so two equal
  inputs share one computation and a replay's freshly decoded input finds the same key.
- One view name asked at two value types is the tier's refusal, never a cast.

**How replay treats it.** `Durable.runDeriving` is `runReading` with a `DerivationRecorder` handed to
the witness beside the entry reader. The first computation of each view is journaled at its ordinal
under capability `Derive`, never `ReadEntry`: a derivation reads nothing, and the trace says so. The
subject is `<view>@<input key>` and the completed value is the derivation `{view, input}`, never the
derived value. The value is a pure function of an input the journal already holds, because the read
that produced it is journaled. So a resume is SERVED the record and RECOMPUTES the view from the
SERVED input, exactly as D41 re-decodes journaled content. It never recomputes from the moved world: a
test kills the run after the derivation, changes the relation so it has no cycle, and the resumed run's
index still shows the dead run's cycle. A resume whose plan would derive another view, or the same view
over another input, at that ordinal is the divergence the wrapper already refuses. `Durable.derivations`
reads an invocation's derivations off the journal alone, as `Durable.findings` reads its findings; the
two now share one reader (`completedRecords`). "Computed at most once per run" is per process run: a
resume is a new run, and it computes each view once more, from served inputs.

**Rejected: journaling the derived VALUE and serving it on resume.** That needs a codec per view, and
a projection such as an index of closures has none. It would grow the journal by the size of every
view. And it would serve a value that a code change to the view had made wrong, where recomputing
serves the current code's answer over the recorded input. That second risk is the host's own: a view
is versioned with the host, as a read's codec is (D41).

**Rejected: routing a derivation through the entry reader.** The journal would then show a second read
of something nobody read. That is the conflation the shard names.

**Rejected: a new `ServerEffectRegistry` member for the recorder**, which is how a finding's recorder
travels. A record gaining a member breaks every full-literal construction (FS0764). The recorder is the
run's, not the registry's, so it rides `runDeriving`'s witness builder.

**The wire: NEITHER construct crosses it.** The relation primitives are functions a witness calls;
no program tree names a relation, and no arm, member, refusal class or ordering of the program wire
moves. The `Derive` journal capability is like `ReadEntry` and `ReadExtent`, which the specification
does not specify: the effect journal is the durable tier's own record, not a wire family. The program
wire specification's normative text, schemas, resident emitter and `manifest.json` are unchanged, and
this repository's codec (`ProgramWire`, `HandlerWire`) is untouched.

**Version.** Additive: new types, modules and functions, one new entry point (`Durable.runDeriving`),
and no existing type, member or case changed. `runGuarded`'s witness builder takes the recorder, but
that function is `internal`. `v0.10.0` is tagged, so this cannot ride it: it opens the `0.10.1` draft.

**Tidied in the same landing.** Reviewed: `Durable.fs`, `ServerEffect.fs`, `src/Fuaran.Program/`, this
record and `STABILITY.md`. Removed: the second copy of the journal-trace reader. `Durable.findings` and
the new `Durable.derivations` would have repeated the same filter-sort-decode fold, so both read
through `completedRecords`, and `findings` lost its private copy of the fold. Considered and kept: `ServerEffect.fs`, which
this phase does not change, and in which nothing is made dead or duplicate by it.

## D48 — The staging model reaches the staged read and the report: the query posture is the REGISTRY's (D44's sketch amended), a reaching read is staged as a host call is and lands in a query slot, `Report` is a seventh arm carrying a concrete finding, both closed defect vocabularies name `staged-query` in the model, and the journaled finding is modelled at an ordinal as the entry read is; closes D44's and D45's "recorded rather than claimed" paragraphs (2026-10-21)

**2026-10-21. Phase 2212.** Two paths in the server tier were pinned by suites and by no theorem: a
read under an evaluator its host could not declare a pure read (D34, D44) and a finding (D45). The
extracted model planned every read while planning, `Undo.fst`'s `stage_defects` answered `[]` for a
read, the model had no `Report` arm, and the oracle differential ran production at `PureRead` only
and refused `Report` by name. This entry puts both paths in the model as equations the prover checks
and the differential exercises, and retires both gap paragraphs (each now points here).

**Premises checked against the tree first.** (1) *D44's sketch — "give `w_query` a posture" —
places the posture on the WITNESS.* Production reads it off the REGISTRY
(`ServerEffectRegistry.queryPosture`, `registry.QueryEvaluator |> QueryEvaluator.isStaged`), and the
registry is where the model keeps every other host declaration the plan phase reads (the gate, the
policy, the lookup, the op performer). The sketch is amended: the posture is `r_query_posture` on
the registry, the ONE fact the run and the static postures consult, and `w_query` stays the
evaluator-and-land arrow it was. (2) *The staged list holds host calls that land in a state slot or
nowhere.* Production's `Landing` has a third arm, the query slot, landed through `LandQuery` rather
than `Assign`; the model's `sc_into: opt string` became `landing` (`LNowhere | LState | LQuery`),
production's own vocabulary, and the witness gained `w_land_query`. (3) *The model had no replay
vocabulary at all.* "Both closed defect vocabularies" could not be a theorem over one; `Undo.fst` now
carries the EFFECT-axis half of `HandlerWire.replayReasons` (`replay_defect`,
`replay_defects_of_effect`), bounded below. (4) *A staged read's answer is a table; the journal
holds a value.* Production routes a reaching evaluator through `encodeAnswer` into the wrapper and
`decodeAnswer` out of it (`QueryEvaluator.through`), so the staged token's answer is the encoded
table and the landing decodes — the model's `w_land_query` is `decodeAnswer` then `LandQuery`.

**The shape, clause for clause.** `plan_effect`'s `RunQuery` arm matches `r_query_posture`:
`Reaching` stages `staged_read cap reg.r_query_stage name query` — capability `RunQuery`, the token
and argument the registry answers (production's `fun _ -> evaluator.Evaluate source pipeline
resolve`, encoded), landing `LQuery name` — records `TReached "RunQuery"` on the trail and extends
neither the store nor `ac_performed`; `PureRead` is the arm as it was. `r_query_stage` splits the
staged closure into token and argument exactly as `r_op_perform` does, the third instance of that
split. `Report f` reads `r_record` (`RecordFinding`, the live recorder or the durable one) and
extends `ac_performed` and `ac_findings` with nothing else touched; the outcome carries
`oc_findings` on commit AND on rollback, as production's does. `land` is one function, shared by
`perform` and the durable `replay`, with the query-slot arm. `Undo.stage_defects` takes the posture
as a REQUIRED parameter, as production's does (D44: a default is the gap). The finding is a concrete
record (`f_code`, `f_severity`, `f_message`) rather than a type parameter, because the theorems
about the arm are about findings.

**The theorems.** Staging: `pure_read_plans_while_planning` (the `PureRead` arm as an equation over
`w_query`), `pure_read_reads_no_stage` (the whole plan is the same under every staging arrow —
"exactly as before"), `staged_read_stages_one_call` (the `Reaching` arm as an equation: one call, one
trail step, nothing else), `staged_read_asks_no_evaluator` (the read's stage is the same under every
`w_query`), `staged_read_not_asked_on_resume` (a completed read is served, the performer invoked only
at the ordinals after it, the record landed in the query slot), `report_records_and_moves_nothing`,
`report_refused_halts`, `findings_in_program_order` (the outcome's findings are the plan's, stage by
stage, on commit and rollback — the perform phase adds none), `finding_served`,
`finding_diverged_refused`, `different_finding_refused`, `finding_unrun_is_live`. Undo:
`staged_read_named_in_both_vocabularies`, `worst_one_way`, `report_names_no_defect`,
`staged_read_undo_refused` (`StagedQueryPostureTests`' predicate as a theorem: a one-read program
under `Reaching` commits with the trail `[TReached "RunQuery"]` and its undo is refused
`undo-one-way-step` at step 0 naming `RunQuery`). Every earlier theorem keeps its statement and
re-proves; `plan_pure`, `plan_stage_pure` and `perform_spec` gained the new arms and clauses.

**The journaled finding is in reach of the durable model exactly as the entry read is.** Production
records a finding through `wrapAt` under `Report`, subject the finding's content address, declared
idempotent, the finding encoded as the value and the record decoded back. `journal_finding` is that
wrapper's answer at an ordinal `k`, with the codec (`enc`/`dec`) and the address (`subject`) as
arrows; `diverged_refusal` carries `wrapAt`'s two divergence codes (the entry-read-naming one where
the record is an entry read). The claim D45 made — served on resume, a different finding refused —
is `finding_served` and `different_finding_refused`, the latter conditional on the address telling
the findings apart. What is NOT modelled is the cursor: a report is recorded while planning at an
ordinal the model does not thread through `plan`, so the whole-run durable differential covers
staged-read programs with no report, and the finding is compared recorder-to-recorder over nine
journal shapes. This is D39's one-cursor assumption, inherited unchanged.

**The replay vocabulary is bounded on purpose.** `replay_defects_of_effect` decides the arms
`HandlerWire.replayReasons` decides on the effect axis itself — the staged read, the host call, the
notification, and nothing for a report, an `ApplyOps`, an `EmitPatch`. The op-axis arms
(`ProgramWire.replayDefectsOfOp`) and the action-axis arm (`replayDefectsOfActionIn`) are the wire
module's walks over the encoded document and stay outside the model; the differential compares the
two over the corpus's EFFECT stages. Modelling the op-axis walk would be a model of `ProgramWire`,
which is another phase's subject if it is anyone's.

**The differential.** `ToyStagingOracleTests` draws handlers under a scripted reaching evaluator
(`stagedReadCases`, eight cases, the declared pure read as the control), reporting programs
(`reportCases`, six), and runs both through the undo host, where both postures are compared under
the registry's declaration and the effect-stage replay reasons beside them; the effect-gate corpus
gains the arm and two shapes (729 triples); a new host list, `Phase 2212 - the staged read and the
report as oracle at the toy witness`, runs `durable_run` beside `Durable.run` twice over the
staged-read corpus, exercises the undecodable-record assumption on both sides, and compares
`journal_finding` with the durable recorder over nine journal shapes with a go-red bend.
`ToyDurableReplayTests`' hand-built witness and registry gained the new members. The scripted
performer marks a staged read's own refusal (`refused:RunQuery`) so the claim against the log can
stop there.

**Assumptions kept, with the evidence that would falsify each.**

- *One cursor.* A report's ordinal precedes every staged call's by the number of plan-phase records
  before it; the model addresses it by its own ordinal. Falsified by a production run whose
  `Invoked`/`Replayed` lists do not shift by the report count — the durable host's first test would
  then diverge on a reporting program, which is why it excludes them today.
- *The codec round-trips.* `finding_unrun_is_live` answers `dec (enc f)`, the finding itself only
  under `dec (enc f) == ROk f`. Falsified by a `Finding.encode`/`decode` pair that does not
  round-trip; `ReportTests` pins the pair.
- *The content address tells two findings apart.* `different_finding_refused` is conditional on
  `subject g =!= subject f`. Falsified by a collision in `Finding.subject`'s SHA-256 over the canonical
  form.
- *A served query record that no longer decodes is a refusal at the snapshot.* `w_land_query` is
  total; `plainJournal` reads such a record as `JRefusal query-answer-undecodable`, which halts where
  production's `decodeAnswer` halts, with the ordinal replayed on both sides. Falsified by production
  refusing somewhere other than the read, or not counting the ordinal replayed — the host's second
  test runs that shape on both sides.
- *The evaluator-blindness of a staged read is per stage.* `staged_read_asks_no_evaluator` is stated
  over the read's own stage; the lift to a whole plan is by inspection that no other arm names
  `w_query`. A plan-level equation would need the extensionality lemmas over the op views, which
  nothing downstream asks for yet.
- *The model's `decide` names one divergence code.* A staged call at an ordinal where the record
  holds an ENTRY READ is refused `durable-entry-read-diverged:<read>` by production's `wrapAt` and
  `durable-replay-divergence` by the model's `decide` (Phase 1980's shape, unchanged here; the
  finding's `journal_finding` carries both codes). No differential case holds that shape. Recorded
  as a known imprecision of a shipped theorem's refusal text, not of its verdict; a later phase that
  threads `diverged_refusal` through `decide` closes it.
- *A read with no binding channel.* Production halts a `RunQuery` under a composition with no
  dispatch axis (`NoBindingChannel`); the model has never had that clause, and the toy always has a
  channel. Pre-existing and unchanged.

**Tidied in the same landing.** `run` is `run_planned` without the plan and `run_planned` answers
through `finish`, which was duplicated in the durable section — one constructor where there were
three; `land` was defined twice (once in the durable section) and inlined in six lemma bodies across
the three modules, and is now one function the lemmas call; the oracle host's `evalErrorKind`
(production's `QueryFault.describe` is read instead), its hand-written reverse effect mapping
(`productionEffect`), and the gate mutant's hand-written outcome constructors (`Staging.finish`).
Considered and kept: `Undo.fst`'s five mutually-recursive lemma groups over the op views, each
restating the `plan_views` skeleton — the duplication is structural (each proves a different
property by the same induction) and a shared induction principle would be a redesign.

**Version.** Nothing packed moves: the oracle project is `IsPackable=false` and the hosts are test
code. `STABILITY.md` is untouched.

## D49 — `Fuaran.Program.Relation` is DELETED before it ships, not wrapped: the graph questions have one home, `Fuaran.Core.Relation` (Core D205); Program's tests state their recursive questions by definition rather than take that package; the `0.10.1` draft ships the derived view alone; amends D47 (2026-10-21)

**2026-10-21. Phase 2382.** D47 put five total functions over a finite relation in `Fuaran.Program`.
Its premise check read this repository's `src/` and missed that Core already held an iterative Tarjan in
`Fuaran.Core.Propagation`. fuaran-core Phase 552 then gave the question one home, `Fuaran.Core.Relation`:
FSharp.Core-only, Fable-clean, over any comparable node, with this repository's law set ported (Core
D205). Two implementations of one question is the duplication that package exists to remove.

**Premises checked against the tree first.** (1) *No caller outside this repository's tests.* A search of
every estate for `Fuaran.Program.Relation` and for the five functions' call shapes found the roadmap
engine's three call sites already on `Fuaran.Core.Relation` (roadmap-engine Phase 888), its verb host no
longer taking the `Fuaran.Program` package at all, and nothing else. Program's own tree algebra never
calls it: a recursive question is asked by a domain's witness, in the host language (D47 premise 2).
(2) *`0.10.1` is untagged.* `v0.10.0` is the newest tag, local and on the remote, so the module never
reached a published consumer and its removal breaks no one.

**Decided: delete, do not forward.** A forward would keep a second name for one function, for no caller,
and would pin `Fuaran.Core.Relation` (first shipped in Core `0.40.0`) into a package whose whole
dependency set is FSharp.Core. `Relation.fs` and its compile line go; so does the test-assembly
`InternalsVisibleTo` grant, which existed only for the linearity law's read of `Relation.work`, and the
package `Description` returns to its pre-D47 wording.

**Decided: Program's `RelationTests` go with it, after a law-by-law comparison with Core's.** Every law is
in Core's `RelationTests`: every cycle found, cycle membership by self-reach, components by mutual reach
and as a partition, cycles as the non-trivial components in order, order-and-repeat invariance, reverse
topological order, the counted work `N + E`, the dense diamond with and without its back edge, the
200,000-long chain (Core adds the ring that closes it), `reachable` and `terminals` against their
definitions, and a source outside the relation reached as itself. **One law is deliberately not carried:**
"members of a component are ascending". Core D205 decided members come out in the pass's POP ORDER, so
a simple cycle's members reversed are its path, and replaced the law with that one. That is a decided
difference in the contract, not a gap in the port, and with this module deleted no surface states the
ascending order any longer.

**Decided: the derived-view tests ask their questions BY DEFINITION, in the test.** `DerivedViewTests`
stated roadmap-engine#752's shapes (cycle membership, and readiness over redirects through the chain
ends of carried phases) with `Relation.cyclesAmong` and `Relation.terminals`. They now use a private
`Reach` module inside the test: a worklist closure, cycle membership as "reaches itself by one edge or
more", and chain ends as the successor-less nodes reached or `None` when a cycle is reached. The fixtures
are a handful of nodes, so the linear pass buys nothing there, and the test project takes no
`Fuaran.Core.Relation` reference: this repository pins the Core spine at `0.38.1`, and a test-only pin of
one Core package at `0.40.0` would split the substrate the suite compiles against for no gain. The
derived view itself, its tests' assertions and every journal shape are unchanged.

**Version.** The `0.10.1` draft (`STABILITY.md`) loses `Fuaran.Program.Relation` and keeps the derived
view. Relative to the tag `v0.10.0` it stays ADDITIVE: the module removed was never released. Had
`v0.10.1` been tagged first, this would have been a breaking change at the next version.

**Tidied in the same landing.** Reviewed: `Fuaran.Program.fsproj`, `Fuaran.Program.Tests.fsproj`,
`DerivedViewTests.fs`, this record, `STABILITY.md` and the `0.10.1` comment in `Directory.Build.props`.
Removed: `Relation.fs` and `RelationTests.fs` whole, the `InternalsVisibleTo` grant they alone needed,
and the relation clauses of the package description, the version comment and the 0.10.1 draft entry.
Considered and kept: D47's relation paragraphs, amended in place rather than cut, because they are the
record of a decision that was taken and reversed.

## D50 — The program wire's JSON syntax is Core's, CITED: a parse refusal is `malformed-json`; the wire states its own limit VALUES — five syntactic bounds at the tree wire's section-21 values and four program-shape bounds (action depth 32, 1 024 actions per handler, repeat bound and parameter `hi` 1 024, each collection 1 024) — enforced on the way down and refused as `limit-exceeded` (2026-10-23)

**2026-10-23. Phase 2259** (the device-langsec findings L1 and L2: a repeated member was unspecified,
and no depth or size was). `PROGRAM_WIRE.md` §2 adopted the tree wire's canonical discipline, which
said how to WRITE a document and nothing about a repeated member or a bound, so two program hosts were
free to read different languages from one set of bytes — the parser differential in its classic form.

**Premises checked against the tree first.** (1) *The Core pin must rise to carry fuaran-core#462.* It
need not: Phase 2228 already raised every `Fuaran.Core.*` pin to 0.40.2, and that release carries both
#462 (the repeated member, `DuplicateMember`, refused at every reader) and #465 (`JsonLimits` on
`ReadOptions`, `JsonRefusal.LimitExceeded`). `Directory.Packages.props` does not move. So a repeated
member was ALREADY refused by this host before this phase, for the wrong reason: every parse refusal
was reported as `malformed-referenced-value`, the class that sends a reader to the other
specification. (2) *An escaped lone surrogate is refused by Core.* Confirmed at 0.40.2, once a probe
whose shell had collapsed `\\u` into a real U+D800 — which UTF-8 then wrote as U+FFFD, a valid
document — was rerun with the escape intact. (3) *The corpus vectors can live wherever the families
are.* They cannot, yet: the referenced subject's families, and the two vocabulary-free documents, are
certified by a host that consumes this repository's RELEASED packages and reads the specification's
head, so a reject vector naming a new class there turns that host red until it raises. This phase's
vectors are at the toy subject, which this repository alone certifies.

**Decided: the syntax layer is cited, and its refusal is its own class.** §2 cites Core's
conformance-corpus section *The JSON-syntax layer every wire cites* and restates no row. Every
`ProgramWire.parseDocument` refusal Core classes as malformed — the repeated member, trailing content,
the number grammar, a bare `NaN`, a raw control, an unpaired surrogate, `1e999` — is
`malformed-json` (`RefusalClass.MalformedJson`), with the parser's sentence and position as the
detail. `null-member` keeps its class (rule 5 is this wire's own: Core's grammar admits `null`), and so
do rule 9's undeclared member and rule 6's `$type` dispatch. Row 7: this wire takes Core's answer and
refuses an overflowing exponent, which the tree wire's section 20 admits — the one difference between
the two syntax layers, stated beside the citation as Core's rule asks. No conformant encoder emits it.

**Decided: the syntactic limit values are the tree wire's section-21 values** — depth 256, string
length 1 048 576 code points, 100 000 array items, 100 000 object members, 33 554 432 document bytes —
passed to Core as `WireLimits.json` through `Json.read`, so each is enforced before what it guards is
read. A referenced position carries a tree-wire value spliced verbatim: a program wire tighter than
the tree wire would refuse a value its own specification calls valid (two languages for one value,
the very differential), and one looser buys nothing, because the value is held to its own wire
anyway. A constrained device that needs a smaller arena applies an OPERATIONAL ceiling, which the
specification names deployment policy and never conformance — the same line Core's limits section
draws. The breach is `limit-exceeded`, never `malformed-json`, and its detail names the limit, the
value and the POSITION: Core's breach path spells member keys, which are wire-carried, and §4.4 forbids
echoing them.

**Decided: the program-shape limits, and their values.** Read through the action witness's view
top-down (`ProgramWire.checkActionShape`), refused at the first position past a bound, before
anything beneath it is walked:

| Bound | Value | Why this value |
|---|---|---|
| `actionDepth` | 32 | The fold recurses once per composition level; 32 is a stack a microcontroller can size, and far above any action the corpus's fixtures and scenarios declare (each nests a handful of levels). At the JSON layer it costs about 70 levels, well inside 256. |
| `actionsPerProgram` | 1 024 | The DECLARED size of one handler, summed across its compute stages — what a recognizer must hold. Sixteen times `InteractionBudget.defaults.MaxActions` (64), which prices a RUN: a document may declare more than one run takes (a branch's untaken arm), never unboundedly more. |
| `repeatBound` | 1 024 | A literal bound and a parameter bound's `hi` (the budget prices a parameter at `hi`, D35), so the worst case is bounded by the document alone. |
| `eachCollection` | 1 024 | A literal collection's elements and a stored collection's declared ceiling (D36's), the same rule as the repeat's. |

The DECLARED form is measured, not the lowered one: an `Each` body counts once. The run's price stays
the budget's (`Budget.actionCascadeCost`); these bound the document, so a host sizes its recognizer
before it reads a value. The handler's count is checked twice on purpose — each compute stage alone in
`decodeActionIn` (so the action entry point is bounded wherever it is called), then the sum in stage
order in `HandlerWire.decodeHandlerJson`, which names the stage that passes it. The path is ordinal
(`stages[1].action/0/whenTrue/body`), the view's own arm names and a sequence member's index, so it
echoes nothing the document chose; `ProgramWire.withinStage` re-addresses a stage's breach from the
action's path to the handler's.

**Why limits that narrow what decodes are additive.** Every value sits above every document the
corpus, its three emitters and both certifying hosts produce, and every row of the cited grammar is an
input no conformant encoder emits. A handler declaring two thousand actions decoded before and is
refused now; before, no rule bounded it at all, which is a different language at every host. The
format version stays 3, and the specification's §11.1 says why.

**What the corpus pins, and what this host certifies itself.** Eighteen toy-subject reject vectors: a
`malformed-json` vector per Core row 1–7 at the handler document, the repeated member nested in an
opaque value and at the server-effect, client-effect and outcome documents, and a `limit-exceeded`
vector naming its `limit` for `depth` and every program-shape bound (the actions bound twice: one
stage, and two stages each within it). This host's suite adds, host-locally: every bound AT its value
(accepted) and a unit past it; the four syntactic bounds whose breach is megabytes; the stored
collection's ceiling, which the toy vocabulary of the specification does not spell; the repeated
member at the invocation and logic-tree-ref documents; and that a breach detail echoes no member.

**Not done here, and why.** The referenced-subject and vocabulary-free corpus vectors wait for the host
that certifies them to raise past this repository's next release, in the same change-set as those
vectors (§11.1's fifth artefact). The version slot is opened by the version ledger, not by this
change: `v0.11.0` is tagged, so this lands as the `0.12.0` draft.

Files reviewed for the tidy: `ProgramWire.fs`, `HandlerWire.fs`, `Directory.Packages.props`, the test
project, this record and `STABILITY.md`. Removed: `ProgramWire.parseDocument`'s route through
`Demanded.readStrict`, which lifted the depth breach back into a malformed text — the exact
misdiagnosis rule 10 forbids. Considered and kept: `Demanded.readStrict` itself (the demanded
projection's reader, a different document with its own refusal type, outside this phase's files), and
`Budget.actionCascadeCost` beside `checkActionShape` (one prices a run, the other sizes a document;
they agree on nothing by construction and should not share a walk).

## D51 — Every server-effect member §5.1 marks non-empty is held to it by ONE check: an empty `RunQuery` `name` and an empty `Notify` `channel` are refused on `missing-member`, as an empty `fn` already was; the corpus vectors sit at the toy subject (2026-10-23)

**2026-10-23. Phase 2213** (a conformance gap found by Phase 2195's worker and left alone then because
closing it changes behaviour). `PROGRAM_WIRE.md` §5.1 says `fn`, `name`, `channel`, `code` and
`severity` MUST be non-empty. The handler decoder held `fn` to that, and since D45 the finding's two
tokens, and let a `RunQuery` with `"name": ""` and a `Notify` with `"channel": ""` decode. This host
accepted documents the specification it certifies against calls malformed.

**Premises checked against the tree first.** (1) *Only `fn` was checked.* Not quite: D45 had added a
second copy of the same check for `code` and `severity`, so the decoder carried the rule twice, in two
spellings, and still missed two members. (2) *The specification's corpus can mark a vector with the
release that introduced it, and the downstream certifying host honours that marking.* Neither holds:
the manifest carries no such member, and that host's harness runs every referenced-subject vector the
manifest enumerates. (3) *So the vectors cannot reach the specification's main in this phase.* They
can, on D50's route: the downstream host certifies the referenced subject and the vocabulary-free
documents only, and the toy subject is certified by this repository alone. The two new vectors are
`toy-server-effect/reject-empty-query-name` and `toy-server-effect/reject-empty-channel`, beside D45's
`toy-server-effect/reject-empty-severity`.

**Decided: one check, at the effect decoder.** `HandlerWire.requireNonEmpty` reads a required string
member and refuses it present-and-empty on `missing-member`, the class an absent member is refused on,
with the detail `member '<name>' is empty`: it names the member and never the token (§4.4). All five
members go through it, so the rule is stated once. An empty `fn`'s detail changes to that sentence; its
class does not. The registration key keeps its own check: §4.1 gives an empty key its own class
(`empty-name`) and a length cap, which is a different rule.

**Decided: the encoder does not refuse.** An empty member in a typed value is a construction the host
made, not a document it received; the encoder writes it as it is, and the decoder refuses what it wrote.
That keeps every encoder byte unchanged, and the asymmetry is pinned by a test per member.

**Why the class is the draft's.** No public surface moves; documents no conformant encoder writes stop
decoding, which is the narrowed decode the `0.12.0` draft already carries (D50). It rides that draft.

**Not done here, and why.** The referenced-subject counterparts of the two vectors wait for the
downstream host to raise past this repository's next release, in the same change-set as those vectors
(§11.1's fifth artefact); they are prepared on the specification's `phase-2213` branch for that raise.
Three disagreements on the same question sit outside this decoder and are reported rather than
guessed at: the invocation document's `endpoint` and `nodeId` (§8.3 says non-empty;
`ProgramWire.decodeInvocation` accepts empty), and `HostCall`'s `into` and an outcome notification's
`channel`, which the schemas mark non-empty and the text does not. Where the text and a schema
disagree the text wins, so this host conforms on the last two, and the disagreement is the
specification's to settle.

Files reviewed for the tidy: `HandlerWire.fs`, the test project, `DECISIONS.md`, `STABILITY.md`,
`Directory.Build.props` and the corpus's `toy-server-effect` family. Removed: the inline `fn` check and
the finding decoder's local `token` helper, both replaced by `requireNonEmpty`. Considered and kept: the
registration key's check (its own refusal class and a length cap, so not a duplicate), and the
test-side toy codec's own `nonEmpty` (a different codec, the toy witness's, in another assembly).

## D52 — Effects are limited over TIME by the host: three policy clauses — a count per window, a quantity per window and a dwell — decided at the gate's position from a clock the host supplies once per invocation and counters the store holds under the reserved prefix; every decision is journaled and replay serves it; the demanded document carries the clauses at version 12 (2026-10-24)

**Context.** The throttle (Phase 1746) counts attempts per INVOCATION and says so: a rate over
wall-clock time cannot be replayed, so the window was counted rather than timed. That left the host
with no way to bound the combined effect of commands that are each individually valid — the shape
of the refrigeration incident that motivated the `device-langsec` target, where a legitimate command
was sent too often for too long and a gate judging each alone admitted every one. The argument policy
(D-series through Phase 1982) bounds what ONE effect carries; nothing bounded what N of them did.
`proofs/EffectGate.fst` recorded the gap as a finding: the gate reads the capability and nothing
else, so no policy that counts is provable of it, and a gate over a monitor state was "proposed and
waiting for the production gate to take a state".

**Premises checked against the tree first.** The shard's `tests/Fuaran.Program.Server.Tests/` does
not exist — fuaran#2012 folded the server suites into `Fuaran.Program.Tests`, the one runner
`run.ps1` enumerates — so the tests land there (Phase 401's class, reported rather than worked
around). The demanded version was 11 (D45), so the clauses move it to 12; the
corpus at `conformance/` is a byte copy of the UI tier's generator, bumped in place exactly as Phase
2195 bumped it for version 11. The reserved prefix is the STATE witness's (K5, `IsReserved` /
`ReservedPrefix`), reachable from the durable interpreter through the dispatch position's fold, and
the store witness has had a `Read` since Phase 1976 — so counters in the store needed no new member
anywhere in the core.

**The choice — windowed clauses on the argument policy, decided by a limiter the durable interpreter
installs.** Three new `ServerConstraintClause` cases: `PerWindow(count, window)`,
`QuantityPerWindow(argument, quantity, window)` and `Dwell(window)`, in the host clock's unit, every
number 32-bit as the document's numbers are. They are DECLARED where the other bounds are
(`constrain`), carried where the other bounds are carried (`withConstraints`, so the demanded
document gains no member and the three ride as clause discriminators), and decided where the other
bounds are decided (`ServerArgumentPolicy.check`) — AFTER every stateless clause, together, because
an admission is counted only once the whole policy has admitted the effect. What is new is that the
decision reads a STATE, and the registry says how through one member, `Limiter`, on the shape
`ReadExtent` and `RecordFinding` already have: `denyAll` cannot judge a windowed clause and REFUSES it
(`limit-unjudgeable:no-clock`), and the durable interpreter replaces it. Three alternatives were
rejected: a second declaration map beside `Constraints` (a new demanded member, a new version
argument, and two places a deployer reads bounds from); a windowed `ControlOp` beside `Throttle` (an
operator ACT on a session, where this is a host DECLARATION a deployer reads before anything runs);
and a host-side ledger port for the counters (a second persistence a host must wire, where the store
it already persists has a namespace no program can write).

**The decision function is the model's, clause for clause.** `WindowedLimits.decide` takes the
limit, the clock reading, the quantity the effect carries under the declared argument and the
capability's counter, and answers an admission with the counter it leaves or a refusal naming the
declaration — in the fixed order dwell, count, quantity. Windows are FIXED, anchored at the first
admission: the `count`+1th inside one is refused, the first past it opens a fresh one; the quantity
window is the same shape over the summed argument; the dwell is the distance from the last admission.
A clock that runs backwards reads as "still inside the window", the conservative side. A quantity that
is negative or not a canonical integer is refused under the argument's name BEFORE the limiter is
reached — a negative contribution would buy back a spent cap. `proofs/EffectGate.fst` models it as
`decide` and proves `window_refuses_full`, `window_admits_after`, `window_count_bounded`,
`window_quantity_bounded`, `dwell_refuses_inside`, `dwell_admits_after` and `refusal_moves_nothing`;
`ToyStagingOracleTests` runs the extraction beside production along traces over a grid. The staging
theorems do not move: production composes the decision into the policy arrow they quantify over.

**The clock and the counters follow D39.** The host clock is `DurableServices.Clock`, read ONCE per
invocation at the first windowed decision through the one journal wrapper, under `ReadClock` at its
ordinal, so a replay is served the reading the recorded run took and never consults the live clock
for that invocation. Each decision is then journaled under `Limit` with the capability as its
subject — the counter an admission leaves as the completed value, a refusal's own token as a
`Refused` record — so a replay reproduces every decision from the journal and recomputes none, and a
host reads admissions and refusals off the journal. The counters are read off the ENTRY store under
`<reserved prefix>limit/<capability>`, tallied through the invocation, and written back onto the
outcome's store after the run — committed or not, because an admission the gate let through is spent
whatever the handler did with it afterwards, and a window that forgot an admission on rollback would
be breached by failing. The session adopts the arm's store on rollback already, so the write-back
needs no session change.

**The refusal names the declaration.** `admissions-over-window:<count>/<window>`,
`quantity-over-window:<argument>:<quantity>/<window>`, `within-dwell:<window>`,
`limit-unjudgeable:<no-clock | no-store | window-not-positive | clock-malformed>` — never the reading,
never the counter, never the value. A served refusal is reported with the recorded token whole.

**Version.** Rides the `0.12.0` draft, which is already breaking: `ServerEffectRegistry` and
`DurableServices` gain a field (FS0764 for a full literal), `ServerConstraintClause` and
`ServerConstraintDefect` gain cases (an exhaustive `match` breaks), and the demanded document moves
to version 12 (`STABILITY.md` says what a consumer pays).

**What this does not do, stated.** It does not SLIDE a window: a fixed window is what a counter can
hold and a microcontroller can keep, and a sliding one is a different declaration. It does not count
PERFORMED effects: an admission is counted when the gate admits, so a plan that halts later has still
spent it — conservative by choice, and the opposite choice is the hole the write-back-on-rollback
closes. The trace-level statement — "in every window of the whole timed trace, at most N" — is not a
theorem here: the counter-level invariants are, and `proofs.json` keeps the trace-level Σ on the
not-claimed rung with that reason. A second declaration of one kind on one capability replaces the
first, on `constrain`'s and the throttle's terms.

## D53 — The invocation's `endpoint` and `nodeId` are held non-empty by the SAME check the handler decoder uses, which moves down to `ProgramWire`; an empty one is refused on `missing-member`; the corpus vectors wait on the specification's `phase-2213` branch (2026-10-24)

**2026-10-24. Phase 2436** (the first of the three disagreements D51 reported rather than guessed at).
`PROGRAM_WIRE.md` §8.3 gives the invocation document's `endpoint` and `nodeId` the type "string,
non-empty". `ProgramWire.decodeInvocation` read both with `requireString`, so an invocation naming no
entry point, or no originating node, decoded. This host accepted documents the specification it
certifies against calls malformed.

**Premises checked against the tree first.** (1) *The invocation decoder checks neither member.* True:
both went through `requireString` and nothing else. (2) *D51's helper sits one tier above this decoder.*
True: `HandlerWire.requireNonEmpty` was private to `Fuaran.Program.Server`, and `Fuaran.Program.Bounded`,
where the invocation decoder lives, is the tier `Server` depends on. (3) *Only this repository certifies
the toy subject, so toy vectors are safe on the specification's main.* No longer true, and also beside
the point: a second host now certifies the toy subject, and the invocation is a vocabulary-free
document, which every host runs at whichever subject it certifies. There is no toy copy to make.

**Decided: one check, one tier down.** `ProgramWire.requireNonEmpty` is the helper D51 wrote, moved
beside `requireString` and made public; `HandlerWire` deletes its private copy and calls it, and
`decodeInvocation` calls it for both members. The class (`missing-member`, the class an absent member
is refused on) and the detail (`member '<name>' is empty`) are D51's exactly, so every handler refusal
is unchanged and the two decoders cannot drift. §8.3 names no class for an empty member; the one the
handler document's §5.1 uses is the reading that keeps the specification's one rule one rule.

**Decided: the encoder does not refuse.** As in D51: an empty member in a typed `InvocationRecord` is a
construction the host made. The encoder writes it as it is, and the decoder refuses what it wrote.

**The rest of the file.** Section 8 marks only these two members, and the key, non-empty; the key was
already refused present-and-empty on its own class. The logic-tree reference's `ref` (§9.2) is already
refused empty, with its own detail and a length cap, so it keeps its own check.

**Where the vectors go.** `invocation/reject-empty-endpoint` and `invocation/reject-empty-node-id`, each
refused as `missing-member`. Run against a specification checkout carrying them, this repository's
suite and the Rust toy-subject host's both stay green; the downstream host certifying the referenced
subject accepts the empty endpoint, because its released codec predates this rule. A vector reaches
the specification's main only when every host that runs it stays green, so both ride the `phase-2213`
branch beside D51's referenced-subject counterparts, for the same raise.

**Why the class is the draft's.** One public member is added and documents no conformant encoder writes
stop decoding: the narrowed decode the `0.12.0` draft already carries. It rides that draft.

**Not done here.** `HostCall`'s `into` and an outcome notification's `channel` stay as D51 left them:
the schemas mark them non-empty and the text does not, and that is the specification's question to
settle, not this decoder's.

Files reviewed for the tidy: `ProgramWire.fs`, `HandlerWire.fs`, the test project, `DECISIONS.md` and
`STABILITY.md`. Removed: `HandlerWire`'s private `requireNonEmpty`, replaced by the one in
`ProgramWire`. Considered and kept: the reference decoder's empty-`ref` check (its own detail and a
length cap), and the control journal's own `requireNonEmpty` in `Journal.fs`, which refuses on
`empty-name`, a different class, for a document the specification does not define.

## D54 — A leaf DECLARES the named quantities it spends, typed by the Core unit algebra; the budget prices each with D35's rules and no step, saturating; the demanded document carries the worst case per (name, unit) at version 13; a host's ceiling in the same unit refuses an over-ceiling program before the first stage, and converts nothing (2026-10-24)

**Context.** `Budget.actionCascadeCost` prices one quantity — the STEP — and the G2 gate refuses on it
(Phase 1716, 2018). A device spends heater-minutes, a server spends money or egress bytes, and the
`device-langsec` target wants the same statement about those: the worst case priced from the tree
before anything runs, checked against an envelope the device holds (the plan's G4). D52 bounds a
quantity over TIME at the gate, admission by admission; nothing priced a program's worst case of a
quantity STATICALLY, so a program that would spend 135 heater-minutes in one run was admitted and then
stopped by the window after it had started. `Fuaran.Core.Unit` (fuaran-core Phase 426) is the shipped
dimension algebra, and it was pinned nowhere in this repository.

**Premises checked against the tree first.** The shard's `tests/Fuaran.Program.Bounded.Tests/` does
not exist — fuaran#2012 folded every suite into `Fuaran.Program.Tests`, the one runner `run.ps1`
enumerates — so the tests land there (Phase 401's class, reported rather than worked around, as D52
did). The shard's conditional owner, the program wire specification, does not carry the demanded
document (it is the UI tier's corpus, copied in-repo at `conformance/`), so no specification text
moves and the shared specification checkout is untouched. The demanded version was 12 (D52), so the
member moves it to 13. No `LeafDeclaration` is constructed anywhere in this repository's `src/` — the
UI adapter that did left with fuaran#2012 — so the declaration gains a member at one site and the toy
witness is the first declarer. `Fuaran.Core.Unit` 0.40.2 is served by nuget.org (`tools/check-pins.ps1`
asked), the release the other Core pins sit at.

**The choice — declare at the leaf, price with the walk, carry in the document, refuse at the gate.**

- **The declaration is the witness's.** `LeafDeclaration` gains `Quantities: QuantityDeclaration list`
  — `Name`, `Unit: UnitOfMeasure`, `Amount: int`. The amount is the leaf's WORST CASE, already read:
  the witness's `View` has the leaf's arguments in hand when it declares, so a literal argument is the
  amount and a parameter is the top of its range, decided by the witness. The core takes it as
  declared, exactly as it takes `View`'s shape and `EffectKinds`; nothing proves a witness read its
  arguments honestly, and the fold theorem's posture on `View` is the precedent. A negative amount is
  priced as nothing — a quantity a leaf gives back is not a cost and must not buy down its neighbours.
- **The price is the cascade's walk without the step.** `Budget.quantityCost witness name unit action`:
  a sequence sums, a selection is its DEARER arm, a repeat is its body times the TOP of its bound, an
  `Each` is its lowered elements summed (a stored one its body at the ceiling), a leaf is what it
  declares under the pair, and the assignment, call and guard spend nothing — D35's rules, saturating,
  through the witness's view. No step anywhere: a step is `actionCascadeCost`'s quantity and this is
  another. One (name, unit) per walk; `Budget.declaredQuantities` lists the pairs an action's leaves
  declare. The two prices are ONE model in `proofs/Budget.fst`: `act`'s leaf gains an `amount`, the
  cascade cost ignores it, `quantity_cost` reads it, and one translation of a tree serves both
  differentials at the toy witness.
- **The document carries the worst case per (name, unit), and a tree's is its dearest handler's.**
  `DemandedProjection.Quantities: QuantityDemand list` — `Name`, `Unit`, `WorstCase` — at version 13,
  the unit written as `Unit.render` and read back through `Unit.parse` (a text the algebra refuses is
  the wrong TYPE for the member). `ofTree` takes the MAX over a tree's handler actions, because one
  event reaches one handler and it knows that; `union` and `normalise` SUM the same pair, because what
  is joined either runs together (a handler's stages, `ServerDemanded.ofHandler`) or is a caller's
  alternatives, and a sum is a bound either way. So the figure is EXACT for a program that is one
  action or one handler — the device's case — and a bound for a tree of alternatives joined with a
  server tier. The signed envelope carries it as it carries every member; drift reports a quantity in
  EXCESS when the recomputed worst case is dearer than the signed one.
- **The host declares a ceiling per quantity, and the gate refuses on the document alone.**
  `HostCoverage.QuantityCeilings`, `withQuantityCeilings`; `Demanded.checkProjection` answers
  `QuantityOverCeiling(name, unit, worstCase, ceiling)` when the worst case exceeds the ceiling of the
  same name AND unit, and `QuantityUnitMismatch(name, demanded, declared)` when the host's unit is not
  the program's: the gate CONVERTS NOTHING — `h` against `min` is reported, never scaled — because a
  bound a host wrote that silently bound something else is the misreading the document exists to
  prevent. A quantity under no ceiling is unconstrained (a bound nobody declared is not an empty one,
  the policy clauses' posture) and a ceiling nobody spends against is silent. `ServerSession.initStrict`
  and every strict construction path already consult `checkProjection` before building a session, so
  the refusal is before the first stage with no new call site.

**What is proved (`proofs/Budget.fst`, Phase 1716 extended).** `quantity_saturates_exact` — the
figure is the exact worst case clipped at the bound; `quantity_monotone` — a tree whose leaves declare
more never prices cheaper (`sat_monotone` carried to the quantity, the extension the shard asked
for); the per-shape laws again, over the whole ceiling since a selection spends nothing of its own;
`quantity_gate_exact` — under a ceiling below the bound the gate admits exactly the programs whose
leaves can spend at most the ceiling and refuses the rest with the figure, deciding on a `Tot` function
of the action alone, which is what "before the first stage" IS in the model; and `worked_example` —
the acceptance's 30 + 3 × 20 + max(45, 0) = 135, refused at 120 with 135 and admitted at 135, as a
proved instance. `ToyBudgetOracleTests` runs the extraction beside `Budget.quantityCost` over the
flow corpus, a saturating corpus and the worked example, with a cheaper-arm go-red.

**Version.** Rides the `0.12.0` draft, which is already breaking: `LeafDeclaration`,
`DemandedProjection` and `HostCoverage` gain a field (FS0764 for a full literal — `LeafDeclaration.none`,
`Demanded.empty` and `HostCoverage.nothing` carry the defaults), `CoverageFinding` gains two cases, the
demanded document moves to version 13, and `Fuaran.Core.Unit` 0.40.2 joins the pins (`STABILITY.md`
says what a consumer pays).

**What this does not do, stated.** It does not price a SERVER EFFECT stage's quantity: a handler's
effect stages carry arguments computed at plan time, not declared by a witness, so the static worst
case of money or egress through them is a registry declaration (a capability's argument as a quantity,
on `QuantityPerWindow`'s reading of an argument) that `ServerDemanded.ofEffect` would price — a
deliberate successor, not a residue, because it needs the registry's declaration vocabulary to grow
and the server-tier walk to read it, and the dispatch-axis path here is complete without it. It does
not CONVERT between compatible units: a ceiling applies in the unit the program declared, and the
algebra's `conversionFactor` stays unused at the gate until a host asks for it. It does not price a
quantity per NODE of the tree: a node's render cost is the step budget's `treeCost`, and a quantity is
spent by actions.

## D55 — Argument policy gains a floor and an opt-in presence clause as two clauses of its OWN vocabulary, not Core's decode shapes: `AtLeast(argument, limit)` on `AtMost`'s reading, and `Required(argument)`, the one clause not vacuous over an absent argument, refused as `argument-required:<argument>`; the demanded document carries both at version 14 (2026-10-24)

**Context.** The argument policy had a ceiling on a number (`AtMost`, Phase 1982) and no floor — D25
deferred one because nothing needed it — and every clause reads an argument the effect does not name
as vacuously satisfied (Phase 1975), by design: an allow-list bounds what an effect reaches under a
name, and an effect naming nothing there reaches nothing there. The `device-langsec` target's first
consumer, Fuaran-Micro (Phase 2264), needs both: a device must not read "no duration given" as "no
limit", and a duration of zero minutes is as wrong as one of ten thousand.

**Premises checked against the tree first.** The shard's `tests/Fuaran.Program.Server.Tests/` does
not exist (fuaran#2012 folded the server suites into `Fuaran.Program.Tests`), so the tests land there,
as Phases 2260 and 2261 reported. The demanded document was at version 13 (D54). The specification
(`PROGRAM_WIRE.md`) enumerates no policy clause and no refusal token of the argument policy, so no
specification text moves. Core is pinned at 0.40.2, and `Fuaran.Program` references `Fuaran.Core.Wire`
only.

**The decision this phase was asked to take first — reuse Core's decode-shape vocabulary, or grow the
policy's own? Grow the policy's own, and keep it Core-shaped.** Core's shipped surface has two
candidates. `Decoder.intRange lo hi` and `Decoder.closed known` (`Fuaran.Core.Wire`) decode ONE JSON
value of a document under construction: a member is a member, absence is `MissingField` (or `Ok None`
under `optField`), and the result is a decoded value or a `DecodeError`. `ValueSpace.IntRange(lo, hi)`
with `Space.validate` (`Fuaran.Core.Function`) is a hole's value space at the invocation seam. Neither
is the argument policy's question, for four reasons, each of which would have to be paid to reuse it:

1. **The policy does not decode a document; it judges what an effect REACHES.** `arguments` flattens
   five effect arms into `(argument, value)` pairs — a query's sources, an op's declared reach and
   destination class, a finding's tokens, a host call's top-level members — and one argument may
   occur many times (three `source` pairs, a `path` per op). Every value must satisfy the clause.
   `intRange` reads one member of one object; the gate would have to re-wrap each pair as a `JInt`
   to call it, and the multiplicity and the vacuous reading would still live here.
2. **The integer reading differs, and the difference is a protection.** D25's R2 admits only the
   canonical decimal spelling, because a second spelling of one number passes a bound under one
   reading and reaches the performer under another. `Space.readInt` reads `05` as five, by its own
   documented rule; reusing it would re-open exactly the hole R2 closed.
3. **The closure of the clause set is the point** (`ServerConstraintClause`'s header): the demanded
   document carries the host's declaration to a deployer as data, under one discriminator per clause.
   Reusing `ValueSpace` would put a second, wider vocabulary (`FloatRange`, `StringLen`, `Enum`,
   `SlotTree`) on that wire, none of which the gate judges, and move `atMost`'s wire shape — a
   breaking change to a released clause in exchange for nothing a deployer reads differently.
4. **It would add a dependency for one constructor.** `Fuaran.Core.Function` is referenced nowhere in
   this repository; a package pin for the shape of two integers is the opposite of the long-term
   doctrine's "reuse an existing seam", because the existing seam here is the policy's own
   `integerOf` and its `AtMost` arm.

**Closed objects** (`Decoder.closed`) answer a different question again — "refuse a member nobody
declared" — which the policy can already say per argument with `AllowList`, and which the shard does
not ask for. It is not added. What IS taken from Core is the SHAPE: `AtLeast` and `AtMost` on one
argument are `intRange`, both ends inclusive; `Required` is `field` where every other clause is
`optField`. A host that knows Core's vocabulary reads the policy's without a glossary.

**The choice.** Two `ServerConstraintClause` cases, appended so `clauseOrder` extends rather than
renumbers:

- **`AtLeast(argument, limit)`** — every value under the argument must read as a canonical integer no
  less than `limit`. `AtMost`'s reading exactly: a non-integer is refused rather than ignored, the
  refusal is `OffList argument` (`argument-not-allowed:<argument>`), naming the argument the host
  declared and never the value, and the clause is vacuously true where the effect names nothing under
  the argument. The two integer bounds now share one reading, `everyInteger`, so they cannot drift.
- **`Required(argument)`** — the effect must name at least one value under the argument. It decides
  PRESENCE and nothing else, so it composes: `Required(minutes)` beside `AtLeast(minutes, 1)` refuses
  no `minutes` under its own token and `0` under the floor's. Its refusal is a new
  `ServerConstraintDefect.Missing argument`, rendered `argument-required:<argument>` — a token of its
  own rather than `OffList`'s, because "no value was given" and "the value given is not admitted"
  are different remedies for a program's author, and neither names a value. "Present" is the
  policy's own reading of an argument: a host call's top-level string or integer member, never a
  nested value or a boolean, so a `Required` over a nested member is refused as absent — the
  conservative side, on the scope the policy module's header already states for every other clause.

The default does not move: every clause other than `Required` keeps the allow-list's vacuous reading,
and a host that declares no `Required` sees no behaviour change.

**No stated law of the gate moves.** `proofs/EffectGate.fst` takes the argument policy as an
arbitrary function (`r_policy`), and its staging theorems — `gate_before_perform`,
`gate_refusal_halts_run`, `policy_sufficient` — hold for every policy. The two clauses are stateless,
so the `decide` section Phase 2260 added (the windowed clauses, the only clauses the model states one
by one) is untouched. No model is written first under D14, because there is no model this changes;
`proofs.json` claims nothing new.

**Version.** Breaking, and so not on the released `0.12.0`: `ServerConstraintClause` and
`ServerConstraintDefect` gain cases (an exhaustive `match` breaks), and the demanded document moves to
version 14 on version 12's argument — a discriminator selects a shape, so a reader pinned to version
13 refuses either clause at the clause. A document for a host declaring neither differs from its
version-13 bytes in the version alone; the in-repo demanded corpus is bumped in place, as Phases 2195,
2260 and 2261 bumped it (its `previous-version` vector now carries 13, the version immediately before,
as its description says; it had been left at 11).

**What this does not do, stated.** It adds no floor or presence clause on any shape but an integer
argument and a named argument: a string length, a real number and a nested member stay out of the
vocabulary, by the closure argument above, until a consumer needs one. It does not extend the demanded
corpus's `declared-argument-policy` vector with the two discriminators: that corpus is the UI tier's
emitter's output and is regenerated there (it does not carry Phase 2260's windowed clauses either);
the round trip of both is pinned here by `ArgumentFloorTests`.

## D56 — A constrained host claims conformance under a NAMED profile: `canonical-bytes` and `integer-only` are opt-in narrowings with vectors of their own, enumerated apart from the base corpus; the syntax layer reads first; tighter limits are deployment policy, never a profile; this reference certifies both in a profile-scoped test leg and publishes no profile reader (2026-10-24)

**Context.** The specification's §2.3 obliges a decoder to accept any member order, and §2.8 lets a
number carry a fraction. A recognizer that accepts only canonical bytes, or a device without floating
point, therefore had no codec claim it could make, although each is the shape a microcontroller host
wants: one forward pass checks order instead of sorting, and the hash of the bytes received is the hash
of the document, so a signature over it needs no re-encoding. The `device-langsec` target needs such a
host to make an honest claim that can be checked.

**Premises checked against the tree first.** The shard asked for "the existing accept-any-order
vectors" to be marked outside `canonical-bytes`. There are none, and the absence is structural: every
round-trip vector must re-encode to itself, so it is canonical by construction, and every base reject
vector whose bytes are not canonical (the repeated members, and `1e999`, the corpus's one fraction or
exponent token) is refused by the syntax layer before a profile reads anything. So no vector pins
§2.3's acceptance of out-of-order members at all; a base reader that refused them would pass the whole
corpus. That is recorded as open in the specification's §11.2 rather than "fixed" here, because pinning
it needs a vector kind no certifying host reads today. The profiles' `outside` lists are therefore
empty, and are kept anyway, recomputed by the specification's manifest check and by this leg, so the
first base vector that ever carries a float, or pins a non-canonical acceptance, turns both red until
it is listed. Also checked: the .NET reference has no profile-aware reader; Core reads an integer token
past Int32 as `JFloat`, so `integer-only` cannot be decided on the parsed value and is decided on the
token; and the pinned float layout writes `1E+21`, not `1e+21`, which the leg found when the first draft
of the exponent vector carried the second spelling.

**The decisions.**

1. **A profile is opt-in and narrows only.** A claim naming no profile is the base claim, and every
   vector, scenario and rule reads exactly as it did. That is enforced by where the vectors live: a
   top-level `profileVectors` array beside a `profiles` object, never `vectors`, so no host that claims
   nothing meets one. Every existing harness, this repository's toy suite, the UI tier's referenced
   suite and the Rust core's, reads `vectors` by subject and is untouched.
2. **A profile vector is a document the BASE reader accepts**, carrying its own profile's defect and no
   other, at the toy subject. Accepted by the base reader is what makes it a test of the profile rather
   than a base refusal filed under another name; one defect is what keeps the class determined for a
   host claiming both. Toy only, as the driver's binding asks: the referenced subject's hosts certify
   against the tree wire's vocabulary and move in their own change-sets.
3. **The order of reading is fixed: the syntax layer and the no-null rule first, then the profiles,
   then everything else.** A forward recognizer may stop building at a profile defect, but reports its
   class only once the text is known well-formed, so a malformed document is malformed to every host.
   A key equal to its predecessor is a repeated member, never an order defect. The alternative,
   "either class where both apply", was weighed and rejected: it would make the `outside` lists
   depend on which defect a host happened to meet first, and a list that cannot be computed is not a
   falsifier.
4. **Tighter limits are deployment policy, never a profile**, on the tree wire's section 21.2 rule 6:
   declared beside the claim, refused `limit-exceeded`, never called non-conformant, and pinned by no
   vector because no value suits every device. An adoption entry records them in `declaredLimits`, and
   its claimed profiles in `profiles`; Phase 2267's adoption record is extended, not duplicated.
5. **This reference certifies both profiles in a profile-scoped leg, and publishes no profile
   reader.** The leg (`ToyWireConformanceTests.profileTests`) composes the profile reader over the
   published strict reader (`ProgramWire.parseDocument`) and canonical encoder, in decision 3's order.
   It asserts every profile vector is accepted by the base reader and refused under its profile for its
   class, accepted under the other profile alone, that every base vector of the toy run reads under both
   profiles exactly as under none, that each `outside` list equals the set it computes, and that a
   vector rid of its defect turns it red. No published surface moves, so `STABILITY.md` and the version
   do not. A published profile reader waits for a consumer that runs one: the constrained hosts this
   serves are other implementations, for which this reference is the oracle, and a .NET host that
   wanted to refuse non-canonical bytes in production would be the first reason to publish it.

**What this does not do, stated.** It specifies no third profile, and no profile over the scenario
families: a profile narrows what a CODEC accepts. It carries no profile vector at the referenced
subject or for the two vocabulary-free documents. And it pins no vector for §2.3's acceptance of any
member order, for the reason given above, which the specification records as open.

## D57 — A typed read hashes its content only when a second read could use the memo: the decode memo is slotted by codec name and subject, a slot's first read holds its content unhashed, an equal re-read is served by an ordinal comparison, and SHA-256 keys appear only once a slot's content moves; amends D41's cost, not its correctness rule (2026-10-25)

**Context.** D41 memoises each typed read's DECODE for the run, keyed by the codec's name and a SHA-256
over the content read, and computed that hash on EVERY read, before it could know whether any later
read would look the key up. Most subjects are read once per run, so on the common path the hash was
pure cost. A consumer migrating its read-only commands onto `Reads` measured it on its own 21 MB store:
a migrated read ran 7.6% slower than the code it replaced (4,726 → 5,085 ms, median of 9) with
byte-identical output (fuaran#2461).

**Premises checked against the tree first.** (1) The cost is the hash and nothing else in `Read`: this
repository's bench (`tests/Fuaran.Program.Bench`, a 21.0 MB document of 490,957 records, median of 9,
Release) measured the codec's decode alone at 826 ms, a SHA-256 over the content alone at 188 ms, and a
single `Reads.Read` at 991 ms: the read's overhead over its decode, 165 ms, is the hash. (2) The shard
named a `Fuaran.Program.Server.Tests` project and a `Fuaran.Program.Bench` to extend; both left this
repository with the UI adapters (fuaran#2012, D32). The tests extend the typed-read suite where it
lives (`Fuaran.Program.Tests/TypedReadTests.fs`) and the bench is a new project over the toy witness.

**Decision.**

1. **The memo is slotted by (codec name, subject).** A slot's FIRST read decodes and holds the content
   it read, unhashed. A single read therefore hashes nothing.
2. **A later read of the slot whose content is ordinally EQUAL to the held content is served the held
   decode, without a hash.** The comparison is over the content, never a reference and never metadata;
   it costs one pass over the bytes, and stops at the first difference.
3. **The first read whose content differs promotes the slot**: both contents are hashed once, the
   slot's decodes are keyed by those hashes, and the held content is released. From then on each read
   of the slot hashes its own content and is served a decode only under an equal hash — D41's key,
   now paid only where a content has moved and an earlier decode may still apply. A run that reads A,
   then B, then A again still decodes twice.
4. **D41's correctness rule is unchanged, and its proof restated** on `Reads`: a decode is served to a
   read only when it was produced by the same-named codec from an ordinally equal content, or from a
   content of equal SHA-256 (the collision resistance D41 relied on); a codec is a pure function of
   its content, so serving is indistinguishable from decoding. A same-length rewrite inside one tick of
   a coarse clock decodes fresh. Each read is still its own journaled answer recording the content, and
   a resumed run decodes the recorded content (D39).
5. **The hash count is internal evidence** (`Reads.ContentHashes`, visible to the test suite and to no
   host), so the public surface does not move: the rendered surface of `Fuaran.Program.Server` is
   identical to `v0.13.0`'s, and the version advances to the patch `0.13.1`.

**Measured** (the same bench, before → after, median of 9): a single read 991 → 780–843 ms across two
runs, the decode alone being 818–848 ms in the same runs, so the hash is gone within the decode's own
noise; a second read of unchanged content, given a distinct string with the same characters, 187 →
1.3 ms; a second read of MOVED same-length content 990 → 1,138 ms, because the promotion hashes the
held content as well as the new one. That is the same two hashes over the run that D41 paid, moved to
the read that can use them.

**Rejected.** *Hashing on the second read only* (the shard's sketch), comparing hashes of both reads:
it costs two hashes where an equal re-read needs none, and an ordinal comparison is exact where a hash
is collision-resistant. *Keeping every distinct content and comparing ordinally* instead of promoting
to hashes: it holds every distinct content of a moving subject for the run. *Keeping D41's
cross-subject sharing*: two subjects with equal content shared one decode under D41, and finding that
equality without a hash means comparing against every slot; the slot keying is the shard's and the
cost of the edge is one decode per subject, observable only through `Decodes`.

**The journalled clock read (D52), measured.** A durable invocation of one host call over the toy
witness, in-memory journal, Release, median of 9 batches of 2,000: 2.2 µs unlimited (3 journal
appends) and 6.7 µs under a per-window limit (7 appends) — the clock read and one windowed decision
together cost Program 4.5 µs and four appends, two of them the clock read's `Attempted` and
`Completed`. Nothing in that is avoidable without changing what the journal records: the `Attempted`
record precedes every performer, the clock's included, so a death inside it reads as indeterminate
rather than never-attempted (the header's contract), and the reading is read once per invocation and
only at the first windowed decision. The ~150 ms per run the consumer attributed to the clock read is
therefore not Program's in-process cost; it is consistent with what that host's own journal pays to
make two appends durable, which is the host's to measure and to batch.

## D58 — A server effect's quantities are the REGISTRY's, declared per capability as one performance's worst case; the server placement prices them per EVENT, each call priced as the stages of the handler it reaches; the model does not move, and F1 closes on the effect (2026-11-03)

**Context.** D54 put declared quantities on the WITNESS's leaf, so a compute stage's spend is priced
before the run and an effect stage's is not. D54's last paragraph named the successor: money and
egress are spent through effects, and a host's ceiling on them was silent. The device domain Phase
2264 composed on Program recorded the same gap as finding F1: declared quantities are priced only on action-axis
leaves (D54), while argument policy, time windows and receipts are decided only on server effects
(D17, D52, D24), so one device effect could have the static bound OR the gate, never both.

**Premises checked against the tree first.**

- A server effect has no per-effect registration. The registry (`ServerEffect.fs`) declares by
  CAPABILITY: `Gate`, `Constraints` and the `HostCall` performers. An effect stage reaches
  `ServerDemanded.ofStage` through `ofHandler`, then `ofStage`, then `ofEffect`, and that walk takes
  no registry. Only `ofTreeHandlersAndRegistry` and the two `…WithRegistry` signing calls do.
  `ServerSession.initStrict`, the strict path D54 relies on, called the registry-free walk.
- Nothing repeats an effect STAGE: a handler is a flat stage list. The repetition the acceptance means
  is a tree action's `Repeat` or `Each` over a `Call` to the handler's endpoint. `BoundedActions` runs
  the handler once per execution of the call (the answering arm), so a repeat of 50 over a call runs
  the handler 50 times in one event.
- That makes D54's server-side sum unsound, and not only for effects. `ofTreeAndHandlers` summed each
  reachable handler's compute-stage quantities ONCE beside the tree's, which is not a bound for a
  tree that calls a handler inside a repeat. D54 called the sum "a bound either way"; for a repeated
  call it is not.
- The server package may not match an `ActionView` (`CoreSourceGuardTests`), so the call-aware walk
  belongs in `Budget`, beside the walk it generalises.
- `Fuaran.Core.Unit` 0.40.2 admits no information unit: `By`, `kBy` and `bit` are `UnknownAtom`. Money
  has a minor unit (`c[USD]`). Egress is declared in the dimensionless unit `1`, under a name that
  says bytes. That carries the figure and the gate exactly; what it loses is conversion between byte
  multiples, which the gate never does anyway (D54). The missing atom is a Core finding, not this
  repository's to add.

**The choice.**

- **The declaration is the registry's, per capability.** `ServerEffectRegistry.Quantities`,
  `spends capability declarations` and `quantitiesFor`, in `QuantityDeclaration`'s shape, read as ONE
  performance's worst case. A negative amount prices as nothing, as D54's does. It is declared data
  beside `Constraints` for the reason D17 gives for the policy: a bound written down can be read
  back, carried in the document and signed. It enters the document wherever the policy does:
  `ofTreeHandlersAndRegistry`, `signWithRegistry`, `verifyWithRegistry`, and now `initStrict`, which
  takes the registry-aware document. A walk that takes no registry prices no effect stage, on the
  precedent of the constraints it also omits.
- **`ofStage` prices an effect stage.** It gets the capability's declared quantities as
  `QuantityDemand`s, so a handler's document sums its compute and effect stages by D54's merge.
- **The two-tier document prices per EVENT, through the calls.** `Budget.quantityCostThrough witness
  called name unit action` is D54's walk with one arm added: a `Call` is priced as the SEQUENCE of the
  called handler's stages (`CalledStage.Walked` for a compute stage, walked with its own calls inert,
  one hop; `CalledStage.Spent` for an effect stage's declared amount). A targeted call, which the fold
  refuses, and an endpoint with no handler spend nothing. `quantityCost` is the same walk with no
  handler behind any call, so there is one walk. `ServerDemanded` takes, per (name, unit) any leaf or
  reachable handler declares, the MAX over the tree's actions, because one event runs one action, as
  `Demanded.ofTree` already reads it. A repeat over a call multiplies the handler's whole spend, and
  two events price at the dearer rather than the sum. No new gate call site: `checkProjection`
  decides on the document, as D54 does.
- **The meaning of `quantities` does not move, so the document's version does not.** It is still the
  worst case per (name, unit) of what one interaction can spend. Effect stages now contribute to it
  and the server placement's figure is now a bound. The corpus
  (`conformance/demanded-effect-projection.json`) carries no quantity-bearing vector and needs none:
  an effect's quantity is encoded exactly as a leaf's.

**`proofs/Budget.fst` covers effect stages unchanged — decided, not assumed (D14).** The model prices
an `act`, and its laws (`quantity_saturates_exact`, `quantity_monotone`, the per-shape laws,
`quantity_gate_exact`) hold for every tree and every leaf amount. The new walk prices a call by
INLINING its handler: the priced event is the action with each call replaced by `AChain` of its
stages, a compute stage translated as itself (its calls `ALeaf 0`) and an effect stage as `ALeaf` of
its declared amount. That is an `act` the model already has, so no stated law moves and the model
needs no new constructor. A rejected alternative priced a call by the handler's own SATURATED figure.
That would need a composition law the model does not state: that clipping a handler before
multiplying it agrees with clipping the inlined event. The oracle host (`ToyBudgetOracleTests`) runs
the extraction beside `quantityCostThrough` over the inlining translation: repeats, choices, literal
and stored iterations and parameter bounds over calls, an inert nested call, a negative declaration,
an absent handler, a targeted call and a saturating repeat. Its go-red case, a price naming each
called handler once, is reported. The prover was not run, because nothing it checks changed.

**F1 — closed on the EFFECT.** The finding offered two closures: a quantity declared on the server effect, or
a leaf naming the capability it is gated under. This takes the first:

- The effect already reaches the one gate where argument policy (D17, D55), windows (D52), receipts
  (D24, D43) and undo are decided, so pricing it adds one declaration and no new path.
- The second closure would carry a capability on the dispatch axis into a gate the fold never
  consults. That is a new seam beside the one that exists, which reuse forbids without a third case.

`EffectQuantityTests` shows one device-shaped effect carrying all four protections. The effect is an
actuation as an op on `ApplyOps`, priced at 15 heater-minutes per performance, allow-listed to one
target and limited to one per window, with a receipting performer. Two actuations in one event are
refused under a 20-minute ceiling before the first stage, and one is admitted. At the gate, the first
admission is performed, journaled at its ordinal and receipted. A second inside the window is
refused and journaled at its ordinal. An off-list target is refused by the allow-list.

The allow-list refusal is a function of the plan and the declared clauses alone. So, on D52's
reading, only the invocation's completion is journaled for it, and a replay recomputes the same
refusal and performs nothing. Only what a clock or a counter decided is recorded at an ordinal.

The device domain's workaround is checked against this and still holds TODAY. Its actuations are
leaves, and it refuses the windowed clauses as `clause-out-of-reach` because no gate sees a leaf.
This phase gives the effect shape everything the leaf had (the priced quantity), so the route that
lifts that refusal is for the domain to carry an actuation as an effect (the shape it rejected
because it lost the quantity, now unpenalised) and price it with `spends`. That lifting is the
domain's own later phase, not this one.

**What this does not do, stated.**

- It does not price an effect's quantity from its ARGUMENTS. An argument-read amount needs the
  arguments in hand, and an effect's arguments are computed at plan time. The declared worst case,
  held to its bound by the argument policy's `AtMost` and `Required` (D55), is the static figure.
- It does not carry effect quantities in documents built without a registry (`ofTreeAndHandlers`,
  `Replay.ofTreeAndHandlers`, `Harvest`). Those take a query posture and not the registry, and they
  omit the declared policy for the same reason.
- It does not change the client tier, `Budget.quantityCost`'s answers, or the cascade cost: a call is
  still one step.

**Version.** `v0.13.1` is tagged, so the change advances to `0.14.0`: `ServerEffectRegistry` gains a
field (FS0764 for a full literal; `denyAll` carries the default), and the server placement's figure
moves for a tree that repeats a call. `STABILITY.md` says what a consumer pays.

## D59 — The argument-policy CHECK lives in `Fuaran.Program.Bounded` beside the clauses it decides, as `ArgumentPolicy.check limiter capability clauses arguments payloadBytes`; the refusal vocabulary and the windowed-limit shapes move with it; `.Server` reads an effect into the check's inputs, and keeps forwarding names through 0.14.0, removed in 0.15.0 (2026-11-03)

> **Note, 2026-12-05.** The forwarding names were not removed in 0.15.0: the deletion rode the untagged
> 0.19.0 draft, with `Handler.fs`'s one `describe` call moved to `ArgumentPolicy.describe`.

**Context.** The clause vocabulary, `ServerConstraintClause`, has lived in `Fuaran.Program.Bounded`
since D17, but the check that decides it lived in `Fuaran.Program.Server` as
`ServerArgumentPolicy.check`. The device domain Phase 2264 composed on Program recorded that as
finding F2: a witness that gates its own leaves by the argument policy decides them by calling the
server package's check, so it depends on the .NET server placement, and a constrained or browser
host of the same vocabulary would have to re-implement the check. Re-implementing it is the
divergence a shared witness exists to prevent.

**Premises checked against the tree first.**

- The callers of `ServerArgumentPolicy`, in `ServerEffect.fs`: the windowed counter codec reads
  `integerOf`. Inside the module, `check` reads `arguments`, `payloadBytes`, the private
  `checkClause` / `everyInteger` / `quantityOf`, `WindowedLimit.ofClauses` and the registry. In
  `Durable.fs`: `reachOfOp` and `DestinationArgument` (the facet plan), `integerOf` (the clock
  reading) and `describe` (a refusal journaled at its ordinal). Elsewhere in the package,
  `Handler.fs` calls `check` and `describe`, and `ServerDemanded.fs` reads `arguments`, `reachOfOp`,
  `refsOfSource` and `refsOfTransform`.
- What reads SERVER state, and so stays: `reachOfOp` (the state witness's `Reach`, `View` and
  `Substitute`), `arguments` and `payloadBytes` (the `ServerEffect` vocabulary and the stream
  encoder), `refsOfSource` / `refsOfTransform` (the query vocabulary) and the registry lookup. The
  windowed DECISION (`WindowCounter`, `WindowDecision`, `WindowedLimits.decide`) reads a clock and
  counters, so it stays too.
- What is a pure function of the clauses and of what the effect carries: the integer reading
  (`integerOf`), every stateless clause, the quantity sum, folding the clauses into a windowed limit
  (`WindowedLimit.ofClauses`), the ordering of stateless before windowed, and `describe`. That is
  what moves.
- `Demanded.fs` compiles before `ProgramWire.fs`, so the check cannot measure a payload's canonical
  bytes itself. It is GIVEN them, as it is given the arguments.

**The choice.**

- **`ArgumentPolicy` in `Fuaran.Program.Bounded`, beside `ServerConstraintClause`.** `check limiter
  capability clauses arguments payloadBytes` decides every stateless clause in declaration order,
  reports the first that refuses, then folds the windowed clauses and asks `limiter` once. It is
  the whole decision `ServerArgumentPolicy.check` made, with the effect-reading taken out:
  `arguments` is the effect's `(argument, value)` pairs and `payloadBytes` its canonical size.
  `integerOf`, `quantityOf` and `describe` are public beside it. `ofObject` is the host call's
  argument reading (top-level string and integer members, D25 and Phase 1982), the one reading every
  placement shares, so a leaf witness reads a call's arguments exactly as the server does.
- **The vocabulary moves with it**: `ServerConstraintDefect`, `WindowedLimit` (with `none` and
  `ofClauses`), `WindowedLimiter` and `WindowedLimiter.unjudgeable`. The check's result is a
  `ServerConstraintDefect`, so the type has to sit where the check does. The limiter is a PARAMETER
  rather than left out, because a check that skipped the windowed clauses would admit them, and a
  caller with no clock would then read a declared rate limit as no limit at all. A leaf witness with
  no clock passes `WindowedLimiter.unjudgeable` and is refused `limit-unjudgeable:no-clock`, which
  is what the server placement answers without a clock (D52).
- **`.Server` reads, then delegates.** `ServerArgumentPolicy.check ops registry effect` is
  `ArgumentPolicy.check registry.Limiter capability (constraintsFor capability registry) (arguments
  ops effect) (payloadBytes ops effect)`. Its signature does not move. Every refusal is byte-for-byte
  the token it was, because there is one `describe`.

**Forwarding: kept for 0.14.0, removed in 0.15.0.** `.Server` keeps `type ServerConstraintDefect`,
`type WindowedLimit` and `type WindowedLimiter` as abbreviations of the Bounded types. It keeps the
modules `WindowedLimit` (`none`, `ofClauses`) and `WindowedLimiter` (`unjudgeable`) and
`ServerArgumentPolicy.describe` as forwards. Each is the same type or the same function, not a
copy, so values cross between the spellings freely.

- **Why keep them.** A consumer outside this repository calls `ServerArgumentPolicy.describe` and
  matches `ServerConstraintDefect` cases through `Fuaran.Program.Server`, and it pins `0.14.0`: the
  draft slot this change rides. Dropping the names would force a call-site change at a version that
  does not announce it. The abbreviations keep source written against 0.13 compiling unchanged,
  union-case access through the old name included. One case does not survive: an UNANNOTATED
  `WindowedLimit` record literal in a file that opens only `Fuaran.Program.Server` no longer finds
  its field labels (FS0039), because an abbreviation does not bring a record's labels into scope.
  `{ WindowedLimit.none with … }`, a type annotation or `open Fuaran.Program.Bounded` restores it.
- **Why not `[<Obsolete>]`.** A consumer building with warnings as errors would fail on the
  attribute, which is the break the forwarding exists to avoid. The removal version is stated here,
  in `STABILITY.md`, on each forwarding name's doc comment and in the package README instead.
- **Why only one version.** Two spellings of one vocabulary is a standing invitation to read them as
  two. Nothing inside this repository depends on the forwarding names except `Handler.fs`'s one
  `describe` call: every other file that names a moved type opens `Fuaran.Program.Bounded`, so it
  reads the original once the forward is gone. So removing them in 0.15.0 is a deletion plus that
  one call, and the compiler names every consumer site.
- **Binary compatibility is NOT kept.** The types now live in another assembly. An assembly
  compiled against 0.13.x and loaded beside 0.14.0 without recompilation fails to load them. That
  is why the change is breaking-class and rides the draft rather than a patch.

**What does not move.** Every refusal token and the order refusals are reported in. The integer
reading. The vacuous reading of an absent argument (D25), and `Required`'s exception to it (D55).
`ServerArgumentPolicy.check`'s signature, `arguments`, `payloadBytes`, `reachOfOp`, the three
argument-name constants and `refsOfSource` / `refsOfTransform`. The demanded document and its
version (14). The windowed decision (`WindowedLimits.decide`) and its journal. No theorem moves:
`proofs/EffectGate.fst` models the gate's decision and carries the argument policy as the
registry's `r_policy` arrow (D52), and the arrow's meaning is unchanged. `ServerArgumentPolicy.check`,
which the proofs cite, still exists and decides exactly as before. The prover was not run, because
nothing it checks changed.

**Tests.** `BoundedArgumentPolicyTests` opens only the substrate and `Fuaran.Program.Bounded`. It
reproduces every check-level case `AtMostTests` and `ArgumentFloorTests` assert through the server
placement against `ArgumentPolicy.check`: the integer spellings, the floor, the range, `Required`
and the two planning tokens. It adds the list clauses, the ceiling and its declaration order, the
label, the host-call reading, the windowed clauses through a supplied limiter, and an assertion that
the Bounded assembly references no other `Fuaran.Program` assembly. `ArgumentFloorTests` adds the
differential: over six clause sets and nine argument objects, the server's verdict and token equal
the Bounded check's. Weakening `AtMost` to a strict bound in the Bounded check made both the Bounded
suite and the server's `AtMost` suite fail, so the server decides through it rather than beside it.

**Version.** Rides the `0.14.0` draft (untagged and publicly unpinned, already breaking-class from
D58). `STABILITY.md` says what a consumer pays.

## D60 — A witness DECLARES how its refusals read: `ActionWitness.Refusals` is `Continues` (today's reading, the UI tier's) or `Halts`, under which EVERY refusal halts the fold as a guard does and the RUN settles to all or nothing — the entry store, no effect, the refusal its last diagnostic; the model states and proves it; the handler's atomicity (D8) meets a settled halt as it meets any halt, so the two readings cannot disagree for one program (2026-11-03)

**Context.** The first actuator domain composed on Program (Phase 2264) raised finding F3: a leaf's
`Refuse` records a diagnostic and the sequence continues, keeping what was emitted before it. That is
right for a UI, where an inert action is harmless. For an actuator it means a plan can hold a
performed prefix and a refused remainder, which is exactly the partial actuation an attacker wants.
That domain applied Program's handler reading at its own placement — a schedule performs nothing if
any leaf was refused or any guard halted — and recorded that the rule belongs in Program, where
every host reads it. Phase 2441 lifts it.

**Premises checked against the tree first.**

- Where a refusal arises. `BoundedActions.runFold` produces one at five sites: a write to a
  reserved key, a write whose source did not resolve, a write whose source errored, a call declaring
  a result target, and a leaf the witness refused. The scope defect at the fold's entry was already a
  halt. A guard that does not hold, a branch that cannot decide or whose exit assertion fails and a
  repeat over its bound halt through `halted` / `haltedAfter`; a composition keeps a halted member's
  prefix (`composed`), and the fold never rolls back — the handler does (D8).
- What the model says. `fold_total` stated that only a guard halts among non-composition steps;
  `may_halt` enumerated the three halting shapes; `fold_no_require_no_halt` and `ui_never_halts`
  stood on that enumeration. Every one of those statements would be false under a reading in which a
  refusal halts, unless the statement reads the declaration.
- Where the witness is constructed in this repository: once in `src` (the inverse program's witness
  in `runReversed`) and once in the tests (the toy). The UI adapters left the repository
  (fuaran#2012), so the UI tier's construction site is a consumer's. The opener's index said the
  test project was new; it is not.
- What the first consumer's placement rule reads: EVERY refusal the outcome's diagnostics carry, the
  fold's own as well as the leaf's, and every guard halt — not the leaf's refusal alone.

**The choice.**

- **The declaration is a member of `ActionWitness`, `Refusals: RefusalReading`, with two readings.**
  It sits where `Lower` and `LeafOutcome` sit because it says how `Lower`'s refusal reads. It is a
  record member rather than an optional parameter or a second entry point so that every witness SAYS
  which reading it takes: a witness that cannot be constructed without choosing cannot drift into the
  wrong reading silently, and the fold reads one declaration at every refusal rather than a flag
  threaded through call sites. The price is the breaking class — a full literal fails with FS0764 —
  which rides the `0.14.0` draft that already carries it. `Continues` is today's reading and the
  default a witness with no reason to declare otherwise names; a witness declaring it folds byte for
  byte as before the member existed (`continuing_run_is_fold`, and `GenericityTests` unchanged).
- **Under `Halts`, EVERY refusal halts, not only the leaf's.** The shard names the refused leaf; the
  decision covers the fold's own four as well, through one constructor (`refusal`) that every
  refusal site goes through. Two reasons. The consumer's rule reads every refusal, so a declaration
  covering only the leaf's would leave that per-placement wrapper standing for the fold's own
  refusals and for guard halts — the wrapper this phase exists to lift. And fail-closed is the
  actuator's posture: a tree writing a reserved key, or calling with a declared result target, is
  the untrusted-tree case the refusal exists for, and carrying on past it is the wrong default for a
  device.
- **The RUN settles, not the step.** `run` and `runTraced` (`settle`) return a halted outcome under
  `Halts` as the ENTRY store with NO effect, the diagnostics kept. The run is the unit an actuator
  dispatches, so it is the unit that is all or nothing. Inside a composition the fold keeps its
  prefix semantics under both readings — a sequence still carries the members that ran before the
  halt — which is what lets `sequence_homomorphism`, `each_is_lowering`, `repeat_is_unrolling`,
  `traced_agrees` and the rest stand unchanged over both readings, with only `fold_total` and
  `may_halt` reading the declaration. The store is restored as well as the effects dropped because
  "all or nothing" with the store kept would be all or something, and the entry state is what the
  handler restores on a halt (D8). The diagnostics are kept because the outcome must still say what
  happened; the trace of a traced run is kept because it says what ran, and a halted run is never
  reversed.
- **A guard halt and a flow halt settle the same way under `Halts`.** The atomicity unit is the run;
  a run that actuated twice and then met a guard that did not hold has performed the same partial
  plan as one that met a refusal. The consumer's rule read "no guard halted" beside "refused
  nothing" for that reason. Under `Continues` a guard halt keeps the prefix exactly as Phase 1967
  shipped it.
- **"The refusal names the leaf's position" is read through the acceptance: the outcome names the
  refused leaf.** A halted run's LAST diagnostic is the refusal that halted it
  (`halted_ends_with_refusal`, proved for every witness), by node and by the witness's description
  of the step, after the declines that ran before it; a traced run's trace holds exactly the members
  that ran, so the halting member's ordinal is the trace's length. No positional index is added to
  `BoundedOutcome`: it would be a second record widening at the same version, and the description and
  the trace already locate the step. A domain whose descriptions do not distinguish two leaves names
  the position in `Describe`.
- **The model carries the reading and the theorem (D14, written first).** `refusal_reading`,
  `w_refusals`, `refusal` and `settle` mirror the code member for member. `halting_run_all_or_nothing`
  is the atomicity theorem: under a witness declaring `Halts` and an arm whose answers refuse
  nothing (`arm_refuses_nothing`, the same shape as `arm_preserves_reserved`, discharged for the
  inert arm), a run either did not halt — then it is the fold's own outcome and met no refusal
  (`halting_unhalted_is_refusal_free`) — or it halted, and then its store is the entry store, its
  effects are empty and its last diagnostic is the refusal. `fold_total` gains the clause that a
  halted step is a guard or a step under `Halts`, and writes and emits nothing either way;
  `may_halt` reads the declaration; `fold_no_require_no_halt` takes `Continues` as a hypothesis, as
  it took the absence of flow shapes from Phase 1976; `ui_witness` declares `Continues`, which is
  what `ui_never_halts` now stands on beside its two shape lemmas. The prover checked the module,
  the extraction was regenerated, and the differential host runs the extraction beside the core at
  BOTH toy witnesses over the whole corpus.

**How this composes with the server placement's handler atomicity (D8), so the two readings cannot
disagree for one program.** A handler is a stage list whose compute stages run this fold; the
handler reads the outcome's `Halted` and, on a halt, discards the store, ops, patches, notifications
and effects in favour of the entry state. Under `Halts` the fold hands it a halted outcome that is
ALREADY the entry store with no effect, so the handler's rollback is idempotent over it: both say
"entry state, nothing performed", and the handler additionally discards the ops and patches of
earlier stages, which the fold never held. Under `Continues` a refusal is not a halt, the handler
sees none and commits with the diagnostic, exactly as today. The handler's halt reading IS the fold's
`Halted` flag, and settlement changes only the store and effects of an outcome the handler discards
anyway — so there is no program for which the fold reports a performed run and the handler a rolled
back one, or the reverse. What a halting witness changes at the handler is one thing: a refusal now
rolls the handler back where under `Continues` it would have committed, which is the rule the
actuator wanted and now gets from the core. At the placements that run no handlers — the browser
client, the driver, an actuator's own placement — the settled run is the atomicity unit itself,
which is where the lift lands. What settlement does NOT reach is D8's perform-phase residual: effects
are values the host performs after the run, and a performer that fails after a settled run has
nothing to perform; one that fails midway through a committed run's effects leaves the prefix D8
names, which is the host's boundary and not the fold's.

**Tests.** `HaltingRefusalTests` runs one program through the two toy witnesses that differ only in
the declaration: the shard's third-leaf case under both readings; the refused leaf's position read
off the trace; the fold's own four refusals halting under `Halts` and continuing under `Continues`;
a guard halt and two flow halts settling under `Halts` and keeping the prefix under `Continues`; a
fully admitted run identical under both; every refusal diagnosed and none halting under `Continues`
(the UI tier's reading); and the entry scope refusal settling alike. `ToyBoundedFoldOracleTests`
derives the model witness from whichever production witness it is handed and adds the halting
differential over the whole toy corpus, answered call included. Keeping the effects of a settled run
made four of the eight new cases and the halting differential fail, and made the prover refuse
`halting_run_all_or_nothing`; both were restored.

**Version.** Rides the `0.14.0` draft (untagged and publicly unpinned, breaking-class already from
D58 and D59). `STABILITY.md` says what a consumer pays; `docs/migrations/phase-2441.md` is the diff
per construction site. The actuator domain's adoption — naming the member, then retiring its own
refusal-and-halt check in favour of the fold's — is its own phase (Phase 2455), not this one.

## D61 — The durable tier ships a journal STORE: the `EffectJournal` a run writes, keyed by run, plus a `Close` that retires a COMPLETED run and refuses any other; a file store of one append-only file per run is Program's own; the interpreter never closes a run; the corpus certifies kill-and-resume as a separately enumerated family (2026-11-06)

**Context.** The durable interpreter (D12, D23, D39) resumes a run from its journal, but every
journal Program offered died with the process: `Journal.none` remembers nothing and
`Journal.inMemory` remembers until exit. So the tier's promise — a run killed after an effect resumes
and does not perform it again — held only inside one process, and a host that wanted it across a
restart wrote a store of its own beside Program, or bound an in-memory journal and lived without the
resume. Durability is the tier's charter and the property is the same for every program; the one
host-specific part is where the record lives. Phase 2589 makes the store Program's.

**Premises checked against the tree first.**

- The interpreter already takes its journal as an argument (`DurableServices.Journal`) and already
  does everything the shard asked of a resume: it reads the run's entries once at entry, serves each
  recorded host-call answer, op-stage receipt and entry read in ordinal order, and refuses on a
  changed capability or subject (`durable-replay-divergence`) or a changed entry read (D39). So
  `Replay.fs` — the session-level admission decision — and the interpreter's run loop needed no
  change; what was missing was storage that outlives the process, and the act of retiring it.
- `EffectJournal` is a public record. A `Close` member on it would break every full literal (FS0764)
  and advance the draft's class for a want that only a store has; a new record beside it does not.
- "A completed run's file is deleted" cannot mean the interpreter deletes it as the run returns. A
  completed invocation is REPLAYED, not skipped (the `InvocationStep` marker is an audit fact), so a
  host that dies between the run returning and its outcome being delivered re-runs it against the
  record and performs nothing — and would perform everything again had the record gone with the
  return. `Durable.findings` and `Durable.derivations` read the journal after the run, too.

**Decided.**

1. **`JournalStore` = `{ Journal: EffectJournal; Close: string -> Result<unit, string> }`.** Opening
   a run's journal is reading it by the run id every entry already carries; appending and reading
   are the journal's own functions, so the interpreter takes a store through
   `DurableServices.withStore` and nothing in it changes. A new port with an `Open` returning a
   per-run handle was considered and not taken: the existing seam is already keyed by run, and a
   second shape would need a second interpreter entry for no behaviour.
2. **Closing is the host's act, once it holds the outcome, and only a completed run closes.**
   `Close` refuses `journal-store-run-incomplete` while the run's journal holds no completion marker,
   and answers `Ok` for a run with no record, so a second close answers as the first. The
   interpreter never closes a run.
3. **The file store is Program's**: one append-only file per run under a directory the host names,
   named by the SHA-256 of the run id, one entry per line in `Journal.render`'s canonical form (a
   HOST document, on the control stream's terms). Each append is written through to the disk before
   it returns, because the `Attempted` record ahead of an effect is worth nothing in a buffer. A final
   line with no newline is an append a kill interrupted and was never acknowledged: a read ignores it
   and the next append cuts it off. Any other line that does not decode makes a read RAISE: reading
   past a lost record would re-run the effect it recorded. It claims `SurvivesRestart`, so the facets
   derive the restart-surviving reading for a run under it. The in-memory store is the same port.
4. **The corpus certifies it at the toy witness, enumerated apart.** `kill-and-resume-toy`
   (`PROGRAM_WIRE.md` §10.9) presumes a third obligation, `durable-journal`, so it lives in its own
   manifest arrays (`durableScenarioFamilies`, `durableScenarios`) under the kind `kill-resume`, as
   profile vectors live apart, and a host that declared no durable journal never meets it. Two
   scenarios: a run killed after its first call resumes in a fresh process and performs that call
   exactly once across both; a run whose program changed between the processes is refused by name.
   This repository runs each through a FRESH `JournalStore.file` over the dead run's directory, and a
   GO RED case resumes over a store that kept nothing and must be told apart.

**What this entry does not reach.** The demanded document does not declare a store: which store a
run binds is the host's deployment, and its effect on what the run guarantees already reaches the
placement declaration through the journal's restart claim. Two processes resuming one run at once is
the concurrency question the program wire leaves open (§11.2); the file store serialises appends
within a process only. A host's re-pointing from its own store to this one is that host's phase.

**Version.** Additive: rides the `0.14.0` draft (untagged, publicly unpinned) without moving its
class. `STABILITY.md` records it.

## D62 — A contract member of the program wire leaves draft only with TWO witness families: every corpus entry names the families it certifies under, a member's coverage is the union over the entries exercising it, a member with one family is PROPOSED, and `STABILITY.md` carries the derived record, checked at the gate; the first sweep finds four one-family members, all at the toy (2026-11-06)

**Context.** D30 made the toy a specification subject so Program certifies itself without the UI tier,
and D33 swept the tree neutral. Neither says how many witnesses a member needs before it is stable.
The balance between the domains Program serves held because each push was restated in the contract's
own vocabulary and certified over the toy: a habit, which a review can find and a gate cannot. Two is
Core's rule of three for its own substrate, relaxed for a specification whose witnesses are few: a member one domain asked for and only one domain runs is that domain's, not the
contract's. Phase 2590 makes the count a checked property of the manifest.

**Premises checked against the tree first.**

- "Each vector carries the witness family it certifies under" presumed a member the manifest lacked.
  What it had was `subject` (§10.7), which separates today's two witnesses for every document but the
  vocabulary-free ones, which a host of either subject runs as they stand. So one vector can certify
  under SEVERAL families, and the member is an array, `witnesses`, not a token.
- "Each member's entry in `STABILITY.md`" presumed per-member entries. The record is a per-version log
  and has none, so the record is a new derived table ahead of the version slots, not an edit to them.
- The shard does not say what a member is. The specification already names the units a host certifies
  and claims: the document kinds (§10.1), the obligations a scenario `requires` (§10.2, §10.6, §10.9)
  and the profiles (§10.8). Those are the members; each is read off the manifest directly.
- `run.ps1` cannot carry a new check stage from a phase landing (it is outside what such a landing may
  touch). The gate fails on drift through its test stage instead: the suite compiles the derivation
  the script loads and compares the committed record with the manifest's, so the record cannot drift
  from the vectors without the gate going red.

**Decided.**

1. **The corpus declares its witness families** (`witnessFamilies`: `toy`, `ui`) and every vector,
   profile vector, scenario and durable scenario names those it certifies under (`PROGRAM_WIRE.md`
   §10.10). The specification's manifest check holds every entry to the declared set and to what the
   entry already says about itself — its subject, a vocabulary-free document, a `-toy` scenario family —
   so a mislabelled entry is refused where it is written. No vector's bytes or digest moved.
2. **A member's witness families are DERIVED**, as the union of the `witnesses` of the entries
   exercising it, and a member with fewer than two is PROPOSED. The derivation is
   `tools/WitnessCoverage.fs`; `tools/witness-coverage.fsx` checks or rewrites `STABILITY.md`'s table
   from it, and `ToyWireConformanceTests.fs` compiles the same file, pins it on fabricated manifests,
   holds the committed table to the real manifest, and holds the vectors naming `toy` to exactly the
   vectors this suite runs. An entry naming no witnesses RAISES rather than counting as less coverage.
3. **PROPOSED is a mark, not a refusal.** A proposed member is specified and certifiable and a host may
   claim it. A release carrying one records it; it leaves PROPOSED when a second witness family's
   vectors exercise it, which is a corpus change, never an edit to the table.

**The sweep (2026-11-06).** Eleven members. Seven have both families: the six document kinds and the
`bounded-loop` obligation. Four have one, the toy, and none is the UI tier's alone:

| Member | Class | Where it came from |
|---|---|---|
| `handler-loop` | obligation | D30: the toy's scenario family recording a handler run, which the UI family never carried; the UI tier's server suite asserts handler outcomes in its own code, outside the corpus |
| `durable-journal` | obligation | D61: a host that needed the durable tier's resume to survive a restart; certified at the toy through the file store |
| `canonical-bytes` | profile | D56: a constrained host that reads in one forward pass and hashes the bytes it received |
| `integer-only` | profile | D56: a constrained host without floating point |

Each was restated in the contract's vocabulary and certified over the toy before it landed, which is
why none names its first host. What the sweep shows is the shape of the risk: every single-family member
is one the toy carries alone, so the second witness each needs is a domain other than the toy, and the
UI tier is the nearest.

**What this entry does not reach.** The members are the units a host claims. The arms of the effect
vocabularies (§5.1, §5.2) are not separate members: their coverage would be read out of the vectors'
bytes rather than the manifest's declarations, a different derivation for a finer question. The
release act's reading of the record — "a proposed member in a released minor is a finding" — belongs
to the release tooling, which reads this table; nothing here changes it.

**Version.** Additive and surface-free: rides the `0.14.0` draft (untagged, publicly unpinned) without
moving its class. `STABILITY.md` records it.

## D63 — A plan-phase ACT that is not a read is Program's: a `PlanActor` beside the `EntryReader`, journaled under its own capability `PlanAct` with the act's answer as the completed value, served on a resume and never performed again, refused as `durable-plan-act-diverged:<act>` where a resume would act differently; the three plan-phase recorders travel as one `PlanRecorders` through `Durable.runPlanning` (2026-11-07)

**Context.** D39 journals the plan's ENTRY READ: `Durable.runReading` hands the state witness an
`EntryReader` bound to the run, which journals each read at its ordinal under `ReadEntry` and serves it
to a resume. D41 types the read, and D47 adds the `Derive` recorder for derived views. A plan can also
ACT without reading. A gate wait peeks a queue and SLEEPS between peeks; on a resume a recomputed plan
would sleep again, so a wait that had already slept 110 minutes would sleep them a second time. And a
mutating verb merges a remote store in FIRST and then reads its entry state, which must see the merged
store; with no arm for the merge, a host ran it as a separate durable run ahead of the verb's own, so
no one invocation spanned the merge and the read that depends on it, and a resume could not tell
whether the merge ran. The first host's workaround routed the sleep through the entry reader under a
subject `pause` with a synthetic value: Program served it, but the journal said `ReadEntry` for
something that read nothing, and `durable-entry-read-diverged:pause` read as a moved world when the
cause was a changed act. That is machinery beside Program, which a domain is not to keep. Phase 2222.

**Premises checked against the tree first.**

- `Durable.runGuarded` journals the plan phase through its one wrapper `wrapAt` along five routes: the
  staged query (`RunQuery`, D34), a store-bound extent (`ReadExtent`, D36), the entry read
  (`ReadEntry`, D39), a finding (`Report`, D45) and a derivation (`Derive`, D47). Every one is a read
  or a record, and every one passes `IdempotencyFacet.Idempotent` as its declared facet. None performs
  a host act whose repetition costs anything. So the act had no arm and `ReadEntry` was the only route
  a host could reach: confirmed, and the phase is not reduced to documentation.
- A plan-phase act runs before every stage (§1 of `docs/server-handler-atomicity.md`: every op is
  performed after the plan completes), so it is OUTSIDE the staging and its rollback. Serving its
  record on a resume is therefore not an optimisation; it is the only thing standing between a resume
  and a second performance.
- `PerformerFacets` is a public record. Gaining a field breaks full-literal construction (FS0764); the
  `0.14.0` draft is already of class breaking (D58), so the field rides it without advancing it.

**Decided.**

1. **The arm is a `PlanActor` beside `EntryReader`, not an `EntryReader` taking a read-or-act kind.**
   `PlanActor = string -> (unit -> Result<JVal, string>) -> Result<JVal, string>`: handed the act's
   NAME (the journal subject, the host's own log-safe vocabulary) and the act, it answers what the act
   answered. It is the entry reader's shape on purpose, so a host moving its `pause` off the reader
   changes one call. A kind argument on `EntryReader` was rejected: it changes the type every reading
   host already holds, a breaking change to D39's surface that no reader gains from, and a reader whose
   kind could be "act" no longer says what it does.
2. **It is journaled under its own capability, `PlanAct`** (`PlanActor.Capability`, restated as
   `Durable.PlanActCapability`), so a trace and a divergence say "act". **Keeping acts under
   `ReadEntry` was rejected**: it is the inaccuracy this phase removes. The journal must distinguish
   what a plan did from what it read, because the journal is the trace a host derives an invocation's
   outcome from (D45).
3. **The completed value is the act's own answer**: whatever the host encodes, the empty object where
   the act has nothing to say. It is never a placeholder Program imposes. A served answer lets a plan
   branch on what its act reported (a merge's head, a wait's verdict) and see the same thing on a
   resume; an act with nothing to say pays one empty object.
4. **The divergence code is `durable-plan-act-diverged`, with the act named after the colon**
   (`DurableCode.planActDiverged`). It fires where the resumed plan would perform another act at the
   ordinal, and wherever either side of a divergence is an act: a read, a stage or another recorder
   where the record holds an act names the RECORDED act. Where an act and an entry read meet, the act
   is named, because an act skipped or swapped is the graver of the two divergences. The check runs
   before the act is performed, so a refused resume performs nothing new.
5. **An act's indeterminate window closes by a facet declared PER ACT.** A read is idempotent by its
   shape, so its window closes by re-reading; an act is not. `PerformerFacets.PlanActs` (with
   `declarePlanAct` / `planActFacet`, and `DurableServices.declaringPlanAct`) declares what repeating
   one act does, keyed by its name. An undeclared act reads as `NonIdempotent`, so a process that died
   inside it is refused `durable-indeterminate-step` until the host says repeating it is safe, or opts
   into `acceptingIndeterminateReplay`, which records the override as for any step. A wait, or a merge
   of what is already merged, declares itself `Idempotent`. Folding acts into the host-call `Declared`
   map under a prefixed key was rejected: that map's keys are registered performer names, and a prefix
   convention collides with the first host function named like an act.
6. **The three plan-phase recorders travel as one `PlanRecorders` record** (`Read`, `Derive`, `Act`;
   `PlanRecorders.live` outside a durable run), and `Durable.runPlanning` takes a witness built over
   it. The actor is the third recorder a witness is handed, which is the rule-of-three point for the
   bundle: one curried argument per recorder would make a witness that reads, derives and acts need a
   fourth `run*` entry, and the next recorder a fifth. `runReading` and `runDeriving` keep their
   signatures as views of the same run. Removing them would be a breaking act no consumer asks for, and
   neither is dead: both have hosts and tests.
7. **A non-durable placement performs every act every time it plans.** `PlanActor.live` journals
   nothing, and the direct interpreter never sees the actor at all. `Facets.fs` and
   `docs/server-handler-atomicity.md` state this beside the entry read, and a test pins it.
8. **No program-wire change.** A journal is a host store and not the wire (D43 §5). The journal port
   gains no case, only a capability value, exactly as D39 did. The static facet derivation is
   unchanged, because an act is performed inside the witness, out of sight of the stage list it
   derives from. The proof model's `decide`/`replay` (`proofs/Staging.fst`) is generic over the
   capability and the declared facet, so an act is an instance of the wrapper it already models, not a
   new transition.

**What it closes for the first host.** Once the plane's verb host adopts the arm it can delete its
`pause` subject routed through the entry reader, and run its fold-first prefix through the actor
inside the verb's own durable invocation instead of as a separately journalled run ahead of it.

**Version.** `PerformerFacets` gains a field (FS0764 on a full literal), and the server surface gains
`PlanActor`, `PlanRecorders`, `Durable.runPlanning`, `Durable.PlanActCapability`,
`DurableCode.PlanActDiverged` / `planActDiverged`, `PerformerFacets.declarePlanAct` / `planActFacet`
and `DurableServices.declaringPlanAct`. The `0.14.0` draft is untagged, publicly unpinned and already
of class breaking (D58), so this rides it without moving its class. `STABILITY.md` records it.

## D64 — The proof models do not yet ship as a release asset: the proof kit's asset builder in `fuaran-core` serves one producer, its own kit, so this repository does not fork it; the asset waits on the builder taking a second producer, and the downstream copies stay declared until then (2026-11-07)

**Context.** The UI adapter's two proof claims left this repository with the adapter (fuaran#2012), and
`fuaran-dotnet` re-checks them over byte COPIES of `BoundedFold.fst`, `Budget.fst`, this repository's
runtime floor `oracle/Prims.fs` and five extractions, kept honest by a copy sweep. `fuaran-core` retired
that shape for its own proof kit in fuaran-core#536 (its D206): the kit ships as ONE versioned release
asset, built reproducibly from a declared file list, its sha256 committed and checked by a test, attached
by a tag-only publish job that refuses a sha mismatch, and pinned by sha256 in the adopter, which opens
the models read-only from it. Phase 2383 asked for the same shape here — a `proofs-program-<version>`
asset — using the kit's builder and verifying caller rather than a second mechanism, and for the work to
stop and be raised in `fuaran-core` if the kit could not serve a second producer as shipped.

**Decided: it cannot, as shipped, and this repository does not fork it.** Read at `fuaran-core`'s
`origin/main` and at its released `v0.40.x` kit, `proofs/kit/build-kit-asset.ps1` hard-codes three
things that belong to the producer, not to the mechanism:

1. the archive's NAME, `proofs-kit-<version>.tar` — a second producer cannot emit `proofs-program-<version>.tar`;
2. the DECLARATION, `<proofs>/kit/asset.json` of kind `proofsKitAsset` — a second producer would have to
   file its own asset under the kit's name;
3. the COMMITTED sha, `copies.json`'s `proofsKit.sha256` at the repository root — the only place `-Check`
   reads and `-Update` writes.

Running it here would mean a `proofs/kit/asset.json` that declares this repository's models as "the
proofs kit", a `copies.json` whose only content is a `proofsKit` key this repository does not hold, and a
rename after every build: a fork of the mechanism in everything but the file, and one that breaks
silently the first time the builder's assumptions move. The verifying CALLER side needs nothing new: the
kit's engine already opens read-only models from any directory (`-ModelDirs`) and holds committed `.fs`
files byte-identical to an asset's (`-FloorDir`), so the gap is the builder alone.

**What the builder needs, stated so it can be filed without re-deriving it.** The asset's name prefix,
its declaration path and its committed-sha location become the declaration's, not the script's: e.g.
`-Manifest <file>` (default `<proofs>/kit/asset.json`), the manifest's own `asset` prefix (default
`proofs-kit`), and `-ShaFile <file>` / a JSON path (default `copies.json` `proofsKit.sha256`), with the
kit's own call unchanged byte-for-byte. A producer that does not adopt the kit also needs the builder
itself, which today travels only inside the kit asset; pinning the kit for its builder is a choice that
change should make explicitly.

**What this repository will then do (the shape, recorded now so it is not re-designed).**
`proofs/asset.json` declares `models/BoundedFold.fst`, `models/Budget.fst`, `oracle/Prims.fs` and the
five extractions `oracle/{BoundedFold,Budget,Staging,EffectGate,Undo}.fs`; the gate builds the asset
twice and fails when the two differ or when either differs from the committed sha; the `v*` publish
workflow builds it, refuses a sha that is not the committed one, never replaces different bytes already
attached, and re-fetches the public url to check once more. An adopter that COMPILES the extractions
(`fuaran-dotnet`'s oracle project, which two test projects reference) still commits them beside its
oracle project, as D206 has an adopter commit the kit's floor — an oracle project may compile nothing
outside its directory — and its leg holds every committed file to the asset's bytes with `-FloorDir`; the
models are not committed downstream at all. So the downstream change removes the two model copies and
every copy record, and keeps the extractions as leg-held files rather than deleting them.

**Not changed.** No source, test, workflow or package surface moves; the `0.14.0` draft is untouched.

## D65 — A write receipt names its KIND: `WriteKind` is `Replaced` (the content left), `Appended` (the bytes added) or `Deleted` (no digest); what an invocation left at a target is its last replace or delete and every append after it; a commit stage states what it stages in the same three kinds and is accounted per target; a replace is journaled in the 0.9.0 form; amends D43 (2026-11-07)

**Context.** D43 (Phase 2197) typed a performer's receipt as `OpReceipt = { Writes; Detail }`, with
`WriteReceipt = { Target; Digest }` and the digest covering the content the write LEFT. The first
consumer outside the UI tier, a coordination plane's placement probe on 0.9.0, could not fit two of its
writes into that shape, kept its receipts in the untyped `Detail`, and so Program's `changed` and
`account` saw none of its writes: the commit-side check D43 built was vacuous for the consumer it was
built for (Phase 2223).

**Premises checked against the tree first.** Both writes are UNEXPRESSIBLE, not merely unused.

- *A delete.* `WriteReceipt.Digest` is a required `ContentDigest`, whose representation is private
  and which is only ever computed from content or parsed from a rendering. A removal leaves no
  content, so there was no honest value to put there. Receipting a delete as the digest of the empty
  string would make a removed file and an emptied one the same claim.
- *An append.* A receipt could carry the digest of the appended record, but the field's meaning is
  "the content left at the target", so `Receipts.final` would map the lane to the record's digest
  and `account` against the staged lane file would read `DigestDiffers`, as the shard said. Carrying
  the digest of the whole lane after the append is expressible but defeats the purpose: the writer
  holds the record, not the lane.
- The probe's own receipt vocabulary (`Appended(lane, digest)`, `Deleted path`, beside its replaces)
  is the three-kind shape this entry adopts.

**1. The shape: a closed DU beside the target.** `WriteReceipt = { Target: string; Kind: WriteKind }`
with `WriteKind = Replaced of content: ContentDigest | Appended of addition: ContentDigest | Deleted`.
`WriteReceipt.ofBytes` / `ofText` keep their meaning (a replace); `appendedBytes`, `appendedText`
and `deleted` are new. A commit stage states what it would stage as `WriteReceipt`s too, so a staged
write and a receipted one compare directly.

Rejected:

- *A kind member beside an optional digest* (`{ Target; Kind; Digest: ContentDigest option }`). It
  admits two states that mean nothing (a delete with a digest, a replace without one), which every
  reader would then have to refuse; the DU makes them unrepresentable.
- *A `WriteReceipt` that is itself a DU, each case carrying its target.* Every reader wants the
  target regardless of kind (`changed`, grouping in `accountAll`), and three copies of one field is
  the shape that drifts.
- *Receipting an append as the digest of the target's whole content.* Sound, but it asks the writer
  for bytes it does not hold — the probe's finding — and so leaves the append in `Detail` in practice.

**2. What an invocation left: `Receipts.final : OpReceipt list -> Map<string, WriteKind list>`.**
Per target, in perform order, a replace or a delete SUPERSEDES everything before it and an append
ACCUMULATES after it. So:

- replaced then deleted: `[Deleted]`;
- deleted then re-created: `[Replaced new]`, or `[Deleted; Appended a]` when it was re-created by
  appending (from nothing, the addition);
- appended twice: `[Appended first; Appended second]`;
- replaced then appended: `[Replaced c; Appended a]` — the content, then the addition, because no
  single digest names the concatenation and Program holds no bytes to compute one;
- appended then replaced: `[Replaced c]`.

`changed` is unchanged in meaning: every target replaced, appended to or deleted.

**3. The check is per target.** `accountAll receipts staged` reads the staged writes PER TARGET, in
the order staged, and a target is accounted when its staged writes are EXACTLY `final`'s for it.
A commit stage therefore stages:

- a replaced file as its whole content (`Replaced`), as under D43;
- a removed file as a delete (`Deleted`);
- an appended file as its ADDITIONS over the content the target held before the invocation, one
  staged `Appended` per receipted addition, in order, each digested exactly as the performer
  digested it. For a line-oriented store (an op-stream lane) that is the staged tail split into its
  records. A stage that cannot split its additions as its performer receipted them should have its
  performer receipt the whole content as a replace instead; Program does not guess at a split.

`account receipts write` is the one-write case: the target's `final` is exactly that write. A target
appended to is never accounted by a staged replace of its whole content, since the invocation never
claimed that content.

Staging one of two additions, an extra addition, a target receipted deleted but staged present, or a
target receipted present but staged deleted are all foreign.

**4. `ForeignCause` keeps two causes, generalised, and gains no case.** `Unreceipted` stays;
`DigestDiffers of receipted: ContentDigest` becomes `Differs of receipted: WriteKind list`, and
`ForeignWrite` carries `Staged: WriteKind list` where it carried `Digest`. A separate "receipted as
deleted, staged as present" case was considered and rejected: its remedy is the same as a content
mismatch (what is staged is not what the invocation left), and the refusal text already names both
kinds. The causes D43 kept apart are still apart, for the reason D43 gave. The refusal text renders
a replace as its bare digest, an append as `appended <digest>` and a delete as `deleted`, joined with
` + ` when a target has more than one, so a replace-only refusal reads byte for byte as it did under
D43.

**5. The journal.** A replace is journaled as `{"target":…,"digest":…}`, the 0.9.0 form unchanged; an
append as `{"target":…,"kind":"append","digest":…}`; a delete as `{"target":…,"kind":"delete"}`. A
0.9.0 journal's receipt therefore decodes as replaces with no migration, and a replace-only journal
written now is byte-identical to one written by 0.9.0. Any other write shape — an unknown kind, a
spelled-out `"kind":"replace"` (one form per kind), a delete carrying a digest, an append without one,
a target alone — is `op-receipt-malformed`, never read as some other write or as none (D43 §5). The
durable wrapper decodes through `OpReceipt.decode` as before, so `Durable.fs` does not move: a
resumed run is served the dead run's appends and deletes with their kinds.

**No program-wire change.** The receipt reaches no wire (D43); the journal is a host store. The proof
models take the receipt as an abstract value and are untouched.

**What it closes for the first consumer.** Once the plane probe raises its Program pin it can return
its appends and deletes as typed writes and delete the receipts it carries in `Detail`; its commit
stage then accounts the lane appends and the file removals through `accountAll`, which is the
precondition for any plane verb that commits only its own writes on Program.

**Version.** `WriteReceipt` loses `Digest` and gains `Kind`, `Receipts.final`'s result type moves,
and `ForeignWrite` / `ForeignCause` change shape: breaking. The `0.14.0` draft is untagged, publicly
unpinned and already of class breaking (D58), so this rides it without moving its class.
`STABILITY.md` records it.

## D66 — The handler and outcome decoders hold every member §2 marks non-empty to it: a present-and-empty `into`, notification `channel`, `performed` entry and denial / `Failed` / `PerformFailed` `capability` are refused on `missing-member`; the vectors sit at the toy subject, as D51's did (2026-11-07)

**2026-11-07. Phase 2620** (spillover of the phase that made the specification's text and schemas
agree on non-empty members). §2 now states the rule once and tables every member it covers. The
schemas already said so and no vector exercised these members, so the corpus did not move and this
host stayed green while it accepted an empty `into` on a `HostCall`, an empty notification `channel`
on an outcome, and an empty capability string in every outcome position that carries one.

**Premises checked against the tree first.** (1) *These five positions were read with
`requireString`.* They were: `decodeEffect`'s `HostCall` arm matched any `JStr` for `into`, and
`decodeDenial`, `decodeDiagnostic` (`Failed`, `PerformFailed`), `decodeNotification` and the
`performed` traversal all read a bare string. (2) *The vectors can reach the specification's main in
this phase.* At the toy subject they can, on D50's route, as D51's did: the downstream host certifying
the referenced subject reads server-effect and outcome documents through this repository's
`Fuaran.Program.Server` PACKAGE, pinned at the last release, which accepts these values, so a
referenced vector would turn that host red until it raises the pin. The referenced counterparts wait
for that raise; §10.7 records them as "none, yet". (3) *Nothing in this repository writes these
members empty.* No encoder path constructs an empty capability: every capability string is an arm's
discriminator or `host:` before a non-empty `fn`.

**Decided: the same check, at each reader.** `ProgramWire.requireNonEmpty` already states the rule
(D51), with the detail `member '<name>' is empty`; the denial, the two diagnostics and the
notification read through it. `into` is optional, so its arm refuses `JStr ""` before the
reserved-namespace check rather than calling the required-member helper. A `performed` entry is an
array item with no member name, so its refusal says `a performed entry is empty`. Neither detail
echoes a wire-carried string (§4.4).

**Decided: the encoder does not refuse,** as D51 decided: an empty member in a typed value is the
host's construction, not a document it received.

**Not decided here:** the Rust core of the generic program certifies the same toy subject and is not
on this machine; it takes the six new toy vectors when it next advances its pin of the
specification. `STABILITY.md` records the narrowed decode on the `0.14.0` draft.

## D67 — The proof models ship as ONE release asset, `proofs-program-<version>.tar`, built by the proof kit's own builder from `proofs/asset.json`, which commits its sha256; the builder is obtained by pinning the kit asset by url and sha256; the gate holds the sha, a `v*` tag attaches the asset and refuses a mismatch; D64's deferral is closed (2026-11-08)

**Context.** D64 stopped Phase 2383 at the producer leg: `fuaran-core`'s asset builder served one
producer, its own kit. `fuaran-core#606` made it serve a second one and released it in the kit asset of
`v0.41.0`: `build-kit-asset.ps1` now takes `-Manifest` (a declaration of kind `proofsAsset` naming its
own `assetPrefix`, so the archive is `<assetPrefix>-<version>.tar`), `-ShaFile` and `-ShaPath`, and with
none of them builds the kit exactly as before. Its D245 settled the question D64 left open: a producer
that does not adopt the kit obtains the builder by pinning the kit asset, which carries it as
`kit/build-kit-asset.ps1`. This entry is the resumed design; D64 stays as the record of why it waited.

**Decided.**

1. **The declaration.** `proofs/asset.json`, kind `proofsAsset`, `assetPrefix` `proofs-program`, declares
   eleven files: the five models under `models/`, the runtime floor `oracle/Prims.fs`, and the five
   extractions under `oracle/`. All five models rather than D64's two, because every extraction the
   asset carries is then checkable against the model it was extracted from by whoever opens it, and
   `EffectGate` and `Undo` open `Staging`; a consumer opens only what its roster names.
2. **The committed sha lives in the declaration**, as `asset.json`'s `sha256`. This repository has no
   `copies.json` (it declares no copies), and the declaration is not itself in the archive, so it can
   hold the archive's hash without a cycle; one file then says both what the asset carries and which
   bytes that is. The builder reads and rewrites it through `-ShaFile proofs/asset.json -ShaPath sha256`,
   in place, every other byte untouched.
3. **The builder is pinned, not vendored.** `proofs/proofs-kit.json` pins the kit asset by its release
   url and sha256 (`proofsKitPin`, kit `0.41.0`), never by a commit of `fuaran-core`: the url and the
   sha are the pin. This repository runs its own proof leg, so the kit is pinned for the builder alone.
   `proofs/check.ps1` fetches it into `proofs/obj/kit/` (or takes `-KitAsset` / `FUARAN_PROOFS_KIT_ASSET`,
   the offline path), REFUSES any bytes whose sha256 is not the pin's before anything is unpacked (exit
   2), unpacks it fresh per run and calls the builder from there. The builder's output is a function of
   the declared files alone, so which kit release supplies it does not move this repository's sha. No
   `Fuaran.Core` package pin moves for it.
4. **One entry point, three callers.** `check.ps1 -AssetOnly` builds the asset and holds it to the
   committed sha with no prover (exit 1 when a declared file moved without the sha, naming the remedy
   `-UpdateAsset`); the full leg runs the same step last, as step 7, after the extractions are held to
   the models. The `Proofs.Asset` family in `Fuaran.Program.Tests` runs it on every gate (two builds,
   the same bytes, the committed sha; a planted edit to a model is refused; an impostor kit is refused
   before anything is unpacked). The publish workflow's tag-only `proofs-asset` job runs it on a `v*`
   tag naming `<Version>`, attaches the archive to that release (an asset already attached is compared,
   never replaced), and re-fetches the public url to check the sha once more.
5. **A consumer may build the asset before the tag exists.** Because the bytes are reproducible,
   `check.ps1 -AssetOnly -AssetOutDir <dir>` here builds exactly what the `v<Version>` release will
   carry, so a consumer can pin the release url and the committed sha ahead of the tag and verify its
   leg offline from the local file, as `fuaran-core#536` did for the kit; its online path resolves once
   the release publishes.

**What a consumer does with it** is D64's shape, unchanged: open the models read-only (`-ModelDirs`),
commit the floor and the extractions it compiles beside its oracle project and hold them to the asset
(`-FloorDir`), declare no copy of either.

**Not changed.** No package surface. The asset rides the untagged `0.14.0` draft as an additive release
artefact (`STABILITY.md`); a release that moves no declared file carries the sha of the last.

## D68 — An op performer FAILS with `OpFailure`: the reason beside the receipt of what it performed before failing; the perform fold keeps a failing stage's partial receipt, so the uncommitted outcome's `Receipts` are per EFFECT while `Performed` stays per STAGE; the durable `Refused` record carries the partial and a resume is served it; a death inside a stage stays indeterminate; a partial contributes no inverse; the staging model is unchanged and says why; amends D43 and D8 (2026-11-08)

**Context.** Under D43 an op performer answers `Result<OpReceipt, string>`. A performer that writes
some of an op's files and then fails can only answer `Error reason`, and the receipts of the writes
it DID make are lost: `Handler.perform` records the `PerformFailed` and leaves `Receipts` at the
stages before it. D8's residual — "the ops that ran before it" — is therefore STAGE-granular, and a
multi-write stage that fails part-way leaves files on disk nothing Program returns names. The plane
probe kept an effect-granular receipt list of its own for exactly this; moving onto Program's prefix
(roadmap-engine#769) lost it for every multi-write stage, `Receipts.changed` under-reported, and a
host cleaning up or a resume reasoning about what the dead stage left had to re-read the world
(Phase 2224, finding F-PARTIAL).

**Premises checked against the tree first.**

- The loss is real and is in one arm: `Handler.perform`'s `Error reason` branch does not touch
  `acc.Receipts`. Pinned at the toy witness (`ReceiptTests`, "a performer that writes two of three
  files and fails…"): with the partial dropped from that branch the test reads the two receipts as
  missing, which is the 0.14 behaviour.
- The durable wrapper journals a refusal as `Refused of reason` only; a resume is served the reason
  and nothing else (`Durable.runGuarded`, `wrapAt`). The journal is a host document, not a specified
  one (D23), so its record can grow without a specification act.
- The F* staging model (`proofs/Staging.fst`) carries NO receipt: its accumulator has `ac_externally`
  and `ac_performed` and its `perform` lands a success and halts on a failure; `residual_is_prefix`
  is a statement about CAPABILITIES (`out.oc_performed == take k (caps staged)`). Receipts were added
  to the F# in Phase 1981/2197 beside the model, never in it (`proofs.json`, `op-receipts-out-of-model`
  by the same reasoning as `op-prefix-out-of-model`).
- `HandlerOutcome.Receipts` crosses no wire (D43): `HandlerWire.fs` does not carry it and the
  `PerformFailed` document is `(capability, reason)`. So the partial can reach the outcome without
  touching the program wire specification.

**1. The shape: a failure is a record, not a string.** `OpFailure = { Reason: string; Performed:
OpReceipt }` and `OpPerformance.Performed of (OpPrefix -> 'Node -> 'Op -> Result<OpReceipt, OpFailure>)`.
`Reason` is what the `PerformFailed` diagnostic surfaces verbatim, as the string was; `Performed` is
the receipt of what the performer had done when it failed, `OpReceipt.none` when nothing. Every
registration that existed keeps its signature over a `string` refusal and is lifted
(`OpFailure.plain`): `performedBy`, `performedWithDetail`, `performedWithPrefix`, `performedChecked`,
`performedWithoutReceipt` — the plain failure stays the easy registration. The one new registration,
`performedWithFailure`, is the full form; a performer that wants contracts as well composes them first
(`performedWithFailure (OpContract.checkAll contracts perform)`), because `OpContract.check` / `checkAll`
now run over the failure type: a raw refusal passes through WITH its partial, and a receipt a contract
rejects becomes `OpFailure.plain (describe contract)`.

Rejected:

- *`Result<OpReceipt, string * OpReceipt>` or `Error of reason * partial` as a bare tuple.* The pair
  is the same information with no name for the second half and no place for the easy constructor;
  every caller would spell `, OpReceipt.none`.
- *A `PerformResult` DU (`Completed | Failed | FailedAfter`).* It replaces `Result` with a
  three-way type every registration and every contract must re-learn, and its two failing cases carry
  one shape (`FailedAfter reason none` IS `Failed reason`), which is a shape that drifts. The record's
  `Performed = none` says the same thing with one case.
- *Carrying the partial inside `OpReceipt.Detail` on the success path.* The op did NOT complete; a
  receipt that says it did, with a note, is the lie the two-phase law exists to refuse.

**2. The perform fold keeps the partial; `Performed` does not move.** `Handler.perform`'s failing
branch appends the partial receipt to `Receipts` when it carries anything (a write or a detail), and
appends nothing for `OpReceipt.none`. The uncommitted outcome's `Receipts` therefore name EVERY EFFECT
PERFORMED: the completed stages' receipts and, last, the failing stage's partial. `Performed`,
`Externally` and the `PerformFailed` diagnostic are unchanged: the failing capability is not reported
as performed, and the residual D8 states — the capabilities before the failing one — is exactly what it
was. The two prefixes now have different granularity on purpose: `Performed` answers "which stages
ran", `Receipts` answers "what was written", and the failing stage's partial is the one receipt no
`Performed` entry accounts for. `Receipts.changed` and `accountAll` need no change — they already
read every receipt — so a host's clean-up reads `changed` and finds the two files the dead stage left.

A plain failure is deliberately NOT appended as an empty receipt: `Receipts` records effects, an
empty receipt records none, and a consumer whose performers never report a partial sees the 0.14
reading byte for byte.

**3. The durable journal's `Refused` record carries the partial; a resume is served it.**
`JournalPhase.Refused of reason * partial: JVal option` and `JournaledStep.Refusal` likewise. The op
stage's wrapper encodes the partial as it encodes a completed receipt (`OpReceipt.encode`), journals
it beside the reason, and on a resume decodes the served partial back into `OpFailure.partial`, so the
resumed outcome's `Receipts` are the fresh run's. In the stored form (`Journal.encode`) the member is
`"partial"` and is ABSENT when there is none: a record written before this decision, or by any step
whose failure performed nothing (every host call, read and plan act — `wrapAt` refuses with `None`
there; only the op stage's `wrapAtWith` can carry one), decodes as a refusal with no partial, so an
older journal reads unchanged. A served partial that is not an encoded receipt is refused as
`op-receipt-malformed` in the reason's place (the stage was refused either way; the journal's defect is
what an operator must act on), never read as a receipt with no writes (D43 §5).

**The partial does NOT make a death inside a stage determinate (D23 holds).** The `Refused` record,
like `Completed`, is written AFTER the performer returns. A process that dies inside the performer —
after some writes — leaves `Attempted` alone; the partial it had made is known only to the dead process
and is not a partial the journal can serve. The step stays INDETERMINATE and the resume is refused
(`durable-indeterminate-step`) or re-invoked only under the named facet or override, exactly as before;
`ReceiptTests` pins it ("a death inside a stage stays indeterminate"). The window this closes is the
one between "the performer knew it had failed" and "Program recorded nothing of what it did"; the
window between "the performer was running" and "the process is gone" is where exactly-once ends and is
not moved.

**4. The undo trail: a partially performed stage stays ONE-WAY.** A plan whose run rolled back is
refused by `Undo.run` as `undo-uncommitted-plan` — "the residual a perform-phase failure left is the
forward outcome's to report" — and that is unchanged: the partial receipt is part of that forward
report (`Receipts`), not an inverse. An inverse is the state witness's law over an op APPLIED (K9);
a performer's partial write is neither an applied op nor a thing the witness has an inverse for, and
inventing a compensation from a receipt would be Program guessing at a host's storage. What a host
does with the two files is the host's, read off `changed`.

**5. The proof leg: the staging model is unchanged, and this is why.** `residual_is_prefix` quantifies
over `oc_performed` — the staged CAPABILITIES before the failing one — and the F# that it models
(`Handler.perform`'s halt, `Externally`, `Performed`) does not move; the model never carried receipts
(premise above), so there is no receipt-granular clause to extend and extending the model would mean
modelling `OpReceipt`, which Phases 1981/2197/2223 deliberately kept beside it. The claim therefore
stands as stated: the stage-granular prefix over capabilities. The evidence that would falsify it is
(a) the failing stage's capability appearing in `Performed` (the differential host
`ToyStagingOracleTests` compares production's outcome against the extracted model's on every staged
list it generates, performer refusals included, and would disagree), and (b) `Performed` on a
rolled-back run differing from the capabilities before the failure, which `ReceiptTests` asserts
beside the per-effect receipts. The prover ran on the committed model with its oracle byte-identical,
and the oracle's host agreed with production under the new shape (Phase 2224's envelope records the
run). What the model does NOT say — and is recorded in `proofs.json`'s out-of-model list so nobody
reads it as proved — is anything about receipts, partial or whole.

**No program-wire change.** The receipt reaches no wire (D43); the `PerformFailed` document keeps
`(capability, reason)`; the journal is a host store (D23). The first consumer that wants the partial
across a wire of its own reads it off `HandlerOutcome.Receipts`, as it reads `changed`.

**What it closes for the first consumer.** After a multi-write stage fails part-way, the plane probe's
verb — on Program alone — knows which of the stage's files are on disk: `changed` names them, and a
resumed run is told the same without re-reading the world. The host-kept receipt list D196 deleted does
not come back.

**Version.** `OpPerformance.Performed`'s function type moves, `OpContract.check` / `checkAll` move with
it, `JournalPhase.Refused` and `JournaledStep.Refusal` gain a field: breaking. `v0.14.1` is tagged, so
this ADVANCES the slot to `0.15.0`; `STABILITY.md` carries the DRAFT entry.

## D69 — A refusal can be RETRYABLE: the host classes a refusal when it is recorded (`DurableServices.classingRetryable`, over the step's capability, subject and the performer's reason), the record carries the class (`JournalPhase.RefusedRetryable`), and a resume performs a step whose latest record is a retryable refusal again at the same ordinal; one attempt per resume, no count in Program; a run that stops on one is left RESUMABLE and says so (`DurableOutcome.Retryable`); a refusal that performed part of its effects is retryable only where the step repeats freely; neither the program wire nor the staging model moves (2026-11-18)

**Context.** A durable run that stops on a refusal stops for ever. `Journal.stepOf` reads a step's
latest `Completed` or `Refused` record and the wrapper serves either (D12, D23), so a resume of that run
replays the same refusal and the only way forward is a new run. That is right for a refusal the step's
own inputs decide. It is wrong for one whose cause lies outside the run and can pass: a push rejected
because the remote moved, a lock another process holds, a store that is briefly unreachable. A host
whose run has already performed effects it cannot repeat — a push that landed, then a later step
refused for such a cause — needs the run kept and the refused step performed again once the cause is
gone, and until now could only do it with a step walk of its own beside Program (Phase 2792).

**Premises checked against the tree first.**

- A refusal is recorded AFTER the performer returns (`invoke`), as `Refused(reason, partial)`, and
  served on every later run (`wrapAtWith`'s `JournaledStep.Refusal` arm). Confirmed in `Durable.fs`.
- A refused step performed nothing — except an op stage that failed part-way, whose `partial` records
  what it did perform (D68). So "performing it again disturbs nothing" holds for every refusal with no
  partial and does NOT hold for one with a partial unless the step repeats freely. The design below
  takes that exception rather than the shard's blanket premise.
- Every run that stops on a refusal writes the invocation marker (`Journal.InvocationStep`,
  "uncommitted"), so `Journal.isComplete` is true and a store may retire the run (D61). A run that is to
  be resumed must therefore NOT be marked complete; nothing else in the tree reads the marker as
  "resumable".
- The journal is a host document, not a specified one (D23, D61): `PROGRAM_WIRE.md` §10.9 certifies
  served performances and the divergence refusal, says "whether to re-invoke [an undecided position]
  is a host's declared policy", and specifies no refusal record.
- The staging model (`proofs/Staging.fst`) reads a step through a four-state `journaled`
  (`JUnrun`/`JValue`/`JRefusal`/`JIndeterminate`), and `decide` answers `JUnrun` with
  `Invoke false`, after the divergence check.

**1. Where the class is declared: the HOST, per refusal, at the moment it is recorded.**
`DurableServices.classingRetryable (classify: StepRefusal -> bool)` declares which refusals are
retryable; `StepRefusal = { Capability; Subject; Reason }` is the step as the journal files it (the
derived capability, the subject where the arm has one — the plan act's or entry read's name, an op's
content address — and the performer's own reason). Declarations accumulate: a refusal is retryable
when any declared classifier says so. The default classes nothing, so an unclassed refusal is FINAL and
is served on resume exactly as before. The classifier is asked once, when the refusal is journaled,
and its answer is written into the record; a resume reads the record and never asks again.

Rejected:

- *The performer carries the class in its own refusal.* Only the performer knows the cause, which is
  the argument for it, but the performer's refusal is `string` for every host function, query
  evaluator, read and act Program accepts; typing it would re-type every registration a host has
  written to buy a bit most of them never set. The host is the party that registered the performer and
  owns its reason vocabulary, so a classifier over the reason it answered reaches the same knowledge
  without moving any registration. A reason PREFIX convention (`retryable:<reason>`) was rejected too:
  it changes the text the `PerformFailed` diagnostic surfaces verbatim, and a meaning read into an
  opaque string is the stringly contract the rest of this placement refuses.
- *The effect kind alone, beside the repeat-safety declarations (`PerformerFacets`).* Too coarse:
  one push refuses retryably (the remote moved) and finally (not authorised), and a per-kind flag
  would make the host declare every refusal of the kind one way or lie. The repeat-safety declaration
  is still read — it is the meet below — but it decides whether a retry is SAFE, not whether the
  refusal is transient.
- *Classify at resume time instead of at record time.* The journal would then not say what it holds:
  a host reading a stopped run's store could not tell "resume later" from "never" without the
  classifier the dead process held, and a resume under a changed classifier would decide the same
  record differently. Recording the class makes the record the decision, as a recorded answer already
  is.

**2. The meet: a refusal that performed part of its effects is retryable only where the step
repeats freely.** The class recorded is the classifier's answer AND (the refusal recorded no partial
OR the step's repeat-safety declaration is `Idempotent`). A partial means the performer did part of the
work; performing the step again performs that part again, which is exactly the duplicate the
exactly-once claim forbids unless repeating is harmless by the step's own shape. `IdempotentWithStore`
does not admit it: the store it leans on is this journal, and the journal records a refusal, not the
partial effects as done. Such a refusal is recorded FINAL whatever the classifier said, and the partial
is served on resume as D68 serves it.

**3. The resume: the step is performed again, at the same ordinal.** A resume whose wrapper reaches a
step whose latest record is a retryable refusal — and whose journal holds no invocation marker —
attempts it exactly as it attempts an unrun step: the divergence check first (the recorded capability
and subject must be this call's), the operator controls' refusal next (Phase 1983; a withdrawn
performer is not retried), then `Attempted` and the new result, appended at the SAME ordinal. The
journal stays append-only; `stepOf`'s "the latest result record wins" reads the new attempt. Steps
before it are served as today. The new result is classified as the first was, so the run continues on a
success, stops finally on a final refusal, and stops resumable again on a retryable one. A step with a
retryable record in a journal that DOES hold the marker is served as a refusal, never retried: a
complete invocation is replayed to recompute its outcome and must reach no performer (D61), and the
only way such a record exists is a run that absorbed the refusal and finished.

A retry performs the step against what the resume holds: its served prefix, its served reads and clock.
A step whose every input is served (a windowed `Limit` decision under the served clock reading, say)
refuses again however often it is retried; that is the classifier's to know, and Program does not
second-guess it.

**4. What bounds the retries: nothing in Program; each resume is one attempt.** A resume performs a
retryable step at most once; whether and when to resume again is the host's, which is where the cause
lives (a host knows when the remote moved or a lock was released, Program does not). A count in
Program would be a second policy the host must keep in step with its own, and a backoff would need a
clock the durable tier reads only through the journal. The journal keeps every attempt — each resume
appends its `Attempted` and its result — and `Journal.attemptsOf` counts them, so a host that wants a
bound reads it off the record and stops resuming.

**5. What a run reports when it stops on a retryable refusal.** `DurableOutcome.Retryable` lists the
ordinals a resume of this run will perform again; it is non-empty exactly when the run did not commit
and recorded a retryable refusal, and then the run is RESUMABLE. `DurableOutcome.Retried` lists the
ordinals this run performed again because their record was retryable (an audit list, beside
`Overrides`). A run that stops resumable writes NO invocation marker, so `Journal.isComplete` is false
and `JournalStore.Close` refuses to retire it (`journal-store-run-incomplete`), which is the store
keeping the run for its resume rather than a defect. So a host tells the three ends apart from the
outcome alone: committed; uncommitted with `Retryable` empty ("this will never pass" — the marker is
written and the run may be retired); uncommitted with `Retryable` non-empty ("resume later"). A host
that sees only the store reads the same from `Journal.retryable` over the run's entries.

**6. The journal.** `JournalPhase.RefusedRetryable of reason * partial` is the record (written after
the performer returns, like `Refused`), stored as its own arm `"$type": "RefusedRetryable"` with
`Refused`'s members; `JournaledStep.Retryable of reason * partial` is `stepOf`'s reading of it.
`JournalPhase.tag` gives it `refused-retryable`. A journal written before this decision holds no such
record and reads, renders and describes byte for byte as before; a final refusal is written exactly as
before. An older reader refuses the new arm as an unknown journal phase rather than serving it as
final, which is the right failure for a store that may only be resumed by a reader that knows the
class.

**7. Exactly-once and the receipts a contract checks.** A retried refusal does not weaken the
exactly-once claim: the step it performs again performed nothing the first time, or (§2) performed
something that repeats freely, so the step's effect is still observed once. The facet derivation is
therefore unchanged and `Facets.fs` says so. A retried op stage is performed through the registered
performer, contracts included, so its receipt is checked as any first performance's is, and the
resumed outcome's `Receipts` are the retry's: the refused attempt left no partial (or, under §2, its
partial was of a step that repeats freely), so nothing of the earlier attempt is reported as performed.
`docs/server-handler-atomicity.md` §2 carries the same account.

**8. The proof leg: the staging model is unchanged, and this is why.** The model has no class of
refusal, and the retry is a READING of the record, not a new decision: on a journal with no marker, a
retryable refusal is read as `JUnrun` — nothing the journal must serve — and `decide` answers it as it
answers an unrun step, after the same divergence check, which is what production does. On a journal
with the marker it is read as `JRefusal`, served. The production-to-model adaptor makes exactly that
reduction; there were three identical copies of it (`ToyStagingOracleTests`, `ToyDurableReplayTests`,
`DurableInterpreterTests`), each of which the new case would have had to extend alike, so it is now ONE
(`ToyStagingOracleTests.keyedJournal`) and the other two read through it. `DurableInterpreterTests` adds a
retryable read to the shapes on which production and the extracted `entry_read` are compared, and the
comparison goes red when production serves that record instead of performing it again. What the model does
NOT carry is the classification and the meet of §2, which happen where the record is WRITTEN; the
journal's writes are the host port and already stand outside the theorem. `proofs.json` does not move.

**No program-wire change.** No specified document carries a refusal class: the journal is a host store
(D23, D61), the `PerformFailed` document keeps `(capability, reason)`, and §10.9's `durable-journal`
scenarios never classify a refusal, so every one of them runs and passes as before. The specification
leaves re-invocation policy to the host in so many words, and the retry class is a policy of the same
kind; a scenario family for it waits until a second witness needs the class certified across hosts.

**Version.** `JournalPhase` and `JournaledStep` gain a case, and `DurableServices` and
`DurableOutcome` gain fields: breaking for a host that matches either union exhaustively or constructs
either record in full. It RIDES `0.15.0`, whose class is already breaking (D68) and which is untagged
and publicly unpinned; `STABILITY.md` appends to that entry.

## D70 — A journaled plan-phase answer can STAND ON A CONDITION: the host declares a named check beside the step's name (`DurableServices.standingRead` / `standingAct`), a resume of a run that has not completed asks it of the answer it would serve, and journals what it answered (`JournalPhase.Checked`); an answer that no longer stands is performed again at its ordinal and the plan re-made from there, its later records voided by the check record (`Journal.current`), but only while nothing recorded after it has changed the world; an answer something later has acted on is served, unasked; neither the program wire nor the staging model moves (2026-11-19)

**Context.** A resume replays the dead run's world. A journaled entry read is served and the live world is
consulted for none of it (D39); a journaled plan-phase act is served its answer and not performed again
(D63). That is what makes a run replayable, and it is wrong where an answer was only ever good for the world
it was taken in. The worked case: a run merges a target branch into some work, verifies the merged tree (an
expensive check), then pushes. It dies between the check and the push and is resumed after the target branch
has moved. The journaled merge and the journaled check result describe a tree that is no longer the one to
push, and serving them pushes work verified against a stale base. The consumer's rule is: before the push, ask
whether the merge still stands on the present base and whether the check result is for the present tree, and
re-make each that fell; after the push, re-make nothing. Until now a host could express that only with a step
walk of its own beside Program (Phase 2793).

**Premises checked against the tree first.**

- Every plan-phase answer (entry read, plan act, derivation, finding, extent read) is journaled at its ordinal
  through the one wrapper, `wrapAtWith`, and served from its `Value` arm; the plan phase completes before any
  staged call is performed (D8), so every staged call takes a later ordinal than every plan-phase answer, and
  was planned on all of them. Confirmed in `Durable.fs`.
- `Journal.stepOf` reads a step's latest result record, and a step with records but no result reads as
  indeterminate. A journal is append-only, and nothing in it says a record is no longer the run's.
- The invocation marker is written unless the run stopped resumable (D69 §5); a completed invocation is
  replayed and reaches no performer (D61).
- The journal is a host document, not a specified one (D23, D61, D69): §10.9 of the program wire certifies
  served performances and the divergence refusal and specifies no condition or check record.
- The staging model (`proofs/Staging.fst`) reads a step through the four-state `journaled` and
  `entry_read_served` / `resumed_plan_observes_entry` are stated over a journal snapshot that records the read
  completed. The one production-to-model adaptor reads production's records through `Journal.stepOf`,
  `capabilityOf` and `subjectOf` (`ToyStagingOracleTests.keyedJournal`, D69 §8).

**1. Where the condition is declared: beside the entry reader, by the step's name, on the services — not on
the read or the act.** `StandingCondition = { Name; Stands: JVal -> bool }`: a named check, answered by the
host from the present world, handed the answer the journal holds. `DurableServices.standingRead read condition`
and `DurableServices.standingAct act condition` declare it for the entry read or plan-phase act of that name;
the subject is the one the witness already hands its `EntryReader` or `PlanActor`, so no witness, recorder
type or call site moves, and a witness never learns it is being resumed. The default declares nothing, and an
answer with no condition is served exactly as before.

Rejected: *a condition passed with the read or the act* (a third argument to `PlanRecorders.Read` / `.Act`).
It reads naturally at the call site, but the interpreter needs to know, at the moment an EARLIER answer falls,
whether a LATER recorded step carries a condition (§3), and a condition handed at the call site is known only
once the plan reaches that step on this resume, which is after the decision it is needed for. It would also
re-type every witness that reads or acts, for a declaration most of them never make. The services are where
the host already declares what replay may do with a step (`declaringPlanAct`, `classingRetryable`), and the
condition is a declaration of the same kind.

**2. When it is asked: on a resume that would SERVE the answer, and only then.** The wrapper's `Value` arm, after
the divergence check, asks the condition when the step's capability and subject carry one, the run has not
completed, and nothing recorded after the step pins it (§3). A first run asks nothing: nothing is served. A
completed run asks nothing: its replay recomputes an outcome and reaches no performer (D61), so a check could
only ever be answered and ignored. A served REFUSAL is not checked: a final refusal is the step's own verdict,
and a retryable one is performed again anyway (D69). A host that cannot tell whether an answer stands answers
`false`: an answer not shown to stand is re-made, which is the safe reading.

**3. What a failed check does: re-plan from that ordinal, while nothing recorded after it has changed the
world; otherwise serve, unasked.** The interpreter knows what depends on an answer by ORDINAL: the plan is
deterministic over its answers, so every step at a later ordinal was planned on it. A re-plan is sound
exactly while those later steps having happened does not matter, and the record of each says whether it can:

- a later step whose latest record is a refusal that performed nothing (no partial, D68) reached nothing;
- a later read, derivation, finding, extent read, clock reading or limit decision (`ReadEntry`, `Derive`,
  `Report`, `ReadExtent`, `ReadClock`, `Limit`) changes nothing outside the run, so re-making it is a first
  read or record;
- a later step that carries a standing condition of its own is one the host has declared is re-made when the
  world it was taken in moved, and an earlier answer falling is that world moving;
- anything else — a host call, an op stage, a staged query, a plan act with no condition — may have changed
  the world, with any record at all, `Attempted` alone included.

The answer is PINNED when a later step is of the last kind. A pinned answer is served and its condition is not
asked: whatever it answered, the effect it justified has happened, and the answer is the record of what that
effect was performed against. Re-making it would plan a run whose staged calls the performed ones do not match
(the divergence D12 refuses), and refusing would strand a run that has already performed effects, which could
then never complete and would never report what it performed. That is the worked case's rule: after the push,
nothing is re-made, and the run completes as the dead one would have.

Repeat-safety (`IdempotencyFacet`) does NOT unpin a later effect. It says that performing the same call again
leaves the world as performing it once did; a re-plan does not perform the same call again, it performs the
call the NEW answer plans, and the earlier performance stands in the world beside it. Only the host can say an
earlier performance does not matter, and it says so by declaring a condition on that step.

An unpinned answer whose condition answers `false` is performed again AT ITS ORDINAL, through the attempt path
an unrun step takes (`Attempted`, the performer, the new result, classified as any result is), and every later
ordinal is treated as unrun for the rest of the run: the plan continues on the new answer and performs, rather
than serves, what it reaches next. `DurableOutcome.Remade` lists the ordinals re-made. In the worked case: the
merge's condition falls, the merge is performed again on the present base, the verification it planned is
performed again on the new tree (its record is voided, and it is unasked), and the push is performed once.
When the merge stands and the verification's condition falls, only the verification is performed again.

**4. The journal: the check is a record, and a fall voids the records it supersedes.**
`JournalPhase.Checked of condition: string * stands: bool` is written at the answer's ordinal, under its
capability and subject, after its records and before any re-make, both when it stands and when it falls; it is
stored as its own arm `"$type": "Checked"` with members `condition` and `stands`, and `JournalPhase.tag` gives
`checked-stands` / `checked-fell`. It is not a result: `stepOf` reads past it. A fell check SUPERSEDES every
record appended before it at its ordinal or a later one: `Journal.current` is the journal less those records,
and `stepOf`, `capabilityOf` and `subjectOf` read through it, so every reader in Program (the wrapper, the
trace readers `Durable.findings` / `derivations`, `Journal.retryable`, the operator controls' mid-stage
windows) and the model adaptor see the run as it now stands. The journal stays append-only; nothing is
removed, the supersession is a reading. `Journal.attemptsOf` alone reads the raw records: it counts every
attempt the journal keeps, voided or not, for a host that bounds its resumes.

So a second resume replays the first resume's decision: it reads the re-made answer (or, if the first resume
died inside the re-make, the step as unrun or indeterminate under the act's declared repeat-safety), and none
of the dead run's later answers, which the fall voided. It does not re-make on account of the first fall. It
does ask the condition again, of the answer it now serves, because that is what a standing condition declares:
the world may have moved again since the first resume, and an answer that stood then may not stand now. A
check that stood decides nothing a later resume must honour; it is journaled as the audit record that it ran.

**5. Composition with a retryable refusal (D69).** A later step whose record is a retryable refusal that
performed nothing does not pin an earlier answer (§3), so a push refused because the remote moved leaves the
merge's condition asked on the resume, and when it has fallen the merge, the verification and the push are all
performed again, the push as a fresh performance rather than a retry (`Invoked`, not `Retried`). A re-made act
that refuses retryably is recorded `RefusedRetryable` at its ordinal like any refusal, the run stops resumable
(no marker), and the next resume performs it again through D69's path; its condition is not asked, because
there is no answer to check. A completed run is never checked and never retried.

**6. What this does to the claims.** *Exactly-once:* a durable run performs a journaled step once, except a
plan-phase answer whose declared condition fell on a resume while nothing recorded after it had changed the
world, which it performs again, once per fall. That is a performance the host asked for by declaring the
condition, of a step whose earlier answer the run no longer relies on; no later effect was performed on the
voided answer, because a later effect pins it. The facet derivation reads no plan act (D63) and no condition,
so it is unchanged, and `Facets.fs` says so. *"A resumed plan observes what the dead run's entry saw"* becomes
true except where a standing condition is declared and fell: from that ordinal on, the resumed plan observes
the present world, which is the point. `docs/server-handler-atomicity.md` §2 carries the same account.

**7. The proof leg: the staging model is unchanged, and this is why.** The model has no condition, and needs
none: the check is a WRITE to the journal, made before the step is decided, and the decision reads the journal
after it. Through `Journal.current`, a fell check leaves the step unrun at the moment it is decided, and
`decide` answers an unrun step with `Invoke`, after the same divergence check, which is what production does;
a check that stood leaves the step completed and `decide` serves it, which is what production does.
`entry_read_served` and `resumed_plan_observes_entry` remain true as stated: their hypothesis is a journal that
records the read completed, and a fell check is exactly what makes the journal no longer record that. The
adaptor reads through `stepOf`, so it needed no change, and `DurableInterpreterTests` adds the two check
records to the shapes on which production and the extracted `entry_read` are compared, plus production under a
declared condition that falls against the model over the journal production left. What the model does not
carry is the asking, which is the host's port, like the classification of D69 §8 and the journal's writes.
`proofs.json` does not move.

**No program-wire change.** No specified document carries a condition or a check: the journal is a host store
(D23, D61), and §10.9's `durable-journal` scenarios declare no condition, so every one of them runs and passes
as before. A scenario family for the check waits until a second witness needs it certified across hosts.

**Version.** `JournalPhase` gains a case, and `DurableServices` and `DurableOutcome` gain fields: breaking for a
host that matches the union exhaustively or constructs either record in full. It RIDES `0.15.0`, whose class
is already breaking (D68, D69) and which is untagged and publicly unpinned; `STABILITY.md` appends to that
entry. A run that declares no condition, and every journal that holds no check record, reads, renders, replays
and reports byte for byte as before.

## D71 — The CLOSURE SHARE is one projection of the demanded document: per tier, the DISTINCT demands expressed inside the closed vocabularies (`Inside`) against those that exit to a host (`Exits`), and the share inside in basis points, rounded down; carried on every tier at document version 15 and held by the reader to the lists it is counted from; the two tiers are never added together (2026-11-19)

**Context.** How much of a program's behaviour stays inside the closed algebra, against how much leaves it
for host code, is a number several consumers want and none could compute the same way: each would walk the
artefact itself, under its own name, and two readings of one program could disagree. The one place the number
can be computed exactly already exists. `Demanded.ofTree` enumerates, without analysis, every effect a tree
can cause, every host call it names and every handler the wire could not see; `ServerDemanded` does the same
for the handlers behind it (Phase 2446).

**Premises checked against the tree first.**

- `DemandedProjection` holds, at the client tier, `Effects`, `HostCalls`, `StateNamespaces`, `OpaqueHandlers`,
  `Iterations`, `OpaqueLeaves`, `Values` and `Quantities`, and the optional `Server` tier holds `Effects`,
  `Capabilities`, `Functions`, `Channels`, `Reach`, `Replay`, `Undo` and `Constraints`. Every list is distinct
  and sorted (`normalise`), and the decoder refuses one that is not.
- At the server placement a handler's COMPUTE stages join the client tier (`ServerDemanded.ofStage`), and its
  effect stages the server tier. A compute stage's call action is stripped as the inert arm.
- The registry marks performers in one place: `ServerEffectRegistry.HostFunctions`, the performers for the
  `HostCall` arm, by function name. The document carries each as a `ServerFunctionDemand` in
  `Server.Functions`. Every other arm's capability is in `Server.Capabilities`, so the two lists partition
  the server tier's arms.
- `OpaqueLeaves` (D40) is a member the phase's list of exits did not name. It is an exit of the same class as
  a host call: an act the wire carried whose behaviour lives in the host. It is counted as one (§2).
- The document carries NAMES, not occurrences: no member records how many actions or stages demanded a name.

**1. The unit is one distinct demand, not one occurrence.** A tier's counts are the lengths of its lists,
de-duplicated. Rejected: *count reachable actions and effect stages by occurrence.* The document does not hold
them, so the number would be an output of the walk rather than a projection of the document; a reader holding
the document could not check it, and two producers could carry different numbers for one document. It would
also weigh a capability by how often a tree repeats it, so copying one button would move the figure while
changing nothing about what the program needs from a host. Distinct demands answer the question a consumer
asks: of the things this program can ask for, how many are expressed in the closed vocabularies.

**2. What counts where.** The client tier: `Inside` is `Effects` (closed client-effect kinds) plus
`StateNamespaces` (the fold's own writes and dispatch-time reads, counted once per namespace); `Exits` is
`HostCalls` (a call action's endpoint among them), `OpaqueHandlers` and `OpaqueLeaves`. The server tier:
`Inside` is `Capabilities` (the closed arms: `ApplyOps`, `EmitPatch`, `Notify`, `RunQuery`, `Report`); `Exits`
is `Functions`, the host functions a performer serves. Counted on neither side: `Iterations`, `Values` and
`Quantities` (bounds and values of constructs whose demands are already counted, and spending), and the server
tier's `Effects` (the discriminators the two counted lists partition), `Channels` and `Reach` (arguments of an
arm already counted), `Replay`, `Undo` and `Constraints` (postures and the host's policy, not demands).

A call action's endpoint is an exit at the client tier even when a server walk resolves it to a registered
handler. The client tier's share says how much of the TREE leaves it; what the handler behind the call does is
the server tier's share. Reading the call as inside when its handler is walked would blend the tiers.

**3. The two tiers are never added together.** The client tier's share is `DemandedProjection.Closure`, the
server tier's `ServerDemand.Closure`. A document with no server walk carries the client tier's alone, and its
`server: null` says so. A server walk that found nothing carries a server share of `0 / 0`. Rejected: *one
blended figure for the document.* The tiers count different things, and a blended number for a document
without a server walk would read as a measure of a server side nobody looked at.

**4. The figure.** `BasisPoints` is `inside * 10000 / (inside + exits)` in integer arithmetic, rounded DOWN,
so a tier with one exit never reads as wholly closed, at any size. A tier demanding nothing reads 10000:
nothing exits from it, and the two counts carried beside the figure say it is empty rather than full.
Rejected: *a JSON number with a fraction.* A fraction has no single spelling across hosts, and the document
compares by value. Rejected: *`null` for an empty tier.* A member spelled `null` is an absent member on this
document's own read policy, and the readers this document certifies have no null.

**5. Carried, and checked.** The share is a MEMBER computed from the lists, not a record field: a projection
cannot hold a share its lists contradict, and a record literal of either type compiles unchanged. On the wire
it is `"closure":{"inside":n,"exits":m,"shareBasisPoints":b}`, after `quantities` on the document and after
`constraints` on every server tier, so a consumer reads it instead of recounting. The decoder reads it last,
against lists already known to be canonical, and refuses a share its lists do not project as `NotCanonical` at
`closure` or `server.closure`: the canonical document is the one carrying the counts its lists give. An absent
member is `MissingMember`, on version 13's argument: absence says the producer predates the share.

**6. Version 15, and the two corpora.** The member is present on every document and every tier, so the
document's version moves to 15 and a version-14 document is refused by version.
`conformance/demanded-effect-projection.json` is re-cut by hand at version 15: each document gains its shares,
and no reading moves. Its emitter lives in the UI tier's repository and re-emits when that tier adopts this
release; until then the copies differ by these members, as they did at every earlier move. A test holds every
readable document in it to the encoder's own bytes, since the reader checks the counts and not the member's
place. The definition is certified by a family of its own, `conformance/demanded-closure-share.json`, emitted
from real walks at the toy witness by `ClosureShareTests.emitCorpus`; the corpus carries the definition as its
statement, and the ladder's `tested` row (`closure-share-definition`) cites it.

**Falsifiers.**

- *Every exit the walk can see is in one of the counted lists.* Falsified by a new member naming a host act a
  walk can see but none of `HostCalls`, `OpaqueHandlers`, `OpaqueLeaves` or `Functions` carries. Such a member
  is added to `Exits`, the document's version moves, and the family gains a vector.
- *A closed arm's behaviour is specified, so its capability is inside.* Falsified by an arm whose performance
  is host code the vocabulary does not specify. That arm moves to `Exits`.
- *Distinct demands are the unit a consumer needs.* Falsified by a consumer whose decision depends on how often
  a demand occurs. Occurrence counts would then be a second projection over the walk, under another name, and
  this one would stand beside it.

**Version.** The document's version moves, so a reader pinned to version 14 refuses every document this
writes: breaking. `v0.15.0` is tagged, so the work opens `0.16.0` as a draft of class breaking, and
`STABILITY.md` carries the entry. The walks, coverage, quantities, the signed envelope's recomputation, the
specification and every theorem are unchanged.

## D72 — The file journal store HOLDS A RUN for one live process: the first read or append of a run in a process takes an exclusive hold on a lock file beside its journal, for the process's lifetime, shared by every file store in the process; a second live process is refused before it reads or writes (`JournalStoreRefusedException`, `JournalStore.RunHeld`, naming the run); the hold is given up by a close that retires the run or by the process's end; a hold that cannot prove itself exclusive refuses the run (`JournalStore.HoldUnavailable`); the in-memory store holds by construction; the program wire specification does not move (2026-11-19)

**Context.** `JournalStore.file` (D61's store, Phase 2589) said in its own header that two processes resuming
one run id at once was a question nothing in it answered. Each append opened the run's file and closed it, and
appends were serialised by a lock inside one store value in one process. A host that needed one writer per run
kept a lock of its own beside the store; every host of the file journal would have had to.

**Premises checked against the tree first.**

- At the working head the header still said so, and `JournalStore` has two members, `Journal` and `Close`.
- The defect reproduces with two real processes (Windows, two `dotnet fsi` processes each reading the run once
  and appending a step at a time, as the durable interpreter does). The second process read the first's three
  records as its own run's and appended from ordinal 2, so ordinal 2 held both processes' `Attempted` records;
  the first then died on a raw `IOException` from its next append, because on Windows an append's open
  collides with the other process's. The failure is interleaving or a crash at a random step, never an answer.
- Several file stores in ONE process over one directory are how the existing tests stand for a restart
  (`ToyDurableReplayTests`, `KillAndResume.check`), and those tests remove the directory while the process
  lives. Both constrain the design below.

**1. The hold is per RUN, not per directory.** Two processes running different runs under one directory do
not block each other, which is what a host running several workers over one store needs. Rejected: *one hold
on the directory.* Simpler, and one lock file, but it serialises every run in a store through one process, a
restriction the property does not ask for.

**2. The holder is the PROCESS, for its lifetime.** The hold is one open handle, kept in a table the process
shares across every file store, so two stores in one process over one directory share it and serialise the
run's reads, appends and close on it. Rejected: *the store value as the holder.* A second store in the same
process would be refused, which is not the property (one live PROCESS) and would break every test that
stands for a restart with a fresh store.

**3. Taken at the first read OR append, because a read is how a resume begins.** A process that read a run
unheld, and appended after another process had written to it, would append on a record it never saw: the
defect itself. So a read takes the hold, and a host that only reads is refused while another process holds
the run, and holds it once it has read it. Rejected: *the hold at the first append.* It leaves the read the
interpreter makes at entry outside the hold.

**4. Given up by a close that retires the run (or finds nothing to retire), or by the process's end.** The
system releases an open handle with its process, a kill included, so a dead holder blocks nobody and the next
process takes the run and resumes. There is no other release. Rejected: *a release member on `JournalStore`.*
It would let a live process hand a run on while it may still hold the record it read, which is the window the
hold closes; and it would make the record type grow, breaking every literal of it. A host that needs a run
resumed elsewhere ends the process that holds it. A close refused because the run is incomplete keeps the hold.

**5. The mechanism, per platform, and what it does where there is none.** The runtime's exclusive open of the
lock file: on Windows a share mode the system enforces against every opener (with deletion still shared, so a
host can remove a store's directory); on Linux and macOS `flock(LOCK_EX | LOCK_NB)`, which binds every process
that opens the run through a file store. A process that writes a store's files by other means is outside any
store's contract on any platform. The hold PROVES itself: once taken, a second exclusive open from the same
process must be refused as another process's would be. Where it is admitted — a file system that cannot lock,
or a runtime with file locking switched off (`DOTNET_SYSTEM_IO_DISABLEFILELOCKING`) — the store gives the hold
back and REFUSES THE RUN (`HoldUnavailable`). Rejected: *keep running and withdraw the durability claim.* The
claim `SurvivesRestart` is about restarts, not writers, and is made when the store is built, before any run is
asked for; degrading silently would re-open the defect on exactly the storage least able to show it. The lock
file is never removed: removing it while another process has opened it but not yet locked it lets two
processes hold two files under one name. It is empty, one per run id the directory has held. Windows and Linux
are measured by `JournalStoreProcessTests`, which starts child processes; macOS runs the Linux mechanism and is
not measured, and the store's header says so.

**6. The in-memory store, and the specification.** `JournalStore.inMemory` answers the same contract by
construction: its records live in one process's memory, no other process can reach a run, and it never
refuses. The program wire specification does not move. Its open question (`PROGRAM_WIRE.md` §1 and §11.2) is
two SESSIONS running handlers against the same DOMAIN STATE: where durable state lives, and what two
interleaved handlers do to it. This decision answers a narrower one, two processes writing ONE RUN'S
JOURNAL, and the journal is a host store that is not on the wire; §10.9's `durable-journal` obligation already
runs its second process after the first has ended. Answering the narrower question says nothing about the
open one, and the specification should not read as if it did.

**Falsifiers.**

- *The runtime raises a held file's refusal as a sharing violation on Windows and as `EWOULDBLOCK` (11 on
  Linux, 35 on macOS) elsewhere.* Falsified by a runtime that reports it otherwise: the process test reads a
  raw `IOException` where it expects `RunHeld`, and the classification gains the new form.
- *The system releases the hold with the process.* Falsified by a platform that keeps a dead process's lock:
  the dead-holder case reads `RunHeld`.
- *A second open from the holder's own process is refused exactly when another process's would be.* Falsified
  by a platform whose lock binds per process rather than per open: the self-proof refuses every run there with
  `HoldUnavailable`, loudly, and the mechanism is re-chosen.

**Version.** `JournalStore` keeps its two members and no union gains a case: the surface is additive (a type
and two literals). A second process resuming a held run, and a host on storage that cannot lock, are refused
where they used to run. It rides the `0.16.0` draft, which is already breaking, and `STABILITY.md` carries the
entry.

## D73 — The op channel's refusal has a canonical STRUCTURED form: `OpRefusal` (class `refused` / `malformed` / `unavailable`, a host code, a detail) rendered into the channel's string as `<class>:<code>[: <detail>]` and read back by Program; an op-channel branch whose condition or exit assertion answers `malformed` or `unavailable` HALTS with that refusal, and only `refused` or a reason in no canonical form is the false answer; the outcome report carries a structured refusal's discriminator, the host's outcome keeps it whole; Program's own unavailable-read refusal is written in the form; the rejection type stays `string`; amends D19 §4 and D21 §2 (2026-11-21)

**2026-11-21. Phase 2828. Amends D19 §4 (the W5 ruling) and the op-axis half of D21 §2.**

**Context.** D19 §4 kept the op channel's rejection a `string` and named the crossing for a typed
refusal: render it canonically into the string, parse it back on the far side. The rejection of a seventh
type parameter stands. What the string left out has a correctness cost, which D21 §2 wrote down as a
design choice: on the op axis "the channel has two answers and no third", so `OpView.Choose` read ANY
`Error` from its entry condition as the false answer. A condition that could not be evaluated was
indistinguishable from one that evaluated to false.

**The evidence, reproduced here.** A worked example built against the released 0.14.1 ran a state-only
witness whose draft check answers a `malformed` refusal when asked before anything is loaded. Handed one
`ApplyOps` effect holding a single branch, `Choose(check, [], [delete], Some check)`, the run came back
`Committed = true`, `Flow = [Chose false]`, no diagnostic, and the delete PERFORMED under a registered op
performer. The same check as an `OpView.Require` halted with the reason. The exit assertion did not catch
it: it refused too, which is what the false arm expects. The in-repo verb witness carries the case now
(`tests/Fuaran.Program.Tests/VerbWitnessTests.fs`, "Phase 2828"): a check that raises a structured
refusal (`FileCheck.Raises`), and the branch above over a delete. Written before the change, four of its
eleven tests failed against this tree's `Choose` (the malformed and unavailable conditions, the exit
assertion, the unavailable read); after it, all pass.

**Premises checked against the tree first.** At 0.16.0, `Handler.planOps` still read the condition as
`Result.isOk (state.Stream.Apply entry tree)`, and its exit arm still read an assertion's `Error` after the
false arm as agreement. Nothing in the tree distinguished a condition that could not be evaluated from one
that was false; the premise held, and the mechanism below is built.

**1. The record: `OpRefusal = { Class: OpRefusalClass; Code: string option; Detail: string }`**, in
`Fuaran.Program.Bounded` beside `OpView`. One fixed type, no type parameter. The class is closed at three:
`refused` (the domain says no), `malformed` (the program is wrong) and `unavailable` (an input could not be
read). The code is the HOST's, in its own vocabulary; the detail is whatever else the refusal says.

**2. The form: `<class>:<code>`, then `: <detail>` when the detail is not empty.** `render` writes it,
`tryParse` reads exactly it, and `parse` is total: a text in no canonical form is class `refused` with no
code, the whole text its detail. Three choices inside it:

- **The form is strict.** A code is a non-empty token of ASCII letters, digits, `-`, `_` and `.`, written
  straight after the class's colon. So a reason that merely begins with a class word — `malformed: x`, the
  spelling the evidence's witness used — is NOT canonical, and reads as it read before. Rejected: *read a
  leading class word as the class.* It would have halted the evidence's own string unchanged, but it would
  also re-read every existing witness reason that happens to begin `unavailable:` — "unavailable: the slot
  is taken" is a domain's "no" — and the guarantee this phase gives is that a reason not written in the form
  behaves exactly as it did.
- **`render` normalises a code rather than refusing it.** A character outside the token set is written
  `-`, and an absent or empty code is written `-` (`NoCode`), which `tryParse` reads as no code. The class
  therefore always survives the crossing: an ill-written code must never turn a `malformed` refusal into an
  answer, which is the defect this entry exists to remove. `tryParse (render r)` is `r` with its code
  normalised.
- **Program's other coded strings are not re-read.** `argument-not-allowed:<arg>` and
  `return-contract:<name>` are a denial and a performer contract, not op-channel refusals, and stay as they
  are.

**3. `Choose` (amends D21 §2's op-axis sentence).** An entry condition whose refusal parses as `malformed`
or `unavailable` halts the effect with that refusal, verbatim, before either arm plans; `refused`, and a
reason in no canonical form, is the false answer. An exit assertion answering `malformed` or `unavailable`
halts with its refusal after either arm — after the true arm it is reported as the refusal rather than
wrapped as "did not hold", so its class reaches the report; after the false arm the effect used to commit.
The op axis now agrees with the dispatch axis, where an errored condition already halted ("a branch that
cannot decide is a defect, not a default", D21 §2); what the op axis keeps is that a domain's "no" is a
value, not a halt. `OpView.Require` is unchanged: it already halted on every refusal.

**4. The diagnostic, and the ruling on the report's shape: it does NOT change shape.** The host's
`HandlerOutcome` keeps a `Failed` diagnostic's reason whole, detail included: the outcome is the host's
and holds the host's own state. `HandlerReport.ofOutcome` — the only way to build a report from a run —
writes a `Failed` whose reason is in the canonical form as `Failed(capability, "<class>:<code>")`, with no
detail; every other diagnostic, and a reason in no form, is carried as before. The report gains no member,
no arm and no refusal class, and its `reason` is still a string. The specification already says what a
`Failed` reason carries for an engine failure — the discriminator only, never a message that can quote a
wire-supplied name (§6.5) — and a guard's detail is exactly such a message: a witness that interpolates an
operand puts a wire-supplied value there. So the five-artefact specification act this task would otherwise
have filed is not needed. Rejected: *a host-side field for the detail* (`HandlerOutcome.Refusal`): a record
field is breaking for every full-literal construction, and the session and durable tallies would each need
to accumulate it, to hold what the diagnostic already holds. Rejected: *a new diagnostic arm*: a closed-union
case is breaking for every exhaustive match, and the report would decode to a different arm than the outcome
held.

**5. Program's own unavailable read is written in the form.** `ReadUnavailable.refusal` — and so
`Reads.Refusal()` — is `unavailable:read-unavailable: <subject> (<cause>); …`, where it was
`read-unavailable: <subject> (<cause>); …`. A branch whose condition returns it halts and takes neither
arm (pinned in the verb witness over Program's own `Reads`). Rejected: *teach `parse` the old spelling as a
second way to write class `unavailable`.* It would have kept every byte, and left the form with two
spellings for one value for good; a one-time change of text, recorded in `STABILITY.md`, is the durable
choice.

**6. The staging model is behind, and this entry says so rather than leaving it to be found.**
`proofs/Staging.fst` models the branch's condition as `ROk? (w_apply entry tree)`: every refusal is the
false answer. `choose_plans_the_taken_arm` and `exit_violation_halts` are still true of the model and still
match the code on every refusal in no canonical form and every `refused` one, which is every refusal the
differential host's toy witness produces; they say nothing about the two halting classes, which the model
does not have. Moving the model — a class reader on the witness, a halting arm in `plan_view`, and a lemma
that a branch over an unevaluable condition halts — is deferred to its own change; until it lands, the
claims on those two theorems are narrower than the code's behaviour, by exactly §3.

**7. The ruling on stage two: `OpRefusal` should NOT become `StreamWitness`'s rejection type now.** The
breaking stage would make the state witness's `Stream` a `StreamWitness<'Op, 'Node, OpRefusal>`, so every
`Apply` returns the record and the compiler, not a convention, holds every witness to class its refusals.
The census of what moves:

- **In this repository:** the four test witnesses (`ToyDomain`, `VerbDomain`, `GridDomain`, `DocDomain`) and
  the seven test sites that override a witness's `Stream`; the differential host's model witness, whose
  `w_apply` maps the apply's error to the model's string; `Handler.planOps` and every reason it threads; the
  undo run's apply of inverses; and the journal's served refusals, which are text.
- **Outside it:** the UI tier's adapter witness (in the UI tier's repository), and every second-domain
  instantiation the earlier entries record — the verb (D19), the document pipeline (D20), the spreadsheet
  automation (D29), the actuator (D60) — each of which renders its refusals into the string today; and a
  host in another language that runs this corpus differentially, which moves only if the wire does.

Not now, for three reasons. (a) `StreamWitness` is the substrate's op-stream witness, and the same value is
a domain's op stream, where a refusal is the reason a record was not chained; fixing `'Rej` at a Program type
would put Program's vocabulary into the substrate's chain refusals for every domain that shares the value.
(b) The halt reason crosses as text everywhere it goes — the outcome, the journal, the report — which is D19
§4's argument, and it has not moved. (c) The form already carries the semantics; what the breaking stage
adds is enforcement, and the condition for paying for enforcement is evidence that the convention fails: a
witness that adopted the form and still let a `malformed` or `unavailable` condition read as false. **The
trigger to revisit** is that evidence, or a third reader of the class beyond the branch and the report. This
is a recommendation and an operator call: it is irreversible for every witness in the census, so it is
escalated, not decided here.

**What this forecloses.** A reader of the op channel that needs the class reads it through
`OpRefusal.parse`, never by matching text of its own. A witness that wants a condition to HALT says so in
the form; one that does not changes nothing.

**Falsifiers.**

- *No existing witness reason is canonical by accident.* Falsified by a reason of the shape
  `refused:<token>` / `malformed:<token>` / `unavailable:<token>` written before this version: on a branch
  it would now halt (for the last two) and on the report it would lose its detail.
- *The report's projection is the only place a run's diagnostics reach a caller.* Falsified by a host that
  serialises `HandlerOutcome.Diagnostics` directly: it would carry a refusal's detail, as it did before.

**Version.** Additive by surface: two types and their modules, no record field, no case on an existing
union. `v0.16.0` is tagged, so this advances to `0.16.1`. The behaviour a consumer pays — a branch over an
unavailable read halts, `Reads.Refusal()`'s text, and the report's `reason` for a structured refusal — is
listed in `STABILITY.md`.

## D74 — A document names its own type at the ROOT, and the root is read FIRST: the handler, outcome, invocation and logic-tree-reference readers refuse a root `$type` that names another document, names nothing, is absent or is not a string, as `missing-member`, before any other member is examined; the refusal names the document expected and never echoes the tag; the program wire specification states the rule (§2, Appendix A) and the corpus pins it for all four documents (2026-11-21)

**2026-11-21. Phase 2449.**

**Context.** A differential run of the Rust core against this repository's reference, over the toy
subject's corpus and twenty thousand deterministic mutations of it, found 194 accept/reject disagreements,
and 137 of them were one case: this repository ACCEPTED an outcome, an invocation or a logic-tree
reference whose root `$type` named a different document, and the Rust core refused it. No vector pinned
either reading, so both hosts conformed and the corpus could not tell them apart. That is a parser
differential: two readers acting on different documents built from the same bytes.

**Refuse or accept — the reading.** The text already decided it; only the corpus and this reader had not.
Each of the four documents' member tables gives `$type` as required with a single admitted value (§4.1
`"Handler"`, §6.3 `"HandlerReport"`, §8.3 `"Invocation"`, §9.2 `"LogicTreeRef"`); every schema in the
specification's `schemas/v2/` holds it as a `const`; and this repository's own handler reader already
refused a foreign root. A reader that accepts a foreign root is therefore the defect, and the Rust core
does not move.

**The class is `missing-member`, not a new one.** The required discriminator, with the one value its
table admits, is not there — which is what `missing-member` already says of a required member. Both hosts
already raised it for this case wherever they raised anything (the handler here; all four documents in
the Rust core), so a new class would have moved every host and every pin for a distinction no reader acts
on.

**The root is read first.** Read after §2.9's member check — as this repository's handler reader did — a
whole document of another kind is refused as `undeclared-member` here and `missing-member` there: both
refuse, and the class still differs, which the differential reports and the corpus would pin as a
failure. `ProgramWire.requireDocument` reads the root before anything else, and the four readers call it
first. The detail is `the document is not <what>`: the tag the document chose is wire-carried and is not
echoed (§4.4), so the handler reader's old `'<tag>' is not a handler document` goes with it.

**The corpus.** One `reject-root-type` vector per document, each a valid document's members under another
document's discriminator, so it carries one defect: `toy-outcome/` and `toy-handler/` at the toy subject,
`handler/` at the referenced subject (whose host already refuses it on its released packages), and
`invocation/` and `cross-layer/` for the two vocabulary-free documents. The referenced subject's outcome
counterpart is not carried yet, and §10.7 records why, exactly as for the non-empty rule (D66): its host
reads the outcome through a release that predates the rule.

**Coordination the corpus cannot carry.** The two vocabulary-free vectors are certified at BOTH subjects,
and the referenced subject's host reads them through a released Program package. Until it pins a release
carrying this reading (0.17.0 or later) those two vectors are red there. They are not split off: the
specification's routing rule (§10.7) says such a vector waits beside the hosts' work, and the landing of
the specification's change is held to the release and the pin raise accordingly.

**Measured.** The differential leg, re-run over this change's corpus (seed 2269, 20 000 mutations: 20 101
inputs, 80 404 verdicts under the four claims), against a reference built before this change and then against
this one. Class A, an accept/reject disagreement on an outcome, invocation, logic-tree reference or handler whose
parsed root `$type` is not that document's, counted 358 before (124 outcome, 124 invocation, 110 reference) and
**0** after. Accept/reject disagreements overall went from 394 to 36; the 36 are the other classes the first run
recorded (a referenced value one reader reads and the other refuses, and the canonical-bytes profile), untouched
here. Refusal-class disagreements, which the leg reports without failing, went from 2 582 to 946: reading the
root first is what moved them.

**What did not move.** The server-effect reader (its root names an arm; rule 6 refuses an unknown one as
`unknown-effect-arm`), every other refusal class, every round-trip vector and golden, the journal and the
demanded document. The version moves to 0.17.0 (breaking in behaviour, additive in surface), with Phase
2828's draft riding it, as `STABILITY.md` records.

## D75 — The query-schema check, the argument policy and the halt reason ASK the evaluator package: what a step answers, reads of its input and of its other tables, and is called (`SchemaWalk.ofTransform`, `readsOf`, `peerReadsOf`, `namesMustMatch`, `Transform.verbName`), which tables it reads (`Transform.sourcesOf`) and what an evaluation error is called (`EvalError.kind`) are that package's facts; no source here names a case of its pipeline or its error, and a source test holds that; a finding names a step by its wire tag; the walk's knowledge types are that package's (2026-11-29)

**2026-11-29. fuaran#2878, over fuaran-core#739 and #743.**

**Context.** `Fuaran.Program.Bounded/Schema.fs` carried its own copy of the evaluator package's pipeline
schema reasoning, one case per step: `verbOf`, `readsOfTransform` and `ofTransform` each matched every step
with no catch-all, and the output walk duplicated the package's public `SchemaWalk`. So every new step broke
this repository's build: the raise to Core-Compute 0.47.0 failed (FS0025) on its two new steps. The copy was
wider than that file: the argument policy's reading of the tables a step reads (`refsOfTransform`), the checks
of a step's second table (a join's right-hand keys, a union's peer columns) and the halt reason's discriminator
(`QueryFault.evalErrorKind`, one arm per evaluation error) were copies too, hidden at first because the server
package never compiled behind the first one's errors. Teaching Program the new steps would have been the wrong
fix — Program would know about a clustering, and the next step would break it again.

**The ruling.** Program names no case of the evaluator's pipeline or of its evaluation error. Every fact about a
step or an error comes from the package: fuaran-core#739 published what a step reads and what it is called, and
fuaran-core#743, filed for the three remaining copies, published what a step reads of its other tables, whose
names a set operation's input must match, which tables a step reads, and an error's discriminator. What stays
here is Program's own: the report (`QuerySchemaReport`), its findings, the reader harvest (`readersOfTree`), and
the check that holds each step's reads against the knowledge before it and against each peer's, and the readers
against the knowledge at the end, in the walk's general terms (closed or at-least) and never a particular
step's. Program's `ColumnKnowledge`, `SchemaKnowledge` and `Schema` module go, the package's types taking their
place. `DecouplingTests` reads the case names of both unions from the package and refuses any source under
`src/` that names one; it holds no exception.

**What follows from it, recorded rather than avoided.**

1. **A step's name is its wire tag.** A finding spells a step as the package does (`groupBy`, where Program
   printed `GroupBy`); the operator ruled for the package's spelling over a Program-side re-casing, which would
   have been a second convention for one name.
2. **The peer check is the package's, so it is no longer the union's alone.** Program may not single out a step,
   so the ordered-names check runs for every step `namesMustMatch` names — `Intersect` and `Except` as well as
   `Union`, which the evaluator refuses on the same terms — and the finding is generalised from
   `UnionColumnMismatch` to `PeerColumnMismatch`, carrying the step's name. A prediction's model table is held
   to `peerReadsOf` as a join's right is.
3. **The walk is the evaluator's current one.** A `Sort` key and a `Window`'s partition and order keys are
   required reads (the evaluator refuses them by name); a `Semi` or `Anti` join contributes no right-hand
   columns, and a colliding right column takes the evaluator's first free suffix (`x_right_2` where `x_right`
   is taken), so a reader of a column the old walk invented is refuted; and every open-walk reason is the
   package's wording.
   Each change refuses before it runs a handler that halted when run, and no handler that ran.

`STABILITY.md` 0.18.0 lists each change a consumer meets.

## D76 — An INDETERMINATE step can be RECONCILED by the host: an act on the run's journal (`Journal.reconcile`), taken between runs, records at the step's ordinal who decided and whether the effect committed (`JournalPhase.Reconciled`, with the answer for a committed one); a resume serves a committed answer and reaches no performer, and performs a step not committed once at its ordinal; the evidence stays the host's and the answer is carried as its word, unchecked; a reconciliation of a step that is not undecided, of one already reconciled, of a completed run, or naming nobody, is refused and appends nothing; a run that stops on an undecided step writes no invocation marker, so it stays resumable; the facets read no reconciliation; the staging model does not move (2026-12-01)

**2026-12-01. Phase 2904.**

**Context.** A step the journal holds as `Attempted` with no result is INDETERMINATE (D12): the effect may have
committed and may not, and the journal and the effect are not one transaction. A resume that met one had three
courses, keyed by the performer's declaration and one setting (`Durable.fs`, the `JournaledStep.Indeterminate`
arm): a performer declared `Idempotent` is re-invoked freely; under `acceptingIndeterminateReplay` any other is
re-invoked and an override recorded; otherwise the step is refused, `durable-indeterminate-step`. The last two
are the two hazards D12 names: refusing may lose, re-invoking may duplicate. A host that has since learned what
happened, from the system the effect commits in, had no way to say so. The append port would take a
hand-written `Completed` record, which a resume serves, but that record is indistinguishable from a performer's
answer and names nobody; it is the forgery this decision replaces. And a run that stopped on the refusal wrote
the invocation marker ("uncommitted"), so it was COMPLETE: the store could retire it, and nothing could resume it.

**The ruling.**

1. **The record.** `JournalPhase.Reconciled of actor * Reconciliation`, where `Reconciliation` is
   `Committed of answer` or `NotCommitted`. `actor` is the host's own name for whoever answers for the
   decision: a person, a reconciler process, a runbook. It is required and never blank. The record carries the
   capability and subject the step was attempted under, so the divergence check reads it as it reads the
   attempt. It is stored as its own arms, `ReconciledCommitted` (`actor`, `value`) and `ReconciledNotCommitted`
   (`actor`), and `describe` tags it `reconciled-committed` / `reconciled-not-committed`. So the journal tells
   it apart from a completion (the performer answered: `completed`) and from an override (a second
   `attempted`, then the performer's answer), which re-invoked without knowing.
2. **The reading.** `Journal.stepOf` reads a reconciliation as a result for the attempt it reconciled, under the
   rule that the newest result wins: committed reads as the step's value (`JournaledStep.Value`), not committed
   as a step never run (`JournaledStep.Unrun`). A step attempted again after a not-committed reconciliation is
   indeterminate again, in its own right, and that attempt may be reconciled. `JournaledStep` gains no case.
   The interpreter needs nothing new: it already serves a value, and performs an unrun step through the
   divergence check, the operator controls and the attempt record an unrun step meets. A committed answer to a
   plan-phase step with a standing condition (D70) is checked as any served answer is.
3. **The evidence: the host's, and not carried.** Program does not learn how the host came to know, and records
   no evidence. A committed reconciliation carries the ANSWER, the value the resume serves, as the host's word.
   It is not checked by a contract declared at registration, as an op performer's receipt is (D24): the receipt
   contract is over the planned state, the op and the receipt, the planned state exists only inside a run, and
   the reconciliation is taken between runs, where there is none. Nor is a served answer ever re-checked,
   whoever recorded it. What stands in for the check is accountability: the actor is named, the record is its
   own arm, and an answer a resume cannot use fails there as a recorded one does (an op stage's answer that is
   not an encoded receipt is refused `op-receipt-malformed`).
4. **The entry point: an act on the journal, not a service on the run.** `Journal.reconcile journal invocation
   step actor verdict`, over the `EffectJournal` port, so over any store's journal (`JournalStore.Journal`).
   The knowledge arrives out of band and after the run stopped, and the stopped run's outcome already names
   the step. A service asked during a resume, as a standing condition is, would make every resume ask a host
   that may not know yet. Under the file store the act's read takes the process's hold on the run (D72). The
   act reads, then appends; a host that resumes the same run from the same process while reconciling it
   carries the one-writer obligation, as for any journal it writes itself.
5. **The refusals.** Each appends nothing and names its class: `journal-reconcile-no-actor` (a blank actor),
   `journal-reconcile-run-complete` (the run holds its invocation marker: a complete run's replay reaches no
   performer, and the marker would no longer say what the run did), `journal-reconcile-already-reconciled`
   (the step's newest record is a reconciliation), and `journal-reconcile-not-indeterminate` (the step reads
   as unrun, or as decided by its performer).
6. **A run that stops on an undecided step stays RESUMABLE.** It writes no invocation marker, as a run that
   stops on a retryable refusal does (D69 §5), so `JournalStore.Close` refuses to retire it
   (`journal-store-run-incomplete`) and the resume after a reconciliation goes on with it. A resume of it that
   is not reconciled refuses the same step again and performs nothing. `Journal.indeterminate` reads the
   undecided ordinals from the store alone, as `Journal.retryable` reads the retryable ones. This amends D69
   §5's three ends: the uncommitted run that will never pass is the one with `Retryable` AND `Indeterminate`
   empty. A journal an earlier version sealed this way is not reopened: its reconciliation is refused
   `journal-reconcile-run-complete`.
7. **The facets read no reconciliation.** A reconciled step is observed once in its run, ON THE HOST'S WORD
   about that step, which nothing here can check. The derivation is a claim about the placement. Under the
   refusing policy a run that stops on an undecided step stays stopped until a host acts, which is the loss
   `AtMostOnce` names. So a performer that is not declared idempotent does NOT reach `ExactlyOnceEffective` by
   being reconcilable, and `Facets.ofEffect` says so. A host declaration that it reconciles every undecided
   step was considered and refused: it would be a promise about future acts with no deadline, which the facet
   could neither check nor bound.
8. **The model is not moved; the reconciliation is recorded on the ladder as NOT CLAIMED.** The staging model
   takes the journal as a decided reading per ordinal (`j_step`, `Journal.stepOf`), and the journal's writes
   are the host's port, outside it. A reconciled step reads to it as `JValue` or `JUnrun`, which
   `replay_serves_completed` and `replay_unrun_is_perform` already govern; `indeterminate_refused_by_default`
   and `indeterminate_reinvoked_only_by_name` are untouched and stay true of every step still undecided. The
   reconcile act and `stepOf`'s reading of its record are production's, pinned by `DurableInterpreterTests`
   (one case feeds each reading to the extracted model's journal adaptor), not proved. Every `.fst` is
   unchanged.

**What did not move.** The default still refuses; `acceptingIndeterminateReplay` still re-invokes and records an
override; `JournaledStep`, `DurableOutcome` and `DurableServices` keep their shapes; the program wire
specification does not move, since a journal is a host document (D61); a journal with no reconciliation reads,
renders and describes byte for byte as before. An older reader refuses the new arms as an unknown journal phase
rather than serving them.

**Class.** Breaking: `JournalPhase`, a closed union a consumer matches, gains a case, and a run that stops on an
undecided step is no longer complete. `v0.18.0` is tagged, so the slot advances to 0.19.0. `STABILITY.md` 0.19.0
lists what a consumer meets.

## D77 — A signed pair can say WHERE and WHEN it is valid: the signer may bind it to an audience and a half-open validity interval in seconds since the Unix epoch, carried inside the preimage as version 2 of the signed record, so a bound and an unbound pair can never share a preimage; verification takes what the host asks as one value (`BindingCheck`: neither check, or the audience it is with its own clock reading) and judges the binding only after the signature has made it the signer's; a wrong audience, an early reading and an expired one are refused by name, and so is a check an unbound pair cannot answer and a bound pair verified with neither check; an unbound pair verifies as before when neither check is asked for; no clock and no cryptography enter this repository (2026-12-01)

**2026-12-01. Phase 2905.**

**Context.** D15 signs the PAIR (canonical tree hash, demanded document bytes) and nothing else. Its preimage,
`{"kind":"signed-demanded","version":1,"treeHash":…,"envelope":…}`, names no host and no instant, and `verify`
reads none, so a pair verified on every host that held the key, at any time: one signed for a test host verified
in production, and one signed last year verified today. The signature said that a key vouched for the pairing;
it could not say for whom, or for how long. A person who co-signs a plan before it performs vouches for a host and
a period, and the record had nowhere to put either.

**The ruling.**

1. **The binding is one block, all of it or none.** `EnvelopeBinding` is `{ Audience; NotBefore; NotAfter }`,
   and a record carries `Binding: EnvelopeBinding option`. Two independent members were considered and refused:
   an audience without an interval leaves "signed last year, verifies today" open, an interval without an
   audience leaves "signed for test, verifies in production" open, and the four shapes of two optional members
   would each need its own reading at every verifier. A signer that wants a long-lived pair says so with a long
   interval, in the record, rather than by leaving a member out.
2. **The units.** The audience is an exact string, compared byte for byte; Program reads no structure in it.
   Instants are SECONDS since the Unix epoch, UTC, as `int64`: the signer and the verifier are different hosts,
   so the unit is fixed here rather than left to the host as the windowed limit's is (D52 reads its own host's
   clock in its own unit; this number crosses hosts). The interval is half-open, `NotBefore <= now < NotAfter`.
   On the wire an instant is canonical decimal TEXT, read by `ArgumentPolicy.integerOf`, because the document's
   integer is 32-bit and a clock reading is not; that is the call the windowed limit's counters made, and the
   reading is the same Fable-clean one, so the bounded package stays Fable-clean and one number has one
   spelling. The range is the eighteen digits that reading admits, ±(10^18 − 1).
3. **The preimage: version 2 of the same record.** An unbound pair's preimage is version 1's, byte for byte, so
   every pair signed before this ruling still verifies. A bound pair is written at `BoundVersion` = 2 with the
   three members after `envelope`: `"audience"`, `"notBefore"`, `"notAfter"`. A bound and an unbound preimage
   therefore differ in the `version` member, which every reader reads before any other, and could not coincide
   even without it, since each member is an escaped string in a fixed order. A new kind was considered and
   refused: the record is still the signed demanded pair, and an older reader meeting version 2 is told the
   truth ("this reader reads version 1; the document declares 2"), which is the refusal it should give.
4. **The decoder reads both versions, each with its own member set.** A version-1 record carrying a binding
   member is refused `undeclared-member`, never read as unbound, since the binding would be dropped unseen. A
   version-2 record carries all three members, its instants in canonical text only (`wrong-type` otherwise),
   and a binding no host could accept, an empty audience or an interval holding no instant, is refused
   `not-canonical`: no signer here writes one.
5. **Signing.** `sign`, `signAddressed`, `ServerDemanded.sign` and `ServerDemanded.signWithRegistry` take
   `binding: EnvelopeBinding option`. A binding that could never verify is refused before the sink is asked,
   `SignRefusal.BindingUnusable`, so no key vouches for a record no host could accept.
6. **Verification takes what the host asks as ONE value.** `verify`, `verifyAddressed`, `ServerDemanded.verify`
   and `ServerDemanded.verifyWithRegistry` take `check: BindingCheck`, which is `Neither` or
   `Within(audience, now)`. The request and the value it reads are one argument, so a host cannot ask for a
   check and leave out what the check reads; the clock reading is the host's, passed as a number, so no clock is
   read here (D15).
7. **The order, and why the binding comes last.** `NoKey`, `ForeignKey`, `EnvelopeDrift` and `BadSignature` keep
   their order. The binding cannot be recomputed, so the CARRIED binding goes into the recomputed preimage and
   the signature decides whether it is the signer's; only then is it judged against the check. So a tampered
   audience or interval is a `BadSignature`, even when the tamper would have passed the check, and nothing
   carried is judged before the signature has made it the signer's. Grafting a binding onto an unbound
   signature, or stripping one from a bound signature, is a `BadSignature` for the same reason.
8. **The refusals, five, each carrying what was expected and what was signed.** `WrongAudience(expected,
   signedFor)`, `NotYetValid(now, notBefore)` and `Expired(now, notAfter)` are the three the binding exists for.
   `Unbound(expectedAudience, now)` refuses a host that asked to check what an unbound pair cannot answer, and
   `UncheckedBinding(signed)` a bound pair verified with `Neither`: the record asks for checks the host supplied
   nothing to make. Both are refused rather than passed, on `NoKey`'s ground: a check that degrades quietly is the
   check an operator believes they ran. An unbound pair under `Neither` verifies exactly as it did before this
   ruling. `VerifiedEnvelope` gains `Binding`, the one carried fact it holds, there only because the signature
   verified over it and the check accepted it.

**What did not move.** D15 stands: verification is by recomputation, the signature attests the pairing (now the
pairing and its binding) and not the effects, the signer is the host's sink and the crypto the host's verifier, and
no cryptography enters this repository. No trust decision about the key, or about who may claim an audience, is
made here. The demanded document and its wire do not move; the program wire specification does not carry the
signed record and does not move.

**Class.** Breaking: the signed record and `VerifiedEnvelope` each gain a field, `SignRefusal` gains one case and
`VerifyRefusal` five, and every sign and verify function gains an argument. The surface guard over
`Fuaran.Program.Bounded` reports ten members removed or retyped and eleven added-but-breaking, and over
`Fuaran.Program.Server` four retyped. It rides the 0.19.0 draft (Phase 2904), whose class is already breaking.
`STABILITY.md` 0.19.0 lists what a consumer meets.

## D78 — A bound signed pair can NAME the pair it replaces: the binding gains an optional last member, `Predecessor`, the digest of the replaced pair's preimage in the tree hash's own `sha256:` form, inside the preimage, so a tampered predecessor is a bad signature and a pair that names one never shares a preimage with one that does not; only a bound pair can name one, and a pair that names none claims to replace nothing; a total lineage check (`SignedEnvelope.lineage`) answers whether a successor names exactly the predecessor a host holds, refusing a wrong one and a missing one by name, and verifies neither signature; every pair signed before this ruling, at version 1 and version 2, is byte for byte as it was (2026-12-01)

**2026-12-01. Phase 2906.**

**Context.** D77 lets a signer say where and when a pair is valid. Two signed pairs for two versions of one program
were still unrelated documents: nothing in either said that the second replaced the first, so a host holding both
could not tell a replanned program from an unrelated one signed by the same key. The premise was checked at the
working head, with Phase 2905 landed: the record, its binding, the preimage and the decoder's member sets named
no other signed pair.

**The ruling.**

1. **What the digest is taken over: the predecessor's PREIMAGE, not its signature.** `SignedEnvelope.digest` is
   `sha256:` and the SHA-256 of `preimage treeHash envelope binding`, over the members the record carries. The
   preimage is exactly what the predecessor's signer vouched for, and nothing else: the key id and the signature
   are outside it. Taking the signature too was considered and refused. A signature is the host's crypto's bytes
   and need not be deterministic, so one statement re-signed, or counter-signed under a second key, would answer
   to several digests; and whether a pair was vouched for, and by whom, is `verify`'s answer, which the host asks
   of the predecessor separately. The digest names WHAT was vouched for. The hash is the one the record already
   uses for the tree, `Fuaran.Core.Hash.sha256Hex`, rendered as the tree hash is (`ProgramWire.ContentAddressPrefix`),
   so it is Fable-clean and the same bytes on every runtime; no new hash and no cryptography enter this
   repository. A record whose carried bytes were re-serialised after signing is a different record, and its
   digest says so.
2. **Where it enters the preimage: the binding's optional LAST member.** `EnvelopeBinding` gains
   `Predecessor: string option`, rendered after `notAfter` as `"predecessor"` when present and not at all when
   absent. The record stays at version 2: a bound pair that names no predecessor renders version 2's bytes
   exactly as D77 wrote them, so every bound pair signed before this ruling still verifies, and a pair that names
   one renders a strict extension of them, each member an escaped string in a fixed order, so the two can never be
   the same preimage. A version 3 for the same fact was considered and refused: it would add a version for one
   optional member, and the next optional member would need a fourth. Unlike D77's block, the predecessor is
   optional within its block, because "this replaces nothing" is a true and common statement, where an audience
   without an interval was a hole.
3. **Only a bound pair names a predecessor.** A replacement is a statement made to an audience from an instant
   on: the successor's interval is what tells a host when the replacement holds, and its audience for whom. An
   unbound pair is valid for every host at every instant, so "this replaces that" would be claimed for all of
   them forever, and a host could act on nothing in it but the digest. Carrying the predecessor inside the
   binding makes an unbound successor unrepresentable rather than refused, and it leaves version 1 closed: its
   member set does not move, and a version-1 record carrying a `predecessor` member is refused
   `undeclared-member`, never read as unbound, on D77's ground. A signer that wants a long-lived successor says so
   with a long interval.
4. **What a host reads when none is named.** `Predecessor = None`, and every unbound pair, claims to replace
   nothing. That is the record's statement, not evidence that nothing came before it: an origin of a line and a
   signer that did not say read alike. The lineage check refuses such a successor `NoPredecessor` when the host
   expected a predecessor.
5. **The lineage check.** `SignedEnvelope.lineage successor predecessor : Result<unit, LineageRefusal>` is total
   over both records. It compares the predecessor named in the successor's binding with `digest predecessor`, and
   answers `Ok ()`, `NoPredecessor held` (the successor names none) or `WrongPredecessor(named, held)` (it names
   another), each carrying the digest of the pair the host holds. It verifies NEITHER signature, and its doc
   comment says so: a host verifies each pair with `verify` first, the successor's signature being what makes the
   name it carries the signer's and the predecessor's what makes the digest name a pair someone vouched for. It
   keeps no chain, decides no current pair and carries no state forward: those are the host's.
6. **Signing and reading.** A predecessor that is not a `sha256:` content address is refused at sign,
   `SignRefusal.BindingUnusable`, before the sink is asked (D77's rule 5, extended); the decoder reads the member
   only at version 2, as a content address, and refuses any other value `wrong-type` at `predecessor`.
   Verification does not move: the carried binding, now with its predecessor, goes into the recomputed preimage,
   so a tampered, grafted or stripped predecessor is a `BadSignature`, judged before anything carried is believed.

**What did not move.** D15 and D77 stand. Version 1 and version 2 without a predecessor are byte for byte as they
were, in the preimage, the encoded record and the signature; `BindingCheck`, `VerifyRefusal` and
`VerifiedEnvelope`'s shape do not move. The demanded document, its wire and the program wire specification do not
move.

**Class.** Breaking, riding the 0.19.0 draft, whose class is already breaking (D76, D77): `EnvelopeBinding` gains a
record field, which the surface guard over `Fuaran.Program.Bounded` reports as one constructor retyped and one
field added-but-breaking; `LineageRefusal`, `SignedEnvelope.digest` and `SignedEnvelope.lineage` are additive. The
surface over `Fuaran.Program.Server` does not move. `STABILITY.md` 0.19.0 lists what a consumer meets.

## D79 — A step that moves the PLAN and reaches nothing in the world is a VIEW of the op, not a second way to read: `OpView` gains `Load`, an op planned exactly as an edit is (applied, gated, policy-checked, in the demanded document, on the undo trail) and never staged, so no performer is handed it and `Performed` and `Receipts` name only what reached the world, under both interpreters; a read the load makes of the world goes through the entry reader D39 already gave the plan; giving `Handler.runWith` an entry reader was considered and refused, because the direct interpreter already has the live one and the read would still be spelled as a staged op (2026-12-05)

**2026-12-05. Phase 2829.**

**Context.** A verb whose first step only LOADS into the plan what it will then write — the archive worked example's
`Load` of the report it rewrites — could view that step only as an `OpView.Edit`, the one shape that moves the
state. Under a registered op performer every edit is staged and performed, so the performer was handed the load
and answered an empty receipt: the run reported `Performed = ["ApplyOps"; "ApplyOps"; "ApplyOps"; "ApplyOps"]` and
four receipts for three file operations, and its dry run, which touched nothing, reported one performed op and one
receipt. The in-repository verb witness had the same defect in miniature: its `Read` was an edit, its performer
answered a receipt naming the path it "read", and the archive handler reported four performed ops for three acts.

The premises were checked at the working head. `Durable.runReading` hands the witness an `EntryReader`, and a typed
read (`Reads`, answering `Read<'T>`) goes through it; `OpView` is a closed union of six cases. `Handler.runWith`
takes no reader, which was the premise for option (b) below, and it is true only in a narrow sense: the reader is
not a parameter of either interpreter but a member the host closes its witness over, and under the direct
interpreter that reader is `EntryReader.live` by D39's own design. Both interpreters stage through the same fold
(`Durable.runWith` is `Handler.runWith` with a journalling performer), so the durable interpreter stages and
journals the load as an `ApplyOps` stage today, exactly as the direct one performs it.

**The two options, and what each does.**

(a) **A view case for an op applied while planning and never staged.** `Performed`: a load is never staged, so it
is never a perform-phase entry; in memory, where the apply is the effect and `Performed` names `ApplyOps` once per
effect at plan time, nothing changes. `Receipts`: no performer is asked, so none is earned. The demanded
document: an op's reach reaches the document through `ServerArgumentPolicy.reachOfOp`, over the op and every op
`OpView.beneath` it, whatever its view, so a load's reach stays in it with no change to the projection. The argument
policy reads the same function, so an off-list load refuses the effect at the gate, before the first op plans.
The read itself: the load's `Apply` reads the world through the entry reader, as any plan-phase read does — live
directly, journaled under `ReadEntry` and served on resume by `Durable.runReading`. One read mechanism, unchanged.

(b) **The direct interpreter gains the entry reader the durable one has, so a read is declared and never spelled as
an op.** As stated, it changes nothing: the direct interpreter's entry reader is already the live one, and a read
made inside an op's `Apply` is still made by an op the witness views as an edit, which both interpreters stage.
`Performed` and `Receipts` would still count the load, under both. For (b) to remove the read from the op stream,
the read would have to be declared OFF it — a handler member or a stage kind that loads a value into the state
before or between the stages. That is a second read mechanism beside the entry reader, which the phase was told
not to build; its reach is not an op's, so the demanded document and the argument policy would each need a second
source of reach, and the rule that the document and the enforcement are one enumeration would rest on keeping two
in step; and a declared read has no position in the op sequence, so it could not follow a guard, sit in one arm of
a branch, or read the address an `Each` element substitutes — each of which an op can. It would also need a wire
form in the handler document.

**The ruling.**

1. **(a).** `OpView<'Node, 'Op>` gains `Load`, declared last. What an op IS to the handler is the view's to say —
   `Require` is the precedent, a shape that is applied and never staged — and "this op moves the plan and reaches
   nothing a performer would have to do" is a fact about the op, not about the read inside it. The entry reader
   stays the one way a plan reads the world; the view says only whether the op that reads is performed afterwards.
2. **A load is an edit in every respect but staging.** `Handler.planOps` applies it against the state as of its
   position, so a later op and a later stage read what it loaded; records it on the undo trail with the state it was
   applied to; and stages it under no performance. `Undo.defectsOfOps` reads its undo class as an edit's, because
   it moved the planned state and an undo of the plan must undo that too; `ProgramWire.replayDefectsOfOp` classifies
   it as an edit and a guard are classified; `OpView.beneath`, `scopeDefects`, `iterations` and `values` treat it
   as an edit, with nothing beneath it. Making a load NOT an undo step was considered and refused: the plan's state
   moved, and the drift check — that the inverses fold the committed plan back to the entry state — would fail on
   every plan holding a load whose effect was left in place.
3. **The obligation on the witness**, stated in `docs/generic-tier.md` §3.5: an op it views as a load reaches nothing
   a performer would have to do. If dropping the op from the perform phase would leave the world short of
   something the plan says happened, the op is an edit. Program cannot check this, as it cannot check that an
   edit's reach covers what its performer touches; it is the same kind of declaration.
4. **Declared last, so no other case's tag moves.** Placed beside `Edit`, it renumbered `Require` and every flow
   shape, which the surface guard reported as five cases removed and six added. Last, the guard reports the one
   added-but-breaking case and its tag literal: a consumer built against the six-case union and run without a
   rebuild meets an unmatched case, never a renumbered one.
5. **The staging model is behind, and this entry says so rather than leaving it to be found.** `proofs/Staging.fst`
   has no plan-only op: its `op_view` is `OEdit`, `ORequire` and the flow shapes, and every theorem over the
   `ApplyOps` arm is stated over those. They remain true of the code for every view the model has; they say nothing
   about a load. The differential test's translation into the model refuses a load (`invalidOp`) rather than
   translating it as something it is not; no toy composition views one. `performer_handed_the_plan` — the state
   handed with the last op performed is the plan — now holds when no load follows the last edit, as
   `ServerEffect.fs` says. Moving the model — an `OLoad` in `op_view`, its clause in `plan_view` and `trail_view`,
   and a lemma that a load stages nothing — is its own change, with the prover this repository pins. Until it
   lands, the exclusion is a `policy` row on the proof ladder, `op-view-load-not-modelled` in `proofs.json`.
   _Closed by Phase 2979 (D84): `op_view` has `OLoad`, `plan_view` and `trail_view` their clauses,
   `load_stages_nothing` is proved, `performer_handed_the_plan` is restated to name the plan as of the last
   edit with the final-state reading as a corollary, and the row is retired._
6. **Coordination with Phase 2579 (a read that refreshes).** Nothing here forecloses it. A refresh is a property of
   the READ — what the entry reader serves, and what the journal records on the read's entry — and a load is a
   property of the OP. A load whose read refreshes a cache is still never staged, and its refresh is whatever 2579
   rules it is; whether 2579 makes the refresh a field on the read record or a case of the read kind, the view
   carries no payload that either would have to agree with.

**Migration.** Nothing moves until a witness views an op as a load. A witness that changes a step's view changes
what its runs perform and journal: under the durable interpreter a run recorded with the step as an edit holds an
op stage at that ordinal, and a resume under the new view stages the next op there, so the replay is refused as a
divergence (`durable-replay-divergence`, the subject differing) and never served the wrong record. Pinned in the verb
witness's tests. A host drains such runs before it changes the view.

**What did not move.** `Edit`, `Require`, the flow shapes and their tags; the in-memory placement; the gate, the
argument policy and the demanded document and its wire; `OpPerformance`, `OpPrefix`, `OpReceipt`, `Receipts` and the
journal's records; the program wire and its specification, which carry no view; every `.fst`.

**Class.** Breaking, riding the 0.19.0 draft, whose class is already breaking (D76): the surface guard over
`Fuaran.Program.Bounded` reports `OpView.Load` as one added-but-breaking union case and its tag literal as additive;
the surface over `Fuaran.Program.Server` does not move. `STABILITY.md` 0.19.0 lists what a consumer meets.

## D80 — The argument policy bounds a path by its PREFIX: `AllowPrefix(argument, prefixes)`, matched ordinally on the value as carried, the prefix ending at a `/`, a `..` segment refused rather than normalised; no deny form yet; the clause rides the demanded document at version 16, which is Program's own document and not the program wire's, so the specification does not move (2026-12-05)

**2026-12-05. Phase 2830.**

**Context.** A deployer who wants "anything under `archive/`" had two spellings and neither was the bound. An
`AllowList` over the paths that exist names a universe read BEFORE the run, which is stale the moment a handler
writes a new file under the directory and then addresses it — the staleness Phase 1975 answered from the
other side with `DenyList`. A `DenyList` of everything else has no finite spelling. The policy needed a clause that
admits a SUBTREE.

**Premises checked against the tree first.**

- **Refuted: the clause moves the public wire specification.** The shard asked for `PROGRAM_WIRE.md`, its schemas,
  its emitters and `wire-fixtures/manifest.json` to move with the codec. They carry no demanded-document vocabulary:
  no clause discriminator, no refusal token, no `allowList` / `denyList` / `atMost` anywhere in the normative text,
  the schemas or the manifest. The one mention, §11's open list, says the demanded-effect projection is
  deliberately NOT a family of the specification — its envelope (`kind`/`version`, declaration-ordered members)
  predates it, and governing it is future work. The demanded document is encoded by `Demanded.encode` under its OWN
  version (`Demanded.Version`), and its conformance corpus is this repository's
  `conformance/demanded-effect-projection.json`. So the clause lives in Program's demanded document and its version
  alone; the specification repository is untouched, and no specification section is invented to satisfy the
  shard's wording. D55 found the same of `atLeast` and `required`.
- **Held: the check sits beside the clauses.** `ArgumentPolicy.check` is in `Demanded.fs` (Phase 2440, D59), and
  `ServerArgumentPolicy.check` reads an effect into it, so one arm there decides the clause at the gate's position
  for every placement.
- **Held: a widened prefix is drift.** `SignedEnvelope.verify` compares the recomputed projection with the signed
  one as documents and reports a capability's whole clause set as excess and shortfall when it differs, so no
  code moves there; a test pins it (`HandlerDocumentTests`, "a widened path prefix is drift").

**The clause.** `ServerConstraintClause.AllowPrefix(argument, prefixes)`, appended last so `clauseOrder` extends
(ordinal 10) rather than renumbering. Every value the effect carries under `argument` must be under at least one
prefix. It is vacuously true where the effect names nothing under the argument and refuses under the allow-list's
token, `argument-not-allowed:<argument>`, naming the argument and never the value — the allow-list's reading
exactly, now written once as `everyValue`, which `AllowList`, `DenyList` and the integer bounds share. An EMPTY
prefix list is a real declaration that admits no value, as an empty permitted list is.

**The matching rule** (`ArgumentPolicy.underPrefix prefix value`, public so every port matches one rule):

1. **Ordinal, on the value exactly as the effect carries it.** No case folding, no Unicode normalisation, no
   percent-decoding, no separator conversion. A second spelling of one path would pass the bound under one reading
   and reach the performer under another — R2's argument for a number (D25). The obligation this puts on a
   performer is the one R2 put: it acts on the value it is handed, never a decoded form of it.
2. **The prefix ends at a separator.** `archive` and `archive/` both admit `archive/x`, and neither admits
   `archive-old/x` or `archivex`. A prefix that does not end in `/` also admits the value equal to it (the directory
   itself); one that does, does not admit the bare name. An EMPTY prefix admits nothing: a bound with no extent is
   not "everything", and a host that means everything declares no clause.
3. **A `..` segment is refused, never normalised.** A value with any segment equal to `..`, splitting on `/` and on
   `\`, is under no prefix. Normalising would make the gate a path resolver whose answer the performer's own
   resolution need not share (symbolic links, a host that reads `\` as a separator); refusing is the reading that
   cannot admit an escape. Splitting on `\` too refuses more than a `/`-only host needs, which is the safe side. A
   `.` segment and an empty one are left alone: neither moves a resolved path out of the subtree.

**The deny form: not added.** A `DenyPrefix` ("anything except under `secrets/`") is the obvious symmetry, and it
would read the same `underPrefix`. It is not added, because no consumer has asked for it and each clause is a
breaking `ServerConstraintClause` case and a demanded-document version: paying both for an unasked shape is the
opposite of the smallest correct change. Because the rule is one public function, a later deny form is one arm and
one discriminator, and it inherits the traversal refusal — which a deny form needs even more than an allow form,
since `archive/../secrets/x` would otherwise slip under a deny of `secrets/`.

**The document.** The demanded document carries `{"clause":"allowPrefix","argument":a,"prefixes":[…]}`, the
prefixes distinct and sorted as a permitted set is, and moves to **version 16** on version 12's argument: a
discriminator selects a shape, so a reader pinned to version 15 refuses the clause at the discriminator, and the
number is what tells it why. A document for a host declaring no prefix differs from its version-15 bytes in the
version alone. Both in-repository corpora are re-cut in place, as Phases 2195, 2260, 2261, 2262 and 2446 did:
`demanded-effect-projection.json` at 16, its `previous-version` vector at 15 and its `declared-argument-policy`
vector carrying the new clause (every clause kind, as its description says); `demanded-closure-share.json`
re-emitted by its own test, differing in the version alone.

**The proof.** `proofs/EffectGate.fst` takes the argument policy as an arbitrary function (`r_policy`), and its
staging theorems — `gate_before_perform`, `gate_refusal_halts_run`, `policy_sufficient` — hold for every policy;
the one section that states clauses one by one, `decide`, covers the three windowed clauses, which read a state.
`AllowPrefix` is stateless, so every stated law covers it as it stands: an effect the clause refuses halts the run
before any performer, lands one denial naming the argument, and is equal under every performer. What the model does
not state is the matching rule itself — that an admitted value lies under a prefix — and it never stated the
allow-list's membership either; that is a property of the check, pinned by `AllowPrefixTests`. No model grows, no
`.fst` moves, and `proofs.json` claims nothing new, as D55 found for its two clauses.

**Version.** Breaking, and so on the `0.19.0` draft, whose class is already breaking: `ServerConstraintClause` gains
a case (an exhaustive `match` breaks) and the demanded document's version moves. `ArgumentPolicy.underPrefix` is
additive.

**What this does not do, stated.** It adds no deny form (above), no case-insensitive or normalising variant, and no
bound on a nested member: the policy reads a host call's top-level string and integer members and an op's declared
reach, as every other clause does.


## D81 — A state-only witness has a SHORT FORM: `StateWitness.simple` takes the five members a domain has something to say about (the stream, `Reach`, `View`, `AbsoluteTarget`, `Canonical`) and fills `Diff` empty, `Undo` as `OneWay` with a stated reason, `Substitute` as the identity and `Placeholders` as none; `ProgramWitness.stateOnly` wraps it with neither optional axis filled; each default is the safe answer, and the full record stays what a domain graduates to; additive, with no case and no field (2026-12-05)

**2026-12-05. Phase 2831.**

**Context.** The verb witness (Phase 1974) and the archive sample each wrote out four members of the state axis
that they had nothing to say about: a `Diff` returning `[]`, an `Undo` answering one-way, an identity
`Substitute` and a `Placeholders` answering `[]`. Four members to write, and to get right, for a domain whose
whole content is five.

**Premises checked against the tree first.**

- **Held:** `StateWitness` has nine members, the four the shard names are among them, and `OpView.edits` is the
  only default today. `OpView.Load` exists since Phase 2829 (D79), a load being applied while planning and never
  staged.
- **Held:** `ProgramWitness` has exactly two optional axes, `Walk` and `Dispatch`, and `Unfilled` is the value
  that fills neither.
- **Sharpened: an `Each` over the short form is not refused at validation.** The shard says a body that reads a
  placeholder is refused by the scope check because none is declared. The scope check refuses a read no
  enclosing `Each` binds; a witness declaring no placeholders has no op that reads one, so there is nothing for
  it to refuse. The `Each` the view produces is admitted, and the identity `Substitute` lowers each element to
  the body as written. The behaviour is safe in the sense the other defaults are (the literal text is planned,
  nothing reads an element it was not given), and a test pins it so a change to either default goes red. A
  refusal would need a rule that an `Each` over a witness with no placeholders is a defect, which is a change
  to the scope check and not to a constructor: not made here.

**The decision.** The defaults, and the reason each is the safe one:

- `Undo` is `OneWay "this witness states no inverse for its ops"`. An `Inverse` is a claim the undo run holds
  the witness to; a short-form witness has made none, so the posture reads `one-way`, never `reversible`.
- `Diff` is empty, so no op is offered that the domain did not write.
- `Substitute` is the identity and `Placeholders` is none, as above.

The name is `simple`, the one the shard proposed; it sits in `module StateWitness` beside the type, and
`stateOnly` in a new `module ProgramWitness`.

**Additive.** Two module functions; no union case and no record field moves, so `StateWitness` and
`ProgramWitness` keep their shapes and a witness written in full compiles unchanged. `Demanded.Version`, the
program wire and every `.fst` are as they were.

## D82 — A closed step vocabulary is declared ONCE, on Core's `Codec` combinators: `ProgramWire.steps` is the `$type` union over them, recursive for a step that nests steps; `ProgramWire` adds only what the program wire knows and Core does not — the discriminator, the class a Core decode refusal is read as (`undeclared-member`; `missing-member` for an absent member or one of the wrong kind; `malformed-referenced-value` for an unknown case, a name outside a closed set or an out-of-range value), and the two text forms a state witness's stream carries; no second reader is written; additive (2026-12-05)

**2026-12-05. Phase 2832.**

**Context.** A domain's step codec was written twice, once per direction, by every witness that had one, and the
pair agreed only as far as a round-trip test reached. The canonical form sorts members, so a reader that pattern
matches a member list must spell them in sorted order, and the worked example's reader spelled `When` both ways to
survive it.

**Inventory (task one), read against the tree before any design.**

- **`ProgramWire` offered members, not a codec.** `tryMember`, `requireObject`, `requireMember`, `requireString`,
  `requireNonEmpty`, `tryString`, `requireBool`, `requireArray`, `tag`, `requireDocument`, `declaredOnly`,
  `traverse`, `parseDocument`, `render`, and the refusal classes. Each reads one member of one object; a reader
  built from them is still hand-written per case, with `declaredOnly` remembered per case, and nothing writes.
- **Core's wire package already offered the combinators.** `Fuaran.Core.Wire`'s `Codec<'T>` (Core Phase 379): one
  declaration per value yields its writer, a collecting strict reader and a schema; `Codec.case` and
  `Codec.union key` are a discriminated union, `Codec.record` / `Codec.field` / `Codec.optField` its members,
  `Codec.string`, `Codec.int`, `Codec.enum` (a closed name set), `Codec.list`, `Codec.refine`, `Codec.recursive`
  (a self-referring declaration). Members are read by name, an undeclared member is `UndeclaredMember`, a
  declaration naming a tag or member twice is refused when built, and it compiles under Fable. Program referenced
  the package and used none of it.
- **What the witnesses hand-wrote on top.** The verb witness (`tests/Fuaran.Program.Tests/VerbDomain.fs`): an
  encoder of twelve cases and a reader of the same twelve, the nested ops carried as their canonical text,
  undeclared members silently ignored, errors as free strings. The grid witness (`GridDomain.fs`): the same shape
  for eleven cases and an expression codec beside it. The document witness (`DocDomain.fs`): an encoder only, its
  reader `fun _ -> Error`. The state-only test domain of Phase 2831 (`StateOnlyWitnessTests.fs`): a two-case pair.
  The worked example (`samples/archive-report/Program.fs`): seven cases keyed by member name rather than `$type`,
  its reader matching exact member lists, `When` spelled in two orders.

**The decision.** Program does not grow a second combinator family. A domain declares its vocabulary on Core's
`Codec`, and `ProgramWire` gains the program wire's part only:

- `steps name cases` — the union under `$type` (§2 rule 6), built inside `Codec.recursive` so a case can nest the
  vocabulary; its declaration faults are answered, never raised.
- `classOf` / `refusalOf` — a Core `DecodeError` read in this wire's classes. A step vocabulary is a domain's, so it
  rides the program wire in a REFERENCED position (§3), and a value that is not one of its cases is
  `malformed-referenced-value` — what the toy's own reader answers for an unknown toy case, and what
  `ProgramWire.decodeOp` already answers for any op the witness cannot read. `unknown-effect-arm` was considered and
  refused: it names §5's closed effect vocabulary, and a reader sent there for a domain's step is sent to the wrong
  text. `missing-member` for an unknown tag was considered and refused: D74 reads it so for a document ROOT only,
  where the tag names the document. An absent member and one of the wrong kind are `missing-member`, as every
  member helper in `ProgramWire` classes them. The detail names the code, the path and the expectation, never the
  value found.
- `embedded codec` — a value carried as its canonical text in a string member, the verb's and the grid's shape for
  nested ops; `encodeWith` / `decodeWith` over a `JVal`; `encodeText` / `decodeText`, the two halves
  `StreamWitness.Encode` and `Decode` carry. The stream's writer is total by type, so `encodeText` raises, naming the
  fault, on a value the declaration does not cover; an exhaustive declaration never reaches it.

**Member order.** Order-insensitive by construction: Core's reader looks every member up by name, and the writer
renders canonically. This holds without Phase 2442's corpus vectors, which are not shipped; the specification is
not edited here.

**The verb witness re-expressed.** Its codec is now one declaration, and its writer's bytes are unchanged: fourteen
ops covering every case and every nesting shape write the same text before and after (pinned as literals in
`StepCodecTests.fs`). Its reader is stricter where the hand reader was lax: an undeclared member is refused.

**Not done here.** The grid witness, the Phase 2831 test domain and the worked example keep their hand codecs.
The example would become `steps` over seven `Codec.case`s with its checks as a `Codec.enum`; its wire would carry a
`$type` member instead of keying the case by member name, so its documents change, and the example is not this
phase's file.

**Additive.** Eight module functions; no union case, record field or existing member moves. `Demanded.Version`,
the program wire and every `.fst` are as they were.

## D83 — A handler document reads as an OUTLINE: `HandlerWire.outline` decodes the document as a received handler is decoded and walks every stage and every op through the state witness's `View`, producing a structured form (`HandlerOutline`) and its text (`HandlerOutline.render`) from that one value; the words for an op are the DOMAIN's, supplied to the projection as a function (`'Op -> string`) rather than added to the state witness; every string the outline did not write is rendered as data, quoted and cut at 120 characters; the reach beside each op is the argument policy's own reading, so the outline, the gate and the demanded document agree by construction and a test holds them to it; a compute stage is named and not opened; additive (2026-12-05)

**2026-12-05. Phase 2834.**

**Context.** A handler document shows SHAPE and not meaning. `{"$type":"Require","check":"not-draft"}` says nothing
about what `not-draft` tests, and the answer lives in the witness, in another file, in another process. A reviewer
asked to approve a received program, or a signed act over one, needed its source. The demanded document says what
a handler may reach, but not in what order, under which condition, or what it refuses.

**Premises checked against the tree first.**

- **Held:** `OpView` has seven cases, `Load` last (Phase 2829, D79). The outline names a load as a step planned and
  never performed, and still shows its reach: the policy reads a load's reach as it reads an edit's.
- **Held:** `StateWitness.simple` (D81) and `ProgramWire.steps` (D82) are on the tree; the worked example's
  vocabulary is re-declared in the tests on the second and its witness built with the first.
- **Held:** a wire-carried handler's strings are untrusted (the placement's rule, `HandlerWire`'s header), and a
  document outside the domain's vocabulary is refused at decode (`ProgramWire.decodeOp`,
  `malformed-referenced-value`).
- **Sharpened: "the outline and the demanded document agree on reach".** The demanded document reads an op's reach
  over the op and every op `OpView.beneath` it, and for a LITERAL `Each` that is the lowered body, every element
  substituted, never the body as written. An outline shows the body as written, placeholder standing, because that
  is what a reviewer reads. The two are reconciled by carrying the lowered reach on the `Each` itself
  (`OutlineCollection.Literal`), shown on its line as "over its elements it reaches …"; the body's own reach lines
  show the standing addresses and are not counted again.
- **Sharpened: the demanded document carries reach as REACH only for the arms whose arguments are names an op or a
  finding reaches** (`ApplyOps`, `EmitPatch`, `Report`). A host call's arguments, a query's sources and a
  notification's channel are carried as functions and channels. The outline shows each arm's arguments as the
  argument policy reads them (`ServerArgumentPolicy.arguments`), and the join is asserted against the policy for
  every arm and against the document's reach for the arms it states reach for.
- **Held, with a scope boundary: the worked example's handler outlines as its legacy function reads.** The example
  (`samples/archive-report/Program.fs`) is not this phase's file. It views its load as an edit and keys its steps by
  member name; its vocabulary is mirrored step for step in `OutlineTests.fs`, its load viewed as a load (D79), and
  its outline pinned: a load, two guards with their refusals, a branch whose true arm writes, deletes and appends at
  named paths, and the exit assertion the example's branch carries.
- **Refuted: `tests/Fuaran.Program.Tests/` is new.** It is the repository's test project; a file is added to it.

**Where the words come from: a function supplied to the projection.** Two places were considered.

(a) **A member on the state witness** (`Describe: 'Op -> string`). The words would travel with the witness, and a
host holding one would always have the other. But the state witness is what PLANS: every member is read by the
handler, the policy, the undo run or the durable interpreter, and a description is read by none of them. A record
field is breaking for every domain (every witness literal needs it), and `StateWitness.simple` would take a sixth
argument for a member nothing that runs reads.

(b) **A function the projection takes** (`HandlerWire.outline witness describe document`). Additive: no witness
moves. The words sit beside the witness, where a domain that wants its programs reviewed writes them once, as the
example's tests do. A host that outlines with no words of the domain's can pass `fun _ -> ""`, and the outline is
still the shape, the reach and the refusals, which is what Program can state without the domain.

**The ruling is (b).** The description is a presentation of the op for a reader, not a fact the plan reads, and the
doctrine's smallest correct change keeps it off the contract every domain implements. If a second consumer of the
words appears — a signed approval that binds them, say — that is the evidence for (a), and it would be a breaking
change made then, with the reason.

**The discipline on the words.** A reach's: the domain's own words, never an operand's payload. "write the file",
never the file's content; the paths an op touches are in its reach beside the words, already. Program cannot check
it, as it cannot check that a reach is honest; it renders the words as data (below), so a domain that breaks the
discipline puts document text into a quoted value and never into a sentence. `describe` is asked of every op the
outline names as a step or a condition — an edit, a load, a guard, a branch's entry and exit — and never of a flow
op, whose shape Program states from the view.

**The projection.** `HandlerWire.outlineOf witness describe handler` walks the stages; an effect stage's ops are
walked through `View`, to exhaustion, as `OpView.beneath` walks them: an edit, a load and a guard as steps with
their words and reach; a `Choose` with its condition, both arms (an empty arm reads "nothing") and its exit
assertion; a `Repeat` with its count; an `Each` with its collection (literal elements, or a stored collection's name
and ceiling) and its placeholder; a `Let` with the value's name, as the demanded document names it. An op's OWN reach
is read through `ServerArgumentPolicy.reachOfOp` over a view that opens nothing, so the ops beneath a flow op are
outlined beneath it rather than folded into its line, and no second reading of a reach is written.
`HandlerWire.outline witness describe json` decodes the document with `decodeHandler` first: a document the host
would refuse — an unknown op, an unknown effect arm, an undeclared member, a root of another kind — is refused with
the same refusal and never outlined. Total and deterministic: the same document and the same words read the same
way. The text is `HandlerOutline.render` of the structured form, so the two cannot disagree; the structured form
keeps every string whole, for a reader that renders it its own way.

**Untrusted strings.** Every word in the text is Program's (`handler`, `stage`, `edit`, `load`, `require`,
`choose on`, `when it holds`, `repeat`, `for each`, `let`, `reaches`, an effect's discriminator). Every string Program
did not write — the handler's name, a capability that names a host function, a landing slot, an argument and its
value, a placeholder, a collection's or a value's name, a literal element, and the domain's words — is rendered by
`HandlerOutline.quoted`: cut at `MaxShownLength` (120) characters, never inside a surrogate pair, then written as a
JSON string by the canonical writer, so a quote, a newline or a control character is escaped (`\u000a`) and a
document cannot add a line, a step or a sentence to its own outline. A cut value says how much was cut, outside the
quotes. A payload — a write's content, a notification's payload, a finding's message — is not shown at all: it is
not in any reach, and the words are held not to carry it.

**The join.** `HandlerOutline.reach` lists every reach the outline shows, paired with its stage's capability, a
literal `Each` counted over its elements. `OutlineTests` holds it equal to the argument policy's reading of every
effect stage and to the demanded document's reach, over the verb witness's handlers, the worked example's, a grid
handler (a store-bound loop, a value, a branch, a literal range; its collections and values also agree with the
document's iterations and values) and a toy handler with a compute stage.

**A compute stage is named and not opened.** Its action is the dispatch axis's, which this package never matches
(D1, and the source guard that holds it); outlining it would need the domain's words for actions and for
expressions, a second description, and no consumer has asked for one. The outline says "Compute (an action of the
dispatch axis, not outlined)", so a reviewer sees that a stage exists and is not told what it does; its demand is in
the demanded document's client tier already. A later outline of actions would add a case's content, not a case.

**What did not move.** The state witness and every witness written against it, `OpView`, the demanded document and
`Demanded.Version`, the program wire and its specification, the argument policy, every `.fst`. The worked example is
untouched.

**Class.** Additive: new types (`HandlerOutline`, `OutlineStage`, `OutlineEffect`, `OutlineStep`,
`OutlineCondition`, `OutlineCollection`), a new module (`HandlerOutline`) and two new functions on `HandlerWire`, in
`Fuaran.Program.Server`; no union case, record field or existing member moves. It rides the `0.19.0` draft.

## D84 — The staging model SEES a load: `op_view` gains `OLoad`, declared last, an edit in every respect but staging — applied through `w_apply`, on the trail with the state it was applied to, never staged whatever performer is registered (`load_stages_nothing`); `performer_handed_the_plan` is RESTATED to name the plan AS OF THE LAST EDIT, because the final-state reading is false of the code once a load follows it, and that reading is kept as a corollary under the hypothesis that none does (`performer_handed_the_final_plan`); `staged_from_the_final_state` becomes `staged_from_the_handed_state`, whose final state is a PLAN-ONLY continuation of the state the head of the staged list was staged from; the undo model reads a load's class as an edit's; the `policy` row `op-view-load-not-modelled` is retired; no surface moves (2026-12-05)

**2026-12-05. Phase 2979.**

**Context.** D79 gave `OpView` its seventh case, `Load`, and its section 5 said plainly that the staging model
`proofs/Staging.fst` was behind: its `op_view` had `OEdit`, `ORequire` and the flow shapes, every theorem over the
`ApplyOps` arm was stated over those, the differential translation refused a load (`invalidOp`) rather than
translating it as something it was not, and the gap rode the proof ladder as the `policy` row
`op-view-load-not-modelled`. The premises were checked at the working head: the model's `op_view` was the seven
cases D79 named, at every line the shard cited; the translation arm was where it said; `Undo.fst` and
`EffectGate.fst` also match `op_view` to exhaustion, so the shard's "the other four modules unchanged" could not
hold as written — `Undo.fst`'s `view_defect` (extracted) and three of its lemmas, and `EffectGate.fst`'s
`plan_view_admitted` (a lemma), each gain the one clause, and only `Undo.fs`'s extraction moves for it.

**What the model sees.**

1. **`OLoad : op: o -> op_view v o`, declared last**, as the F# case is, so no other case's tag moves in the
   extraction. Its doc comment names `OpView.Load` and D79 and says what the model sees: the op is applied to the
   planned state as an edit is, and it stages nothing. A read of the world the op makes is the entry read's
   (D39) and is not this shape's to see.
2. **`trail_view` walks the edit and the load in ONE arm** (`| OEdit op | OLoad op ->`, as production's `planOps`
   has `OpView.Edit | OpView.Load`): the state moves and the trail records `(pre, op)`. The two differ only in
   staging, which the trail does not see, so the body is shared rather than copied; `trail_view_load` states the
   equation and that it is `trail_view`'s at `OEdit`.
3. **`plan_view`'s load clause is the edit's with its last line fixed**: the state moves through the same apply,
   and the staged list is UNCHANGED whatever `stage` is. `plan_view_load` is its equation.
4. **`load_stages_nothing`**: under EVERY `stage`, `plan_view` at `OLoad op` equals `plan_view` at `OEdit op` in
   memory (`ONone`); when it plans, the state after it is `w_apply`'s answer and the staged list is the one
   before it. `plan_ops_no_edit` is restated over the widened `flat` (edits, guards and loads): a flat sequence
   with no edit stages nothing, and leaves the state alone when it also holds no load (`loadless`). Every
   earlier theorem keeps its statement; `plan_views_unstaged`, `handed_view`, `trail_agrees_view`,
   `trail_chain_view`, `defects_clear_view` and `plan_view_admitted` gain the arm.

**The `performer_handed_the_plan` ruling.** The theorem said: the last edit of a flat sequence is staged from the
sequence's FINAL planned state. That is false of the code once a load follows the last edit: `Handler.planOps`
stages the edit from the state as of it (`stagedOp perform capability tree tree' op`), then applies the load, so
the committed tree holds what the load loaded and no performer was handed it — which is what `ServerEffect.fs`
says of `OpPerformance.Performed`: the state handed with the last op performed is the state the plan produced
"when no load follows it". Two ways to make the theorem true were open: keep its statement and add the hypothesis,
or restate it so it holds for every flat sequence. The second is taken, because the hypothesis-only form says
nothing about the shape a load after the last edit has, and the shape is exactly the one the model exists to
speak about now. Restated: for a flat sequence that plans with a last edit `e`, the head of the staged list was
staged from a planned state `s` and `e`, and the ops after the last edit (`after_last_edit`: guards and loads,
none of which is staged) planned from `s` with that staged list answer exactly what the whole sequence answers.
The state a performer is handed with the last op it performs is the plan AS OF THE LAST OP PERFORMED, and
whatever moves the plan after it is plan-only. The old reading is the corollary `performer_handed_the_final_plan`:
where no load follows the last edit (`loadless (views w (after_last_edit w ops))`), `s` is the final planned
state, because the guards after it move nothing. `s` is reached through an existential, not named by a function
of the sequence; the second conjunct pins what matters of it — that the remaining plan from `s` stages nothing
and ends at the final state — and the corollary shows it is the final state itself where the old theorem applied.

**`staged_from_the_handed_state`.** The every-shape statement had the same defect: "the head of the staged list
was staged from the final planned state" is false under a load after the last staged edit, and the shapes it
covers (a load inside a taken arm, a repeat body, an iteration) have no `after_last_edit` to name. What is true of
every shape is stated through `plan_only w cap f s staged tree'`: some sequence of views plans from `s` to
`tree'` with that staged list and stages nothing — guards that hold, loads, flow shapes whose taken arms stage
nothing. The theorem: a planned sequence either staged nothing new and its final state is a plan-only continuation
of the entry state, or its head was staged from a state `s` of which the final state is a plan-only continuation.
Before this phase no shape moved the state without staging, so the continuation was the identity and the head was
staged from the final state itself; the theorem is renamed because its name said that and no longer could.
`plan_only` is existential over a view sequence, so it does not say the continuation is the sequence's own tail —
it says what is conserved past the hand-over, that nothing the perform phase will do lies between the state the
performer was handed and the plan's end. The three lemmas it needs are its reflexivity, the one-view load step,
and transitivity through `plan_views_app`, stated over every pair of states because the state a staged call was
staged from cannot be named at the call.

**The undo model.** `Undo.fst`'s `view_defect` reads `OLoad op` as it reads `OEdit op` — the op's declared undo
class — in one arm with it, as production's `Undo.defectsOfOps` does (D79 section 2): a load moved the planned
state, and an undo of the plan must undo it too. `trail_agrees`, the trail's chain and `defects_clear` extend
through `trail_view_load`.

**The differential.** The translation sends `OpView.Load` to `Staging.OLoad op`. The toy gains a loading
composition over the guard composition: a relabel whose label starts with `~` is viewed as a load, applied as the
relabel it is with the marker stripped, so a check after it reads what it loaded — the shape the verb witness's
`load-then-write` has (Phase 2829). Four cases run on both sides at every failure position, on the plan, the
staged list and the state handed: a load after the last edit under a performer (one op staged, the host call, and
nothing for the load; the state handed is the plan as of the edit and the committed tree is that state with the
load applied), a load before a guard that reads what it loaded, a load in memory, and a load whose apply refuses.
The undo differential runs them too and compares the trail: the load is recorded beside the edit with the state it
was applied to, and the undo restores the entry tree, the load included.

**What did not move.** `OpView` and its tags; `Handler.planOps`, `Undo.defectsOfOps` and `ProgramWire.replayDefectsOfOp`;
the gate, the argument policy, the demanded document and its wire; the program wire and its specification;
`BoundedFold.fst`, `Budget.fst` and their extractions; `EffectGate.fst`'s extraction (its one new arm is in a
lemma); `fstar-pin.json`'s release, hash and flags; `run.ps1` and the proofs CI job.

**Class.** None — no surface moves. The change is to the F* models under `proofs/`, their extractions, the
differential suite, the proof ladder and these records; `<Version>` stays at the `0.19.0` draft and `STABILITY.md`
does not move. The proof models' release asset (D67) carries three of the moved models and two of the moved
extractions, so its committed sha256 in `proofs/asset.json` moves in the same commit, as the declaration directs;
the asset rides the untagged `0.19.0` draft, so no released archive is re-cut.

## D85 — A program can DECLARE INVARIANTS: one list per program, handed over with the program and never on the handler document or the witness; one form per axis, as the two guards are split (a store form over `'Expr`, a state form over a guard op), each read exactly as that axis's `Require` reads its condition; checked on the initial state and at the boundary of every unit of atomicity, never inside the fold or between steps; a breach on the initial state refuses the program, and after a unit rolls it back to the last checked state, performs nothing and is recorded on the host's outcome only; meaningful at the UI witness; no wire, member or theorem statement moves; the PLACEMENT of the vocabulary is left open for the maintainers (2026-12-06)

**2026-12-06. Phase 2969. Amends no entry.** The design, the inputs it was read against and what it changes
for Phases 2970 to 2973 are [`docs/declared-invariants.md`](docs/declared-invariants.md); this entry records what
binds. Nothing under `src/` or `proofs/` moves with it.

**Context.** Program proves properties of its one interpreter and gives an author two halting guards (D19 §1, D20
§3) and an argument policy (D59). Each is consulted at a step or at an effect. None states a property of the
program's own state that holds between handlers, and nothing in this repository did.

**Premises checked against the tree first.**

- The two guards are split by axis: `ActionView.Require` resolves through `ExprWitness.Resolve` against the
  binding store, and `OpView.Require` applies an op through `Stream.Apply` against the state, its answer
  discarded. Held.
- `ExprWitness` has two members, `Resolve` and `Uses`: the generic tier sees what an expression reads and never
  what it computes. Held.
- The program wire specification closes the handler envelope (§4.1), the stage kinds (§4.2) and the outcome's
  diagnostic arms (§6.5). So a handler member, a check stage and a breach arm are each a specification act.
- The UI witness views no action as a guard: REFUTED for the shipped witness. Since Phase 2107 the UI tier's
  adapter views its `Require` and `Choose` actions as the core's; `ui_never_halts` is a statement about the model's
  fourteen-arm `ui_view`. It does not change decision 7, whose reason does not rest on it.

**The decisions.**

1. **The declaration is the PROGRAM's.** One list, declared once for the whole program, handed to Program by the
   host with the program's initial state and handlers. Not a member of the handler document: an invariant
   declared on one handler binds only that handler, and the envelope is closed. Not a witness member: a witness is
   written once per domain, an invariant once per program, and a required member breaks every witness. The
   condition's bytes are the domain's vocabulary, spelled in the domain's own artefact and lowered by its adapter,
   so **no member of the program wire specification moves** and no specification act is taken. The demanded
   document does not state the declarations in this programme. A declaration is refused whole, before anything
   runs, for an empty, over-long (256) or repeated name, for a state-form op that does not view as a guard
   (`invariant-not-a-guard`), and for a state-form op that reads a placeholder.
2. **One form per axis.** A store-form invariant reads the dispatch axis's binding store; a state-form invariant
   reads the state axis's state. A composition filling both may declare both; at a state-only composition the
   expression type is `Nothing`, so a store form cannot be written there. This follows the two guards and D20's
   reading of K4: a domain keeps its state in one place or the other.
3. **The condition is an ordinary condition of its axis, read as that axis's guard reads one.** Store form: an
   `'Expr` resolved through `ExprWitness.Resolve`; it holds when it resolves to the boolean `true`, and any other
   value, an unresolved condition and an errored one are breaches, each named as such. State form: an op the
   witness views as `OpView.Require`, applied through `Stream.Apply`, answer discarded; `Ok` holds, and a refusal
   is a breach read in the canonical form (D73), so the breach says whether the condition was false or could not
   be evaluated. A state-form op must be a GUARD, because an edit applied for its answer holds whenever it
   applies. No restricted form at the generic tier and no new member: a structural view of an expression waits
   on Phase 2971's measurement. A witness filling only the state axis pays nothing new; one with no guard op can
   declare no invariant.
4. **Checked at the boundary of every unit, and nowhere else.** On the initial state when the host opens the
   session or the loop; at the end of every client event's run (the store form); at the server handler's phase
   boundary, after the plan and before the perform phase (both forms), and at the durable interpreter's; at the
   end of an undo run (the state form). Never between two steps or two stages, and never in the fold: an invariant
   may be false inside a unit, which is what separates it from a guard. Every invariant is checked, in declaration
   order, and every breach is reported.
5. **What a breach is.** On the initial state the program is REFUSED, naming every breached invariant; nothing
   has run. After a unit the unit ROLLS BACK to the LAST CHECKED STATE: a server handler to its entry state as a
   plan-phase halt does, so nothing is performed and §6.4's residual cannot arise from a breach; a client run to
   its entry store with no effects, whatever refusal reading the witness declared (D60's settle is not changed: a
   breach is not a step's refusal); at the server session, where an event's fold may answer calls that commit
   themselves (D7, D8), to the store as the last committed handler left it, or the entry store when none did. The
   fold never checks and never rolls back (D19 §1 stands). Beside the rolled-back outcome the host's outcome
   carries a BREACH RECORD naming the unit and each breached invariant with its reading.
6. **The outcome document does not move.** The breach record is host-side, as `Flow` (D25), `Receipts` (D43) and
   `Findings` (D45) are; the document reads `committed: false` with the plan's diagnostics, which §6.3 permits.
   A breach arm would be a sixth diagnostic arm, and an invariant's name is author-chosen and travels with the
   program, so echoing it to a caller is the leak §6.5 refuses an endpoint for.
7. **An invariant is meaningful at the UI witness.** The UI tier's store is a binding store and its bindings are
   its expressions, which is the store form exactly. An invariant is checked outside the fold, so whether the fold
   can halt there does not bear on it. Phase 2972 stands.
8. **The PLACEMENT is not ruled here.** Whether the invariant vocabulary stays in Program, as a property of a
   program's state, or belongs with the separate effect-policy library that a ruling moves the argument clauses
   and egress rules into, is put to the maintainers, with both options, a recommendation (Program) and the
   reasons in the design document's section 8. Decisions 1 to 7 hold under either answer; under the other, the
   vocabulary and its evaluator move and Program keeps the boundary hook, the rollback and the breach record.

**Why no entry is amended.** D8 is extended, not changed: its phase boundary gains a second condition, and a
breach there is a plan-phase halt on D8's own terms. D19 §1, D20 §3 and D60 are read and not changed: the fold
still never rolls back, the guards are untouched, and D60's reading still governs every refusal of a step. No
member is added to any axis (D20's foreclosure stands).

**What this forecloses.** An invariant as a view shape, a stage kind, a handler member or a witness member; a check
between the steps of a unit or inside the fold; an invariant that holds because an edit applied; a breach that
leaves a partly performed plan; an invariant's name in a document a caller receives.

**Not claimed.** That an invariant holds of the world a performer acts on: it is checked on the planned state.
Concurrency between two sessions over one state, which the specification leaves open. Invariants over composition
surfaces.

**Class.** None — no surface moves. The change is this entry and a design note; `<Version>` stays at the `0.19.0`
draft and `STABILITY.md` does not move. What Phase 2970 builds on it is additive (new entry points; no existing
record gains a field) and is classed by the surface guard when it lands.

## D86 — A read that REFRESHES what it reads is journaled as a READ of its own kind: the plan declares the refresh beside the read (`Refresh`, its target and the act) and reads through the run's `RefreshingReader` (`PlanRecorders.Refresh`, typed `Reads.Refreshing`); the read is journaled ONCE, at its ordinal, under its own capability `ReadRefreshed`, the target beside the answer; a resume is served the answer and performs no refresh; a refresh that fails is the read's failure; `Durable.tally` counts a run's reads, refreshes and effects apart, off the journal alone; a case of the read kind and not a field, so no journal union or record moves; the journal is not on the program wire, so the specification does not move (2026-12-06)

**2026-12-06. Phase 2579.**

**Context.** A plan sometimes reads from a source it first brings up to date: a `git fetch` that moves a
remote-tracking ref before the read of what the ref tracks, a cache fill before the read of its content. The
refresh moves something in the world, and nothing a reader of the run observes: it is not an effect, and a host
that records it as one has a run whose only "effect" is a moved ref. Hidden inside a plain read, through the
entry reader (D39), it is invisible: the journal records a read, and a count over the journal reads "N reads, 0
effects" over a run that moved a ref. The ruling this entry implements is that Program gains a NAMED shape for
such a read, rather than a host recording the refresh as an effect, so a run can be described as "N reads, 1
refresh, 0 effects".

The premises were checked at the working head. Program has no read declaration ON a witness: a plan reads
through the recorders a durable run hands the witness (`PlanRecorders`, D63), at a call site inside the domain's
`Apply`, by name; so the declaration is made there, and `Witness.fs`, the bounded fold, the query schema and the
effect registry do not move. The bounded fold never sees a plan-phase read, so its atomicity under a halting
refusal reading (D60) is untouched: a refresh that fails is a read's failure, which the plan meets as it meets
any read's. No run summary counting reads apart from effects existed; `DurableOutcome.Invoked` counts every
ordinal performed, reads among them.

**1. The shape: `Refresh` and `RefreshingReader`.** `Refresh = { Target; Perform }`: the named cache or ref,
in the host's own log-safe vocabulary, and the refresh, `unit -> Result<unit, string>`. A `RefreshingReader` is
the entry reader's shape with the refresh declared beside the read: handed the read's name, the refresh and the
live read, it answers the value the plan sees. `RefreshingReader.live` refreshes and then reads, every time; the
one `Durable.runPlanning` hands the witness, as `PlanRecorders.Refresh`, is bound to the run. `PlanRecorders`
gains the field: D63 made it a record for exactly this, a fourth plan-phase recorder being a field rather than
another `run*`.

**2. A case of the read KIND, not a field on the read record.** The shard asked which. A field was considered in
both places it could go. On the journal entry (`JournalEntry` or `JournalPhase`), it is a record field or a union
case every reader of the journal pays for, to describe one kind of step. In the recorded VALUE of a plain entry
read, it is ambiguous: an entry read's value is the host's answer, any `JVal`, so a wrapper member cannot be told
from an answer that happens to carry one. A case of the read kind costs neither: the journal already tells its
steps apart by CAPABILITY (`ReadEntry`, `ReadExtent`, `ReadClock`, `Derive`, `PlanAct`, ...), and every reader of
it (the divergence check, pinning, `findings`, `derivations`, `describe`) dispatches on that string. So a
refreshing read is journaled under its own capability, `ReadRefreshed` (`RefreshingReader.Capability`, restated
as `Durable.RefreshReadCapability`), its subject the read's name, its completed value the refresh record
`{"refreshed": <target>, "value": <answer>}` (`RefreshRecord`), whose shape the capability makes unambiguous.
The answer is what the plain read would have recorded: a raw read's value, or a typed read's `ReadRecord` (D41).

**3. Journaled once, served without a refresh.** The read goes through the run's one wrapper, as every
plan-phase read does: ONE ordinal, `Attempted` and then `Completed` with the record. The refresh is performed
INSIDE the journaled performance, before the read, so it happens only where the read is performed: a resume
served the record performs no refresh and no read, and the journaled answer stands, which is what keeps the run
replayable. A refresh is declared repeatable, as a read is, because repeating it moves the cache to the present,
which is what a first refresh does; so an indeterminate window over a refreshing read closes by refreshing and
reading again, and such a read is never left for reconciliation (D76).

**4. A refresh that fails is the READ's failure.** Its reason is the read's: under the raw reader, the read's
refusal, journaled `Refused` under `ReadRefreshed`, and the read itself is not attempted; under typed reads,
`Read.Unavailable` naming the read with the refresh's reason, journaled as the read's answer, exactly as a read
that could not read is (D41). Never an effect's: no effect is recorded, and a handler whose plan halts on it
commits nothing, as for any read.

**5. A resume that reads differently is the entry read that diverged.** The divergence check treats a
refreshing read as an entry read: a resume that drops the refresh, or adds one, reaches the same ordinal under
the other capability and is refused `durable-entry-read-diverged:<read>`, naming the read. A resume that names
ANOTHER target for the same read is refused the same way when the served record's target differs: the plan
changed what it refreshes.

**6. A standing condition is the read's.** A condition declared with `standingRead` (D70) names a read by its
name, and a read that gains a refresh would otherwise lose it silently. So the condition declared on the read's
name stands for its refreshing form too, asked of the ANSWER the record carries, never of the record; where it
falls the read is made again at its ordinal, its refresh first, and the check is journaled at the refreshing
read. For pinning, a refreshing read changes nothing outside, as a read does: the cache it moved is acted on by
no later step.

**7. Typed reads refresh too.** `Reads.Over(reader, refreshing)` builds a run's typed reads over both readers,
and `Reads.Refreshing(codec, subject, refresh, read)` is `Read` through the refresh. Reads built over the entry
reader alone refuse it with the tier's error (`RefreshingReader.Unbound`) rather than perform the refresh
unjournaled, which would hide it in the read again. `Reads(reader)` and `Reads.Over(reader)` are unchanged.

**8. The tally: `Durable.tally journal invocation`.** A `RunTally { Reads; Refreshes; Effects }` read off the
journal ALONE, as `findings` and `derivations` are, so it reads the same after a kill and a resume. Each count
is of PERFORMANCES, the `Attempted` records a step leaves each time it is performed: a step a resume is served
counts nothing again, and one performed again (retried, re-made, re-invoked) counts each time, because each time
it reached the world. Reads are the entry reads, the refreshing reads, a stored collection's extent and the host
clock; refreshes the refreshing reads among them; effects the host calls, the performed op stages, the staged
queries and the plan-phase acts. A staged query is counted with the effects because its host could not declare
its evaluator a pure read (D34, D44): Program cannot say it reached nothing. Program's own records — a finding, a
derivation, a limit decision, the invocation marker — are none of the three.

**9. The wire: the journal record is NOT on the program wire, so the specification does not move.** The journal
entry's stored form is a host document (Phase 2589, D61), on the operator-control stream's terms: the program
wire specifies what a handler declares and reports, and a journal is what one host recorded while running it.
The specification's replay section and its kill-and-resume family observe performances and refusal tokens, never
an entry record, and no specified document carries a read's record. So `ProgramWire`, the specification's text,
schemas, resident emitter and manifest do not move; the five-artefact coupling does not apply.

**10. The proof leg: the staging model is unchanged, and this is why.** The model's `entry_read` is the wrapper
at a read's settings (idempotent, no operator refusal) under the identity `(ReadEntry, subject)`; a refreshing
read is the same wrapper under the identity `(ReadRefreshed, subject)`, its refresh folded into the live answer
the model takes as an argument. `entry_read_served` therefore already says what is answered on a resume: the
record, whatever the live answer would have been. That the refresh is not PERFORMED is not expressible in a model
whose live answer is a value, which is how it was for every plan-phase read; it is production's, and the tests
hold it with a falsifier (the same resume through the live reader refreshes again). `proofs.json` does not move.

**What did not move.** `JournalEntry`, `JournalPhase`, `Journal.encode` / `decode`, and every journal that
holds no refreshing read, which reads, renders and describes byte for byte as before; `EntryReader` and every
plain read's record; `DurableOutcome` and `DurableServices`; the witness, the bounded fold and its halting reading;
the gate, the argument policy and the demanded document; the program wire and its specification; every `.fst`.

**Class.** Breaking: `PlanRecorders` gains a field, so a host constructing it in full adds `Refresh` (one built
from `PlanRecorders.live`, or handed one by the run, is unaffected); `Reads`'s primary constructor is now
private, its public one-argument constructor kept. Everything else is additive. It RIDES `0.19.0`, whose class is
already breaking and which is untagged; `<Version>` does not move and `STABILITY.md` appends to that entry.

## D87 — A durable run can GIVE BACK what it took, on every exit: once a plan act that took something has answered, the plan DECLARES a compensation (`PlanRecorders.Compensate`: a compensator the host registered by name, `DurableServices.compensating`, the argument it is handed and the step that discharges it), journaled at its ordinal under `Compensates`; every exit of the run that did not reach the discharge — a refused step, an undecided one, an exception out of a performer, a resume refused — performs each compensation it owes, last declared first, once, journaled under `Compensate` past every step the run recorded; a compensation's refusal is recorded and the outcome is the halt's; the declarations are read off the journal; a run whose compensations have all run is complete, and one that has begun compensating attempts nothing it planned again; a process that dies performs nothing; a compensation is never attached to an effect kind by the registry; no union case, journal record or wire moves (2026-12-06)

**2026-12-06. Phase 2852.**

**Context.** A host's transaction may take something it must give back: a claim on a queue, taken under a bounded
wait, under which a long verification runs and which a planned release gives back on the run's own path. Moved
onto the durable interpreter, the release is decided in two places: the planned release on the success path, and
the host's own `try … finally` on every other path. The second is not an interpreter beside Program, but it is a
second owner of a rule the journal cannot see, and a resume cannot tell whether it ran. The ruling this entry
implements is that a gap in Program's contract is closed in Program, not built beside it by each host.

**The premise, checked first, and held.** Nothing a halted durable run performs existed. `Durable.runGuarded` ends
a run by writing, or withholding, the invocation marker, and performs nothing on any exit. Program's only
compensation was op UNDO: `UndoClass.Compensate` is a state witness's declaration of what undoes an op in effect,
read by `Undo.run`, which undoes a COMMITTED plan when its host asks and refuses an uncommitted one
(`undo-uncommitted-plan`). A test reproduces the case before any design: a run that takes a claim under a plan act
and halts on a later refusal leaves the claim taken, and its journal records the take and the refusal and nothing
about giving the claim back.

**1. What is compensated: a plan act.** A bounded wait is a plan-phase act (D63 names "a wait between two peeks" as
its motivating act), journaled under `PlanAct` and served on a resume, so the act that takes a claim is a plan act
and has answered before the plan goes on. The plan therefore declares the compensation where it holds the act's
answer, through the recorders the run hands it (`PlanRecorders.Compensate`, a `CompensationRecorder`), as a fifth
recorder joins the record D63 made for this. A perform-phase effect's success is known only after the plan, so no
plan can declare for it; what undoes a committed plan's ops is op undo, which stays as it is.

**2. What a compensation is: an act of the run's exit, the host's, named.** The host registers a `Compensator` by
name — the act that gives back, handed an argument, and what repeating it does
(`DurableServices.compensating name facet perform`). The plan declares a `Compensation { Name; Argument; Until }`:
the compensator's name, what it gives back (the taking act's ticket, in the host's encoding), and the `Discharge`,
the step that gives the thing back on the run's own path, addressed as the journal files it (`Discharge.hostCall`,
`Discharge.act`, `Durable.opDischarge`). A compensation is performed outside the staging, after the handler's fold
has returned, where no staging and no rollback exist, so it is an act, as a plan act is, and never an effect staged
through the gate. A host whose release is a registered host function calls it from the compensator, so the code
that releases is one function.

**3. The declaration is journaled; a refused one takes on nothing.** It goes through the run's one wrapper, at its
ordinal, under `Compensates`, the subject the compensator's name, the recorded value the argument beside the
discharge's address (`CompensationRecord`). It is Program's own record, like a finding: it reaches nothing, pins
nothing for a standing condition (D70), and is counted by `Durable.tally` as none of reads, refreshes and effects. A
declaration naming a compensator the host has not registered is refused `durable-compensation-unregistered:<name>`
before anything is recorded, so a plan never takes on what its run cannot give back. A resume that declares it
with another argument or discharge is refused as the replay divergence. Outside a durable run
(`CompensationRecorder.live`) a declaration is accepted and nothing is performed: no interpreter owns that run's
exits.

**4. Performed on every exit.** The exit runs after the handler's fold on every path — the outcome returned, and an
exception out of it — and performs every declaration the run did not discharge. A declaration is discharged where a
step at its `Until` address, recorded after it, completed with an answer; a step that was refused or left undecided
gave nothing back. Each owed compensation is performed through the one wrapper, last declared first, once, at an
ordinal of its own past every step the journal holds, under `Compensate`, the subject `<name>@<the declaration's
ordinal>`, so two declarations of one compensator stay apart. The declarations are read off the JOURNAL, not off
the plan the exit followed: a resume refused before its plan reaches a declaration — another act where the dead run
took the claim — still gives back what the dead run declared. A compensation's refusal is recorded as any step's
is, and the run's outcome is the halt's: `DurableOutcome.Outcome` is untouched, and an exception goes on once the
compensations have run. `Durable.tally` counts a performed compensation among a run's effects.

**5. On resume.** A compensation that answered — completed or refused — is served and named in
`DurableOutcome.Compensated`. One attempted with no answer is undecided and closes by the standing rule (D12, D76):
re-performed where its compensator is declared `Idempotent` or the host accepts indeterminate replay, refused
otherwise and named in `Indeterminate`, until the host reconciles it. One refused retryably (D69) is performed
again. A run whose owed compensations have all run is COMPLETE, whatever its steps were: the exit writes the
invocation marker, so a run that stopped on a retryable or undecided step is not left resumable, and a
reconciliation of it is refused as a completed run's. The reason is the order of the world: the compensation gave
back what the run's later steps were planned under, so going on would perform them without it.

**6. A run that has begun compensating attempts nothing it planned.** Between the first compensation and the
marker — a compensation undecided, or refused retryably — a resume serves what the journal answered and refuses
every step of its plan it would PERFORM, with `durable-run-compensated` and nothing recorded: a retryable refusal, an
undecided step a host declared safe to repeat, and a step reconciled since are all refused rather than performed. No
standing condition is asked of it, because a fell check would void the compensation's own record (D70's
`Journal.current`). Only the compensations it still owes are performed. `DurableOutcome.Retryable` names only a
compensation of such a run, and so, read off the store, do `Journal.retryable` and `Journal.indeterminate`:
`Journal.compensating` says a run has begun, and for such a run the two readings name its compensations alone.

**7. What stays outside: a process that dies.** A process that dies performs nothing: a compensation is attempted
before it is performed, and nothing a dead process attempts lands. A dead holder's claim is the queue's own ageing
to release, and the hold a dead process left on its run file is the file store's (D72). The tests model a death as
a journal that accepts nothing after it, and hold that such a run gives nothing back, and that its resume does. An
exception a live process survives is an exit, which is the line between the two.

**8. The registry supplies HOW, never WHETHER — the question the shard asked.** Whether an undeclared compensation
may be attached to an effect kind by the host's registry rather than per plan: no. The registry names how a thing is
given back; only a plan's declaration, journaled after the act that took it has answered, binds a run to giving it
back. Three reasons. The DISCHARGE is the plan's knowledge: which later step gives the thing back, and whether the
plan staged one, is known to the plan and to no registration, and a registry-attached compensation would either
fire on a run whose own path already gave the thing back or need a discharge rule of its own. The OBLIGATION must be
in the journal before the exit that performs it, so a resume and a reader see it; an attachment is an obligation no
record carries until the exit. And an effect's success is known only in the perform phase (1. above). A compensator
the plan names is refused unregistered at the declaration; one a later host no longer registers is left unperformed
at the exit, nothing recorded, the run left open, and its name in `DurableOutcome.Uncompensated`.

**9. The host case.** A host moving a transaction with a claim onto the durable interpreter registers the claim's
release as a compensator, declares it from the plan once the bounded wait has taken the claim, and discharges it
with the planned release: the release is decided in one place, the plan, and a resume reads whether it ran. A host
adopting this retires the `finally` that released the claim on every other path in the release that adopts it.

**10. The wire and the proofs.** The journal is a host document (D61), not on the program wire, so the specification
does not move. The staging model (`proofs/Staging.fst`) is the staged list's discipline; a compensation is not a
staged call and runs after the list has stopped, so no theorem's statement moves and `proofs.json` does not move.
That the exit performs what is owed is production's, held by a test per exit path and a falsifier: with the exit
disabled, seven of the ten fail.

**What did not move.** `JournalEntry`, `JournalPhase`, `JournaledStep` and `Journal.encode` / `decode`: a
declaration and a compensation are new CAPABILITIES over the existing phases, as D86's refreshing read is, so every
journal that holds none reads, renders and describes byte for byte as before; op undo; the witness, the bounded fold
and the staging; the facets; the program wire and its specification; every `.fst`.

**Class.** Breaking: `PlanRecorders` gains `Compensate`, `DurableServices` gains `Compensators`, and
`DurableOutcome` gains `Compensated` and `Uncompensated`, so a host constructing one in full adds the field.
Everything else is additive. It RIDES `0.19.0`, whose class is already breaking and which is untagged; `<Version>`
does not move and `STABILITY.md` appends to that entry.

## D88 — A live process can GIVE UP its hold on an incomplete run: the store gains `Release`, which records the release in the run's journal (`Journal.ReleaseStep`, under `Journal.ReleaseCapability`) and gives the hold up, leaving the run incomplete and resumable by the next process that reads it; until this process reads a released run again an append to it is refused (`JournalStore.RunReleased`); a close refused on a run the process did not hold gives back the hold it took to answer; a release performs, declares and discharges nothing, so a run's compensations stand as they stood; the lock files leave with the hold (delete-on-close on Windows, removed by the store on Linux once its descriptor shows the file is still named, kept on macOS); disposing the directory under a live hold is the platform's act and every later release or close of the run is answered; amends D72 §4 and §5 (2026-12-06)

**2026-12-06. Phase 2853.**

**Context.** D72 made the file store hold a run for one live process and gave that hold up only by a close that
retires the run, or by the process's end. A host met both limits on the day it adopted the release. It disposes of
an invocation, whatever the invocation's verb answered, by moving the invocation's journal directory aside: with the
run incomplete, the hold is still open in that directory, and on Windows the system refuses the move, so the verb
failed after its effects had landed. A host that ends an invocation in a process that goes on had no way to let an
incomplete run go but to end the process. And the store's directory kept one `.lock` file per run it had ever held,
which a host whose readers walk the whole tree met as files it did not write and, while held, could not open. The
ruling this entry implements is that the host needs a contract from the store, not a second hold of its own beside
it.

**The premise, checked first, and held.** At the working head `JournalStore` had two members, `Journal` and
`Close`, and nothing on it gave up a hold on an incomplete run. Reproduced on Windows with two runs in one live
process: `Close` of the incomplete run answered `journal-store-run-incomplete` and kept the hold; a move of the
directory under that hold raised `IOException` (access denied); a retired run left its `.lock` beside where its
journal was. One fact sharpened the case: on the same machine a RECURSIVE REMOVAL of the directory under the same
live hold SUCCEEDED, because the lock file is opened with deletion shared. The refusal the host met is a move's,
not disposal's in general. Linux was not measured on the machine that reproduced it; its outcome is the process
tests' on the repository's Linux CI.

**1. The release is a member of the store, and it answers D72's reason for refusing one.** `Release: string ->
Result<unit, string>`. D72 §4 rejected a release member for two reasons. The second, that the record type grows, is
the price, and it is paid: the class is breaking. The first was that a release would let a live process hand a run
on while it may still hold the record it read. That window is now closed by the store rather than left to the host:
the store marks the run RELEASED for the process, and until a read takes the hold afresh, an append to the run from
this process is refused (`JournalStore.RunReleased`, raised as `JournalStoreRefusedException` before anything is
written). A process cannot write on a record it read before letting the run go, because another process may have
resumed and extended it since; a resume reads first, which is what it does already, so the interpreter is
unaffected. The mark is the process's, as the hold is: any read of the run in the process re-enters it. Rejected:
*refuse the release while the process may be mid-run.* No store can see a run in flight; the mark refuses the stale
append itself, which is the act that would do the harm. Rejected: *a release that hands the run to a named process.*
The next process is whoever reads it next, as after a death.

**2. What a release records, and what a resume sees.** An incomplete run with a record gains one entry: ordinal
`Journal.ReleaseStep` (`-2`), capability `Journal.ReleaseCapability` (`Release`), a completion with the value
`"released"`. Negative and apart from the invocation marker, it is no step's, no result's and no compensation's:
`Journal.stepOf`, `isComplete`, `retryable`, `indeterminate`, `compensating`, the divergence check, the exit's
ordinal past every step and `Durable.tally` all pass it by, so a released run resumes exactly as it would have
unreleased, and a reader of the journal sees when and how often it was let go. A completed run, or one with no
record, records nothing: there is nothing to hand on. A release of a run this process does not hold touches nothing
and answers `Ok`, as a close of a run with no record does. Rejected: *a journal phase of its own.* A closed union
case would make every match on `JournalPhase` grow and the stored form move for a record no reader acts on; a
reserved ordinal and capability is how the invocation marker and D87's records are carried. Rejected: *record
nothing.* The shard asks for a release that is explicit and journalled, and an audit of a run handed between
processes should not have to infer the hand-off from timestamps.

**3. What `Close` does on a released run.** It reads the run under a hold it takes for the purpose. Completed (a
later process finished it), it retires the run and clears the mark. Incomplete, it answers `RunIncomplete` and GIVES
THE HOLD BACK, and the run stays released. Generally: a refused close leaves the hold as it found it, so a close by a
process that did not hold the run no longer keeps a hold it took only to answer (D72 §4's last sentence is about the
process that holds it, and still holds for that one).

**4. A release and the run's compensations (D87).** A release is a store act: it performs, declares and discharges
nothing. A compensation the run declared and never performed, because the process that declared it died before the
exit, stays owed, and the resume's exit performs it; one refused retryably stays owed and is performed again by the
resume; a run whose compensations have all run is complete, so its release records nothing and `Close` retires it.
Each of the three is a test. Rejected: *a release performs the compensations owed.* Owing is the exit's to settle,
and a release is the opposite of an exit: the run is not over, and the next process may still reach the discharge on
the run's own path.

**5. The lock files leave with the hold.** A run's lock file exists while a live process holds the run, and the store
removes it when it gives the hold up — by a close, a release, or a refused close giving back what it took. On Windows
the hold is opened delete-on-close: the system removes the file the handle opened when the handle closes, a kill
included, and never another file of the same name. On Linux the store removes the file its descriptor names at that
moment, read from `/proc/self/fd`, so it removes its own lock wherever a host's move put it and never a file another
process created at the old path. D72 §5 kept the files for a reason that still stands: a process that has opened a
lock file and not yet locked it, when its holder removes it, would lock a file no longer named while a third process
creates and locks a new one. On Windows that window does not exist, because the exclusive open is the lock. On Linux
the open and the lock are two calls, so every hold, once locked, checks the descriptor table that its file is still
named, and opens again if it is not; a process that cannot read the table is refused the run (`HoldUnavailable`)
rather than trusted. A process killed on Linux leaves its lock file, which the next holder of that run takes and
removes. On macOS no such check is available here, so the store never removes a lock file there, as under D72; macOS
remains unmeasured. Program offers no listing of a run's files; `fileOf` names the journal. Rejected: *a sibling
directory the store owns for its locks.* It writes outside the directory the host named, at a path the host did not
choose and may not own, and two spellings of one directory would name two lock directories, which is two holds on one
run. Rejected: *lock the journal file itself.* Removing a retired journal opens the same window with the record
inside it.

**6. Disposing a directory under a live hold.** The store's guarantee is the release: a host that closes or releases
every run it holds can then move or remove the directory on every platform, and nothing of the store's is open in it.
Disposing under a live hold is the host's act, and its outcome is the platform's: on Windows a move is refused by the
system, an `IOException` out of the host's own call with the hold and the run untouched, while a removal is admitted;
on Linux both are admitted, and the hold stays on the lock file wherever the move put it. In every case a later
`Release` or `Close` of the run is answered, never raised: it gives the hold up, removes the lock file where it now
is, and records nothing where no journal is left at the directory's path. Each outcome is a process test that runs on
its own platform. Rejected: *make the store tolerate a move under a live hold on Windows.* Only by keeping nothing
open in the directory, which is the hold.

**7. The host case.** A host that ends an invocation it will not go on with in this process, and then moves or
removes the invocation's journal directory, releases the run first: it closes a completed run and releases an
incomplete one, then disposes of the directory. It needs no hold of its own beside the store's, and the lock it kept
for want of one retires in the release that adopts this.

**8. The specification and the proofs.** The journal is a host document (D61), not on the program wire, so the
specification does not move; neither does any `.fst` or `proofs.json`.

**Falsifiers.**

- *A release leaves the run resumable and records itself.* Falsified by a resume after a release that differs from
  one without it: the compensation tests read the outcome and the journal line for line.
- *The store refuses a stale append on a released run.* With the refusal disabled, two tests fail.
- *The lock files leave with the hold.* With delete-on-close disabled on Windows, seven of the twelve tests fail.
- *A refused close gives back the hold it took.* With the hold kept, the cross-process test of it fails: another
  process cannot take the run.
- *On Linux a descriptor names its file until it is removed, and a removed one reads `(deleted)`.* Falsified by a
  kernel that reports otherwise: the hold is refused `HoldUnavailable`, loudly, or re-opens until its bound and is
  refused as held.

**Class.** Breaking: `JournalStore` gains `Release`, so a host constructing a store record adds the member.
`Journal.ReleaseStep`, `Journal.ReleaseCapability` and `JournalStore.RunReleased` are additive. The surface guard over
`Fuaran.Program.Server` reports exactly that: one added-but-breaking record field and the constructor it widens. It
RIDES `0.19.0`, whose class is already breaking and which is untagged; `<Version>` does not move and `STABILITY.md`
appends to that entry.

## D89 — A retryable refusal decides the attempt it answered and NO LATER ONE: a step attempted again after it, by the resume that retried it, with no result since, is UNDECIDED (`JournaledStep.Indeterminate`, naming that attempt's capability), so a resume refuses it by default, re-invokes it only for a performer declared idempotent or under the override, and the host can reconcile it; a retryable refusal with no later attempt is still performed again; a compensation's retry reads the same way; no record form moves, and a journal written before reads this way too; amends D69 §3 and §7 (2026-12-06)

**2026-12-06. Phase 2924.**

**Context.** D69 made a refusal retryable and read a step through its newest RESULT: a resume performs a step whose
latest record is a retryable refusal again at its ordinal, appending `Attempted` and then the new result. It did not
say what the journal holds when the process dies between those two records. Then it holds, at the step's ordinal,
`Attempted`, `RefusedRetryable`, `Attempted`, and nothing after. `Journal.stepOf` read that newest first, passed
the unanswered attempt, met the refusal and answered `Retryable`, so the next resume performed the step a third
time. If the dead retry had reached the world, and the performer is not declared idempotent, that is a duplicate
effect, and nothing in the journal said it may have happened. An attempt with no result is exactly what D12 named
undecided; a retry is an attempt.

**The premise, checked first, and held.** At the working head `stepOf` answered `Retryable` for the three-record
history (its `RefusedRetryable` arm did not consult the attempt it had passed; only a not-committed reconciliation,
D76, did). Reproduced with the interpreter before any change: a push refused retryably, a resume whose push raises
inside the performer, and a third resume, which performed the push again — three pushes where the world had seen
two. The test ("the premise: the next resume does not perform the push a third time") was committed alone and red,
before the fix.

**1. The reading.** A retryable refusal is a result for the attempt it answered. An `Attempted` recorded after it
at the same ordinal, with no result after that, makes the step undecided, naming that attempt's capability, as any
attempt with no result is. Two results are followed by an attempt in a journal the interpreter writes: a retryable
refusal (D69) and a reconciliation as not committed (D76), and both now read alike; the second already did. After a
completion, a final refusal or a reconciliation as committed, a resume serves the step and attempts nothing, and an
answer whose standing condition fell is voided by its check record (D70, `Journal.current`) before it is read, so
the change reaches exactly the reachable defect. Rejected: *read ANY result followed by a later attempt as
undecided.* It is the same rule stated over results no interpreter attempts after; it would decide only journals a
host wrote by hand, which is the port's question and outside this ruling. Rejected: *a record of its own for a
retry in flight* (a `Retrying` phase). The two records a retry writes already say it: the reading was wrong, not
the record, and a new arm would move the stored form for every reader. Rejected: *a retry count or ceiling.* D69 §4
stands: one attempt per resume, no count in Program; `Journal.attemptsOf` counts both attempts.

**2. Every reader of the step, against the reading.** They all read `stepOf`, so they move together.
`Journal.retryable` and `Journal.indeterminate` list the step by exactly one of them: the second, now.
`Journal.reconcile` accepts it, and its record carries the RETRY's attempt (the newest `Attempted`), which is the
one the journal cannot decide; reconciled as committed, a resume serves the answer; as not committed, it performs
the step once. The run stays resumable: it stops undecided, `DurableOutcome.Indeterminate` names the step, and no
invocation marker is written (D76). The replay-divergence check is unaffected: a retry is journaled under the
identity of the attempt before it. A standing answer earlier in the run (D70) is now PINNED by the dead retry, where
a retryable refusal that performed nothing did not pin it: the retry may have reached the world, and an answer
something may have acted on is served, unasked. `Controls.midStageWindows` reports the retry, in flight or dead, as
an open window, which a mid-stage suspend records; before, a retry in flight was invisible to it. `Durable.tally`
counts `Attempted` records and is unaffected.

**3. The resume, course by course.** For the three-record history: the default refuses with
`durable-indeterminate-step` and reaches no performer; a performer declared `Idempotent` is re-invoked, with no
override to record; under `acceptingIndeterminateReplay` it is re-invoked and the override is recorded; reconciled
as committed it serves the answer; reconciled as not committed it performs once. A step refused retryably with no
later attempt is performed again, as D69 ruled. A test for each.

**4. Compensations (D87).** An exit performs a compensation through the same wrapper as any step, at an ordinal of
its own, so a compensation refused retryably whose retry died inside the compensator reads as undecided too: the
resume's exit does not perform it again unasked, the run stays open with the compensation named in
`Journal.indeterminate`, and a reconciliation as not committed lets the next exit perform it once and complete the
run. Tested.

**5. Journals written before this change.** No record form moves: `JournalEntry`, `JournalPhase` and the stored
form are as they were, and the history above is byte for byte what a process before this change wrote. So a stored
run left in that state reads as undecided when it is next read, where it read retryable, and its next resume refuses
the step rather than performing it again. A retry that answered, refused again, or was never attempted reads as it
did. A completed run never holds this shape: a dead process writes no marker.

**6. The proof leg: the staging model is unchanged, and this is why.** The model reads a step through `j_step`, and
the one production-to-model adaptor reads it through `stepOf` (D69 §8), so the history reduces to `JIndeterminate`
with no adaptor change, and `indeterminate_refused_by_default` and `indeterminate_reinvoked_only_by_name` govern its
resume as stated; a test asserts the reduction, and that a retryable refusal alone still reduces to `JUnrun`. No
ladder row stated the retry reading (D69 §8 kept `proofs.json` still), so none moves for it; `proofs/README.md` says
the reduction beside the reconciled one. In the same change the ladder gains the `policy` row D86 §10 left
unwritten: the model does not name the refreshing read's `ReadRefreshed` capability, worded on D70's terms, with no
theorem statement moved and no `.fst` touched.

**No program-wire change.** The journal is a host document (D23, D61); no specified document carries a retry or its
reading.

**Falsifiers.** With the guard on the retryable refusal removed, eight of the ten new tests fail and one errors (the
reconciliation it relies on is refused `journal-reconcile-not-indeterminate`); the tenth, a retryable refusal with no
later attempt performed again, passes on both, as it must.

**Class.** No union case, record field, member or signature moves; the surface is unchanged and the change is a
reading a consumer can observe. It RIDES `0.19.0`, which is untagged and whose class is already breaking;
`<Version>` does not move and `STABILITY.md` appends to that entry, under what a consumer pays.

## D90 — A declared invariant is CHECKED: the placement is ruled to Program; the check is composed around the runs as new entry points (`BoundedActions.runChecked`; `Handler.runPlannedChecked` / `runWithChecked`; `Durable.runChecked`; `Undo.runChecked`; `ServerSession.initChecked` / `dispatchChecked`), each returning the breaches beside an unchanged outcome; a server breach is a halt at the phase boundary, so nothing is performed; the session rolls back to the last checked state; with nothing declared each is the run it wraps; the theorems are about the composition; extends D85 (2026-12-06)

**2026-12-06. Phase 2970.**

**Context.** D85 decided what an invariant is, where it is declared and what a breach is, and left one question
to the maintainers: whether the vocabulary stays in Program or moves to the effect-policy library. **The
placement is ruled to Program**, as D85's design note recommended (option A), and this entry records what was
built on that answer.

**Premises checked first.** D85 superseded the shard's "restate the fold's model over the invariant shape": the
check is composed around `BoundedActions.run` and `Handler.runPlanned`, so no statement of either model moves,
and the theorems are about the composition. The check never runs in the fold. The run, `runWith`, `runPlanned`
and every outcome type keep their signatures. And one premise was sharpened: a server handler's perform phase
can still land a host call's result in a binding slot AFTER the boundary, so "the committed store satisfies
the declarations" is not true unconditionally; it is stated below in the form that is.

**1. The vocabulary** (`Fuaran.Program.Bounded`): `InvariantCondition.OverStore` / `.OverState`, `Invariant`,
`InvariantReading` (`NotTrue`, `Unresolved`, `Errored`, `Refused` with the canonical refusal), `InvariantBreach`,
`InvariantDeclarationDefect` with its tokens, and `Invariants.validate`, `storeBreaches`, `stateBreaches` and
`breaches`. Every type is new; no record gains a field and no closed union a case.

**2. The client run.** `BoundedActions.runChecked` runs `run` and checks the store forms against the store it
returned; a breach answers the entry store with no effect, keeping the diagnostics, the halt flag and the
placement. D60's settle is not changed: a breach is not a step's refusal.

**3. The server handler.** `Handler.runPlannedChecked` checks every invariant against the planned state when the
plan completed, and a breach marks the plan halted at the boundary, so `finish` rolls back as for a plan-phase
halt and nothing is performed. `runPlanned` is the same function with a boundary that asks nothing.
`Durable.runChecked` reaches the same boundary through the journalled run; the check reads only the plan, so
nothing is journaled for it. `Undo.runChecked` checks the state forms at the inverse handler's boundary, since
the bindings an undo restores are restored after it. The Indeterminate and Unrun arms of the durable wrapper
answer as they did.

**4. The session.** `ServerSession.initChecked` refuses an initial state that breaches, naming every breach.
`dispatchChecked` runs each handler an event reaches through the checked handler run, so a breaching handler
rolls itself back while the fold carries on, and checks the event's final store (store forms) before the commit.
An event breach rolls the bindings back to the last checked state: the store the last committed handler left,
or the entry store. A handler that committed is never rolled back (D7, D8), and its edit stands. The step reports
itself uncommitted with no client effect; `ServerStepOutput` does not move, and the breach record (`Some
handler` or `None` for the event, with the breaches) is returned beside it.

**5. The theorems.** `BoundedFold.fst` §10: `run_checked_preserves_invariants` (a), `run_checked_breach_rolls_back`,
`run_checked_holding_is_run`, `run_checked_undeclared_is_run` (c). `Staging.fst`, at the phase boundary:
`breach_performs_nothing` (b), `checked_holding_is_run`, `checked_undeclared_is_run` (c), and
`checked_commit_held_at_the_boundary` (a at the server: a committed run was accepted at its boundary, and where
nothing staged lands in a slot the committed store is the planned store). Each is tied to production by a
differential host at the toy witness with a go-red.

**Why nothing is amended.** D85 is extended, not changed: every decision in it is what was built. D8's boundary
gains the second condition D85 named; D19 §1 and D60 are untouched.

**Not claimed.** That an invariant holds of what the perform phase lands after the boundary, or of the world a
performer acts on; under the durable interpreter a plan act performed while planning stands, as under any
plan-phase halt. Concurrency between two sessions over one state. The session's event check and the undo's
end-of-run check as theorems: they are production's compositions of the checked handler run, tested and not
modelled.

**Class.** Additive. The surface guard reports added members only, over both packages. The change rides the
`0.19.0` draft, whose class is already breaking, so the slot does not advance.

## D91 — A declared invariant is NOT discharged statically by a standing leg: a spike walk at the toy witness proves 25 of 33 sample claims and none it proves is breached by the real fold, but no witness here can state those claims, what it proves are memberships over literal writes, and a standing leg would need a structural view of an expression, of an op and of an invariant at the generic tier; the walk and its differential stay in the test project as the measurement; nothing under `src/` moves (2026-12-06)

**2026-12-06. Phase 2971. Amends no entry.** The measurement, the samples, the walk and the differential are
[`docs/declared-invariants-static-discharge.md`](docs/declared-invariants-static-discharge.md); this entry records
the ruling.

**Context.** D85 and D90 check a declared invariant at run time, on the initial state and at the boundary of every
unit. D85 §3 left a structural form of an invariant at the generic tier to this measurement: how many of the
invariants an author would declare a total walk, of the kind `Demanded.ofTree` is, can show to hold before a program
runs, and at what cost.

**Premises checked first.**

- The generic tier sees what an expression reads and never what it computes (`ExprWitness` is `Resolve` against a
  concrete store and `Uses`). Held, and sharpened: a literal write's value IS visible (`ActionView.Assign`), so what
  a walk lacks is a structural view of an expression and a structural invariant form, and nothing else.
- The walk runs at a witness whose expressions it can see. Held: the toy's `Const` and `Read`.
- The toy can state an integer bound. REFUTED: `ToyExpr` has no comparison, a store form holds only on the boolean
  `true`, so its one non-trivial store form is "the key holds true", which breaches on the samples' empty initial
  store; its op channel has no guard, so no state form is declarable. No witness in this repository has a
  comparison. The claims are therefore written in a structural form of the spike's own, and the run-time half runs
  at a test witness that widens the toy's expression type by those forms, the fold unchanged.
- The samples hold integer state to bound. Sharpened: one key in fourteen scenarios. Membership, whose integer case
  is the bound, is measured beside it.

**What was measured.** Fifteen samples (the `driver-semantics-toy` family's fourteen seeds and `archive-report`),
33 claims fixed and committed before the walk was written. The walk, generic over `ActionView` with the two
structural views handed in, is inductive per claim, so it needs no fixpoint. It proved 25: the integer bound (1 of
1), 21 of 24 memberships, 3 of 5 label claims. The 8 left: a relation, two the argument policy refuses at run time,
one through a handler's commit, two whose handler PLANS what they forbid, and two no structural form states. The
differential runs every sample through `BoundedActions.runChecked` and `ServerSession.initChecked` /
`dispatchChecked`, beside the unchecked trajectories: no claim reported proved is breached, and five falsifiers turn
it red when the walk is made to prove them.

**The decision.** No standing leg, now. Three reasons, in order of weight:

1. **Nothing could declare what it proves.** At every witness in this repository the proved claims are not
   declarable, so a static verdict would discharge a claim the run-time check cannot read. Making them declarable
   is the domain's: its expression language must state them.
2. **It would cost three generic members.** A structural view of an expression (an `ExprWitness` member), of what
   an op writes (a state witness member) and a structural invariant form. A required member breaks every witness,
   which is D85 §1's reason for keeping invariants off the witness.
3. **What it proved is the cheap part.** Every proof is a membership or a bound over slots the tree writes with
   literals; every toy claim it left involves a handler's plan or commit, the argument policy or a relation, which is
   where the run-time check already stands and rolls back.

**What would reopen it.** The same walk, measured at a witness whose expression language can state a bound (the UI
witness is the candidate, through its literal and state-read bindings), showing that the claims its programs'
authors declare fall in the per-slot fragment and are not already visible as literal writes. Nothing is filed.

**A finding the measurement made, recorded and not changed.** At a server handler's boundary the check reads the
PLANNED state (D85 §4), so a plan that writes what a claim forbids is a breach there even when its perform then fails
and nothing commits. A claim that holds only of committed states cannot be declared over such a handler. This is
D85 working as written; a test pins the one place the two readings differ.

**The other host.** A static verdict is a property of a program, its witness and its placement, decided before
anything runs, so a standing version would be .NET tooling and would hold of another host exactly as far as that
host folds as the reference does. The Rust host carries no declared invariants today. Phase 2791's Verus spike
proves laws of that host's budget code, a claim about a host rather than a program; the two share only the
assumption that the host's fold is the model's.

**Not claimed.** That a walk with a relational domain, an invariant-inference pass, or a prover would not do better;
the ruling is about this walk's kind, as the shard scoped it. Anything at the UI witness, which was not measured.

**Class.** None. Test files, a document and this entry; `<Version>` stays at the `0.19.0` draft and `STABILITY.md`
does not move.

## D92 — The handler OUTLINE lists a program's declared invariants after its stages: the declaration is read as an ARGUMENT beside the handler, never off the document (`HandlerWire.invariantsOf`), validated as a host validates it and refused with the same defects; a state form shows its guard as a guard step does, a store form only what its expression reads, never what it computes; every string is quoted as data; with none declared the text is the outline's, byte for byte (`HandlerOutline.renderWithInvariants`); extends D83 and D85 (2026-12-06)

**2026-12-06. Phase 2973. Amends no entry.**

**Context.** D83 gives a received handler document an outline a reviewer reads without the source. D85 and D90 let
a program declare invariants and check them at every unit's boundary. A reviewer of a received program should see
what the program promises, not only what each handler does.

**Premises checked first.** The outline (`HandlerOutline`, `HandlerWire.outlineOf` / `outline`) and the declaration
(`Invariant`, `Invariants.validate`) both exist as shipped. The declaration is not on the handler document and not
on the witness (D85 §1): it is one list per program, handed over by the host beside the program. So the outline
cannot find it in what it reads, and takes it as an argument.

**The decisions.**

1. **New entry points; nothing existing moves.** `HandlerWire.invariantsOf witness describe declared` answers the
   declaration as the outline lists it (`OutlineInvariant`: the name and an `OutlineInvariantCondition`), and
   `HandlerOutline.renderWithInvariants invariants outline` writes the outline's text followed by the list.
   `outlineOf`, `outline`, `render` and the `HandlerOutline` record are untouched, so the outline of a handler
   stays a property of the handler alone, and the invariants a property of the program.
2. **A declaration the host would refuse is refused, not outlined.** `invariantsOf` runs `Invariants.validate` and
   answers its defects, by position, as `outline` answers a document the host would refuse with the host's
   `WireRefusal`.
3. **What is shown of a condition is what the contract already answers.** A condition is opaque at the generic
   tier (D91). Of a state form: its guard op as a guard step is shown, the domain's words for it through the same
   `describe` the outline takes, and the op's own reach through the argument policy's one reading (the reading is
   now one private helper the outline and this share). Of a store form: the bindings and queries the expression
   reads, through `ExprWitness.Uses`, and never a value; an expression that reads nothing is said so. No member is
   asked of any witness and no description of an expression is invented.
4. **The text.** After the stages, one header line counting the invariants and saying when each is checked, then
   one line per invariant in declaration order. The name, every description and every key are rendered through
   `HandlerOutline.quoted`, so a declaration cannot add a line or a step to the outline, and a long string is cut
   at the outline's bound and says so. With none declared `renderWithInvariants` is `render`.

**D85 §6 is not crossed.** The outline is the host's reviewer's text, not a document a caller receives; the names
it shows are the program author's own, shown as data, as the handler's own author-chosen name already is.

**Not claimed.** That a listed invariant holds: the outline says what is declared and when it is checked, and the
check is D90's. A structural rendering of an expression, which waits on a structural view at the generic tier.

**Class.** Additive. The surface guard over `Fuaran.Program.Server` reports fourteen added members and nothing
else, and `Fuaran.Program.Bounded` is unchanged. The change rides the `0.19.0` draft, whose class is already
breaking, so the slot does not advance.

## D93 — A replay of a COMPLETED run reaches no performer at an UNDECIDED step: the step answers the default `durable-indeterminate-step` refusal and is listed in `DurableOutcome.Indeterminate`, whatever the performer's declaration and whatever `acceptingIndeterminateReplay` says; nothing is appended and no override is recorded; an UNRUN step on the same replay is left as it is, unruled; no record form, member or theorem statement moves; amends D89 §3 and the re-invocation routes of D12 for a completed run (2026-12-06)

**2026-12-06. Ruled by the repository owner.**

**Context.** D61 and D69 settle that a completed invocation is REPLAYED, not skipped, to recompute its outcome,
and that the replay reaches no performer; D69 says what a retryable refusal answers there (the refusal, served),
and D72, D76 and D89 keep the marker off a run that stopped undecided. None of them said what an UNDECIDED step
answers on that replay. The wrapper's undecided arm did not ask whether the run had completed: a performer declared
`Idempotent`, or any performer under `acceptingIndeterminateReplay`, was invoked again, and its `Attempted` record
and result were appended to the sealed journal. Only the default answer, the refusal, matched D61.

**The premise, checked first, and held.** A journal holding a land answered, a push `Attempted` with no result and
the invocation marker, replayed through `Durable.runWith`. Under the default the push is refused and listed. With
the push declared `Idempotent`, under the override, and under both, the push performer was reached once each time.
Three of the four new tests ("a replay of a completed run answers an undecided step with the default refusal") were
red before the fix; the default case passed on both, as it must.

**1. The ruling.** On a replay of a completed run an undecided step answers what the default answers: the halt
under the call's capability with `durable-indeterminate-step`, the ordinal in `DurableOutcome.Indeterminate`, no
performer at it or after it. The performer's declaration and the opt-in are not read there. Nothing is appended:
the marker is already written and is not written again, and no override is recorded because nothing was
re-invoked. `DurableOutcome.Indeterminate` is the list meant; `Journal.indeterminate` stays empty for a completed
run, as it was, because it names what a RESUME would meet and no resume goes on with a completed run, and
`Journal.reconcile` still refuses a completed run (D76).

**2. What it amends.** D89 §3 named the re-invocation of an undecided step for a performer declared idempotent and
under the override, and D12 named the opt-in; both now hold for a run that has NOT completed only. A run that has
not completed resumes an undecided step exactly as before.

**3. How a completed run comes to hold one.** A dead process writes no marker, so the interpreter does not seal a
run it left undecided. A run whose exit performed every compensation it owed is marked complete whatever its steps
were (D87), but its replay is compensating and attempts nothing it planned, so it reached no performer before this
change either. What reached one is a journal a host's port wrote or carried in that shape; the fix closes the
wrapper for every such journal rather than reasoning about how it arrived.

**4. Left: an UNRUN step on a replay of a completed run.** Reproduced: a sealed journal holding only the land, under
a handler that lands and then pushes, replays the land and PERFORMS the push, appending its records to the sealed
journal. That contradicts D61's "reaches no performer", but no decision says what such a step answers instead: it
has no record to serve and no undecided attempt to refuse, and reading it as divergence or as undecided would be a
new ruling. This entry does not extend §1 to it by analogy. Nothing there is changed, and it is left for a ruling. _(Closed by D94: the step is refused as a divergence.)_

**5. The proof leg.** The staging model has no invocation marker: it reads a step through `j_step` alone, and the
production-to-model adaptor reduces an undecided step to `JIndeterminate` whether or not the run completed, so
`indeterminate_reinvoked_only_by_name` is stated over journals that carry no completion. No differential host
feeds a completed run holding an undecided step, and none moved. The ladder gains a `policy` row,
`durable-completed-replay-not-modelled`, on D69 §8's terms; no theorem statement moves and no `.fst` is touched.

**No program-wire change.** The journal is a host document (D23, D61); no specified document carries a completed
run's replay.

**Falsifiers.** With the completion guard removed, three of the four new tests fail (the push performer is
reached); the fourth, the default, passes on both.

**Class.** No union case, record field, member or signature moves; the change is a behaviour a consumer can
observe. It RIDES `0.19.0`, which is untagged and whose class is already breaking; `<Version>` does not move and
`STABILITY.md` appends to that entry.

## D94 — A replay of a COMPLETED run refuses a step the sealed journal holds NO RECORD for: it is answered as the replay's DIVERGENCE (`durable-replay-divergence`, or the read's or act's own divergence where the step is a plan-phase read or act), reaches no performer, and appends nothing; steps after it are not reached; it is not listed in `DurableOutcome.Indeterminate`; a run that has not completed performs an unrun step as before, and a run that has begun compensating answers its planned steps as before; no code, member or record form is minted; closes D93 §4 (2026-12-06)

**2026-12-06. Ruled by the repository owner; the code is the maintainers' reading.**

**Context.** D93 §4 left open what a replay of a completed run does at a step the sealed journal holds no record
for. The wrapper read it as unrun and performed it: a sealed journal holding only a land, replayed under a handler
that lands and then pushes, served the land, PERFORMED the push and appended its records to the sealed journal,
against D61's "a completed invocation is replayed and reaches no performer".

**The premise, checked first, and held.** At 64344ae the replay above performed the push once; with a third stage
behind it, both pushes. Two of the four new tests ("a replay of a completed run refuses a step the journal holds no
record for (D94)") were red before the fix; the two controls passed on both.

**1. The ruling (the repository owner).** On a replay of a completed run, a step the sealed journal holds no record
for is REFUSED. No performer is reached and nothing is appended to the sealed journal.

**2. The code, and why it is the divergence (the maintainers' reading, not the owner's words).** A completed run
recorded nothing at that ordinal, so a replay that reaches a call there has diverged from the run it replays, and no
recorded answer exists to serve: it is the case `durable-replay-divergence` already names, with "nothing recorded"
in place of "something else recorded". The wrapper's one selection of the divergence code is shared by both cases
(`divergence` in `wrapAtWith`), so a plan-phase ACT is refused `durable-plan-act-diverged:<act>` and an ENTRY READ
(or a refreshing one) `durable-entry-read-diverged:<subject>`, as their divergence always was, and every other
call `durable-replay-divergence`. The halt is the existing `PerformFailed` under the call's capability; nothing
new is needed to say it. No code is minted. The step is NOT listed in `DurableOutcome.Indeterminate`: it was never
attempted, so there is nothing to reconcile, and `Journal.reconcile` refuses a completed run in any case (D76).

**3. Checked before the fix.** No other path answers divergence for such a journal under any setting: the divergence
check fires only where the journal holds a record at the ordinal, and here it holds none. The refusal's shape
carries the capability and the code, which is all "nothing recorded here" needs.

**4. What is unchanged.** A run that has NOT completed performs an unrun step exactly as before (tested). A run that
has begun compensating (D87) still answers a step it planned with `durable-run-compensated` (tested over a sealed,
compensated journal whose planned release is unrun); only a compensation its exit would perform at an unrecorded
ordinal of a completed run is now refused as divergence, and a run is marked complete only once every compensation
it owed is recorded, so its exit finds them served. Steps after the refused one are not reached: the handler halts
there (tested with a second push behind it, under the idempotent declaration and the override). The operator
controls' refusal is asked only where a performer would be invoked, so it is not asked here.

**5. The proof leg.** The staging model has no invocation marker, so `replay_unrun_is_perform` is stated over
journals that carry no completion, as `indeterminate_reinvoked_only_by_name` is (D93 §5). No differential host feeds
a completed run, and none moved. The `policy` row `durable-completed-replay-not-modelled` now names both cases; no
theorem statement moves and no `.fst` is touched.

**No program-wire change.** The journal is a host document (D23, D61); the `kill-and-resume` scenarios resume runs
that did not complete.

**Falsifiers.** With the completion guard on the unrun arm removed, two of the four new tests fail (the push is
performed); the two controls pass on both.

**Class.** No union case, record field, member or signature moves; the change is a behaviour a consumer can
observe. It RIDES `0.19.0`, which is untagged and whose class is already breaking; `<Version>` does not move and
`STABILITY.md` appends to that entry.

## D95 — Windowed limits, demanded JSON parsing, embedded wire codecs, durable compensations, file journal stores and denial detection fail closed: wider-width/saturating limit arithmetic and non-negative counters; `JDoc` AST null erasure preserving `DuplicateMember` and escaped keys; `WireLimits` enforced on `ProgramWire.embedded`; permanently-refused compensations preserved in `Uncompensated` rather than marked compensated (amends D87 §5); bounded `JournalStore.file` process caches with per-line SHA-256 hash-chain and invocation verification; lock-synchronised `DenialDetector.watching` (2026-12-10)

**2026-12-10. Phase 3039.**

**Context.** Six fail-open edges were identified across `Fuaran.Program.Bounded` and `Fuaran.Program.Server`:
unchecked `int32`/`int64` arithmetic in `WindowedLimits.decide` and unguarded negative counters in
`WindowCounter.decode`; raw-string slicing in `Demanded.parseDocument` (`eraseMemberNullAt`) that bypassed
`DuplicateMember` checks and failed to decode JSON-escaped keys; missing `WireLimits` enforcement on
`ProgramWire.embedded`; `Durable.compensateOwed` marking permanently-refused compensations in
`DurableOutcome.Compensated` and sealing the run complete; unbounded process-wide `held`/`released` caches and
unverified lines in `JournalStore.file`; and unsynchronised mutable counter state in `DenialDetector.watching`.

**The premises, checked first, and all held.** Every defect reproduced red-before-green in
`HardeningRegressionTests.fs` (14/14 initial regression tests failed on the unpatched tree before the fixes).

**1. Windowed limits (`ServerEffect.fs`).** `WindowCounter.decode` now rejects negative `count` or negative
`quantity` as `window-counter-malformed`, aligning production with the `nat` fields in `proofs/EffectGate.fst`.
`WindowedLimits.decide` evaluates timestamp differences (`now - since`, `now - last`) and quantity sums
(`sum + quantity`) in `System.Int128` and count caps (`int64 count + 1L > int64 cap`) in `int64`, with saturating
updates on admission, so extreme timestamps or counts never wrap to admit past a limit.

**2. Demanded JSON parsing (`Demanded.fs`).** The raw-string slicing helper `eraseMemberNullAt` and single-caller
`readStrict` are removed. `Demanded.parseDocument` parses once through `Fuaran.Core.JDoc.read` under
`ReadOptions.strict.Limits`, walks the AST to erase object-member `DNull` entries (recording path-qualified member
names up to `MaxErasedNulls` and refusing root or array-item `null` as `NotJson`), and converts to `JVal` via
`JDoc.toJVal`. This enforces `DuplicateMember` across all keys (including null-valued and JSON-escaped keys),
decodes JSON escapes on member names, and prevents a nested `server: null` from spoofing a missing top-level
`server` tier.

**3. Embedded wire codecs (`ProgramWire.fs`).** `ProgramWire.embedded` parses embedded text through
`Decoder.parse WireLimits.readOptions` before calling `codec.ReadAll`, enforcing all five §2.10 limits on embedded
payloads and mapping breaches to `RefusalClass.LimitExceeded`.

**4. Durable compensation failure preservation (`Durable.fs`, amends D87 §5).** In `Durable.compensateOwed`, only a
compensation that completes (`Ok _`) is added to `DurableOutcome.Compensated`. A retryable refusal or indeterminate
step stays in `Retryable` / `Indeterminate` as before; a permanent (non-retryable) refusal is recorded in the
journal as `Refused` as before, is NOT added to `Compensated`, is preserved in `DurableOutcome.Uncompensated`, and
withholds the invocation completion marker so the run stays open rather than being silently retired as compensated.

**5. File journal store bounds and integrity (`Journal.fs`).** `JournalStore.file` bounds process-wide `held`
handles at `JournalStore.MaxHeldRuns` (4096, failing closed with `HoldUnavailable` when full rather than dropping
active holds) and `released` tombstones at `JournalStore.MaxReleasedRuns` (4096, pruning retired journals first and
evicting oldest entries while keeping queue memory bounded). Every line on disk is written as
`<sha256-hex>\t<canonical-json>\n`, hash-chained from a run-scoped genesis digest (`fuaran-journal-v1\n<run>`).
`readHeld` verifies every line's digest, chain link, JSON/journal decode, and exact `entry.Invocation = run` match
(raising `InvalidDataException` instead of silently filtering foreign entries); `appendHeld` trims torn tails and
reads the tip digest in bounded backward chunks, failing closed on a damaged tail.

**6. Denial-detector concurrency (`DenialDetector.fs`).** `DenialDetector.watching` guards `outside`, `ordinary`
and `reached` under a per-watcher lock, atomically snapshots and consumes the breach window inside the lock, and
invokes `registry.OnDenied`, `detector.OnPattern`, `detector.MidStage` and `DurableControls.record` outside the
lock to avoid re-entrancy deadlocks while eliminating lost updates and duplicate breach reports.

**Class.** Additive (`JournalStore.MaxHeldRuns` and `JournalStore.MaxReleasedRuns` literals); no existing public
signature or union/record shape changes. The D87 §5 behaviour amendment and file-journal integrity format ride the
open draft slot `0.19.0`; `<Version>` does not move.

## D96 — O(E) indexed durable replay and journal scans, local gate parallelisation under 120 s, mega-file decomposition and trimmed Directory.Build.props (2026-12-10)

**2026-12-10. Phase 3042.**

**Context.** After Phase 3039 (`b6e9081`), `Durable.runGuardedAt` re-ran `Journal.current` and linear scans
(`Journal.stepOf`, `capabilityOf`, `subjectOf`) on every step — yielding `O(E^2)` replay time on large journals and
`O(E^3)` worst-case scans in standing-condition pinning (`pinned`) and exit compensation (`compensateOwed`), while
`Journal.resumableWhere` (`retryable`/`indeterminate`) and `Durable.completedRecords` (`findings`/`derivations`) were
also `O(E^2)`. In addition, `Demanded.fs` (3,058 lines, 170 KB), `Durable.fs` (2,996 lines, 157 KB) and `Journal.fs`
(2,246 lines, 107 KB) combined separable concerns into >100 KB files; `Directory.Build.props` stood at 335 lines due
to archived release-note comments; and the full local verification gate (`run.ps1`) ran sequentially in 188.75 s cold.

**Premise check at take (`b6e9081`, all 5 held; premise 2 sharpened):**
- **Durable replay (`b6e9081` baseline, `bench-replay.fsx`):**
  - 500 steps (1,001 events): first run 1.12 ms, replay **77.85 ms**, `Journal.indeterminate` 22.98 ms
  - 1,000 steps (2,001 events): first run 2.27 ms, replay **166.51 ms**, `Journal.indeterminate` 61.02 ms
  - 2,000 steps (4,001 events): first run 5.90 ms, replay **467.20 ms**, `Journal.indeterminate` 194.57 ms
  - 5,000 steps (10,001 events): first run 16.25 ms, replay **1,542.27 ms** (~95x slower than first run), `Journal.indeterminate` **405.27 ms**
- **Full gate baseline (`b6e9081`, cold `pwsh -NoProfile -File run.ps1`):** **188.75 s** total
  (`dotnet tool restore` 4.31 s, `fantomas` 3.10 s, `check-pins.ps1` 2.64 s, `dotnet build Fuaran.Program.slnx` 53.80 s,
  `Fuaran.Program.Bench` 13.78 s, `Fuaran.Program.Bounded.Tests` 15.74 s, `Fuaran.Program.Tests` 41.80 s,
  `Fable/node` parity leg 52.74 s).

**1. O(E) indexed durable replay, journal scans, pinning and compensation (`Journal.fs`, `DurableReplay.fs`, `DurableCompensation.fs`).**
- `Journal.JournalIndex` (internal, `Journal.fs`) builds a single `Dictionary<int, IndexedStep>` over
  `Journal.current entries` in one `O(E)` pass using `Journal.advanceStep` (proven equivalent to newest-first
  `Journal.stepOf`, and pinned across 200 randomised adversarial phase sequences in `DurableReplayPerfTests.fs`),
  supporting `O(1)` `StepOf`, `CapabilityOf`, `SubjectOf`, `IsComplete` and `O(1)` `RecordFellCheck` voiding.
  `Journal.resumableWhere` (`retryable` / `indeterminate`) and `DurableReplay.completedRecords` (`findings` /
  `derivations`) now build one `JournalIndex` rather than rescanning per step.
- `DurableReplay.ReplaySession` precomputes `maxPinningStep` once over `JournalIndex` so `pinned step` reduces from
  `O(E^2)` per step (`O(E^3)` total) to `O(1)` (`maxPinningStep > step`).
- `DurableCompensation.compensateOwed` indexes `maxCompletedByCapSubj` and `firstCompensateBySubj` in one `O(S)` pass
  over `JournalIndex`, reducing discharge checks and ordinal lookup from `O(E^3)` to `O(E)`.
- **Post-change measured timings (`bench-replay.fsx`, same harness):**
  - 500 steps (1,001 events): replay **1.66 ms** (46.9x faster), `indeterminate` **0.40 ms** (57.5x)
  - 1,000 steps (2,001 events): replay **4.35 ms** (38.3x faster), `indeterminate` **0.76 ms** (80.3x)
  - 2,000 steps (4,001 events): replay **7.94 ms** (58.8x faster), `indeterminate` **1.77 ms** (109.9x)
  - 5,000 steps (10,001 events): replay **19.91 ms** (**77.5x faster**), `indeterminate` **5.40 ms** (**75.0x faster**)
- All five regression tests in `tests/Fuaran.Program.Tests/DurableReplayPerfTests.fs` (equivalence over 200 random
  journals, 10,001-event replay, 10,000-event `indeterminate`/`retryable`, 2,000-read standing-condition pinning and
  1,000-declaration exit compensation) pass in ~130 ms total.

**2. Cohesive module decomposition with 100% public API compatibility.**
All extracted files keep the exact same namespace (`Fuaran.Program.Bounded` or `Fuaran.Program.Server`), type/module
names, signatures and Fable portability (`Demanded` forwards public/internal codec symbols to `internal DemandedParser`):
- `src/Fuaran.Program.Bounded/Demanded.fs` (3,058 lines, 170 KB) ->
  `ArgumentPolicy.fs` (495 lines, 28.1 KB) + `DemandedParser.fs` (1,550 lines, 82.0 KB) + `Demanded.fs` (1,096 lines, 54.6 KB).
- `src/Fuaran.Program.Server/Journal.fs` (2,246 lines, 107 KB) ->
  `Journal.fs` (1,538 lines, 77.2 KB) + `JournalStore.fs` (823 lines, 39.9 KB).
- `src/Fuaran.Program.Server/Durable.fs` (2,996 lines, 157 KB) ->
  `DurableReplay.fs` (1,021 lines, 46.7 KB) + `DurableCompensation.fs` (256 lines, 10.8 KB) + `Durable.fs` (1,767 lines, 94.4 KB).
- `tests/Fuaran.Program.Tests/CoreSourceGuardTests.fs` extends its structural guards (`no second stage fold` and
  `no contract surface names an engine`) to scan `JournalStore.fs`, `DurableReplay.fs` and `DurableCompensation.fs`
  beside `Journal.fs`, `Facets.fs` and `Durable.fs`, while `Handler.runPlannedAt` remains in `Durable.fs`.

**3. Local gate optimisation under 120 s (`run.ps1`, delivered via operator-commit patch `run-ps1.patch`).**
- Overlaps the read-only `tools/check-pins.ps1` preflight with `dotnet tool restore` + `dotnet fantomas src tests`.
- Builds `Fuaran.Program.slnx` once, runs `Sync-InRepoAssemblies` (SHA-256 verification and refresh of every in-repo
  library `.dll`/`.pdb` across all test runner `bin/` directories in ~10 ms — closing the transitive-copy staleness
  hazard documented in `run.ps1` without per-runner MSBuild overhead), and executes all three `.NET` test runners
  (`Bench`, `Bounded.Tests`, `Tests`) and the Fable/node parity leg (preserving `--noCache`) in parallel, emitting each
  leg's complete output verbatim in deterministic original order.
- **Measured timings (same tree, full lane, zero checks dropped):**
  - Cold baseline (`b6e9081`, unmodified `run.ps1`): **188.75 s**
  - Optimised `run.ps1` (warm): **76.91 s** (exit 0: 18 + 824 Expecto tests, Bench, Fable `--noCache` + node)
  - Optimised `run.ps1` (cold, after removing all `bin/`, `obj/` and Fable `output/`): **54.89 s** (3.44x speedup;
    restore+fantomas||pins 2.29 s, full cold build 22.90 s, parallel tests+Fable 29.70 s)
- **Falsifier probe:** Perturbing `BoundedActions.halted` (`Halted = true` -> `false`, signature-preserving IL body
  change two hops below `Fuaran.Program.Tests`) and running optimised `run.ps1 -Lane fast -SkipFormat -SkipPins` failed
  red immediately (exit 1 on the bounded-fold oracle/parity suite), confirming no stale transitive assembly is served.

**4. `Directory.Build.props` trim (`CHANGELOG.md`).**
Archived release-note comments (`0.2.0` through `0.19.0` draft notes) moved verbatim in summary form to `CHANGELOG.md`
(103 lines); `Directory.Build.props` trimmed from **335 lines to 21 lines** while preserving `<Version>0.19.0</Version>`,
`<WarningsAsErrors>FS0025;$(WarningsAsErrors)</WarningsAsErrors>`, `<FuaranRestorePath>public</FuaranRestorePath>` and
every MSBuild property verbatim.

**Class.** Non-breaking internal refactor and performance optimisation (`JournalIndex`, `DemandedParser`, `DurableReplay`
and `DurableCompensation` are `internal`; all public types, modules, literals and signatures keep their exact names and
shapes). Rides the open draft slot `0.19.0`; `<Version>` does not move.

## D97 — `EffectJournal.AppendBatch` with single-open, pooled-buffer, hash-chained, single-`Flush(true)` persistence in `JournalStore.file` (2026-12-11)

**2026-12-11. Phase 3070.**

**Context.** Before this change, `JournalStore.file` (`src/Fuaran.Program.Server/JournalStore.fs`, extracted from
`Journal.fs` by Phase 3042 / D96) opened a fresh `FileStream(..., FileOptions.WriteThrough)`, trimmed any torn tail,
read the tail hash, wrote one `<hex64>\t<json>\n` hash-chained line (Phase 3039 / D95), and called `stream.Flush(true)`
on every `Journal.Append`. A buffered durable host flushing `K` buffered entries before its first performing step paid
`K` exclusive lock acquisitions, `K` `FileStream` opens, and `K` disk fsyncs.

**Premise check at take (`7ad6fe5`):**
- **File location (sharpened):** `JournalStore.file` moved from `Journal.fs` to `src/Fuaran.Program.Server/JournalStore.fs`
  under Phase 3042 (D96); `EffectJournal` remains in `src/Fuaran.Program.Server/Journal.fs:162-173`.
- **On-disk format (sharpened):** Phase 3039 (D95) added run-scoped per-line SHA-256 hash chaining (`<hex64>\t<json>\n`
  from `genesisHash run`), so `AppendBatch` must chain `prevHash` continuously across entries in memory so every byte on
  disk matches sequential `Append`.
- **Additive compatibility (held):** External hosts (including `Fuaran-Roadmap`'s `Perform.fs`) construct `EffectJournal`
  via 3-field record literals `{ Append = ...; Read = ...; SurvivesRestart = ... }` and tests wrap journals with
  `{ inner with Append = ... }`.

**Decision.**
1. **Additive `EffectJournal.AppendBatch` member + `Journal.withAppendBatch` (`Journal.fs`).**
   - `EffectJournal` keeps its three stored record fields (`Append`, `Read`, `SurvivesRestart`) unchanged and exposes
     `member this.AppendBatch: JournalEntry list -> unit`.
   - Native batch writers are attached via `Journal.withAppendBatch (appendBatch: JournalEntry list -> unit) (journal: EffectJournal)`
     into an internal `ConditionalWeakTable<obj, JournalEntry list -> unit>` on a freshly allocated record copy (never
     mutating an existing reference). `Journal.declaringDurable` propagates any attached batch writer; `Journal.none`
     attaches `ignore`; `Journal.over` (`inMemory`) attaches `entries.AddRange`.
   - Any custom 3-field `EffectJournal` literal — and any `{ inner with Append = ... }` wrapper — is absent from the
     table and automatically falls back to `entries |> List.iter this.Append`, preserving 100% source/binary
     compatibility and guaranteeing that overridden `Append` interceptors are never bypassed.
2. **Single-open, pooled-buffer, single-`Flush(true)` batch write (`JournalStore.fs`).**
   - `JournalStore.fileWithObserver` (internal, backing `fileWithBounds` and `file`) routes both `Append` (as a
     single-entry batch) and `AppendBatch` through one shared `appendBatchHeld` implementation, guaranteeing
     byte-for-byte identity by construction.
   - An empty batch `[]` is a complete no-op (zero holds, zero directory creation, zero opens, zero flushes).
   - A single-invocation batch acquires `holdingWith` once, opens `FileStream(..., FileOptions.WriteThrough)` once,
     truncates any torn tail before the first line of the batch, verifies and reads the tail hash (or `genesisHash run`
     if empty, failing closed with `InvalidDataException` on a tampered tail), serializes all entries into one
     `ArrayPool<byte>.Shared` buffer while advancing `prevHash` per line, issues one `stream.Write` (splitting only if a
     pathological batch would exceed `Int32.MaxValue` bytes), calls `stream.Flush true` once, and returns the buffer in
     `finally`.
   - Multi-invocation batches split into maximal contiguous spans per invocation so cross-invocation chronological order
     and per-run refusal semantics (`RunHeld`, `RunReleased`) match sequential `Append`.
3. **Verification, timings and proof status.**
   - **Deterministic I/O count + falsifier (`JournalStoreProcessTests.fs`):** `JournalStore.fileWithObserver` pins
     100-entry `AppendBatch` at `opens = 1, writes = 1, flushes = 1` vs `100 / 100 / 100` for sequential `Append` with
     byte-identical on-disk files; the `{ inner with Append = ... }` wrapper falsifier records `opens = 10, flushes = 10`
     and 10 intercepted calls on a 10-entry batch.
   - **Measured NTFS disk-fsync speedup (`bench-append-batch.fsx`, alternating sequential-first and batch-first,
     byte-identical on disk):**
     - N = 25 (5,904 B): `35.50 ms -> 1.52 ms` (23.4x seq-first) / `29.14 ms -> 2.20 ms` (13.3x batch-first)
     - N = 100 (23,154 B): `155.84 ms -> 2.61 ms` (59.7x seq-first) / `159.67 ms -> 3.02 ms` (52.9x batch-first)
     - N = 250 (57,804 B): `329.40 ms -> 3.70 ms` (89.1x seq-first) / `319.13 ms -> 3.35 ms` (95.2x batch-first)
   - **F\* proofs (`proofs/check.ps1 -Runs 3`, pinned F\* `v2026.09.06` / Z3 `4.13.3`):** `PROOF LEG GREEN` — 3 cold
     runs with `--quake 3` over all 5 models (`BoundedFold`, `Budget`, `Staging`, `EffectGate`, `Undo`), all extractions
     byte-identical to committed `proofs/oracle/*.fs`, all 171 differential oracle cases green, and release asset sha256
     (`40cf38c5e55b3e4071ca6fe3e8de7206e419edb623bf31865032ab4343e0a787`) identical to `asset.json`. Zero changes to
     `Staging.fst`.

**Class.** Additive (`EffectJournal.AppendBatch` member and `Journal.withAppendBatch` function; no record fields added,
no existing members retyped, on-disk journal format unchanged). Rides the open draft slot `0.19.0`; `<Version>` does
not move.

## D98 — Native claim-check digest-only `ReadRef`, additive `ReadRecord` digest encoding, and `Reads.ReadByDigest` / `Reads.ReadBytesByDigest` (2026-12-11)

**2026-12-11. Phase 3071.**

**Context.** Before this change, `Reads.Read` (`src/Fuaran.Program.Server/DurableReplay.fs`) required every durable
typed read to pass through `ReadCodec<'T>` (`string`) and `ReadRecord.encode`, writing the entire raw string inline into
`JournalPhase.Completed` and JSON-escaping it into `.journal`. Large-input durable hosts reading multi-megabyte stores
or snapshots therefore paid multi-megabyte JSON-escaping CPU and disk write amplification on every mutating invocation,
and left multi-megabyte orphan journals on crash.

**Premise check at take (`44347f5`):**
- **Post-3042 module layout (sharpened):** Phase 3042 (`D96`) extracted `ReadRecord`, `RefreshRecord`, `EntryReader`,
  `RefreshingReader`, and `Reads` from `Durable.fs` into `src/Fuaran.Program.Server/DurableReplay.fs` (and `JournalStore`
  into `JournalStore.fs`). `ReadCause`, `ReadUnavailable`, `Read<'T>`, `ReadCodec<'T>`, and `ContentDigest` remain in
  `src/Fuaran.Program.Server/ServerEffect.fs`. `Durable.fs` and `Journal.fs` pass arbitrary `JVal` payloads transparently
  through `JournalPhase.Completed`, so neither required code changes.
- **`ReadRecord` and `ReadCause` additive stability (sharpened):** `ReadRecord` in `DurableReplay.fs` is a standalone
  F# `module` (CLR class `Fuaran.Program.Server.ReadRecord`), not a discriminated union; introducing `type ReadRecord`
  would force `ModuleSuffix` and break binary compatibility. Similarly, adding a union case to `ReadCause` would break
  exhaustive matches. Keeping `module ReadRecord` intact with additive `RecordedRead` + `DigestRefMember` /
  `encodeDigestRef` / `decodeDigestRef` / `encodeRecord` / `decodeRecord`, and reporting digest drift/absence through
  `ReadCause.NotRead` with the canonical `ReadRef.MovedSinceReadCode` (`"moved-since-read"`) prefix, keeps the entire
  change strictly additive.
- **Wire encoding of `int64` and digests (sharpened):** `Fuaran.Core.JInt` is 32-bit, so `ReadRef.ByteLength : int64`
  rides as a canonical non-negative decimal string (matching `WindowCounter` in `ServerEffect.fs`), and `ReadRef.Digest`
  reuses `ContentDigest`'s strict `"sha256:" + 64 lowercase hex` convention.
- **Test layout and proofs (held):** `tests/Fuaran.Program.Tests/TypedReadTests.fs` and `ToyDurableReplayTests.fs` exist
  in place; `Staging.fst`'s `entry_read` is polymorphic over `#v: Type0`, so `resumed_plan_observes_entry` holds
  verbatim with zero `.fst` changes.

**Decision.**
1. **`ReadRef` and `module ReadRef` (`src/Fuaran.Program.Server/ServerEffect.fs`).**
   - `ReadRef = { Digest: string; ByteLength: int64; Locator: string }` with `ReadRef.ofBytes`, `ReadRef.ofText`,
     `ReadRef.validate` (enforcing non-empty `Locator`, non-negative `ByteLength`, and `ContentDigest.parse` strict
     `sha256:` + 64 lowercase hex), `ReadRef.MovedSinceReadCode` (`"moved-since-read"`), `ReadRef.unavailableReason`,
     and `ReadRef.movedSinceReadReason`.
2. **Additive `RecordedRead` and `ReadRecord` digest-ref codec (`src/Fuaran.Program.Server/DurableReplay.fs`).**
   - `RecordedRead = Content of string | Unavailable of string | DigestRef of ReadRef`.
   - `ReadRecord.DigestRefMember = "digestRef"`, `ReadRecord.encodeDigestRef`, `ReadRecord.decodeDigestRef`,
     `ReadRecord.encodeRecord`, `ReadRecord.decodeRecord`.
   - Canonical wire shape: `{"digestRef":{"byteLength":"<decimal>","digest":"sha256:<64-hex>","locator":"<locator>"}}`.
     Decoding fails closed (`Error ReadRecord.Malformed`) on missing, extra, duplicate, non-canonical, overflow, or
     invalid members.
   - Existing `ReadRecord.encode` and `ReadRecord.decode` keep their exact signatures and wire format for inline
     `{"content":...}` and `{"unavailable":...}` records.
3. **Claim-check `Reads` entry points (`src/Fuaran.Program.Server/DurableReplay.fs`).**
   - `Reads.ReadByDigest(codec: ReadCodec<'T>, subject, locator, resolve: string -> Result<string, string>)` — computes
     `ReadRef.ofText` on live runs, journals only `DigestRef` (never JSON-escaping raw content into the journal and never
     pinning large strings in `Reads`'s `Unhashed` slot), and decodes via digest-keyed memoisation (`decodeByDigest`).
     On resumed runs, invokes `resolve readRef.Locator`, recomputes SHA-256 and UTF-8 byte length, and returns
     `Read.Unavailable` (without calling `codec.Decode`) if missing or drifted. Legacy inline `content` / `unavailable`
     records replay unchanged.
   - `Reads.ReadBytesByDigest(codecName, decode: byte[] -> Result<'T, string>, subject, locator, resolve: string -> Result<byte[], string>)`
     — same guarantees over raw `byte[]`, avoiding UTF-16 string materialization on live runs.
   - `Reads.ReadByDigest(subject, read: unit -> Result<'T * ReadRef, string>, resolve: ReadRef -> Result<'T * ReadRef, string>)`
     — one-pass claim-check entry point for streaming/multi-file stores that compute `(value, readRef)` in a single pass
     without concatenating a multi-MB payload; validates `ReadRef` before journaling and verifies `Digest` + `ByteLength`
     on resume (allowing content-addressed cache locators).
   - Works transparently with Phase 3070's `AppendBatch` and Phase 3039's SHA-256 hash-chained `JournalStore.file`.
4. **Verification, compact journal measurements and proof status.**
   - **Unit and file-backed replay tests (`TypedReadTests.fs`, `ToyDurableReplayTests.fs`):** 14 new tests covering
     `ReadRef` validation, fail-closed `ReadRecord` wire decoding, 0-byte and `Int64.MaxValue` lengths, compact `.journal`
     size over 2 MB payloads, live single-resolution and digest-keyed memoisation, fresh-`JournalStore.file` crash-resume
     exact match, same-length 1-byte tamper refusal (`moved-since-read`, `Decodes = 0`), missing-source refusal,
     `AppendBatch` + hash-chain round-trip, and legacy inline record replay compatibility.
   - **Measured compact journal size and NTFS write speedup (`bench-read-ref.fsx`, alternating inline-first and
     digest-first over `JournalStore.file` `AppendBatch`):**
     - 2 MB payload (2,097,207 B UTF-8): `ReadRecord` value JSON `2,330,244 B -> 146 B` (15,961x smaller); on-disk
       hash-chained `.journal` `2,330,565 B -> 467 B` (4,991x smaller); elapsed `23.59 ms -> 11.24 ms` (2.1x inline-first)
       / `11.09 ms -> 4.65 ms` (2.4x digest-first).
     - 16 MB payload (16,777,278 B UTF-8): `ReadRecord` value JSON `18,641,434 B -> 147 B` (126,812x smaller); on-disk
       hash-chained `.journal` `18,641,755 B -> 468 B` (39,833x smaller); elapsed `84.45 ms -> 16.36 ms` (5.2x
       inline-first) / `81.68 ms -> 15.92 ms` (5.1x digest-first).
   - **F\* proofs (`proofs/check.ps1 -Runs 3`, pinned F\* `v2026.09.06` / Z3 `4.13.3`):** `PROOF LEG GREEN` — 3 cold
     runs with `--quake 3` over all 5 models (`BoundedFold`, `Budget`, `Staging`, `EffectGate`, `Undo`), all extractions
     byte-identical to committed `proofs/oracle/*.fs`, all 171 differential oracle cases green, and release asset sha256
     (`40cf38c5e55b3e4071ca6fe3e8de7206e419edb623bf31865032ab4343e0a787`) identical to `asset.json`. Zero changes to
     `Staging.fst`.

**Class.** Additive (`ReadRef` + `module ReadRef`, `RecordedRead`, `ReadRecord` digest-ref members, and
`Reads.ReadByDigest` / `Reads.ReadBytesByDigest`; no existing types, union cases, record fields, or wire encodings
changed). Rides the open draft slot `0.19.0`; `<Version>` does not move.

## D99 — A durable SESSION checks its declared invariants: checked forms of the durable session's entry points (`Durable.armChecked` / `stepViaChecked`; `DurableControls.runWithChecked` / `armChecked` / `stepViaChecked`), composed from D90's boundary and `dispatchChecked`'s event check and rollback; the checked step's transport is handed the DISPATCH, not an arm; a replay of a completed run answers the declaration in force and reaches no performer; under the controls a suspension and a planning-time refusal come before the boundary, a breach before a withdrawn op stage; with nothing declared each is its unchecked form; tested, not modelled; extends D90 (2026-12-11)

**2026-12-11. Phase 3018.**

**Context.** D90 gave the durable interpreter a checked run (`Durable.runChecked`) and the direct session a
checked step (`ServerSession.dispatchChecked`), and left the durable SESSION unchecked: a host that steps a
session through `Durable.stepVia`, `Durable.arm` or the controlled forms had no way to have the program's
declarations checked. This entry records the checked forms of those entry points.

**Premises checked first.** Held: `Durable.runChecked` and `ServerSession.dispatchChecked` exist and are the
pieces to compose; `Durable.arm` / `stepVia` and `DurableControls.runWith` / `arm` / `stepVia` had no checked
form; nothing in this repository steps a durable session through them yet. Held after the split of D96: the
durable entry points are still in `Durable.fs`, and none of the files split out of it moves. Sharpened: the
shard named a checked `stepVia` composed from the existing transport shape, and that shape cannot carry the
event check (§2).

**1. The handler.** Each checked form runs every handler an event reaches as `Durable.runChecked` does: the
planned state is checked at the durable phase boundary, and a breach halts the plan there, so nothing is
performed, no perform record is journaled and the handler rolls itself back. The check reads only the plan,
so a replay of the same invocation re-makes the same plan from the journal and reaches the same breach. The
invocation marker is written as it is for any plan-phase halt; it is not a perform record.

**2. The step, and why its transport is handed the dispatch.** An unchecked durable step is
`transport arm session`, where the transport (a host's K8 step) calls `ServerSession.dispatchWith arm`. The
event's check reads the fold's FINAL store, which only the dispatch sees: an arm answers one handler at a time
and never sees where the fold ends. So `Durable.stepViaChecked` hands its transport the dispatch,
`session -> nodeId -> action -> step`, built from `ServerSession.dispatchChecked`'s event check and rollback
over the durable handler run, and returns the breaches by unit (`Some handler`, or `None` for the event) beside
the step. A transport written over the dispatch is the same transport for both steps: its arm form is
`fun arm -> t (ServerSession.dispatchWith arm)`. Considered and refused: checking the event's store inside the
arm (it is not the final store when the fold answers a second handler); and a second transport parameter that
returns the final store (it changes nothing a host writes, and adds a way to pass a store that was not the
fold's). `Durable.armChecked` remains for a host that keeps an arm-taking transport: it checks the handlers it
answers and hands each one's breaches to a sink, and checks no event store.

**3. A replay of a COMPLETED run.** The check is a function of the plan and the declaration in force when it
runs. A completed run replayed under the declaration it was made under answers its own verdict. Replayed under a
declaration its plan now breaches, it answers the breach and rolls the handler back; its plan acts are served
from the journal, it reaches no performer and it appends nothing, since a completed invocation writes no second
marker. The journal still says what the run did: the record is the journal, never the replay. D93 and D94 stand
unchanged: no completed run reaches a performer.

**4. The controls, and the order of refusals.** `DurableControls.runWithChecked`, `armChecked` and
`stepViaChecked` add the boundary to the controlled forms; each control is asked where it always was, so the
order is a consequence and not a new rule. A suspended session refuses the dispatch at its gate before any
handler runs, so nothing is checked, and the step answers the suspension. A throttle or a withdrawn HOST
performer refuses at the registry while the plan is made, so the plan halts before the boundary and no breach
is recorded. A withdrawn OP performer refuses at the op stage, in the perform phase: a breach at the boundary
comes first, the stage is never reached, and no control refusal is recorded beside the breach. Where the
declaration holds, the stage is reached and refuses as before.

**5. Tidy.** The durable arm reuses the session's own arm (`ServerSession.armWith`, made internal) rather than
repeating its body; the event check and rollback are `dispatchChecked`'s, factored into an internal form that
takes the handler run; and the controlled run, arm and step share one composition each with their unchecked
forms.

**Not claimed.** A theorem for any of it: the staging model carries no session, no invocation marker and no
control stream, and each checked form composes what is already modelled (`breach_performs_nothing`) with what
D90 records as tested, so the composition is tested at the toy witness with a go-red, and the proof ladder says
so. That an invariant holds of what the perform phase lands after the boundary (D90). A checked step at the UI
tier, whose adapter is written over an arm.

**Class.** Additive. The surface guard reports added members only. `v0.19.0` is tagged, so the change opens the
`0.20.0` draft.

## D100 — Several independent reads at once: `Reads.ReadMany` over a run's batch reader (`EntryBatchReader`, `PlanRecorders.ReadMany`); the reads the run would perform are read first, up to a degree at once, and every read is then handed to the entry reader in declared order, so the journal is byte for byte the one the reads one after another leave; a read the journal holds is served and never read; the batch's records are appended together; a read that throws is thrown at its turn; tested, not modelled (2026-12-11)

**2026-12-11. Phase 3072.**

**Context.** A plan that reads several independent stores reads them one after another: each `Reads.Read` goes
through the run's `EntryReader`, which journals the read at the next ordinal before the plan can ask for the next.
Where each read waits on the world (a file, a remote store), the run waits for the sum of them. The journal's
determinism is the constraint: the ordinals, the records and their bytes must not depend on which read finishes
first, and a resume must be served what was journaled.

**Premises checked first.** Held: `Reads`, `EntryReader`, `ReadRecord` and `RecordedRead` are in
`DurableReplay.fs` since D96, and the cursor is the replay session's (`ReplaySession`, same file); the entry reader
a plan is handed is built in `Durable.fs` (`runGuardedAt`) over the session's wrapper. Held: `EffectJournal.AppendBatch`
(D97) and the claim-check reads (D98) are in place, and both are used unchanged. Held: no `Task`, `async` or
`SemaphoreSlim` was in the server package, and the Fable parity leg compiles no server source, so a thread pool
is safe to use here. Sharpened: the shard named `SemaphoreSlim` and `Task.WhenAll`; the reads are synchronous
thunks, so the batch is a declared-order work queue served by `min(degree, live reads)` workers, the calling
thread one of them, joined with `Task.WaitAll` — degree 1 starts no task. Refuted: the shard called the change
additive. A run can only hand a plan a batch reader through `PlanRecorders`, so the record gains a field (§3), and
the class is breaking.

**Decision.**

1. **`EntryBatchReader` beside `EntryReader`, which does not move.** `int -> (string * (unit -> Result<JVal,
   string>)) list -> Result<JVal, string> list`: the degree, then the reads by subject, answering one result per
   read in declared order and stopping after the first `Error`, as a plan reading one after another stops.
   `EntryBatchReader.live` (outside a durable run) reads them all ahead. Every batch reader is one shape: the reads
   the run would perform are read first, up to the degree at once, and then each read is handed, in declared
   order, to the run's own `EntryReader`, whose read answers what was read ahead. So every read is journaled at
   its ordinal exactly as a read on its own is, by the same code, and the order the live reads finish in decides
   nothing.
2. **`ReadRequest<'T>` and `Reads.ReadMany(maxDegree, requests)`.** A request names one of the four `Reads`
   members — `Read`, the two `ReadByDigest` forms and `ReadBytesByDigest` — and the batch answers what those
   members, called one after another, would answer: the same records at the same ordinals, the same decodes and
   memo, the same `Degraded`. Each member was split into its live read and the serving of its record (a private
   stage), so the single read and the batch share one body; `Reads.Read` and the others are now that stage read
   alone. A read that could not read, or that its codec refuses, is its own slot's `Read.Unavailable`. A request
   refused before it reads (a claim-check request with no locator) stops the batch there; the reads before it are
   journaled and the reads after it are not read. A degree below 1 reads one at a time. A `Reads` built without a
   batch reader (`Reads(reader)`, `Reads.Over reader`, `Reads.Over(reader, refreshing)`) reads the batch one read
   after another on the calling thread, never ahead. A refreshing read is not a batch member: its refresh is an act
   the run performs immediately before its read, which a read ahead would reorder.
3. **`PlanRecorders.ReadMany`, the run's batch reader.** D63 made a further plan-phase recorder a field rather than
   another `run*`, and the record is the only thing a run hands its plan, so the batch reader is a field, appended
   last. Rejected: attaching it to the `EntryReader` value through a weak table, as D97 attached `AppendBatch` to the
   journal — an F# function value has no identity a host can rely on (a partial application or a wrapper makes a
   new one), so the batch would fall back to one read at a time without anyone seeing why. Rejected: retyping
   `EntryReader`, which every host and witness names. Under `Durable.runPlanning` the run's batch reader asks the
   replay session which of the next ordinals its wrapper would PERFORM (`PerformsAhead`, answered off the index
   alone: nothing written, the cursor unmoved), and reads only those ahead. A read the journal holds is served and
   never read; a step the journal holds as diverged, undecided or held is refused at its turn by the wrapper, as it
   is alone. The reads are read ahead only while the run is not compensating.
4. **The batch's records are appended together.** While a batch runs, the session holds the records it writes and
   appends them, in the order written, with one `EffectJournal.AppendBatch` when the batch ends, however it ends.
   Only reads run under it, and a read repeats freely: a process that dies before the append leaves the reads
   unjournaled and a resume reads them again, as it reads again a read whose `Attempted` record it finds alone. A
   journal without a native batch writer appends them one by one (D97's fallback).
5. **A read that throws is thrown at its turn.** An exception in a read ahead is caught with its stack, and thrown
   when that read's turn comes, inside the wrapper, so the journal is the one the reads one after another leave:
   the reads before it completed, its `Attempted` record, nothing after it. A read after it that was already read
   ahead is discarded unjournaled; it was a read, and nothing in the world moved. Rejected: turning the exception
   into that slot's `Unavailable`, which would journal a record the sequential reads never write.
6. **One difference from the reads one after another, recorded rather than hidden.** The batch journals every read
   before it decodes any, so a record the serve refuses as malformed (`ReadRecord.Malformed`) is refused after the
   later reads are journaled. Only a journal holding a record no typed read wrote can show it.

**Verification.** Seven unit tests in `TypedReadTests.fs` (answers in declared order under a reversed completion
order forced with gates; degree 1 on the calling thread; at most the degree at once, and the degree reached; degree
0; unavailable and refused slots kept apart; a refused request stopping the batch; a `Reads` without a batch reader
reading in turn) and five durable tests in `ToyDurableReplayTests.fs` over `JournalStore.file` (every form journals
byte for byte the file the reads one after another write, under declared, reversed and mixed completion orders;
one `AppendBatch` and no read record appended alone; a resume serves every journaled read and runs no live read; a
batch resuming a sequential run that died inside the reads serves what was journaled and reads the rest, to the
bytes of an uninterrupted run; a throwing read leaves the sequential journal). No test waits on wall time: the
orders are forced with gates. Each was seen red against a deliberately broken batch reader.
**Proof leg** (`proofs/check.ps1 -Runs 3`, pinned F\* `v2026.09.06` / Z3 `4.13.3`): `PROOF LEG GREEN` — 3 cold
checks with `--quake 3` of the five models, every extraction identical to its committed oracle, all 171 differential
cases green, and the release asset's sha256 (`40cf38c5…0a787`) identical to `asset.json`. No `.fst` changed.

**Not claimed.** A theorem. The staging model's `entry_read` answers one read at its ordinal; a batch is, in the
journal, those reads one after another, which is what the byte-identity tests witness, so the model needs no batch
form and no `.fst` moves. A speed-up figure: the gain is the overlap of reads that wait on the world, which a host
measures on its own stores.

**Class.** Breaking: the surface guard reports `PlanRecorders` gaining `ReadMany` (and its constructor), and
everything else added — `EntryBatchReader`, `ReadRequest<'T>`, `Reads.ReadMany`, two `Reads.Over` overloads.
Rides the `0.20.0` draft: the slot does not advance, its class does. A host that builds `PlanRecorders` in full
adds the field; one that takes `PlanRecorders.live` or the recorders a run hands it changes nothing. The journal's
records and stored form, `EntryReader`, the program wire and every `.fst` do not move.

## D101 — An async durable runner for a host bound by a task boundary: `Durable.runGuardedAsync` and `runCheckedAsync` (with `Task` forms) drive the synchronous run PASS by PASS over one stepwise replay session, suspending where a seam built over the run's `DurableAwait` reaches outside, appending what the pass recorded before awaiting, and replaying with the answer held; `AsyncEffectJournal` journals the run; the journal and the outcome are the synchronous run's over the same answers, by construction; a batch read awaits its reads together and blocks no thread; tested, not modelled (2026-12-11)

**2026-12-11. Phase 3089.**

**Context.** A server host whose own boundary is an `Async` or a `Task` — a request handler, a queue consumer, a
host that awaits its stores — reaches the world through calls that complete later. The durable runner's seams are
synchronous (`JVal -> Result<JVal, string>`, `unit -> Result<'T, string>`, `JVal -> bool`), so such a host either
blocks a thread-pool thread on every call or does not use the durable runner. The journal's guarantees are the
constraint: one cursor, records in step order, `Attempted` durable before anything is performed, an interrupted
step read as undecided on resume, and every exit compensating what it owes (D87).

**Premises checked first.** Held: since D96 the replay session, `Reads`, the entry reader and the batch reader are
in `DurableReplay.fs`, the compensation recorder and `PlanRecorders` in `DurableCompensation.fs`, and the file
store in `JournalStore.fs`, which this change does not touch. Held: D99's checked forms are in place, and
`runGuardedAt` takes the boundary check as its first argument (`boundaryOf invariants`), so the async runner covers
the checked boundary by handing the same check to each pass (§6). Held: D97's `AppendBatch` and D98's claim-check
reads are used unchanged; D100's batch reader joins its workers with `Task.WaitAll`, which blocks, and §5 says what
a batch does instead under the async runner. Held: the Fable parity leg compiles no server source, so nothing here
reaches it. Sharpened: the shard asked for async read, perform, standing-condition and compensator interfaces in
`ServerEffect.fs`; one adapter over the existing seam types serves all of them (§2), so the registry, the witness,
`PlanRecorders`, `OpPerformance`, `StandingCondition` and `Compensator` do not gain async twins and
`ServerEffect.fs` does not move.

**Decision.**

1. **The async run is the synchronous run, pass by pass.** `runGuardedAsync` runs the body `runGuardedAt` runs —
   the same plan, gate, staging, ordering, replay wrapper, compensation and exit — over a replay session built
   STEPWISE. A stepwise session persists across passes and remembers, for each step a pass DECIDED, its capability,
   subject and answer; a later pass reaching that step with the same capability and subject is answered that
   answer and records nothing (any other is the replay's divergence). Where a seam suspends (§2), the pass ends:
   the runner appends what the pass recorded, awaits the work, holds the answers, and runs the next pass from the
   first step. A step that suspended inside its performer, after its `Attempted` record, is PENDING, and the pass
   holding its answer finishes it — the completion record is appended — rather than attempting it again. So the
   journal is the records the synchronous run writes over the same answers, in the same order, and the outcome is
   that run's outcome. The parity is structural: there is one body, not a second runner kept in step with the
   first. Rejected: an async fork of `Handler.runPlannedAt`'s fold and of the replay wrapper, which would be a
   second copy of the interpreter (about 2000 lines) whose agreement with the first is a matter of maintenance.
   The synchronous entry points (`runChecked`, `runWith`, `runReading`, `runDeriving`, `runPlanning`, `run`, the
   arms and steps) keep their signatures and behaviour: they build the session non-stepwise, which is the session
   they built before.
2. **`DurableAwait`, the run's awaited seams.** One per run, handed to the runner and used to build the seams:
   `Perform` (a host function or a compensator's performance), `Read` (a plan read, act, refresh or batch member,
   as `PlanRecorders` and `Reads` take them), `Refresh`, `Condition` (a standing condition whose check is awaited)
   and `Performed` (an op performance whose performer is awaited), each over `Await`. Inside a pass, a seam answers
   what its act answered when the runner holds it; otherwise it raises the session's internal suspension, which
   carries the act. An awaited answer is keyed by its step, by whether it is the step's standing check or its
   performance, and by its order within that, so a performer that awaits twice is answered twice. An act that threw
   is that answer: the exception is thrown where the seam is reached again, inside the step, as the synchronous
   run throws it. Outside a run — under a synchronous runner, or after the run — a seam built over it refuses with
   `InvalidOperationException`, because the alternative is to block; and an await outside any step (a witness that
   awaits while being built) is refused the same way. One `DurableAwait` serves one run at a time. A seam built
   without it is called as the synchronous runner calls it.
3. **`AsyncEffectJournal` journals the run.** `Append`, `AppendBatch`, `Read` and `SurvivesRestart`, each awaited;
   `AsyncEffectJournal.ofSync` adapts an `EffectJournal` (its native `AppendBatch` used where it has one),
   `create` builds one from an append and a read, and `none` keeps nothing. The runner reads the journal once at
   entry and appends each pass's records with one `AppendBatch` BEFORE it awaits anything, so an act's `Attempted`
   record is durable before the act runs (D63's ordering, which a crash inside the act relies on), and the run's
   last records when it ends, however it ends. `services.Journal` must be `Journal.none` — a journal there would be
   bypassed — and any other is refused with `ArgumentException`.
4. **What a pass may not do.** A witness, performer or condition that catches the suspension and carries on would
   leave a pass that ran past a step it never decided; the runner detects it (the session saw a suspension the pass
   did not end on) and refuses the run with `InvalidOperationException`. `witnessOf` is called once per pass, so a
   witness reads and acts on the world only through the recorders it is handed, as D63 already asked of it.
5. **A batch read awaits its reads together.** Under the async runner `PlanRecorders.ReadMany`'s fetch asks every
   read the run would perform (D100 §3's `PerformsAhead`) for its act and raises ONE suspension carrying them all
   and the batch's degree; the runner awaits them with `Async.Parallel` bounded by that degree, and the next pass
   journals each in declared order through the entry reader, exactly as D100 rules. No thread is blocked and no
   `Task.WaitAll` runs; a read in the batch not built over the run's `DurableAwait` is read inline, and if another
   member suspended it is read again on the next pass — reads repeat freely (D100 §4), and a host that wants each
   read once builds them all over the run's `DurableAwait`.
6. **`runCheckedAsync` is the checked boundary, D90's and D99's**: each pass is handed `boundaryOf invariants`, so
   a breach performs nothing and is returned beside the outcome. With nothing declared it is `runGuardedAsync`.
7. **The `Task` forms** (`runGuardedTask`, `runCheckedTask`) start the run with a `CancellationToken`. A
   cancellation is not an answer: it ends the run where it stands, as a process that stopped — nothing more is
   performed, nothing is compensated, and the step it interrupted reads as attempted on resume.
8. **Denials are delivered once.** The registry's `OnDenied` fires whenever a pass's plan reaches a denial; the
   runner holds each pass's denials and delivers the final pass's when the run ends, so a host sees each denial
   once, after the run rather than during it.

**Cost.** Each awaited answer costs a replay of the plan up to it: a run with `n` awaited acts runs `n + 1` passes,
each re-folding the plan over memoised answers (no journal read, no record written, no act repeated). For a
server handler, whose plan is small beside its I/O, this is the right trade for one interpreter. A batch read is
one suspension, whatever its size.

**Not covered.** `DurableControls` (suspension, throttling, withdrawn performers) and the session forms (`arm`,
`stepVia` and their checked forms) have no async form here: each is a transport over the synchronous dispatch, and
an async form of them is a change to the session's transport, not to the runner. A host under the controls runs
synchronously, as before.

**Verification.** Eight tests in `ToyDurableReplayTests.fs` run one world, every act of it awaited, through both
runners — the synchronous runner handed each act run to completion, the async runner handed the same acts through
its `DurableAwait` — over journals of their own, and require the same outcome, the same journal record for record,
and the same acts performed: live execution (a read, two op stages, a host call); a crash inside an op stage and
its resume (the op undecided, never performed again); a retryable refusal and its retry; a standing condition that
fell and the re-made plan; a compensation on the exit a refused verify takes; a batch of reads; the checked
boundary (a breach performs nothing); denials delivered once over a run that replays after its denial. Four more
pin the async runner alone: an attempt is on the journal before its act is awaited (read from inside the act); a
cancellation leaves the interrupted step attempted and gives nothing back; a seam reached outside a run refuses;
a services journal is refused. No test waits on wall time: the one ordering that matters is forced with a gate.
Each was seen red against a deliberately broken runner (the append moved after the await; the decided-step memo
removed; the denials delivered every pass; the journal guard removed; an unbound seam blocking; the checked form's
check dropped).

**Not claimed.** A theorem. The staging model answers a step at its ordinal; the async run writes, step for step,
the records the synchronous run writes, which is what the byte-identity tests witness, so no `.fst` moves.

**Class.** Additive: the surface guard reports added members only — `AsyncEffectJournal` and its module,
`DurableAwait`, and `Durable.runGuardedAsync`, `runCheckedAsync`, `runGuardedTask` and `runCheckedTask`. Rides the
`0.20.0` draft, already breaking since D100: the slot does not advance and its class does not move. No existing
member, record field, union case, the journal's records and stored form, the program wire or any `.fst` moves.

## D102 — The demanded corpus has one writer, the UI tier's emitter: a version move here edits the copy to that emitter's bytes and leaves `generator` alone (2026-12-11)

**2026-12-11. A ruling; no phase.**

**Context.** D32 item 4 moved the corpus's emitter to the UI tier's repository (`fuaran-dotnet`,
`src/Fuaran.UI.Program.Server.Tests/emit-demanded-conformance.fsx`) and kept the canonical file here, beside the
codec that is its authority. A document-version move lands here first, so this copy has been edited by hand at such
moves, to the bytes the emitter writes once that tier adopts the release. On 2026-12-05 the copy's `generator` member
was changed to say the file is hand-maintained here, while the UI tier's copy declaration still named its emitter
as the writer. At `v0.20.0` the two files agreed in every vector and differed in that one member, so the byte
comparison the declaration asks for could not pass, and two repositories each claimed to write one file.

**Decision.** The UI tier's emitter is the file's one writer. `generator` names it, and this copy is byte-identical
to the emitter's output whenever the two sit at the same document version. A version move that lands here before
the UI tier adopts it still edits this copy by hand, to exactly the bytes the emitter will write, and leaves
`generator` unchanged: the edit anticipates the writer and does not replace it. The UI tier re-emits at its raise
and the two files are compared byte for byte. A difference then is a defect in whichever side departed from the
encoder's bytes.

**Rejected.**

- *This repository as the writer.* Two of the vectors are harvests of a UI program, which nothing here can produce
  (D32 item 4), so a hand-kept file could only ever be checked against the emitter's output.
- *A member that names no writer.* It hides the question the copy declaration exists to answer.

**What moved.** `conformance/demanded-effect-projection.json`'s `generator` member names the emitter again, and the
file is the emitter's output at version 16, byte for byte. `docs/generic-tier.md` §6's paragraph on these vectors
named a script this repository no longer holds, and now names the writer. No vector, reading, document version,
public member or `.fst` moves, and no package's contents change.

## D103 — The argument policy reads every JSON shape or refuses it: a whole number in any JSON shape is evaluated exactly, a member no clause can read is named and refuses every clause that names its argument (`UnexpectedArgType`), a summed quantity saturates, and `AllowPrefix` refuses a NUL and an empty segment as it refuses `..`; the Rust port carries the same rule (2026-12-15)

**2026-12-15. Phase 3031. Breaking, on the `0.21.0` draft.**

**Context.** `ArgumentPolicy.ofObject` read a host call's top-level `JStr` and `JInt` members and dropped every
other member. Fuaran.Core's reader holds an integer token past `Int32` as `JFloat`, so `3000000000` was dropped,
and so were `100000.0`, `true`, `{}` and `["admin"]`; a dropped member is one no clause sees, so every clause on
its argument passed vacuously (the allow-list's reading of an absent argument). `AtMost("n", 100)` admitted all
five, and a `DenyList` was dodged by wrapping the refused name in an array. `quantityOf` summed with an unchecked
`total + n`: ten eighteen-digit values wrapped to a negative the limiter admitted and then stored, buying back
the window's spent cap. `underPrefix` (D80) already refused `..`, so `/safe//../secret` was refused; a NUL and an
empty segment were not.

**Decision.**

1. **A number is read in every JSON shape, exactly.** A `JFloat` that is whole and inside `[-2^63, 2^63)` is
   read as the decimal text of its `int64`, which is exact there; `integerOf` then reads it on its one canonical
   reading (eighteen digits at most, so a larger magnitude is refused under the allow-list's token, as its text
   always was). Fractions stay outside: every numeric clause is an INTEGER bound, and a fraction compared against
   one would be a second reading of the number the performer receives.
2. **What no clause can read is NAMED, never dropped.** `ofObject` returns an `EffectArguments`: the readable
   pairs (`Values`) and the names whose value is a boolean, an array, an object, a fraction, a non-finite float
   or a magnitude past `int64` (`Uncheckable`). A clause that names such an argument — every value clause,
   `Required` and `QuantityPerWindow` — refuses it as `ServerConstraintDefect.UnexpectedArgType`
   (`argument-type-unexpected:<argument>`), before any value is judged and before the limiter is asked. A
   token of its own, on D55's reasoning for `Missing`: "this is not a value the bound can judge" and "this
   value is not admitted" are different remedies. A member no clause names refuses nothing, as before.
3. **`Required` does not read such a member as given.** D55's reading refused it as `Missing`, which was
   fail-closed and named the wrong remedy; reading it as present would have admitted a boolean under a
   required duration. It refuses under (2)'s token.
4. **One record, so the reading cannot be half-passed.** `check` takes the `EffectArguments`. A separate
   `uncheckable` parameter was rejected: a leaf witness writing `check ... (ofObject payload) ...` would have had
   to remember the second reading, and the one that forgot would fail open. `ofPairs` reads arguments that are
   text already. `ServerArgumentPolicy.arguments` — what the outline and the demanded document show as reach —
   reads `Values` only: an uncheckable member is not a name a handler reaches.
5. **A summed quantity saturates** at `Int64.MaxValue`, as the limiter's own arithmetic does (D95) and as the
   Rust port's `quantity_of` already did. A saturated sum is past every 32-bit quantity a clause can declare, so
   the limiter refuses it as `OverQuantity`. A typed overflow refusal was considered and not taken: the
   saturated sum's refusal is TRUE (the quantity is over the cap), and it keeps the two hosts on one rule.
6. **`underPrefix` refuses a NUL and an empty segment**, on D80's terms for `..`: refused, never cleaned. Two
   adjacent separators (`//`, `\\`, `/\`, `\/`) are a second spelling a resolver collapses — at the head, a
   network path — and collapsing them would make the gate the resolver; a NUL ends the path a C-string performer
   opens. A single separator at the head or the tail is not an empty segment.
7. **The Rust port (`fuaran-program-rs`, its D10) carries the same rule**: `Clause::AllowPrefix` with
   `under_prefix`, the same reading of a number, the same uncheckable shapes (and `null`, which this host's
   reader does not produce), and the same tokens. Each host's suite asserts the same rows as tokens; the program
   wire specification holds no argument-policy vectors (its handler-argument-policy family is recorded as "none in
   the corpus"), so the parity is by mirrored rows, not by a shared corpus.

**Rejected.**

- *Rendering an unreadable member as its JSON text and judging that.* A `DenyList` on `admin` admits
  `["admin"]`, whose text is not `admin`; and the text would enter the demanded document's reach.
- *A reserved value standing for "uncheckable" among the pairs.* Every string is a value a host call can carry,
  and the marker would reach the outline as a name.
- *Collapsing `//` and resolving `..`.* D80's argument: the gate's answer and the performer's resolution need
  not agree.

**What moved.** `ArgumentPolicy.ofObject`, `ofPairs`, `check` and `quantityOf`; `EffectArguments`;
`ServerConstraintDefect.UnexpectedArgType`; `underPrefix`; `ServerArgumentPolicy.check` reads a host call whole.
The version advances to `0.21.0` (breaking over the tagged `v0.20.0`); `STABILITY.md` records what a consumer
pays. No `.fst`, no wire, no demanded-document version moves.

## D104 — Admission charges every node and never lowers past a ceiling: an empty composition is one step, an `Each` is priced as its elements times its body without being lowered, a document whose LOWERED form passes `Budget.maxLoweredActions` is refused `limit-exceeded` (`loweredActions`) at the decoder, a quantity walk prices such an action at the bound without lowering it, and the budget's arithmetic reads a negative operand as nothing; the Rust port carries the same rule (2026-12-15)

**2026-12-15. Phase 3032. Behavioural and additive, on the `0.21.0` draft.**

**Context.** Three defects, each measured red before the change (`ExpansionCapTests`).

1. *An empty composition was free.* `actionCascadeCost` folded a `Sequence` from 0, and an `Each` over a literal
   collection was its lowered elements summed, so `Seq []` and `Each([], …)` cost nothing and a pass over one cost
   nothing. `Repeat(1024, Each(1024, Seq []))` priced at ONE step (the repeat's bound) while its run walks a
   million empty passes; four nested `Each`es over an empty body priced at zero.
2. *Pricing lowered before it compared.* `actionCascadeCost`, `quantityCost` and `declaredQuantities` built
   `ActionWitness.lowered` for every literal `Each`, so four nested `Each`es of 220 elements — a 2 KB document,
   inside every §2.11 limit — lowered 220^4 bodies before any ceiling was read (the pricing test ran past its
   5 s bound). The decoder measures the DECLARED form (§2.11), so it admitted the document in milliseconds, and
   every walk downstream that lowers an `Each` (the demanded projection's iteration walk, the replay
   classification, the handler outline, the undo walk, the quantity walks) met it unbounded.
3. *The arithmetic clamped only from above.* `satAdd` / `satMul` saturated past `Int32.MaxValue` and passed a
   negative operand through: `treeCost` under a `Walk.Cost` of −5 answered −16 for a four-node tree (each node
   paid for its neighbours), and `satMul -65537 65536` truncated to −65 536. The shard's "underflow" was this:
   not a wrap of the int64 sum, but no floor.

**Decision.**

1. **Every node costs at least one step.** A `Sequence` is `max 1` of its members' sum; an `Each` over a literal
   collection is its lowered form's price, `max 1 (elements × body)`. Every other arm already cost at least one.
   So a pass over an empty body is charged, and `Repeat(1024, Each(1024, Seq []))` prices at 1 048 577.
   Quantities do not move: a quantity is what leaves spend, and an empty composition spends none of it.
2. **The step price never lowers.** Substitution preserves shape (the witness's obligation, which the Rust port
   already priced on), and the step price reads shape alone, so every lowered element prices as the body does.
   `actionCascadeCost` is O(declared size) and a nested `Each` saturates without one body built.
3. **`Budget.loweredSize` measures the lowered form from the declared one**, O(declared size), saturating: a
   node is one; a sequence one plus its members; a selection one plus BOTH arms (a walk visits both); a repeat
   one plus its body (no walk unrolls one); an `Each` over a literal collection one plus elements × body; over a
   stored collection one plus its body. **`Budget.maxLoweredActions` = 65 536** — one full-extent iteration
   (1 024) over a body of 64 nodes, the default `MaxActions`.
4. **The decoder refuses past it.** `ProgramWire.checkActionShape`, once the declared form is within §2.11,
   refuses an action whose lowered size passes the ceiling as `limit-exceeded`, detail
   `limit loweredActions of 65536 exceeded at <path>` (`stages[i].action` in a handler). One choke point covers
   every lowering walk downstream for every decoded document. It is a HOST-DECLARED limit in PROGRAM_WIRE.md's
   sense ("Declared limits are deployment policy, never conformance"): refused `limit-exceeded`, naming the
   limit and its value, and no vector of the corpus lies past it. The specification does not move.
5. **A quantity walk asks first, per walked action.** `quantityCostThrough` prices an action (the event's, or a
   called handler's compute stage) lowering past the ceiling at `Int32.MaxValue`, which every ceiling on the
   pair refuses, without lowering it; `declaredQuantities` reads such an action's pairs off its declared form.
   Asked once per walked action rather than per `Each`, so two sibling iterations each under the ceiling cannot
   sum past it. This is defence in depth for an action built in process; the decoder is the boundary.
6. **The arithmetic is non-negative.** `satAdd` and `satMul` read a negative operand as 0 before they saturate,
   so no figure is ever below nothing and nothing truncates. Inside the model's domain (non-negative operands,
   `sat_monotone`) nothing moves.
7. **The model moves with production.** `proofs/Budget.fst`: `action_cascade_cost` and `exact_cascade_cost`
   price `AChain` and `AEach` at `max_int 1`; `exact_pos` (every node is at least one) is new;
   `cascade_saturates_exact`, `choose_covers_either_arm`, `each_is_elements` and both `*_member_within` laws are
   re-proved unchanged in statement. `repeat_literal_is_unrolling` is RESTATED: for a count of zero or below the
   repeat runs no pass but unrolls to the empty sequence, now one step, so the law is `<=` there and `==` for a
   count of one or more. The extraction (`oracle/Budget.fs`) and the release asset's sha256 move with it; the
   proof leg is green on the pinned prover. `BoundedFold.fst`'s `view_cost` keeps counting an empty composition as
   nothing: `fold_steps_within_cost` bounds a run by it, and the price is never below it, so the chain from a
   run's steps to the gate's figure holds as `<=` (`proofs.json` says so).
8. **The Rust port (`fuaran-program-rs`, its D11) carries the same rule**: `action_cascade_cost` charges an empty
   sequence and an empty iteration one step, `budget::lowered_size` and `budget::MAX_LOWERED_ACTIONS` are the
   same measure and ceiling, a stage action past it is refused `limit-exceeded` under the same limit name
   (`loweredActions`), and `quantity::cost` / `quantity::declared` ask first. The rows are mirrored, as D103's.

**Rejected.**

- *A second "work" figure beside the step price.* It would have left the gate's proved figure pricing a million
  empty passes at one step and asked every placement to compare two numbers.
- *Guarding each lowering walk where it sits* (the demanded iteration walk, the replay classification, the
  outline, the undo walk): five files and five answers to one question, where the decoder answers it once.
- *Lowering lazily under a running count.* Still O(ceiling) work per walk, and every walk would need it.
- *A typed `CoverageFinding` for an over-ceiling action.* The saturated worst case already refuses against every
  ceiling on the pair; a new finding arm would move the demanded document for no decision.

**Not claimed.** *(Amended by D106, Phase 3199.)* Every action-lowering walk (`Demanded`, `ProgramWire.replayDefectsOfActionIn`, `BoundedActions` and `Undo`) now measures `Budget.loweredSize` before lowering and refuses an over-ceiling action built in process without expanding it (D106). On the op axis (`OpView.Each` / `StateWitness.lowered` — `HandlerWire.outlineOf`, `Undo.defectsOfOps`, `ProgramWire.replayDefectsOfOp`, `OpView.beneath` and `Handler`'s op-loop planner), no lowered-op ceiling is declared yet. A quantity pair named only by an element substituted into a leaf is not seen by `declaredQuantities` past the ceiling; `quantityCost` prices every declared pair at `Int32.MaxValue` and `Demanded` refuses the action as `limit-exceeded` (`loweredActions`).

**What moved.** `Budget.satAdd`, `satMul`, `actionCascadeCost`, `quantityCostThrough` (and so `quantityCost`),
`declaredQuantities`; `Budget.loweredSize` and `Budget.maxLoweredActions` are new; `ProgramWire.checkActionShape`
refuses `loweredActions`. Rides the open `0.21.0` draft; no wire, no demanded-document version moves.

## D105 — The undo's drift check reaches a plan with a compensation in it: each exact inverse is checked at its own recorded pre-state, and the first that breaks K9 is refused `undo-inverse-drift` naming its edit, so an inverse that answers nothing is never reported undone (2026-12-16)

**2026-12-16. Behavioural, on the `0.21.0` draft. Amends D22 §2 and §5.**

**Context.** D22 §2 made the drift check the one place a broken inverse law (K9) is caught, and ran it only
over a plan whose every edit has an exact inverse: such a plan folds back to the recorded entry state, and a plan
with a compensation in it has no state to fold back to. So in a MIXED plan an exact inverse was never checked.
`UndoClass.Inverse` is a function to an op list with no way to refuse, so a witness that cannot derive an inverse
for some pre-state answers `[]`; beside a compensation that ran as nothing, and `Undo.run` answered a committed
undo that had undone nothing the edit changed. Measured red before the change: the verb witness's write-and-publish
plan with the write's inverse answering `[]` (`VerbWitnessTests`), and the same shape at the toy witness beside the
extracted model (`ToyStagingOracleTests`), where the model answered the same false success.

**Decision.** The drift check keeps its whole-plan reading for a plan of exact inverses, unchanged, refusals and
ordinal included (step 0). For a plan with a compensation in it, every recorded edit whose class is an exact inverse
is checked at its OWN recorded pre-state: the op applied to that pre-state, then the inverse computed from it,
must answer the pre-state through `Canonical`. The first edit that fails is refused `undo-inverse-drift` with
its ordinal in the plan and the reason "an exact inverse does not restore the state its edit was applied to",
before anything performs. The check needs nothing the trail does not already hold: the plan phase records every
edit with the state it was applied to and `Stream.Apply` is pure, so re-applying it is what the run did.

**The model moved first** (`proofs/Undo.fst`, D14 applied again): `edit_lawful`, `first_unlawful` and `drift` are
new, and `undo_run` reads `drift`. `undo_run_reaches_compensated` and `undo_residual_is_prefix` each take one more
hypothesis, that a plan which is not all exact inverses has no unlawful edit; `undo_run_restores` is re-proved
unchanged in statement, since its plan is all exact inverses and that branch did not move.
`mixed_plan_unlawful_inverse_refused` is new: the refusal, its ordinal, and nothing run under every registry. The
proof leg is green on the pinned prover; the extraction (`oracle/Undo.fs`) and the release asset's sha256 move
with it.

**Rejected.**

- *Let an inverse refuse* (`Inverse of ('Node -> Result<'Op list, string>)`, or a new class case). It closes the
  same hole at the source, but it breaks the public `UndoClass` union every witness implements, and a witness that
  returned `[]` would still need the law check to be caught. Left open as a later ergonomic choice, not a fix.
- *Check every exact inverse per step in every plan.* A plan of exact inverses is already checked whole, against
  the entry state, which is the stronger statement of what the undo reaches; adding a per-step reading there would
  change refusals for plans that undo correctly today, for no hole.

**Not claimed.** A compensation obeys no law, so a compensation that answers `[]` is still performed as the
declared nothing (D22 §2: `compensable` says the undo is declared, not verifiable). A witness whose `Canonical`
does not read what an op changes cannot be checked by either reading; that is the witness's to fix.

**What moved.** `Undo.run` and `Undo.runChecked` refuse where they answered a committed undo; the `UndoRefusal`
shape, the codes and every public signature are unchanged. Rides the open `0.21.0` draft; no wire, no
demanded-document version moves. Exposed before it: any caller of `Undo.run` or `Undo.runChecked` whose witness
answers an exact inverse that does not restore its edit, in a plan that also holds a compensation.

## D106 — Every walk that lowers an action's `Each` asks `Budget.loweredSize` first and refuses past `Budget.maxLoweredActions` without expanding it; the Rust port saturates its step price at `Int32.MaxValue` so both hosts report one price (2026-12-20)

**2026-12-20. Phase 3199. Behavioural, no signature change, on the `0.21.0` draft. Amends D104.**

**Context.** D104 capped an action's lowered size at `Budget.maxLoweredActions` (65 536) in `ProgramWire.checkActionShape`
and in the two quantity walks (`Budget.quantityCostThrough` and `Budget.declaredQuantities`), leaving the remaining
action-lowering walks unguarded for an action built IN PROCESS and never handed to a decoder. Measured red under a wall-clock
bound before the change (`ExpansionCapTests`):

1. `Demanded.ofAction`, `Demanded.ofTree`, `Demanded.check` and `ServerSession.initStrict` (over a tree or a registered
   handler built in process) expanded every literal `Each` through `Demanded.demandsOfAction`.
2. `ProgramWire.replayDefectsOfActionIn` (and `HandlerWire.replayReasons` / `HandlerWire.replaySafety`) expanded every
   literal `Each`.
3. `BoundedActions.run`, `runInert`, `runChecked` and `runTraced` (and `Handler.run` / `Durable.run`, which fold a
   compute stage through `BoundedActions.runTraced` with no cascade-cost gate) expanded every literal `Each`, and
   nested store-bound `Each` loops (`Collection.Stored`) whose static `Budget.loweredSize` is linear could still
   accumulate past 65 536 lowered bodies at run time.
4. `BoundedActions.reversible`, `BoundedActions.reverse`, `Undo.reasons`, `Undo.run` / `Undo.runChecked` and
   `Undo.restoreBindings` expanded every `Each` of a compute stage whose leaves sit inside the reversible fragment.

(`HandlerWire.outlineOf`, also named in D104's *Not claimed*, maps `Compute _ -> OutlineStage.Compute` without
inspecting the action; its `Each` lowering at line 861 is `StateWitness.lowered` on the op axis, noted below.)

**Decision.**

1. **Every action-lowering walk measures `Budget.loweredSize` before it lowers, with no public signature change.**
   - **`Demanded`:** `demandsOfTopAction` checks `Budget.loweredSize <= Budget.maxLoweredActions` once per walked
     action (so sibling iterations each under the ceiling cannot sum past it). Over the ceiling it walks the declared
     body once without lowering and records `{ Reason = "limit-exceeded"; Name = "loweredActions" }` in `OpaqueLeaves`,
     which `Demanded.check`, `Demanded.checkProjection` and `ServerSession.initStrict` refuse by default-deny as
     `CoverageFinding.UnacceptedOpaqueLeaf("limit-exceeded", "loweredActions")`.
   - **`ProgramWire.replayDefectsOfActionIn`:** checks `Budget.loweredSize` at entry; over the ceiling it walks the
     declared body once without lowering and includes `ReplayDefect.UndecidableAction` (`ReplaySafety.Unknown`), never
     certifying an unlowered action `Safe`.
   - **`BoundedActions.run` and `runTraced`:** refuse an action past `Budget.maxLoweredActions` at entry (ahead of the
     first step, store untouched, trace empty) with `BoundedDiagnostic.Refused` naming
     `limit-exceeded: limit loweredActions of 65536 exceeded at action`, and cap cumulative lowered elements across
     `Collection.Stored` iterations at `Budget.maxLoweredActions` under the same refusal.
   - **`BoundedActions.reversible`, `BoundedActions.reverse` and `Undo`:** `reversible` answers `false` past
     `Budget.maxLoweredActions` without lowering (so `Undo.reasons` / `Undo.posture` report
     `UndoDefect.ComputeOutsideFragment` / `UndoVerdict.Unknown`), `reverse` answers the empty `Reversed.Sequence`
     (and caps cumulative `Collection.Stored` reversals at `Budget.maxLoweredActions`), `Undo.firstRefused` (and so
     `Undo.run` / `Undo.runChecked`) refuses an over-ceiling compute step with `Code = "limit-exceeded"` and
     `Reason = "limit loweredActions of 65536 exceeded at action"`, and `Undo.restoreBindings` refuses it with the
     matching `BoundedDiagnostic.Refused` without lowering.
   - `Budget.fs` compiles ahead of `BoundedActions.fs` in `Fuaran.Program.Bounded.fsproj` (`Budget.fs` depends only on
     `Witness.fs`), so every walk shares `Budget.loweredSize`, `Budget.maxLoweredActions` and one internal spelling of
     the refusal tokens.
2. **One step price across hosts.** The Rust port (`fuaran-program-rs`, its D12) keeps summing `action_cascade_cost` in
   `u64` and saturates at `i32::MAX` (`2 147 483 647`), matching `Budget.actionCascadeCost`, `quantity::SATURATION` and
   `proofs/Budget.fst`. Neither `.NET`, its Fable build, nor any `.fst` model, extraction or proof asset moves.

**Not claimed.** `OpView.Each` (`StateWitness.lowered` / `OpView.beneath` in `HandlerWire.outlineOf`,
`Undo.defectsOfOps`, `ProgramWire.replayDefectsOfOp`, `ServerArgumentPolicy.reachOfOp` and `Handler`'s op-loop planner)
operates over `'Op list`, which `Budget.loweredSize` does not measure; bounding lowered ops across the op axis is
separate work.

**What moved.** `BoundedActions.run`, `runInert`, `runChecked`, `runTraced`, `reversible`, `reverse`; `Demanded.ofAction`,
`ofTree`, `check` (and callers including `ServerSession.initStrict`); `ProgramWire.replayDefectsOfActionIn` (and
`HandlerWire.replayReasons` / `replaySafety`); `Undo.firstRefused`, `run`, `runChecked`, `restoreBindings`, `reasons`,
`posture`; compile order of `Budget.fs` and `BoundedActions.fs` in `Fuaran.Program.Bounded.fsproj`. Zero public
signature changes; rides the open `0.21.0` draft.

## D107 — Cross-host argument-policy parity is certified against `wire-fixtures/argument-policy/vectors.json`, and `PROGRAM_WIRE.md` names `loweredActions` beside §2.11 (2026-12-20)

**2026-12-20. Phase 3203. Conformance and specification alignment, no signature change, on the `0.21.0` draft. Supersedes D103's and D104's "specification does not move" notes.**

**Context.** D103 (Phase 3031) closed the vacuous-pass bypass across JSON shapes, `AllowPrefix` and `quantityOf` in both `.NET` and Rust, and D104 / D106 (Phases 3032 and 3199) bounded lowered `Each` action expansions at `Budget.maxLoweredActions` (65 536) under `limit-exceeded` / `loweredActions`. Both landed without moving `fuaran-program-specification`: cross-host parity of `ArgumentPolicy` and Rust `policy.rs` was held by mirrored tables in each host's test suite, and `loweredActions` remained an unnamed host-declared limit.

**Decision.**

1. **The program wire specification carries the shared `argument-policy` vector family (§10.11).** `wire-fixtures/argument-policy/vectors.json`, deterministically emitted and byte-checked by `wire-fixtures/emit.mjs` and indexed in `manifest.json` under `policyFamilies` / `policyVectors` (`kind: "policy-vectors"`, `requires: "argument-policy"`, `witnesses: ["toy", "ui"]`), specifies and pins canonical decimal integer parsing (`integerOf`), JSON integer and whole-float shapes (`3000000000`, `100000.0`, `100.0`, `1e18`), every JSON-representable uncheckable shape (`{}`, `{"n": 1}`, `true`, `false`, `[]`, `[1000]`, `1.5`, `-0.5`, `1e300`, `-1e300`) refused as `argument-type-unexpected:<argument>` across all seven argument-naming clauses (`allowList`, `denyList`, `atMost`, `atLeast`, `allowPrefix`, `required`, `quantityPerWindow`), unconstrained uncheckable pass-through, `AllowList`/`DenyList` lock composition, `Ceiling` and declaration order, `Label`, `Required` + `AtLeast`, all `AllowPrefix` / `underPrefix` rows (`..`, `//`, `\\`, `/\`, `\/` and `U+0000`), non-positive and unclocked windowed refusals, saturating `quantityOf` at `2^63 - 1`, and clocked fixed-window precedence (`dwell` -> `count` -> `quantity`).
2. **`PROGRAM_WIRE.md` names `loweredActions` (65 536) beside §2.11.** Rule 11 states the `O(declared size)` saturating lowered-node formula, names `loweredActions` with the value both hosts declare (`65 536`), and specifies its `limit-exceeded` / `loweredActions` refusal on §10.8's declared-limit terms.
3. **`ArgumentPolicyConformanceTests` certifies `ArgumentPolicy.check` and `ServerArgumentPolicy.check` against every vector, and mirrored parity rows are retired.** `ArgumentPolicyConformanceTests.fs` verifies the manifest entry, file SHA-256, §2 strict no-null parse, run count, eleven-clause and eight-token coverage, and go-red mutation probes; `fuaran-program-rs` (`tests/argument_policy_conformance.rs`, its D13) certifies `policy::check` against the same file. Duplicated parity tables in `BoundedArgumentPolicyTests.fs`, `AllowPrefixTests.fs`, `AtMostTests.fs` and `ArgumentFloorTests.fs` are retired, leaving only `.NET`-specific contracts (the `EffectArguments` and `WindowedLimit` F# records, non-JSON IEEE-754 `nan`/`infinity`/`-infinity` floats, `Handler.runWith` planning halts, `Demanded` v16 serialization, the `sameCheck` server/bounded differential, and `Fuaran.Program.Bounded`'s assembly-isolation check).

**What moved.** `ArgumentPolicy.fs` (doc citation), `ArgumentPolicyConformanceTests.fs` (new), `Fuaran.Program.Tests.fsproj`, `BoundedArgumentPolicyTests.fs`, `AllowPrefixTests.fs`, `AtMostTests.fs`, `ArgumentFloorTests.fs`, `STABILITY.md` and `CHANGELOG.md` — together with `fuaran-program-specification` and `fuaran-program-rs` in one forward-coupled change-set. Zero public API, wire byte or `.fst` changes; rides the open `0.21.0` draft.

## D108 — `Fuaran.Program` retires its internal clause evaluator onto host-installed policy over Core's context+grant registry seam; `Demanded` v17 carries opaque canonical policy documents by value, and no shipping package depends on `Fuaran.Policy` (2026-12-20)

**2026-12-20. Phase 3080. Breaking, on the `0.21.0` draft. Supersedes D13, D19's `EffectDestination`, D52, D55, D59, D80 and D103's internal clause types while preserving D107's §10.11 conformance corpus.**

**Context.** From D13 through D103, `Fuaran.Program.Bounded` (`ArgumentPolicy.fs`, `Demanded.fs`) and `Fuaran.Program.Server` (`ServerEffect.fs`) grew a dedicated eleven-clause policy vocabulary (`ServerConstraintClause`, `ServerConstraintDefect`, `ArgumentPolicy.check`, `ServerArgumentPolicy.check`), a fixed-window counter evaluator (`WindowCounter`, `WindowedLimit`, `WindowedLimits.decide`), and a client-side origin allow-list (`EgressOrigin`, `EgressRule`, `EgressPolicy` in `Fuaran.Program.Runtime`). Two substrates have since superseded that duplication:

1. `Fuaran.Core.Function` (`0.48.0`, `fuaran-core#638`) ships the domain-neutral context+grant registry seam (`Seam<'Ctx, 'Decl, 'Args, 'E>`, `PolicyGate<'Ctx, 'Decl, 'Args>`, monotone three-way `PolicyDecision` `Allow | NeedsApproval | Deny` joined under `PolicyDecision.join`, and single-use `Grant` bound to an invocation preimage).
2. `Fuaran.Policy` (`0.1.0`) ships the standalone policy language, canonical document codec, stateless and fixed-window/dwell evaluator (`PolicyEvaluator.evaluate`, `evaluateWithCounters`, `toCoreGate`), and egress rules.

Keeping a second clause evaluator inside `Fuaran.Program` would maintain two copies of one algebra, whereas making `Fuaran.Program`'s shipping packages depend directly on `Fuaran.Policy` would violate the substrate boundary D18 and D34 hold (`src/*` and `proofs/oracle` depend only on `Fuaran.Core.*` and `Fuaran.Compute.*`).

**Decision.**

1. **Shipping packages depend only on `Fuaran.Core.*` and `Fuaran.Compute.DataFrame` — never on `Fuaran.Policy`, `Fuaran.Trust*`, or `Fuaran.UI.*`.**
   - Central pins advance `Fuaran.Core.{Wire, Column, Tree, OpStream, Unit}` to `0.48.0` and add `Fuaran.Core.Function` `0.48.0` to `Fuaran.Program.Runtime` and `Fuaran.Program.Server`.
   - `Fuaran.Policy` `0.1.0` is pinned solely as a **test-host dependency** under `tests/` (`Fuaran.Program.Tests`, `Fuaran.Program.Bench`). `CoreBoundaryTests` enforces both boundaries across project files, source lines, `project.assets.json` restore graphs, and built `.dll` assembly metadata, with synthetic go-red probes for `Fuaran.Policy` and `Fuaran.Trust`.
2. **The internal clause, destination, egress, and window evaluators are retired completely (a move, never a maintained copy).**
   - Removed from `Fuaran.Program.Bounded`: `ArgumentPolicy.fs` (`ServerConstraintClause`, `ServerConstraintDefect`, `EffectArguments`, `WindowedLimit`, `WindowedLimiter`, `ArgumentPolicy`), `EffectDestination`, and `ServerConstraintDemand`. `OpReach.Destination` and `EffectWitness.Destination` become `string option` (`None` when absent, `Some label` for a log-safe destination label such as `"local"` or a normalized origin).
   - Removed from `Fuaran.Program.Runtime`: `EgressOrigin`, `EgressRule`, `EgressPolicy`, and `EffectRegistry.withEgress`. `EffectDenial` (`Unregistered | GateRefused | DestinationRefused`, §5.3 `encodeWire` / `ofWire` / `describe`) stays intact, and `EffectRegistry<'Ctx, 'Effect>` re-bases onto Core's `Seam`: `withPolicyGate`, `addPolicyGate`, `withGate`, `permissive`, `decideWith` / `decide`, `performWith` / `perform`, and `performAllWith` / `performAll`, projecting destination-grounded `[destination-*]` denials onto `EffectDenial.DestinationRefused`.
   - Removed from `Fuaran.Program.Server`: `WindowCounter`, `WindowDecision`, `WindowedLimits`, `ServerArgumentPolicy`, and `ServerEffectRegistry.Constraints` / `constrain` / `constraintsFor` / `Limiter` / `withLimiter`. Replaced by `ServerEffectInvocation` (`ofEffect`, `normalizeHostArguments`, `arguments`, `payloadBytes`, injective `preimage`), `ServerGateContext`, `ServerGateStateCheck` (`NoState | PreClockError | NeedsClockAndState`), `ServerGateStatePort` (`unjudgeable`, `storeKey`), and `ServerEffectRegistry`'s Core-seam surface (`withContext`, `withGrants`, `withGrant`, `withPolicyGate`, `addPolicyGate`, `withStateCheck`, `withStatePort`, `withPolicyDocument`, `withPolicyDocuments`, `decideInvocation`, `decideEffect`). `Durable.fs` journals `ReadClock` once per invocation and `Limit` per stateful decision as before, persisting the host's opaque `JVal` gate state under `ReservedPrefix + "limit/" + capability`.
3. **Demanded documents (`Demanded.Version = 17`) and `SignedEnvelope` carry opaque canonical policy documents by value.**
   - `ServerDemand.Policies : JVal list` (`"policies":[...]`, each element a JSON object rendered in `Rendering.CrossHost` canonical JSON with ordinal-sorted keys and zero `null` tokens, validated fail-closed by `Demanded.decode`) replaces `ServerDemand.Constraints`.
   - `ServerDemanded.withPolicy` attaches `registry.Policies` onto `ServerDemand`, and `SignedEnvelope.serverExcept` diffs whole canonical policy documents by structural equality, so `SignedEnvelope` continues to bind the host's canonical policy document by value under the existing signature without `Fuaran.Program.Bounded` knowing any policy-clause constructor.
4. **All 226 §10.11 `argument-policy/vectors.json` vectors, `driver-semantics-toy`, egress, fixed-window/dwell, and three-way `NeedsApproval` + `Grant` paths are certified through host-installed `Fuaran.Policy` `0.1.0`.**
   - `tests/Fuaran.Program.Tests/PolicyHost.fs` installs `Fuaran.Policy` (`PolicyEvaluator.evaluate`, `evaluateWithCounters`, `toCoreGate`, and `PolicyCodec`) onto `ServerEffectRegistry` and `EffectRegistry`.
   - `ArgumentPolicyConformanceTests` certifies all 226 `wire-fixtures/argument-policy/vectors.json` vectors through `Fuaran.Policy`; `BoundedArgumentPolicyTests` certifies client egress (§5.3 `DestinationRefused`), three-way `NeedsApproval`, injective single-use `Grant` lifting (`Grant.ofInvocation`), `Grant` non-lifting of `Deny`, and secondary `addPolicyGate` tightening; `ToyStagingOracleTests` verifies `Fuaran.Policy.PolicyEvaluator.evaluateWithCounters` agrees with the F\* `EffectGate.decide` extraction over all 1,050+ trace points.
   - None of the five F\* proof models (`BoundedFold.fst`, `Budget.fst`, `Staging.fst`, `EffectGate.fst`, `Undo.fst`) or their committed extractions moves, and `proofs/asset.json` remains at its verified digest.

**What moved.** `Directory.Packages.props`; `ArgumentPolicy.fs` (deleted), `Fuaran.Program.Bounded.fsproj`, `Witness.fs`, `ProgramWire.fs`, `DemandedParser.fs`, `Demanded.fs`, `SignedEnvelope.fs`, `src/Fuaran.Program.Bounded/README.md`; `Fuaran.Program.Runtime.fsproj`, `EffectRegistry.fs`, `src/Fuaran.Program.Runtime/README.md`; `Fuaran.Program.Server.fsproj`, `ServerEffect.fs`, `Handler.fs`, `ServerDemanded.fs`, `HandlerWire.fs`, `Durable.fs`, `src/Fuaran.Program.Server/README.md`; `samples/archive-report/{Program.fs, README.md}`; `conformance/{demanded-effect-projection.json, demanded-closure-share.json}`; `tests/Fuaran.Program.Tests/PolicyHost.fs` (new) and the test and benchmark suites under `tests/`; `STABILITY.md` and `CHANGELOG.md`. Breaking, on the open `0.21.0` draft.
