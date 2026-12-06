# Declared invariants — how many a static walk can discharge, and at what cost

**Status:** measurement, Phase 2971 (2026-12-06), a spike. `DECISIONS.md` D91 records the ruling. The walk and its
differential live in the test project (`tests/Fuaran.Program.Tests/StaticDischarge*.fs`); nothing under `src/` or
`proofs/` changes. It follows [`declared-invariants.md`](declared-invariants.md) (D85) and the run-time check D90
built.

## 1. The question

A declared invariant is checked at run time on the initial state and at the boundary of every unit (D85, D90). The
question here is how many of the invariants an author would declare can be shown to hold **before** the program
runs, by a total walk of the kind `Demanded.ofTree` already is, and at what cost. The comparison that prompted it is
a UI framework that emits, per reducer, one obligation for the initial state and one for preservation, and
discharges them with a prover. This spike asks the cheaper question first: how far a walk gets with no prover at
all.

## 2. What the walk can see, and at which witness it runs

At the generic tier an expression is opaque. `ExprWitness` has two members: `Resolve`, which evaluates an
expression against a **concrete** store, and `Uses`, which names the keys it reads. So a walk sees what an
expression reads and never what it computes, and an invariant's store-form condition is an `'Expr` like any other.

The generic tier is not blind to every value, though. `ActionView.Assign` carries a literal write as a `JVal`; the
reserved namespace is `StoreWitness.IsReserved`; a literal `Each` lowers through `ActionWitness.lowered`; a repeat's
literal bound is an integer. What a walk lacks is exactly two things:

1. a **structural view of an expression**: a literal, a read of one key, a placeholder, or opaque; and
2. a **structural invariant form**: a condition over one key the walk can read without running the domain.

So the spike runs at the toy witness, whose `Const` and `Read` are that view, and the walk is written generic over
`ActionView` with the view handed in as a function. At the toy the function is six lines (`toyShape`); a second,
three lines, says what literal an op writes where (`toyOpWrite`), for the state axis.

The toy cannot **state** the claims, however. `ToyExpr` has no comparison and no arithmetic, and a store-form
invariant holds only when its condition resolves to the boolean `true`, so the toy's one non-trivial store form is
`Read key` ("the key holds true"). Every sample starts from the empty store, where that form is unresolved, so it
breaches on the initial check. The toy's state axis views every op as an edit, so no state form is declarable there
either. No witness in this repository has a comparison form. The claims are therefore written in a structural form
of the spike's own (`StaticDischargeSamples.Claim`), and the run-time half runs at a **spike witness**: the toy's
actions, fold, store and effects unchanged, its expression type widened by the claim forms, and its op channel by a
guard spelling. A test pins that the widening moves nothing the fold does.

## 3. The samples, fixed first

The programs are the conformance corpus's `driver-semantics-toy` family (its fourteen seeds: ten on the bounded
loop, four on the handler loop under the `toy-relabel` handler set) and the one program under `samples/`
(`archive-report`). The corpus's `driver-semantics` family is at the UI subject, which this repository does not
run, so it is not measured.

For each, the invariants a careful author would declare are in `StaticDischargeSamples.fs`, committed **on its
own, before the walk was written**; the commit order is the evidence that the list was not shaped to the result.
Every claim on a store key admits the key's absence, because each sample starts from the empty store. The claim
forms are: an integer bound (`IntWithin`), finite membership (`OneOf`, of which the bound is the integer case), a
node's label (`LabelOneOf`, the state axis), a relation between two keys (`WhenThen`), and a claim no structural
form states (`Unstructured`).

## 4. The walk

`StaticDischarge.discharge` reaches every handler of the tree through the walk axis and the dispatch axis, the
shape `Demanded.ofTree` walks (the idea is copied; no helper in `Demanded.fs` is shared or changed). Each handler's
action is read level by level through the view, over an abstract state that keeps, per slot, the concrete values it
may hold, "whatever it held before" or "anything":

- a write of a literal, or of an expression whose shape is a literal or a read, updates the slot; a write the fold
  would refuse (a reserved key, an unresolved source) leaves it;
- a guard and a branch follow every way their condition may read, and a halt ends the event where it stands;
- a repeat unrolls to its bound (a parameter bound over its declared range) and a literal `Each` lowers as the fold
  lowers it, both stopping once the state settles, and answering "anything" past 256 iterations;
- a call reaches the handler the placement registers for its endpoint, or nothing; a handler commits or rolls
  itself back, so both are kept, and the committed state is also a state an event can end on (a checked session
  rolls an event back to it). A host call's or a query's result lands as "anything".

The check is **inductive and per claim**, so there is no fixpoint: the claim is read on the concrete initial state
(the empty store and the tree's literal labels), then every handler is walked from a state in which the claim's slot
holds something the claim admits and every other slot holds anything, and the claim is read on every state the
handler can leave. **Proved** means it holds initially and no handler can break it from any state that satisfies
it. **Not proved** names the initial state, or the node and event of the handler that defeats it with the actions
whose writes reached the slot, or that the claim is outside the walk's forms. A relation is proved only vacuously
(when the first key can never come to hold its value).

## 5. The result

| Sample | Claims | Proved | Left to run time | What defeated the rest |
|---|---|---|---|---|
| `sequence-folds` | 2 | 2 | 0 | — |
| `choose-takes-an-arm` | 2 | 2 | 0 | — |
| `repeat-bounded` | 2 | 2 | 0 | — (the one integer bound, `n` within 0..5, is proved) |
| `each-over-literal` | 3 | 3 | 0 | — |
| `require-halts` | 4 | 3 | 1 | "after runs only once armed": a relation; the walk keeps each slot apart |
| `leaf-refusal-continues` | 3 | 3 | 0 | — |
| `closure-free-call` | 2 | 2 | 0 | — |
| `refused-event` | 1 | 1 | 0 | — |
| `fixed-base-reresolution` | 1 | 1 | 0 | — |
| `budget-refusal` | 0 | 0 | 0 | the program holds no state |
| `handler-op-channel` | 3 | 3 | 0 | — |
| `handler-argument-policy` | 2 | 0 | 2 | the `off-list` handler: the walk does not read the argument policy that refuses its plan |
| `handler-staged-perform` | 2 | 0 | 2 | the `declined` handler: its plan writes what both claims forbid |
| `handler-nested-call` | 4 | 3 | 1 | "after copies the status": the walk does not decide whether the nested handler commits, so the copy may read a status it cannot see |
| `archive-report` | 2 | 0 | 2 | both outside the structural forms: one is over the model through named host checks, the other is about the world a performer acts on, which no invariant states (D85) |
| **All** | **33** | **25** | **8** | |

By form: the integer bound 1 of 1; membership 21 of 24; labels 3 of 5; the relation 0 of 1; unstructured 0 of 2.

Every one of the 25 is a membership or a bound over slots written with literals, or copied from a literal-written
element, and three of them (`each-over-literal`'s "last is the last element", "reached only records an element that
passed its guard", and `sequence-folds`' "an event leaves msg at the second message") need the walk to follow order
and guards inside a unit, since the claim is false between the steps of a handler.

Of the 8 not proved, the run time names the two of `handler-staged-perform` (below); the other four the walk
measured were never breached in the runs, so they are imprecision, not counterexamples: two to the argument
policy, one to a handler's commit, one to a relation.

**The two readings differ in one place, and it is D85's.** At a server handler's phase boundary the check reads the
**planned** state, before the perform phase. The `declined` handler plans a status write and a relabel and then its
perform is declined, so nothing commits; a claim that "a declined perform lands no status" holds of every committed
state and is still breached at the boundary. The walk did not prove it, and was right not to. A claim that is only
true of committed states cannot be declared over a handler whose plan passes through what it forbids.

## 6. Soundness, and what the test does not cover

The differential (`StaticDischargeTests`) runs every toy sample through the checked entry points Phase 2970 added,
case for case: `BoundedActions.runChecked` on the bounded loop, and `ServerSession.initChecked` /
`dispatchChecked` on the server session under the handlers the scenario names, each beside the unchecked
trajectory, 300 seeded runs of 12 random events. Every declared claim's name the checks report, and every state on
which the reference reading finds a claim false, is collected. **No claim the walk reports proved is ever breached.**
Every breach the reference reading finds, the checked forms name too. Five falsifiers, claims the real fold breaks
(one per form and placement), are walked and not proved, and when the walk is made to report them proved the
differential goes red on each; the same was done once by editing the walk to prove everything, and the test went
red before it was restored.

What the walk assumes that the test does not show:

- **The two structural views are faithful.** A literal resolves to itself, a read to the key's value, and an
  unresolvable expression never resolves; a relabel writes its literal. A witness whose view lies makes the walk
  unsound, and nothing checks a view against `Resolve` except runs.
- **The handler set is the one the host registers.** A verdict is per placement: the same tree proves different
  claims on the bounded loop and under a handler set.
- **The initial state is the empty store and the tree's labels.** A host that starts elsewhere re-reads the claim
  there, which is a concrete check.
- **Every interleaving.** The runs sample event orders; the walk's claim is about all of them, by induction.
- **What was not run.** The durable interpreter and the undo run (`Durable.runChecked`, `Undo.runChecked`) are not
  exercised, and a durable session does not yet check declared invariants across its runs. A host call's or query's
  result after the boundary is "anything" to the walk and is not reached by any sample. Concurrency between sessions
  is not modelled, as D85 does not claim it.
- **A leaf never writes the store** (K3), which the fold enforces and the walk relies on.

## 7. What the abstract expression type cost

- **For the walk:** two functions per witness, six lines and three at the toy. At the generic tier this is one new
  member on `ExprWitness` (a structural view of an expression) and one on the state witness (what an op writes).
  A required member breaks every witness, which is D85 §1's own reason for keeping invariants off the witness.
- **For a claim to be declarable:** the domain's expression language must state it. At the toy that meant
  widening the expression type by the claim forms and the op channel by a guard spelling, about a hundred lines of
  test code (`spikeWitness`), and a structural invariant form at the generic tier, which D85 §3 deferred to this
  measurement. Without it a static verdict discharges a claim the run-time check cannot read.
- **For the walk itself:** about 700 lines, formatted, generic over the core's action view; no change to `src/`.
  On this machine it decides the 31 toy claims a hundred times in about 14 ms, some 4.5 µs a claim.

## 8. The other host

A static verdict is a property of a program, its witness and its placement, decided before anything runs, so a
standing version would be **.NET tooling only**: it runs where a program is admitted, not where it executes. It
holds of a run on another host exactly as far as that host folds as the reference does, which the conformance corpus
and the differential legs certify; it adds no obligation of its own there. The Rust host of the Program algebra
carries no declared invariants and no run-time check today, so nothing there would read a verdict.

Phase 2791 is a different kind of claim: it proves, in Verus, laws of the Rust core's own budget code. That is a
proof about a host, where this is a check of a program. The two meet only in the assumption both make, that the
host's fold is the one the model states; a 2791 ruling for a proof leg would strengthen that assumption for the
budget and would not change anything here.

## 9. The ruling

D91 rules **against a standing leg** now. The walk is sound on what it was given, cheap, and proved 25 of 33 claims,
but the binding constraint is not the walk: no witness here can state the claims it proves, and what it proved are
memberships and one bound over slots the tree writes with literals. Every toy claim it left involves a handler's
plan or commit, the argument policy or a relation, which is where the run-time check of D90 already stands. A standing leg would need
two new witness members and a structural invariant form at the generic tier, each a breaking change, to discharge
claims nothing could yet declare. D91 names what would reopen the question.
