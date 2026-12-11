# Declared invariants — where one lives, what it reads, and what a breach is

**Status:** design note, Phase 2969 (2026-12-06), brought to what was built by Phase 2970 (2026-12-06) and by Phase 3018, the durable session (2026-12-11).
Records the decisions in `DECISIONS.md` D85; D90 records the build. No wire member moves. The question this
note left open, the PLACEMENT of the vocabulary (section 8), is ruled: the placement is ruled to Program
(option A). Section 9 says what each of Phases 2970 to 2973 takes from it, and what 2970 built.

## 1. What an invariant is here

An **invariant** is a condition over a program's state that the program's author declares once, for the
whole program, and that must hold on the state the program starts from and on the state every handler
leaves. It is a claim the author makes about their own program, and Program checks it.

It is three things it might be mistaken for, and it is none of them:

- **Not a guard.** A `Require` (D19 §1 on the dispatch axis, D20 §3 on the state axis) is written by a
  handler, at a position in it, and decides whether the rest of that handler runs. An invariant is
  written by the program, binds every handler, and is checked only at the boundary of a unit. Between
  the steps of one handler it may be false; that is what makes it an invariant and not a guard, and it
  is why a handler can move a state through a non-conforming intermediate (debit before credit) and
  still be correct.
- **Not an effect policy.** The argument policy (D59) and the gate decide whether one EFFECT may happen,
  from what the effect carries. An invariant decides whether a STATE is acceptable, from the state. It
  is never consulted per effect and reads no effect's arguments.
- **Not a runtime guarantee.** The program wire specification's §6.6 refuses a handler document that
  declares a delivery, idempotency or restart posture, because those are facts about the host. An
  invariant is a fact about the program's own state, and it is checked rather than trusted: a program
  that declares one does not assert it holds, it asks to be stopped when it does not.

An invariant can only cause a rollback. It cannot widen what a program reaches, add an effect, or
change a value. That is why an untrusted author (§4.4 of the specification) may declare one: the worst
an adversarial declaration can do is refuse the program's own work.

## 2. What the record constrains

Each input below was read before anything here was proposed. The right-hand column is the constraint it
puts on the design.

| Input | What it says | What it constrains |
|---|---|---|
| D1 | Control structure is the evaluator's; richer structure is vocabulary that lowers to the core, never a second evaluator | An invariant is not a new view shape and not a second interpreter. It is evaluated through the arrows the contract already has (`ExprWitness.Resolve`, `Stream.Apply`), and checked outside the fold |
| D2 | The language is total; cost is bounded by the tree | A check is a finite number of total evaluations: one per declared invariant, at each unit boundary. Nothing recurses and nothing loops |
| D4, D18, D20 | The contract is cut three ways; a member added to it names its axis; a path names the axes it reads | Adding a required witness member breaks every witness. An invariant is declared per program, not per domain, so it is not a witness member (section 3). Each form names the axis it reads (section 4) |
| D8 | The handler is the unit of atomicity; a plan phase, then a perform phase reached only if the plan completed | The check sits at the phase boundary, after the plan and before the perform. A breach is a plan-phase halt, so it performs nothing (`plan_halt_performs_nothing` in `proofs/Staging.fst`) |
| D14 | The model is written first | 2970 states the boundary theorems before the port. Because the check is composed around the fold rather than inside it, the fold's own statements are not restated at all |
| D19, D20 | Two guards, one per axis: the fold's over the binding store, the op channel's over the state. The fold never rolls back; the handler does. A refusal crosses as a string | The two forms of an invariant follow the two guards exactly (section 4). Rollback belongs to the unit, never to the fold. A breach's reason crosses as the guard's does (W5, D73) |
| D25, D43, D45 | `Flow`, `Receipts` and `Findings` are members of the host's outcome that the outcome document does not carry, so no specification act was needed | The breach record is host-side on the same terms (section 6) |
| D59 | The argument-policy check lives beside its clauses and decides effect arguments | The policy's subject is an effect's arguments. An invariant's subject is the state. They share a refusal posture and nothing else |
| D60 | A witness declares how its refusals read; under `Halts` a run settles to all or nothing | A breach is not a refusal of a step. It rolls the run back whatever reading the witness declared (section 6) |
| `proofs/README.md`, the three axes | Each theorem names the members it reads; the fold's laws read the dispatch axis only; a state-only witness inherits every staging theorem | The check adds no member to any axis, so no row of the axis table moves. A state-only witness can declare state-form invariants and nothing else, and the type says so |
| `proofs/README.md`, the fold theorem | `fold_total`, `sequence_homomorphism`, `fold_no_halting_shape_no_halt` and their UI corollaries are statements about the fold | None of them is touched: a program declaring no invariant runs exactly the fold it runs today, and one that declares some runs that fold and then a check (section 6) |
| Specification §4.1 | A handler is "a named, ordered list of stages and nothing else", exhaustively | A member on the handler document is a specification act across the five artefacts (text, schemas, emitter, manifest, codec) |
| Specification §4.2 | Two stage kinds, closed | A check stage would be a third kind, the same act |
| Specification §6.5 | Five diagnostic arms, each with normative members | A breach arm in the outcome document is the same act |
| Specification §6.6 | A handler declares no runtime guarantee; a requirement is a different document | An invariant is a checked requirement about the program, not a declared guarantee about the host |
| The ruling on argument clauses and egress rules | They leave Program for a separate effect-policy library, specified as data, which the host installs and on which Program depends not at all; the library must run integers-only with no allocator on a device, and its requests take the shape principal, action, resource, context | The placement question (section 8). The library's input is an effect request; it has no access to a program's state |
| The ruling on the model-update-view runtime | It never evaluates behaviour carried as data; a placement is hosted on it through a bridge beside Program | An invariant is carried by the program, so evaluating it is Program's, at whichever placement the bridge hosts |
| The ruling on governed surfaces | Where a model can reach the behaviour, a Program is the strict form: pure by construction | The check must stay pure. It is: `Resolve` is a pure arrow, `Apply` is pure, and the state a state-form check produces is discarded |

## 3. The declaration site

**Decided: on the PROGRAM, as one list declared once for the program, which the host hands to Program
with the program and its initial state. Not on the handler document, and not as a witness member.**

The three candidates, and why two are refused:

- **On the handler document — refused.** An invariant must hold after every handler. Declared on a
  handler, it binds only the handler that carries it: a program of ten handlers would repeat it ten
  times, and the one that omitted it would escape it. And the handler envelope is closed (§4.1), so the
  member would be a specification act for a placement the specification only partly describes.
- **As a witness member — refused.** A witness is written once per domain, in code; an invariant is one
  author's claim about one program. A member could at most say where a domain's artefact keeps its
  declarations (as `DispatchWitness.Handlers` says where a node keeps its actions), and a required
  member would break every witness for a projection the adapter can make without one.
- **On the program — chosen.** In this repository a program is what a host holds under the identifier a
  composition surface names (§9.2): its tree, if it has one, and the handlers the host registered for
  it. The declaration is one more part of that, and it is handed over where the others are: the initial
  state at the session's start, the handlers at registration.

The shape, as a design sketch (2970 chooses the names):

```fsharp
/// One declared invariant: a name the author chose and a condition over ONE state.
type Invariant<'Expr, 'Op> =
    { Name: string
      Condition: InvariantCondition<'Expr, 'Op> }

and InvariantCondition<'Expr, 'Op> =
    /// Over the dispatch axis's binding store (section 4).
    | OverStore of 'Expr
    /// Over the state axis's state, through a guard op (section 4).
    | OverState of 'Op
```

**What moves on the wire: nothing in the program wire specification.** No handler member, no stage
kind, no diagnostic arm, no fixture byte. The condition's bytes are the DOMAIN's vocabulary: an
`'Expr` and an `'Op` are referenced positions in the specification's sense (§3), and this repository
never spells them. So the author writes the declaration in the domain's own artefact (for the UI tier,
the tree; that is Phase 2972, and it is an act on the tree wire specification, not on this one), and the
domain's adapter lowers it into this value, exactly as it lowers the domain's actions into the view.

Two consequences follow, and both are stated rather than discovered:

- **The demanded document does not state the declarations in this programme.** It is Program's own
  document (the D80 precedent), so stating each invariant's name and reads there would be a version of
  that document and not a specification act. It is not taken by 2970: a reviewer's surface is the
  outline (Phase 2973), and a deployer who needs the declaration bound by a signature has it bound
  wherever the domain spells it in a hashed artefact (the tree hash covers a tree). A later phase may add
  names and reads to the demanded document, as names and never as payloads.
- **Validation at declaration.** A declaration is refused, whole, before anything runs, when a name is
  empty, longer than 256 characters (the handler name's bound, §4.1), or repeated; when a state-form
  condition's op does not view as `OpView.Require` (`invariant-not-a-guard`; section 5 says why); and
  when a state-form condition reads a placeholder (it sits at no `Each`, so nothing could bind one). A
  name is author-chosen and so untrusted: it is rendered as data wherever it is shown (D83's rule) and
  never echoed into a document a caller receives (section 6).

## 4. What it reads

**Decided: one form per axis, as the two guards are split. A store-form invariant reads the dispatch
axis's binding store; a state-form invariant reads the state axis's state. A composition filling both
axes may declare both forms.**

The split is not a convenience. It is where a domain keeps its state, and D20's reading of K4: an
event-driven domain keeps its model in a binding store (the UI tier), and a domain whose state is its
tree, or whose handler is a verb, has no store at all. One form for both would have to choose a state
the other kind of domain does not have, which is exactly the defect D20 §3 removed from the guard.

- **The store form** is checked where the store moves: at the end of every run of the fold (a client
  event's handler, and a server session's event, under either interpreter) and at the end of every
  server handler's plan.
- **The state form** is checked where the state moves: at the end of every server handler's plan, under
  either interpreter, and at the end of an undo run. A client event moves no state on this axis (the client fold writes the
  store, and the tree is re-resolved from it), so the client placement never checks the state form.

The type carries the rule for a composition that fills fewer axes: at a state-only composition the
expression type is `Nothing` (D20 §1), so a store-form invariant cannot be written there. Nothing has to
refuse it at run time.

## 5. The expression fragment

**Decided: an invariant's condition is an ORDINARY condition of its axis, read exactly as that axis's
guard reads one. No restricted form at the generic tier, and no new witness member.**

- **Store form:** an ordinary `'Expr`, resolved through `ExprWitness.Resolve` against the store, as
  `ActionView.Require`'s condition is (D19 §1). It holds when it resolves to the boolean `true`. Any
  other value, an unresolved condition and an errored one are breaches, and the breach carries which of
  the three it was, with an errored condition's text verbatim. What it reads is `ExprWitness.Uses`, the
  arrow the demanded projection already reads.
- **State form:** a guard op, applied through `Stream.Apply` against the state, its answer discarded, as
  `OpView.Require` is (D20 §3). `Ok` holds. An `Error` is a breach, and its reason is read in the
  canonical refusal form (D73), so the breach says whether the condition was false (`refused`, or a
  reason in no canonical form) or could not be evaluated (`malformed`, `unavailable`). Both are
  breaches: an invariant that cannot be shown to hold has not held.

**Why the state form must be a GUARD op and not any op.** `OpView.Choose`'s entry applies any op for its
answer. An invariant cannot, because an edit applied for its answer answers `Ok` whenever the edit
applies, so an invariant written as an edit would "hold" vacuously and never be checked against
anything. A domain that has declared an op a guard has said that the op answers and moves nothing,
which is the only reading under which "holds" means anything.

**Why no restricted form.** At the generic tier an expression is opaque: `ExprWitness` has `Resolve` and
`Uses` and nothing else, so Program can see what a condition reads and never what it computes. A
restricted form (integer bounds over named keys, say) would need the witness to expose a structural view
of its expressions, a new member on every dispatch witness, to serve a static check that does not yet
exist. Phase 2971 is the measurement that would justify one; until it does, the run-time check needs
nothing it does not already have.

**What it costs a witness that fills only the state axis: nothing new.** It declares state-form
invariants through the `Stream` and `View` it already fills. If its `View` is `OpView.edits`, it has no
guard op and can declare no invariant; it gains one by viewing an op as `Require`, which is the same act
that gives it an op-channel guard today.

**What it costs a dispatch witness: nothing new either.** `Resolve` and `Uses` are already members.

**What the generic tier CAN see statically, recorded for 2971.** An assignment's literal value is visible
(`ActionView.Assign(key, value, from)` carries `value: JVal option`), the keys a program writes are
visible, and an invariant's reads are visible through `Uses`. So one discharge is generic and needs no
view of an expression: an invariant whose reads are disjoint from every key any reachable action or
handler can write is preserved by every handler, and needs only its initial-state check. Integer bounds
need to see the expression, so a spike over them runs at a witness whose expressions it can see (the
toy witness of the specification's §10.6, or the UI tier's bindings), not at the generic tier.

## 6. What a breach is

**Decided: an invariant is checked at the boundary of every unit of atomicity and nowhere else. On the
initial state a breach REFUSES the program before anything runs. After a unit a breach ROLLS THE UNIT
BACK to the last checked state, performs nothing, and is recorded on the host's outcome, naming the
invariant and the unit. The fold never checks and never rolls back.**

### When it is checked

| Moment | What is checked | Where |
|---|---|---|
| The program starts | every invariant, against the initial state | when the host opens the session or the loop, before any event is accepted (`Invariants.breaches`; `ServerSession.initChecked`) |
| A client event's run ends | every store-form invariant, against the run's final store | around the fold's run, after the run has settled (`BoundedActions.runChecked`); at the server session, the event's final store before the commit (`ServerSession.dispatchChecked`) |
| A server handler's plan completes | every invariant, against the planned state (store and tree) | at the phase boundary, after the plan and before the perform phase (`Handler.runPlannedChecked`, `runWithChecked`; each handler a session event reaches) |
| The same, under the durable interpreter | the same | at its own phase boundary, before the first perform (`Durable.runChecked`; under the operator controls `DurableControls.runWithChecked`) |
| A server session's event, under the durable interpreter | each handler as above, then every store-form invariant against the event's final store | the session's two checks, with the durable run behind each handler (`Durable.stepViaChecked`, `DurableControls.stepViaChecked`); the arm alone checks the handlers (`Durable.armChecked`, `DurableControls.armChecked`) |
| An undo run ends | every state-form invariant, against the restored state | at the inverse handler's phase boundary (`Undo.runChecked`); the bindings an undo restores are restored after it, which is why only the state forms are read |

Every invariant is checked at each moment, in declaration order, and every breach is reported, not
only the first: each check is pure and independent of the others, so reporting all of them costs
nothing and spares an author a fix-one-find-the-next loop.

It is never checked between two steps of a handler, between two stages, or inside the fold. That is
the property that separates it from a guard, and it is why the fold's laws do not move.

### What the outcome is

- **On the initial state:** the program is refused. Nothing has run, so there is nothing to roll back;
  the host does not open the session, and the refusal names every breached invariant. This is distinct
  from every run-time outcome because no handler is involved.
- **After a server handler:** the handler does not commit. Its outcome is the outcome a plan-phase halt
  already produces (D8, §6.2 of the specification): the entry state, no patches, no notifications, no
  client effects, `Performed` empty because the perform phase was never reached, diagnostics, flow and
  findings kept because they are the record of why. Beside them the host's outcome carries a BREACH
  RECORD: the handler's name, and each breached invariant's name with its reading (false, unresolved,
  errored with its reason; or the refusal class). Because the check precedes the perform phase, a
  breach can never leave a residual: §6.4's one exception cannot arise from it.
- **After a client event's run:** the run is all or nothing whatever reading the witness declared
  (D60): the entry store, no effects, the run's diagnostics kept, and the breach record. Under
  `Continues` a refused leaf still leaves the rest of the run standing, and the invariant is checked on
  what stood.
- **After an undo run:** the undo is refused and the state stays as it was before the undo. An exact
  inverse restores a state that was itself checked when it was committed, so only a compensation, or an
  inverse that is not exact, can breach.

### How it differs from a `Require` halt and from a budget refusal

| | `ActionView.Require` | `OpView.Require` | A budget refusal | An invariant breach |
|---|---|---|---|---|
| Written by | the handler, at a position | the handler, at a position | the host (a ceiling) | the program, once, for every handler |
| Checked | at its step | at its op | before the run, from the tree | at the boundary of every unit, and on the initial state |
| Reads | the binding store as of its step | the state as of its op | the tree's price | the state the unit ends with |
| Outcome | the fold halts; the handler rolls back | `Failed (ApplyOps, reason)`; the handler rolls back | the run is not started | the unit rolls back to the last checked state; the breach record names the invariant and the unit |
| On the outcome document | the `Bounded` or `Failed` arm | the `Failed` arm | the host's refusal | `committed: false`, no new arm (below) |

### Which placement rolls back

The UNIT does, never the fold (D19 §1 stands). At the server placement the unit is the handler (D8). At
the client placement it is the event's run. At the server session an event's fold can answer a call, and
the answered handler commits itself (D7, D8), so the event's run is not one unit: it cannot be rolled
back past a handler that committed. There the rule is the general one, read precisely: **a breach rolls
back to the LAST CHECKED STATE**, which is the entry store when no handler committed during the event,
and the store as the last committed handler left it otherwise. Every state a rollback reaches was itself
checked, so a breach never leaves an unchecked state standing.

### Why the outcome DOCUMENT does not move

The breach record is a member of the host's outcome (`HandlerOutcome`) that the outcome document does not
carry, on the precedent of `Flow` (D25), `Receipts` (D43) and `Findings` (D45). The document reads
`committed: false` with whatever diagnostics the plan produced, which §6.3 already permits. Two reasons,
of which the second would decide it alone:

- A breach arm would be a sixth diagnostic arm (§6.5), a specification act across five artefacts.
- An invariant's name is author-chosen and travels with the program, so it is wire-carried in the sense
  §6.5 uses for an endpoint. Echoing it into a document a caller receives is the leak `HandlerUnregistered`
  is refused for carrying. The host holds the name already, in its own declaration list, and reports the
  breach in its own document.

A caller across a trust boundary that needs to know WHY a handler did not commit is answered by its host,
as it is for a finding. Should a breach arm ever be wanted on the wire, it is argued in the specification,
carrying an index into the host's declaration rather than the name.

### The durable interpreter

The check is a pure function of the plan and the declaration, so a resumed run that re-makes its plan
from the journal reaches the same verdict; nothing new is journaled for it. A breach is a plan-phase halt,
so nothing is performed and no invocation marker is written as committed. A state-form guard whose
`Apply` reads the world reads it through the run's entry reader (D39), as every plan-phase read does, and
the durable interpreter journals that read as it journals the plan's own.

**The durable session (Phase 3018, D99).** A session stepped through the durable interpreter is checked as
`ServerSession.dispatchChecked` checks the direct one: each handler an event reaches at its durable boundary,
and the event's final store before the commit, rolling back to the last checked state. The checked step's
transport is handed the DISPATCH, not an arm, because the event's check reads the fold's final store, which
no arm sees; an arm checks the handlers it answers and nothing else. A breach journals no perform record,
and a replay of the invocation reaches the same breach.

A replay of a COMPLETED run answers the declaration in force when it is replayed. Under the declaration the
run was made under, that is the run's own verdict. Under one its plan now breaches, the replay answers the
breach and rolls the handler back, while the run's invocation marker still says what the run did; it reaches
no performer and appends nothing, so D93 and D94 stand. The record is the journal, never the replay.

Under the operator controls the refusals meet in a fixed order, each asked where it always was. A suspended
session refuses the dispatch at its gate, so nothing is checked. A throttle or a withdrawn host performer
refuses while the plan is made, so the plan halts before the boundary. A breach at the boundary comes before
a withdrawn op performer's stage, which it never reaches, so no control refusal is recorded beside it.

## 7. The UI witness

**Decided: an invariant IS meaningful at the UI witness. Phase 2972 is not withdrawn.**

The shard's premise was that the UI witness views no action as a guard (`ui_never_halts`). That has not
been true of the shipped UI witness since Phase 2107, which maps the UI language's `Require` and `Choose`
actions to the core's `ActionView.Require` and `ActionView.Choose`; `ui_never_halts` remains a theorem
about the model's fourteen-arm `ui_view`. But the answer does not rest on it either way: an invariant is
not a guard and is checked outside the fold, so whether the fold can halt at a witness says nothing about
whether a state there can be declared acceptable or not.

What the UI tier has is a binding store of values, read through its bindings, which are its expressions.
That is the store form exactly: "the cart's count is never negative" is a binding that resolves to a
boolean. A click whose run would break it is rolled back, with no effect performed, which is a behaviour
a UI author can use. The UI tier's state-axis ops (tree ops) view as edits, so it has no guard op and
declares no state-form invariant; nothing in this design asks it to.

## 8. The placement question: Program, or the effect-policy library

**Ruled (2026-12-06): the placement is ruled to Program, option A below. The section is kept as the record of
how the question was framed.**

A ruling has the argument clauses and egress rules leaving this repository for a separate effect-policy
library, specified as data, installed by the host, on which Program takes no dependency. An invariant
is also a fail-closed rule a run must satisfy. So it is a fair question whether the invariant vocabulary
belongs with that library rather than here.

**Option A: it stays in Program, as a property of a program's state.** The declaration, its two forms,
the check and the breach are Program's. The policy library stays the policy over effects.

**Option B: it belongs with the effect-policy library.** The vocabulary of conditions, its evaluator and
its verdicts are the library's. Program keeps only a boundary hook: at each unit boundary it hands an
installed check the state and rolls back on a refusal.

**Recommended: A.** Five reasons, the first deciding:

1. **What it reads.** An invariant reads the program's STATE, through the domain's own witness
   (`Resolve`, `Apply`). The policy library reads an effect REQUEST (principal, action, resource,
   context) and never a program's state. Under B either the library takes Program's or the domain's
   state types, reversing the dependency the ruling forbids, or the host projects the state into a
   request context at every boundary, a second encoding of a state the witness already reads.
2. **Who declares it.** An invariant is the AUTHOR's claim about their own program, and it can only
   narrow what the program does. A policy is the HOST's ceiling over programs it does not trust. The
   ruling moves the host's rules out of Program; an author's claim about a program is part of the
   program, as its handlers are.
3. **Where it acts.** The check must sit between the plan and the perform phase, inside the handler, so
   that a breach performs nothing. The policy is consulted per effect, before each effect (§6.1). It has
   no notion of the end of a plan.
4. **Where it runs.** The library must run integers-only with no allocator on a device, and decides
   over its own small value domain. An invariant's condition is a domain expression of any type, resolved
   through a domain arrow. The library could not hold that evaluation without becoming generic in the
   domain, which is Program's job.
5. **When.** The library is not yet built. Under B the run-time check waits on it; under A it does not,
   and nothing in A prevents a later move.

**The reasons for B, stated as strongly as they go.** The ruling made the policy library the one rule
language a reviewer reads, so a second fail-closed rule vocabulary in Program is what it set out to
end. A HOST's bound on state ("the cabinet is never above eight degrees") is a policy in every sense
that matters, and would sit naturally beside destination and window rules; under A a host wanting one
declares an "invariant" in the author's vocabulary, and the principal split becomes a convention. And
the signed demanded document already carries the host's declared policy by value, where state bounds
could ride too.

**What A leaves open for B's strongest case.** A host-declared state bound is a real requirement. Under
A it can be met without moving the vocabulary: the check takes the declarations of two principals, the
program's and the host's, each in the same two forms. Whether the HOST's list should instead live in the
policy library is a separate, later question, and A does not foreclose it.

## 9. What changes for Phases 2970 to 2973

### Under A (as recommended)

- **2970 (the run-time check), as built** (D90). The vocabulary and the check are `Fuaran.Program.Bounded`'s
  (`Invariant`, `InvariantCondition`, `InvariantBreach`, `InvariantReading`, `Invariants.validate` and the three
  check functions); the client run is `BoundedActions.runChecked`; the server handler is
  `Handler.runPlannedChecked` / `runWithChecked`, the durable interpreter `Durable.runChecked`, the undo
  `Undo.runChecked`, and the session `ServerSession.initChecked` / `dispatchChecked`, each returning the
  breaches beside an unchanged outcome. The theorems are `BoundedFold.fst` section 10 and the phase-boundary
  section of `Staging.fst`. Lemma (a) at the server is stated in the form that is true: a committed handler
  was accepted at its boundary, and its committed store is the planned one where nothing staged lands in a
  slot, since a host call's result lands after the boundary and is not re-checked. The original framing
  follows.
- **3018 (the durable session), as built** (D99). A session stepped through the durable interpreter is checked
  as the direct one is: `Durable.armChecked` and `stepViaChecked`, and under the operator controls
  `DurableControls.runWithChecked`, `armChecked` and `stepViaChecked`, each beside its unchanged unchecked form.
  The checked step's transport is handed the dispatch rather than an arm (section 6, "The durable
  interpreter"). No model moves; the composition is tested and not modelled.
- **2970 (the run-time check)** implements sections 3 to 6, and its declared files are not enough. The
  server handler's phase boundary is in `src/Fuaran.Program.Server/Handler.fs`; the session that holds
  an initial state is `src/Fuaran.Program.Server/ServerSession.fs`; the durable interpreter's boundary is
  in `src/Fuaran.Program.Server/Durable.fs`; the undo run is `src/Fuaran.Program.Server/Undo.fs`; and
  "a breach performs nothing" is a statement of `proofs/Staging.fst`, not of `proofs/BoundedFold.fst`.
  Its model-first task (D14) changes shape: the fold's statements are not restated, because the check is
  composed around the fold. The theorems are about the composition: a run from a state satisfying the
  declarations ends in one satisfying them or in a breach whose state is the last checked state; a
  breach at a handler's boundary performs nothing; a program declaring none runs exactly the fold and
  the handler it runs today. The existing `run`, `runWith` and `runPlanned` keep their signatures and
  types; the checked forms are new entry points (no record gains a field, so a program declaring none is
  unchanged by construction, and the version follows the surface guard's class: additive). Given its
  width, a driver may split the server placement's half to a successor.
- **2971 (the static spike)** runs at a witness whose expressions it can see, as its own premise task
  anticipates (section 5), and should report the generic frame discharge of section 5 beside the
  integer bounds. Its `Demanded.fs` key file is unaffected.
- **2972 (the UI spelling)** is not withdrawn (section 7). It lowers the UI tree's spelling to store-form
  declarations, not to a view shape, since an invariant has none. Its corpus scenario "a handler would
  breach" is a UI event's run rolled back with no effect, and it needs the checked run of 2970 in a
  released version.
- **2973 (the outline)** cannot read invariants off the handler document, because they are not there.
  The outline takes the program's declaration as an argument, beside each handler, and renders each
  condition through a domain-supplied rendering (`'Op -> string`, as D83 already takes, and an
  `'Expr -> string` beside it), quoted and cut at 120 characters as data.

### Under B

- **2970** stops at its premise task, as its shard already says. A narrower Program phase replaces it:
  the boundary hook (a host-installed check over the state at each unit boundary), the rollback to the
  last checked state, the breach record, and the staging statement that a breach performs nothing. The
  vocabulary, its evaluator, its verdict corpus and its proofs are filed against the policy library and
  wait for it to exist, its specification public first.
- **2971** moves with the vocabulary, or is withdrawn until the library has one.
- **2972** is withdrawn or re-scoped: under B the declaration is the host's, and a host's policy is not
  spelled in a program's tree.
- **2973** is withdrawn: the outline is a projection of the program, and under B the invariants are not
  the program's.

## 10. What this does not claim, and what it forecloses

- **Not claimed:** that a host's execution refines the model; that an invariant holds of the WORLD a
  performer acts on (it is checked on the planned state, and what a performer does is trusted on the
  terms §6 already states), nor of what the perform phase LANDS in a binding slot after the boundary, nor
  that a durable plan act (D63) performed while planning is undone by a breach; concurrency between two sessions over one state (the specification's §11.2
  leaves it open, and so does this); invariants over composition surfaces.
- **Foreclosed:** an invariant as a view shape, a stage kind, a handler member or a witness member,
  each for the reason given in section 3; a check between the steps of a unit; an invariant that
  "holds" because an edit applied; a breach that leaves a partially performed plan.
