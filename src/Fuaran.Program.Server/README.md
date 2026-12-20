# Fuaran.Program.Server

The **server-logic placement** of the bounded program loop: a generated tree names a handler, and
the handler runs as data — read, compute, mutate, respond — with no hand-authored update function.

> **Since 0.6.0 (Phase 1896) this package is domain-generic.** The handler loop, the server-effect
> vocabulary and its codecs, the session and the durable interpreter run over a domain's witness and
> reference no UI-tier package. An event is dispatched by the transport, not the algebra, so the
> session starts at `ServerSession.dispatchWith`; the UI event step (and the pre-0.6.0 names as
> aliases) is the `Fuaran.Program.Server.UI` adapter, released in the same version until 0.7.1
> and from the UI tier's repository since then (fuaran#2012).

> **The handler now has a wire form** (`HandlerWire`), specified and conformance-tested against a
> corpus that lives outside this package. A handler is still host-registered: the tree carries only
> the endpoint that names one, and nothing here makes a received handler runnable — registration
> stays a host act. What the wire form changes is that a handler can now be *shipped, inspected,
> diffed and checked* somewhere it does not run.
>
> One consequence is easy to miss because it changes no code: **every string in a wire-carried
> handler is untrusted**. Before, a handler's body was host data and only the endpoint came off the
> wire — which is why it was safe to record a host-function name in a log and unsafe to record an
> endpoint. That asymmetry is gone, so a diagnostic carries the *derived* capability and never a name
> a document supplied.

## The shape

```
inbound event
  → validate                                   (the SAME gate as the other placements)
  → budget                                     (the SAME cost functions)
  → interpret the bounded action against the store   (the SHARED interpreter)
      … or, at a call whose endpoint names a handler, run the handler's stages
  → perform the handler's effects, gated        (this placement's own vocabulary)
  → re-resolve the base tree's bindings         (the SHARED resolution pass)
  → respond
```

Only the effect line is new. Everything else is imported from `Fuaran.Program.Bounded`, which is
what makes "one algebra, several placements" a property of the code rather than a claim in a
document — and what lets the tier-parity family assert that a tree naming **no** handler behaves
here exactly as it does in a browser.

## A handler is a stage list

```fsharp
{ Name = "refresh"
  Stages =
    [ Effect (ServerEffect.RunQuery("rows", source, pipeline))
      Compute (Action.SetState("status", Some (JStr "ready"), None))
      Effect (ServerEffect.ApplyOps ops)
      Effect (ServerEffect.Notify("audit", payload)) ] }
```

`Compute` is the bounded algebra, run by the shared interpreter — there is exactly one call site for
it in the package, and nothing else in the package matches on an action at all. `Effect` is one arm
of the closed server vocabulary. Sequencing is the core algebra's; the stage list only lets the two
vocabularies interleave, which is what a handler is for.

## The effect vocabulary is closed

| Arm | What it does |
|---|---|
| `RunQuery` | evaluate a declarative pipeline over a source; the table lands in a query slot |
| `ApplyOps` | **the only domain-state mutation** — an op sequence through the witness's apply engine; under a registered op performer (`OpPerformance.Performed`, 0.7.0) the apply is a PLAN and each op is staged and performed after the plan commits |
| `HostCall` | the named, registered, policy-gated escape to computation the total algebra cannot express |
| `EmitPatch` | ops shipped to a connected client, touching nothing durable |
| `Notify` | a host-channel message |

Extensibility is a host act — register a performer — never a widening of the DU. The gate is
consulted **before** anything runs: before a pipeline is evaluated, before an op reaches the apply
engine, and before a performer is looked up as a callable, so no side effect of any kind can precede
the policy decision. Every refusal is recorded, and a refusal carries the capability only, never the
payload it wanted to act on.

## The gate decides on arguments, destinations, windows and approvals through a host-installed `PolicyGate`

"`HostCall` allowed" is not "`HostCall` to `api.example.com` allowed". An admitted capability can
still carry a value that came off the wire — an endpoint, a channel, a source name — and a gate that
decided on the capability alone could not see where the call actually went.

Since Phase 3080 (`DECISIONS.md` D108), `Fuaran.Program.Server` holds **no internal policy-clause
evaluator**: argument bounds, destination and egress rules, fixed-window counts/quantities, minimum
dwell, and three-way single-use approval grants live in `Fuaran.Policy` (or any host evaluator) and
install onto `ServerEffectRegistry` through Core's context-and-grant policy-gate seam
(`Fuaran.Core.PolicyGate`, `Fuaran.Core.Grant`, `fuaran-core#638`):

```fsharp
registry
|> ServerEffectRegistry.register "fetch" performer
|> ServerEffectRegistry.withGate (fun capability -> capability = "host:fetch")
|> ServerEffectRegistry.withPolicyGate policyGate
|> ServerEffectRegistry.withPolicyDocument canonicalPolicyJson
```

For each admitted capability, `ServerEffectInvocation.ofEffect` extracts the capability name, the
call's JSON arguments (normalising whole-integer floats in `[-2^63, 2^63)` to canonical decimal text
while preserving uncheckable JSON shapes for fail-closed refusal), the `(argument, value)` reach pairs,
and the canonical payload byte count. Core's `Seam` evaluates every installed `PolicyGate` under
`ServerGateContext`, combines decisions monotonically (`Allow < NeedsApproval < Deny`), and lifts
`NeedsApproval` to `Allow` only when a matching single-use `Grant` (`Grant.ofInvocation`) is presented.

When a host gate declares stateful limits over time (counts per window, summed quantities per window,
minimum dwell), it installs a pure `ServerGateStateCheck` via `ServerEffectRegistry.withStateCheck`.
Under `Durable.run`, the host clock (`DurableServices.withClock`) is read once per invocation and
journaled under `ReadClock`, each state decision is journaled at its ordinal under `Limit`, and the
opaque `JVal` counter state is persisted under `<reservedPrefix>limit/<capability>` whether or not the
handler committed.

When the host attaches its canonical policy JSON via `ServerEffectRegistry.withPolicyDocument`,
`ServerDemanded.withPolicy` embeds that document as an opaque canonical JSON object (`server.policies`,
`Demanded.Version = 17`) under the existing `SignedEnvelope` signature, so a deployer reads and
evaluates the signed policy by value without `Fuaran.Program.Server` depending on `Fuaran.Policy`.

### What an effect spends, priced before the run

A window counts admissions as they happen. Some bounds must hold before anything starts: the money a
program can spend through a paid API, the bytes it can send, the minutes a heater can run. The host
declares what ONE performance of a capability spends, in the shape a leaf declares it (Phase 2438,
D58):

```fsharp
registry
|> ServerEffectRegistry.spends "host:charge" [ { Name = "api-spend"; Unit = cents; Amount = 2 } ]
```

`Unit` comes from the Core unit algebra (`Unit.parse "c[USD]"`), and `Amount` is the performance's
worst case, so a negative amount spends nothing. The demanded document prices every effect stage of
the capability with it, beside what a compute stage's leaves spend (D54). It prices per event, and
each call is priced through the handler it reaches. One event runs one action, and a call in that
action runs the handler once per execution. So a repeat of 50 over a call to a handler whose effect
stage spends 2 prices 100, and a host's ceiling of 50 (`HostCoverage.withQuantityCeilings`) refuses
the program in `ServerSession.initStrict`, before its first stage. A ceiling in another unit is
reported as a mismatch and never converted.

The declaration is the registry's, so it enters the document where the argument policy does:
`ServerDemanded.ofTreeHandlersAndRegistry`, `signWithRegistry`, `verifyWithRegistry` and
`initStrict`. A walk that takes no registry prices no effect stage. The static price and a
`QuantityPerWindow` clause are complementary: the first bounds one run before it starts, the second
bounds the sum of many runs over time. One capability can carry both, and an argument policy and a
receipted performer besides, all decided for the same effect.

## Atomicity, stated honestly

The **handler** is the unit. Stages thread a value; nothing commits until the last stage succeeds; a
denial or a failure discards the store, the ops, the effects and the notifications and keeps only the
diagnostics that say why. A half-applied handler is unrepresentable in the returned value, and
`Committed` reports which happened.

A run has **two phases** (D8), which is what extends that guarantee past the state this placement
owns. The PLAN phase runs every stage, gating each host call, resolving its performer and checking its
landing slot but **not invoking it**; the PERFORM phase, reached only if the plan completed, invokes
the staged calls in declaration order. So a domain failure happens before anything external runs. The
price is stated: a later stage cannot read an earlier host call's result. The residual staging does
not abolish — a performer failing in the perform phase leaves its predecessors run — is reported, as
`Committed = false` with `Performed` naming exactly the calls that happened.

Since 0.7.0 (`DECISIONS.md` D19) two more things halt or stage. A `Compute` stage whose action meets
the shared fold's `Require` shape and does not hold comes back `Halted`, and the handler treats it as
an effect that failed: every later stage is skipped, nothing reaches the perform phase, and the
outcome rolls back with the fold's own refusal saying why. And a placement whose ops reach the world
registers an op performer — `Handler.runWith … (OpPerformance.performedBy perform) …`, or
`ServerServices.OpPerformance` for the session loop — under which `ApplyOps` is a staged arm too: its
ops are applied in memory while planning and performed after the plan commits, one staged call per op
in plan order beside the host calls, with `Performed` naming `ApplyOps` once per op that ran and a
part-way failure reported as the prefix that did. `Handler.run` is `runWith` in memory, the UI tier's
placement and the default. Since Phase 1974 (D20) the performer is handed the planned state as of
each op beside the op (`'Node -> 'Op -> Result<unit, string>`), an op the state witness views as a
guard (`OpView.Require`) is resolved against the plan and never staged, and a handler runs under a
witness that fills no dispatch axis — effect stages only, with a landing slot refused while planning
as `no-binding-channel`. The argument policy reads what an op REACHES through the state witness's
`Reach`, so an `AllowList` or a `Ceiling` on `ApplyOps` binds, and the demanded document carries the
reach beside the capability. Since Phase 1976 (D21) an op the state witness views as a branch
(`OpView.Choose`) plans as the arm its entry condition picks — the condition is an op applied for its
answer, `Ok` the true arm and a refusal the false, except that since Phase 2828 (D73) a refusal of class
`malformed` or `unavailable` in the canonical form (`OpRefusal`) halts the effect — and is refused, with the assertion named, when its
exit assertion disagrees with the arm it took; one viewed as a repeat (`OpView.Repeat`) plans its
body that many times. Since Phase 1990 (D29) one viewed as a per-element iteration (`OpView.Each`)
plans its body once per element of a literal collection, each op with the element substituted for the
placeholder through the state witness's `Substitute`, and an op sequence reading a placeholder no
`Each` binds is refused before its first op plans. The policy and the demanded document read an op's
reach over itself and every op beneath it, both arms and every substituted element included.

### Declared invariants at the phase boundary

A program's declared invariants (`DECISIONS.md` D85, D90; the vocabulary is `Fuaran.Program.Bounded`'s) are
checked at the boundary of every unit, never between stages. `Handler.runPlannedChecked` /
`Handler.runWithChecked` check every invariant against the PLANNED state once the plan completes, before the
perform phase: a breach halts the plan there, so nothing is performed, the handler rolls back as a plan-phase
halt does, and the breaches are returned beside the unchanged `HandlerOutcome`. `Durable.runChecked` is the
same boundary inside the durable interpreter; the check reads only the plan, so nothing new is journaled and a
replay reaches the same verdict. `Undo.runChecked` checks the state forms at the inverse handler's boundary,
so an undo that would breach leaves the state as it was before it. At the session, `ServerSession.initChecked`
refuses an initial state that breaches, and `ServerSession.dispatchChecked` checks each handler an event
reaches at its own boundary and the event's final store before the commit; an event that breaches rolls its
bindings back to the LAST CHECKED STATE (the store the last committed handler left, or the entry store), never
past a handler that committed, reports itself uncommitted and emits no client effect, and the breach record
names each unit (`Some handler`, or `None` for the event). With nothing declared each is its unchecked entry
point. What is not claimed: the check reads the plan, so a host call's result that lands in a binding slot
after the boundary is not re-checked, and a durable plan act performed while planning stands as it does under
a plan-phase halt. `proofs/Staging.fst` proves the boundary (`breach_performs_nothing`,
`checked_commit_held_at_the_boundary`).

A session stepped through the durable interpreter is checked the same way (Phase 3018, `DECISIONS.md` D99).
`Durable.stepViaChecked` runs each handler an event reaches as `Durable.runChecked` does and checks the
event's final store before the commit, with `dispatchChecked`'s rollback and breach record; its transport is
handed the DISPATCH (`session -> nodeId -> action -> step`) rather than an arm, because the event's check reads
the fold's final store and no arm sees it, so a transport written over the dispatch serves both steps
(`fun arm -> t (ServerSession.dispatchWith arm)` is its arm form). `Durable.armChecked` checks the handlers
alone, and hands each one's breaches to a sink. Under the operator controls, `DurableControls.runWithChecked`,
`armChecked` and `stepViaChecked` add the check to the controlled forms, and the refusals meet in a fixed
order: a suspended session refuses before anything runs, a throttle or a withdrawn host performer halts the
plan before the boundary, and a breach at the boundary comes before a withdrawn op performer's stage. A replay
of a completed run answers the declaration in force at the replay, reaching no performer and appending
nothing. The composition is tested, not modelled.

The question the note left open — **idempotency on replay** — is answered by the second interpreter
below, and answered with its boundary attached rather than in general. The note itself
([`docs/server-handler-atomicity.md`](../../docs/server-handler-atomicity.md)) remains the record of
how the trade was framed.

## A second interpreter: durable execution

The same algebra, a different discipline. `Durable.run` interprets the **same handler**, through the
**same stage fold**, under **deterministic replay over an effect journal**: re-running an invocation
from its entry state recomputes every step it took, and the one kind of step a re-run cannot
recompute — a `HostCall`, whose answer came from outside — is served from the journal instead of
being repeated.

It calls `Handler.run` rather than reproducing it. What it supplies is a registry whose performers
consult the journal first, which puts the entire difference between the two interpreters at the one
arm that commits outside. `ServerSession.stepWith` takes the arm as an argument, so the second
interpreter reaches the placement without a second copy of the validate → budget → fold →
re-resolve sequence.

A step is journaled **twice** — `Attempted` before the effect and `Completed`/`Refused` after — so a
crash has three readable outcomes rather than two:

| The journal says | What a replay does |
|---|---|
| nothing | run the step |
| attempted, and a result | **serve the result**; the performer is not invoked |
| attempted, no result | **indeterminate** — refused by default |

The third row is where "exactly once" genuinely ends, and nothing in this package closes it: the
effect commits in a system this host does not own, and the journal is a second system, so a crash can
land between them. `DurableServices.acceptingIndeterminateReplay` is the named opt-in that re-invokes
instead — taking the duplicate hazard rather than the loss — and it returns an override **record**,
on exactly the terms `Replay.admit`'s does. A performer declared idempotent is re-invoked too, with no
override to record. Neither reaches a performer on a replay of a run that has **completed**: there an
undecided step answers the default `durable-indeterminate-step` refusal and is listed in
`DurableOutcome.Indeterminate`, whatever the declaration and the opt-in. `DECISIONS.md` D93.

A replay that reaches an ordinal holding a *different* capability from the recorded run is refused
(`durable-replay-divergence`) rather than served the wrong answer. So is a replay of a run that has
**completed** that reaches an ordinal the run recorded nothing at: no performer is reached and nothing is
appended to the sealed journal. `DECISIONS.md` D94.

A read that **refreshes** what it reads first — a fetch that moves a ref before the read of what the
ref tracks — is a read of its own kind, not an effect. The plan declares the refresh beside the read
and reads through the run's `RefreshingReader` (`PlanRecorders.Refresh`); the read is journaled once,
at its ordinal, under its own capability `ReadRefreshed`, with the target beside the answer. A resume is
served the answer and performs no refresh, and a refresh that fails is the read's failure.
`Durable.tally` counts what a run did — its reads, the refreshes among them and its effects, each a
count of performances — off the journal alone, so it reads the same after a kill and a resume.
`DECISIONS.md` D86.

A run can **give back what it took**. Once a plan act that took something has answered, the plan
declares a compensation (`PlanRecorders.Compensate`) — a compensator the host registered by name
(`DurableServices.compensating`), the argument it is handed and the step that discharges it. Every exit
that did not reach the discharge — a refused step, an undecided one, an exception out of a performer, a
refused resume — performs each compensation it owes, last declared first, once, journaled past every
step the run recorded. A run whose compensations have all run is complete; one that has begun
compensating attempts nothing it planned again. A process that dies performs nothing. `DECISIONS.md`
D87.

A journal **store** (`JournalStore`) keeps a run's journal by run id, and its file store holds a run
for one live process at a time (D61, D72). A live process that will not go on with an **incomplete** run here and now
**releases** it (`JournalStore.Release`): the release is recorded in the run's journal
(`Journal.ReleaseStep`), the hold is given up, and the run stays resumable by the next process that
reads it. A release performs, declares and discharges nothing, so the run's compensations stand as they
stood; and until the releasing process reads the run again, an append from it is refused
(`journal-store-run-released`). `DECISIONS.md` D88.

## The facet a placement may claim

`Facets` derives what a registration guarantees — a delivery facet, an idempotency facet and a
restart visibility — from the handler stages **and** the interpreter's discipline, because the same
stage list guarantees different things under the two. The vocabulary mirrors a composition
contract's, tag for tag, so the two sides agree on names without either taking a type dependency on
the other.

Delivery is deliberately **not ranked** — at-most-once may lose, at-least-once may duplicate, neither
dominates — so the conjunction runs over the hazard (may lose, may duplicate) where union is
associative, commutative, idempotent and has an identity. The composition is therefore never stronger
than any arm it holds, and where a registration proves *both* hazards the answer is that **no named
facet says it**, rather than whichever of the two reads better.

`ExactlyOnceEffective` is reachable and is not free:

- the four arms that never leave the interpreter earn it under replay, because they are recomputed
  rather than re-performed;
- a `HostCall` earns it only where the host has **declared** the performer idempotent, or declared it
  deduplicated by a store *and* configured re-invocation;
- an **undeclared** performer earns it under no configuration at all — strict refusal makes the
  placement at-most-once and re-invocation makes it at-least-once, and neither is exactly-once;
- a journal that does not survive a restart derives the direct interpreter's posture exactly.

`Facets.checkDeclaration` is the end-to-end check: from the registration, through the per-arm
derivation and the conjunction, to the triple a composition's logic-tree slot carries. A declaration
that promises **less** raises nothing; one that promises more is refused, per axis
(`facet-delivery-inflated` and its siblings), with an `facet-undeclared-performer` line saying why the
derivation was weak. `Durable.declaration` produces the honest declaration directly, naming the
placement (`PlacementId.durable`) and the logic tree it is about by the D6 by-id reference.

## Replay: two modes, and a classification that says why

A handler's replay safety is **derived from its declared form** — `safe`, `unsafe`, or `unknown`,
where the middle value is the point: only a proof is a finding, and an undecidable stage is reported
as undecided rather than guessed in either direction. `HandlerWire.replayReasons` is the primitive
and the classification is the verdict of its reasons, so the two cannot disagree; each reason names a
stage ORDINAL and a defect from a closed vocabulary — `relative-addressing`, `non-literal-write`,
`opaque-host-call` and the rest — never a string the handler document supplied.

`Replay.admit` is the decision that consumes it. A host names which replay it is in and gets what it
is admitted to do:

- **`Audit`** — apply the recorded ops and nothing else. The handler is not consulted at all, which
  is the code shape of "effect-free unconditionally": there is nothing here for a later edit to make
  conditional on a classification.
- **`Resume`** — re-evaluate read stages, and only those. An `unsafe` handler is **refused** with a
  typed code carrying its reasons; an `unknown` one proceeds, carrying its reasons, because refusing
  it would round "no proof available" up to a proof of harm. A host explicitly configured to accept
  re-execution is admitted and receives an override **record**, so a resume that overrode a refusal
  is afterwards distinguishable from one that never needed to.

This is the admission decision, not a resume engine: it answers whether a handler may be resumed and
what a resumer may re-evaluate, from data alone, before anything runs. Performing the re-evaluation
is the session's job.

`Replay.ofTreeAndHandlers` is the projection join — the capability envelope below, with each
reachable handler's posture on it, so a manifest can state replay posture per handler without
re-deriving it.

## Asking before running: the capability envelope, both placements at once

`ServerDemanded.ofTreeAndHandlers handlers tree` answers **what this program on this host can ever
ask for**, as one document spanning both placements: the tree's own client-tier demands, plus, for
every handler the tree can NAME, that handler's server-effect discriminators, the capabilities its
gate will be asked about, the host functions and channels it reaches, and the state namespaces its
landing slots write. Every one of those names is read off the effect value through the same two
functions the interpreter and the gate use, so a demanded capability and a gated one are the same
string by construction rather than by agreement.

It is exact for a stronger reason than the client tier's. A handler is host-registered data whose
stage list is fixed before any untrusted tree arrives, so the walk is not inferring an envelope — it
is reading one the host already wrote down.

`ServerSession.initStrict` is the opt-in construction path over it, and it reads its server-side
coverage off the effect registry the session was wired with rather than asking for it twice.
Unregistered and gate-refused stay **separate findings**, mirroring the runtime denial vocabulary: a
host function with no performer is absent whatever the policy says, and only the second is fixed by a
policy change. `init` remains the default — an uncoverable demand is still refused where it is made.

Three silences are deliberate. An endpoint with no registered handler contributes nothing and yields
no finding: that string is the one value in this subsystem that comes off the wire, and a
pre-execution finding naming it would be exactly the leak the payload-free denials avoid. A call
action inside a stage demands nothing, because it is the documented no-op. And a query's landing slot
is not a demand — the source it reads is.

`ServerDemanded.ofTreeHandlersAndRegistry` is the same document with the host's **declared argument
policy** joined on — the clauses for the capabilities this tier demands, and no others, so a host's
whole registry never leaks into a document about one program. A capability the host did not constrain
contributes nothing, which is how the document says *unconstrained* by silence rather than by an empty
bound a reader would have to interpret. `signWithRegistry` / `verifyWithRegistry` are `sign` /
`verify` over that walk, and the policy is therefore part of what verification **recomputes**: a host
that has since widened an allow-list, raised a ceiling or dropped a clause presents as drift. Signing
the demand without the policy would have left the bound attestable and unverifiable — a verifier could
read what the host once claimed and could not tell whether it still held.

## Reading a handler without its source: the outline

A handler document shows shape, not meaning: `{"$type":"Require","check":"not-draft"}` does not say what
`not-draft` tests. `HandlerWire.outline witness describe document` reads a received document as a reviewer
would, and refuses one the host would refuse (it decodes with `decodeHandler` first):

```
handler "archive-report"
stage 0: ApplyOps
  load "the report to archive" (into the plan, never performed); reaches "read" = "reports/q3.txt", "destination" = "local"
  require "a report was loaded" (the effect is refused unless it holds)
  require "the report is not a draft" (the effect is refused unless it holds)
  choose on "apply was requested"
    when it holds:
      edit "write the loaded report"; reaches "write" = "archive/q3.txt", "destination" = "local"
      edit "delete the report"; reaches "delete" = "reports/q3.txt", "destination" = "local"
      edit "append the report's name"; reaches "append" = "archive/index.txt", "destination" = "local"
    when it does not hold:
      nothing
    then asserts "apply was requested" (holds after the first arm, fails after the second)
```

The shape is Program's, read through the state witness's `View`: a branch with both arms and its exit
assertion, a repeat with its count, an `Each` with its collection and placeholder, a `Let` with its value, a
load as a step that is planned and never performed. The words are the domain's, supplied as `describe:
'Op -> string` beside the witness rather than inside it, and held to a reach's discipline: no operand's
payload. The reach beside each op is the argument policy's own reading of it, so the outline, the gate and
the demanded document cannot disagree about what a handler touches (`HandlerOutline.reach`).

The outline is a structured value (`HandlerOutline`) and its text is written from it
(`HandlerOutline.render`), so the two cannot disagree either. In the text, every word is Program's and every
string the document or the domain supplied is quoted, escaped and cut at 120 characters
(`HandlerOutline.quoted`): a document cannot add a line or a step to its own outline. A compute stage is named
and its action is not opened. `DECISIONS.md` D83.

A program's declared invariants (D85) are the program's, handed over beside it and never on the handler
document, so the outline takes them as an argument: `HandlerWire.invariantsOf witness describe declared`
refuses a declaration the host would refuse, with `Invariants.validate`'s defects, and
`HandlerOutline.renderWithInvariants invariants outline` lists the rest after the stages:

```
the program declares 2 invariants, each checked on the initial state and at the boundary of every unit, never inside one:
  invariant "status is set": over the store, an expression reading the binding "status"
  invariant "readout is idle": over the state, "the node holds the label" holds; reaches "target" = "readout"
```

A condition is opaque at the generic tier, so the outline shows only what the contract answers of one: a state
form's guard as a guard step shows it, a store form's reads (`ExprWitness.Uses`) and never what it computes. Every
string is quoted as the outline quotes one, and with nothing declared the text is `HandlerOutline.render`'s,
byte for byte. `DECISIONS.md` D92.

## Refusing an unsatisfiable handler before the tree runs

The schema coupling between a query and the node that reads its result used to be a runtime failure,
and a deliberately thin one — the diagnostic carries the evaluation error's discriminator and never
its message, because the message quotes names taken from a pipeline that is host-declared today and
wire-carried after the cut.

`ServerSession.initStrict`, above, is the other half of that trade — its second half. Alongside the
coverage question it derives each pipeline's output schema statically (the evaluator package's schema walk) and checks
it against the readers' declared columns. The two ask different questions and their findings stay apart
(`ServerStrictFinding`): a host correcting the first edits its registry, and one correcting the second
edits a pipeline or a grid. The refusal names the column, the reader and what the query does provide — it can, because it
happens before the untrusted tree is involved. The runtime posture is unchanged.

`ServerSession.querySchemaReport` returns the same walk as data, including what it declined to decide:
a query whose output is not statically closed and a reader whose projection is closure-held are both
legitimate, so neither is a finding. `ServerServices.withSourceSchema` declares a named source's schema
beside the resolver that serves its rows; declaring buys the check, and not declaring costs only the
check. `init` remains the default, exactly as at the other placements.

## Defaults are closed

`ServerServices.create` denies every dispatch, registers no handler, permits no effect and resolves
no data source. `createPermissive` opens the two gates by name; it conjures no handlers, performers
or sources, because those are host acts. This loop runs emitted trees against durable state, which is
the most consequential thing in this domain — an open default would contradict the reason the bounded
path exists.

## Design commitments

See [`DECISIONS.md`](../../DECISIONS.md) — D1 (pipeline core; no second evaluator), D2 (total, not
Turing-complete, with host functions as the escape), D3 (closed per-placement effect vocabularies
behind a registered, policy-gated seam), D4/D5 (the UI-typed first instantiation and its one-way
dependency direction), D6 (the by-id reference vocabulary for placing a program tree), D7 (call
recognition is an arm of the shared fold, so this package matches on an `Action` nowhere), D8
(host-effect atomicity is two-phase staging), D9 (the handler declares where its results land; a
tree-declared result target is refused), D10 (a query reader's expectation is declared, by the fields
the reading node already carries), D11 (the evaluation suite lives outside this repository), D12 (the
durable interpreter journals the one arm that reaches outside, and the indeterminate window is
declared rather than closed).

## Licence

Apache-2.0.
