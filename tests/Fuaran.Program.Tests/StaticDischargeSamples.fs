/// Phase 2971's sample list, FIXED BEFORE THE WALK WAS WRITTEN: the programs the
/// spike measures and, for each, the invariants a careful author would declare.
/// It is committed on its own, ahead of the walk, so the result cannot have been
/// shaped to it (`docs/declared-invariants-static-discharge.md`).
///
/// The claims are written in a STRUCTURAL form of the spike's own, because the
/// toy's expressions cannot state them: a toy store-form invariant holds only
/// when its condition resolves to the boolean `true`, and `ToyExpr` has no
/// comparison, so the one non-trivial store form is `Read key` ("the key holds
/// true"), which breaches on the corpus's empty initial store. A careful author
/// declares nothing of that shape here. Each claim says what the author means.
///
/// The programs are the conformance corpus's `driver-semantics-toy` family (its
/// seeds, `ToySeeds.seeds`) and the one program under `samples/`. The corpus's
/// `driver-semantics` family is at the UI subject, which this repository does not
/// run, so it is not measured.
module Fuaran.Program.Tests.StaticDischargeSamples

open Fuaran.Core

/// A claim over a program's state, as a careful author means it. Every claim on
/// a store key admits the key's ABSENCE, because every sample starts from the
/// empty store and an invariant is checked on the initial state (D85 §4).
[<RequireQualifiedAccess>]
type Claim =
    /// The store key is absent or holds an integer within `lo`..`hi`: the
    /// integer bound the phase is scoped to.
    | IntWithin of key: string * lo: int * hi: int
    /// The store key is absent or holds one of the values: finite membership,
    /// whose integer case is the bound. An empty list says the key is never
    /// written.
    | OneOf of key: string * values: JVal list
    /// The node's label is one of the literals: a claim on the STATE axis (the
    /// tree an op relabels), not on the binding store.
    | LabelOneOf of nodeId: string * labels: string list
    /// Whenever `key` holds `value`, `other` holds `otherValue`: a relation
    /// between two keys.
    | WhenThen of key: string * value: JVal * other: string * otherValue: JVal
    /// A claim the structural forms above cannot state, in the author's words.
    | Unstructured of statement: string

/// One declared invariant: its name and what it claims, with why a careful
/// author would declare it.
type DeclaredClaim =
    { Name: string
      Claim: Claim
      Why: string }

/// Where a sample's program comes from.
[<RequireQualifiedAccess>]
type SampleSource =
    /// A `driver-semantics-toy` scenario, by its seed's name.
    | ToyScenario of seed: string
    /// A program under `samples/`, by its directory.
    | SampleProgram of directory: string

type Sample =
    { Name: string
      Source: SampleSource
      Claims: DeclaredClaim list }

let private claim name what why =
    { Name = name; Claim = what; Why = why }

let private str (s: string) = JStr s

let private toy (seed: string) (claims: DeclaredClaim list) =
    { Name = seed
      Source = SampleSource.ToyScenario seed
      Claims = claims }

/// The samples, in the corpus's seed order, then `samples/`.
let samples: Sample list =
    [ toy
          "sequence-folds"
          [ claim
                "msg is one of the two messages"
                (Claim.OneOf("msg", [ str "first"; str "second" ]))
                "the only writes to msg are the two literals"
            claim
                "an event leaves msg at the second message"
                (Claim.OneOf("msg", [ str "second" ]))
                "the first write is overwritten inside the same unit, and a unit's boundary is where an invariant is read" ]

      toy
          "choose-takes-an-arm"
          [ claim
                "flag is a boolean"
                (Claim.OneOf("flag", [ JBool true; JBool false ]))
                "lower and raise write the two booleans"
            claim
                "arm names an arm"
                (Claim.OneOf("arm", [ str "true-arm"; str "false-arm" ]))
                "the branch writes one of its two arm names" ]

      toy
          "repeat-bounded"
          [ claim
                "the stored count is within the repeat's declared range"
                (Claim.IntWithin("n", 0, 5))
                "n is the parameter bound of a repeat declared over 0..5"
            claim
                "seen only records yes"
                (Claim.OneOf("seen", [ str "yes" ]))
                "the repeated body writes the one literal" ]

      toy
          "each-over-literal"
          [ claim
                "last holds an element of the collection"
                (Claim.OneOf("last", [ str "a"; str "b"; str "c" ]))
                "the body writes the element it is substituted with"
            claim
                "an event leaves last at the last element"
                (Claim.OneOf("last", [ str "c" ]))
                "the elements run in order and the last write wins"
            claim
                "reached only records an element that passed its guard"
                (Claim.OneOf("reached", [ JBool true ]))
                "a false element halts at its guard before the write" ]

      toy
          "require-halts"
          [ claim "before only records ran" (Claim.OneOf("before", [ str "ran" ])) "one literal write"
            claim "after only records ran" (Claim.OneOf("after", [ str "ran" ])) "one literal write"
            claim
                "armed is only ever true"
                (Claim.OneOf("armed", [ JBool true ]))
                "arm writes true and nothing unsets it"
            claim
                "after runs only once armed"
                (Claim.WhenThen("after", str "ran", "armed", JBool true))
                "the guard on armed stands before the write to after" ]

      toy
          "leaf-refusal-continues"
          [ claim
                "the reserved key is never written"
                (Claim.OneOf("sys.secret", []))
                "a write under the host-reserved namespace is refused by the fold"
            claim "after only records ran" (Claim.OneOf("after", [ str "ran" ])) "one literal write"
            claim "muted is only ever true" (Claim.OneOf("muted", [ JBool true ])) "mute writes true" ]

      toy
          "closure-free-call"
          [ claim
                "no call lands a status"
                (Claim.OneOf("status", []))
                "no handler is registered for the bounded loop, and a call declaring a result target is refused"
            claim "after only records ran" (Claim.OneOf("after", [ str "ran" ])) "one literal write" ]

      toy "refused-event" [ claim "hit only records yes" (Claim.OneOf("hit", [ str "yes" ])) "one literal write" ]

      toy
          "fixed-base-reresolution"
          [ claim
                "msg is one of the two messages"
                (Claim.OneOf("msg", [ str "first"; str "second" ]))
                "two buttons, one literal each" ]

      // The program holds no state: its buttons only beep. A careful author
      // declares nothing over a store it never writes.
      toy "budget-refusal" []

      toy
          "handler-op-channel"
          [ claim
                "status only records relabelled"
                (Claim.OneOf("status", [ str "relabelled" ]))
                "the one registered handler this scenario reaches writes that literal"
            claim
                "the title is Title or Relabelled"
                (Claim.LabelOneOf("title", [ "Title"; "Relabelled" ]))
                "the handler's op relabels the title to the one literal"
            claim
                "the footer stays Footer"
                (Claim.LabelOneOf("footer", [ "Footer" ]))
                "no op this scenario reaches touches the footer" ]

      toy
          "handler-argument-policy"
          [ claim
                "a plan the policy refuses lands no status"
                (Claim.OneOf("status", []))
                "the handler halts at the gate while planning, so its status write never commits"
            claim
                "the footer stays Footer"
                (Claim.LabelOneOf("footer", [ "Footer" ]))
                "the argument policy admits the title and nothing else" ]

      toy
          "handler-staged-perform"
          [ claim
                "a declined perform lands no status"
                (Claim.OneOf("status", []))
                "the handler is the unit of atomicity, and its perform is declined"
            claim
                "the title stays Title"
                (Claim.LabelOneOf("title", [ "Title" ]))
                "the relabel it planned never commits" ]

      toy
          "handler-nested-call"
          [ claim "before only records ran" (Claim.OneOf("before", [ str "ran" ])) "one literal write"
            claim
                "status only records relabelled"
                (Claim.OneOf("status", [ str "relabelled" ]))
                "the nested call reaches the relabel handler"
            claim
                "after copies the status the handler wrote"
                (Claim.OneOf("after", [ str "relabelled" ]))
                "the write after the call reads the status the call has just written"
            claim
                "the title is Title or Relabelled"
                (Claim.LabelOneOf("title", [ "Title"; "Relabelled" ]))
                "the handler's op relabels the title to the one literal" ]

      { Name = "archive-report"
        Source = SampleSource.SampleProgram "samples/archive-report"
        Claims =
          [ claim
                "a loaded report is not a draft"
                (Claim.Unstructured
                    "the model's loaded report, when one is loaded, does not begin DRAFT: a draft halts the plan at its guard and the handler rolls back")
                "the program's purpose is that a draft is never archived"
            claim
                "a dry run performs nothing"
                (Claim.Unstructured "a run whose apply flag is false performs no file action")
                "the legacy function's dry-run branch" ] } ]
