namespace Fuaran.Program.Bounded

open Fuaran.Core

/// One state namespace a program tree touches — the segment of a state key
/// before its first `.`, or the whole key when it carries none. Namespaces
/// rather than keys because that is the granularity a host actually owns:
/// `host.` is already a reserved namespace the interpreter refuses writes to,
/// and a host declaring coverage declares areas, not individual slots.
type StateNamespaceDemand =
    {
        Namespace: string
        /// The tree can write into this namespace: an action views as an
        /// `Assign` to a key in it. That includes a write the domain resolved
        /// against the tree before the fold, whose key the action alone does not
        /// carry (D46). A handler's landing slots are host-declared and so are
        /// not a demand OF the tree.
        Written: bool
        /// The tree reads this namespace at DISPATCH time (a `SetState.valueFrom`
        /// binding). Display-time reads are deliberately absent — see
        /// `DemandedProjection`.
        Read: bool
    }

/// One host function a server-placement handler names.
///
/// Both strings are host-authored — a handler is host-registered data — and they
/// are carried TOGETHER because they are checked against different halves of a
/// host's offer and neither is derivable from the other without re-spelling the
/// namespace prefix by hand, which is the drift this projection exists to make
/// impossible.
type ServerFunctionDemand =
    {
        /// The REGISTRATION key: the name a performer is registered under.
        Function: string
        /// The CAPABILITY the policy gate is asked about for this call —
        /// the function's name inside the host-function namespace. Produced by
        /// the placement's own `capability` function on the effect itself, so a
        /// demanded capability and a gated one are the same string by
        /// construction rather than by agreement.
        Capability: string
    }

/// One reason a handler is not provably re-runnable, as the document carries
/// it: a stage ORDINAL and a token from the derivation's closed defect
/// vocabulary (`staged-query` since version 10, D44). Both are derived facts, so a posture is log-safe on exactly the
/// terms the rest of this document is.
type ReplayReasonDemand =
    {
        /// The stage's position in the declared list, zero-based.
        Stage: int
        /// The defect's wire token — `relative-addressing`, `non-literal-write`,
        /// `opaque-host-call`, and the rest of the closed set.
        Defect: string
    }

/// One handler's replay posture, derived from its declared form.
///
/// Carried per handler rather than aggregated, because that is the granularity
/// the decision is made at: a host resuming a session resumes particular
/// handlers, and a tier-wide verdict would say only that SOMETHING in the
/// registration reaches outside.
///
/// `Reasons` is empty exactly when `Safety` is `safe`. It is present for
/// `unknown` as well as for `unsafe`, and that is the point of carrying reasons
/// at all: `unknown` is the honest answer where no proof is available, and a
/// consumer that cannot see WHICH stage was undecidable has been told nothing it
/// can act on.
type ReplayPosture =
    {
        /// The handler's registration key — an author-declared name, the same
        /// class of string as an endpoint or a capability id, never a payload.
        Handler: string
        /// `safe` | `unsafe` | `unknown`.
        Safety: string
        /// Why, in stage order. Empty for `safe`.
        Reasons: ReplayReasonDemand list
    }

/// One reason a handler is not provably reversible, as the document carries it
/// (Phase 1977): a stage ORDINAL and a token from the undo classification's
/// closed defect vocabulary — `compensated-op`, `one-way-op`,
/// `opaque-host-call`, `outbound-notification`, `emitted-patch`,
/// `compute-outside-fragment`, and since version 10 `staged-query` (D44). Derived facts both, so a posture is log-safe on
/// the terms the replay posture is.
type UndoReasonDemand =
    {
        /// The stage's position in the declared list, zero-based.
        Stage: int
        /// The defect's wire token.
        Defect: string
    }

/// One handler's UNDO posture, derived from its declared form and the state
/// witness's `Undo` member (Phase 1977, DECISIONS.md D22): whether, before it
/// runs, a deployer can read that its run will be undoable to the byte, in
/// effect only, or not at all — and from which stage.
///
/// Carried per handler, as the replay posture is, because that is the
/// granularity the decision is made at. `Reasons` is empty exactly when `Undo`
/// is `reversible`; a `one-way` posture's FIRST reason graded one-way names
/// the stage after which nothing can be undone.
type UndoPosture =
    {
        /// The handler's registration key.
        Handler: string
        /// `reversible` | `compensable` | `one-way` | `unknown`.
        Undo: string
        /// Why, in stage order. Empty for `reversible`.
        Reasons: UndoReasonDemand list
    }

/// One clause of a capability's declared argument policy — the vocabulary a
/// host writes a bound in, and the one this document carries it in.
///
/// **A closed set of eleven, and the closure is the point**: this is what a
/// policy gate can decide about an effect's ARGUMENTS without interpreting a
/// payload, so a further kind is a deliberate widening of what the gate reasons
/// over rather than a new option on a record. The fourth, `DenyList`, was such a
/// widening (Phase 1975): "everything except these" has no allow-list spelling
/// that survives a run which creates the names it later addresses. The fifth,
/// `AtMost`, was another (Phase 1982): "at most N" has an allow-list spelling
/// only as the N+1 literals it permits. The last three — `PerWindow`,
/// `QuantityPerWindow` and `Dwell` (Phase 2260) — are the first clauses decided
/// from a STATE rather than from the effect alone: a limit over time, kept in
/// counters the store holds under the host-reserved prefix and judged against a
/// clock reading the host supplies once per invocation. `AtLeast` and
/// `Required` (Phase 2262, D55) close the two holes a device's interface met
/// first: a number had a ceiling and no floor, and an argument the effect never
/// named passed every clause vacuously, so "no duration given" read as "no
/// limit". `AllowPrefix` (Phase 2830, D80) is the eleventh: "anything under
/// `archive/`" has an allow-list spelling only over a universe read before the
/// run, the same staleness `DenyList` answered from the other side. Every number here is a 32-bit integer, as every other number in this
/// document is; a window and a dwell are in the HOST CLOCK's unit, whatever
/// unit the host reads it in.

type ServerConstraintDemand =
    {
        /// The capability the clauses govern — the same string the gate is asked
        /// about, so a constrained capability and a gated one cannot be two
        /// spellings of an intention.
        Capability: string
        /// What was declared for it. A capability with NO clauses never appears
        /// here at all, so this list is never empty in a normalised document.
        Clauses: ServerConstraintClause list
    }

/// One name an op-carrying arm REACHES, as the document carries it (Phase
/// 1967, the second witness's W3): the capability the op rides, the argument
/// the op names it under, and the name itself — a path, a remote, a node id,
/// or the `destination` class the op witness classified it as.
///
/// The same `(argument, name)` pair the server placement's argument policy
/// reads off the effect and an allow-list binds, so a reach the document
/// reports and a bound the host declares meet on one vocabulary. Every member
/// is an op witness's own answer about a host-registered handler's ops — an
/// author-declared name, never an op's payload (`OpReach`). A finding's two
/// tokens ride it too (Phase 2195, D45): under `Report`, the `code` and the
/// `severity` a handler can report — the pairs an allow-list on that
/// capability binds — and never its message.
type OpReachDemand =
    {
        /// The capability the op rides — `ApplyOps` or `EmitPatch`, or `Report`
        /// for a finding's tokens — which is
        /// the capability the gate was asked about and a clause is declared on.
        Capability: string
        /// The argument the op names the reach under.
        Argument: string
        /// What it names there.
        Name: string
    }

/// How much of one tier of the demanded document stays inside the closed
/// vocabularies, against how much exits to a host (Phase 2446, D71).
///
/// A PROJECTION of the document and nothing else: both counts are read off the
/// tier's own lists, so a reader holding the document can recompute them, and
/// the decoder refuses a document whose carried counts disagree with its lists.
/// The unit is one DISTINCT demand the tier names — an effect kind, a state
/// namespace, a host call, a server capability, a host function — never an
/// occurrence: the document lists names, not actions, and a measure that
/// counted occurrences would be an output of the walk that no reader of the
/// document could check.
///
/// The client tier (the document's top-level members, a compute stage's demands
/// included): `Inside` counts its effect kinds and its state namespaces — what
/// the closed client-effect vocabulary and the fold's own store reads and writes
/// express — and `Exits` its host calls (a call action's endpoint among them),
/// its opaque handlers and its opaque leaves, the three ways a tree's behaviour
/// leaves what a walk can see. The server tier: `Inside` counts the closed arms'
/// capabilities, `Exits` the host functions, the one arm whose behaviour is a
/// performer the host registered. The two tiers are never added together.
type ClosureShare =
    {
        /// The tier's distinct demands expressed inside the closed vocabularies.
        Inside: int
        /// The tier's distinct demands that exit to a host.
        Exits: int
    }

    /// The share inside, in basis points (parts per ten thousand), ROUNDED
    /// DOWN, so a tier with one exit never reads as wholly closed. A tier
    /// demanding nothing reads 10000: nothing exits from it, and the two counts
    /// beside the figure say that it is empty rather than full.
    member this.BasisPoints: int =
        let total = int64 this.Inside + int64 this.Exits

        if total <= 0L then
            10000
        else
            int (10000L * int64 this.Inside / total)

/// What a SERVER placement's handler registration can ever ask of its host —
/// the second tier of the document, and the half a program tree cannot express.
///
/// Every list is DISTINCT and SORTED, on the same terms as the client tier.
type ServerDemand =
    {
        /// The server-effect discriminators the reachable handlers can emit —
        /// the coarse vocabulary, a host function's arm included. DESCRIPTIVE
        /// rather than checked: it answers "does this ever mutate, ever reach
        /// outside" for a reader or a capability manifest, and the two lists
        /// below are what a verdict is computed from.
        Effects: string list
        /// The gate-facing capabilities of the arms whose capability IS their
        /// discriminator — every arm but the host-function one, which is
        /// namespaced per function and so appears in `Functions` instead.
        /// Checked against the host's gate.
        Capabilities: string list
        /// The host functions the handlers name.
        Functions: ServerFunctionDemand list
        /// Named channels the handlers reach beyond their host functions: a
        /// notification channel, a by-reference data source a query names. Same
        /// shape as the client tier's host calls, and checked the same way —
        /// only against a host that DECLARED a surface.
        Channels: HostCallDemand list
        /// What the handlers' OPS reach — every named argument of every op the
        /// two op-carrying arms carry, with the capability it rides (Phase
        /// 1967). The half of a handler's envelope that was invisible before:
        /// a document that said only `ApplyOps` for a handler that writes
        /// files and pushes a branch now says which paths and which remote.
        ///
        /// DESCRIPTIVE, like `Replay` and `Constraints`: no coverage finding is
        /// computed from it. The enforcement is the argument policy at the
        /// placement, which reads the same reach off the same ops; this is the
        /// fact it enforces against, published so a deployer reads the bound
        /// (`Constraints`) beside what it bounds without holding the registry.
        Reach: OpReachDemand list
        /// The replay posture of each handler that contributed to this tier.
        ///
        /// DESCRIPTIVE, like `Effects` and unlike `Capabilities`: no coverage
        /// finding is computed from it, because a posture is not a demand on a
        /// host — it is a property of the handler that a host consults when it
        /// decides whether a session may be RESUMED. The enforcement of that
        /// decision lives at the placement, where the mode is known; this is the
        /// fact it enforces against, published so a capability manifest can
        /// state the posture without re-deriving it.
        Replay: ReplayPosture list
        /// The undo posture of each handler that contributed to this tier
        /// (Phase 1977), on exactly the terms `Replay` is carried: DESCRIPTIVE,
        /// no coverage finding computed from it, the fact a deployer reads
        /// before a program runs — "can this be undone, and up to where?" —
        /// beside what it can reach. The enforcement is the undo run's own
        /// refusal at the placement, which reads the same plan.
        Undo: UndoPosture list
        /// The argument policy the HOST declared for the capabilities this tier
        /// demands — one clause per constrained capability.
        ///
        /// DESCRIPTIVE here, exactly as `Replay` is, and for a sharper version
        /// of the same reason: it is not something a handler asks of a host, it
        /// is something the host answered in advance. A capability the host
        /// constrained but these handlers never name contributes nothing, so the
        /// document stays about this program on this host; a capability they
        /// name and the host did not constrain contributes nothing either, and
        /// that silence reads as unconstrained rather than as an empty bound.
        Constraints: ServerConstraintDemand list
    }

    /// The server tier's closure share (Phase 2446, D71): the closed arms'
    /// capabilities inside, the host functions out. Distinct names, so a tier
    /// that is not yet normalised counts what its normal form counts.
    member this.Closure: ClosureShare =
        { Inside = this.Capabilities |> List.distinct |> List.length
          Exits = this.Functions |> List.distinct |> List.length }

/// What a program tree can ever ask of its host, as data.
///
/// **This is a document, not a view onto a tree.** It is self-describing
/// (`Demanded.encode` emits its own `kind` and `version`), carries no reference
/// back to the tree it came from, and names no consumer — so it can be emitted,
/// stored, shipped and checked somewhere the tree never travels. A capability
/// manifest for the program tier consumes it as-is.
///
/// Every list is DISTINCT and SORTED, so two runs over the same tree produce
/// byte-identical documents and two documents compare by value.
type DemandedProjection =
    {
        /// The `ClientEffect` discriminators the tree can cause — the same
        /// strings a host registry is keyed on, so a demanded name and a
        /// registered name are directly comparable rather than merely similar.
        Effects: string list
        /// The host calls the tree names.
        HostCalls: HostCallDemand list
        /// The state namespaces the tree touches.
        ///
        /// DISPATCH-time reads and writes only. A `Binding.State` read in a
        /// display slot is NOT a demand: it reads the store the host already
        /// owns and supplied, and asking a host to "cover" its own store would
        /// make the projection a description of the tree rather than of what
        /// the tree needs from anyone.
        StateNamespaces: StateNamespaceDemand list
        /// Node ids that accept events but whose actions are closure-held, so
        /// the wire cannot see them. Empty for a decoded tree — see the header.
        OpaqueHandlers: string list
        /// The SERVER placement's tier, when one was projected.
        ///
        /// `None` and `Some` with empty lists are DIFFERENT facts, deliberately:
        /// `None` says no server walk was performed — this document describes a
        /// tree and nothing else — while an empty tier says a walk ran and the
        /// reachable handlers demand nothing. A consumer that collapsed the two
        /// would read "not asked" as "asked, and the answer was nothing", which
        /// is the reading a coverage check must never make.
        Server: ServerDemand option
        /// The collections the store holds that a store-bound `Each` iterates
        /// at run time, each with its ceiling (Phase 1991, D36) — on both
        /// tiers: a compute stage's or a handler's dispatch-axis loop names the
        /// binding keys its source reads, an op-channel loop names the state
        /// collection. "Iterates THIS collection, at most N" is what the
        /// signed envelope then says. Empty for every program with none,
        /// which is every program before this phase.
        Iterations: IterationDemand list
        /// The leaves the tree reaches that declare themselves OPAQUE (Phase
        /// 2130, D40): each an act no walk can see into, named with the reason
        /// class that makes it so. Distinct from `OpaqueHandlers`, which names
        /// NODES whose actions the wire could not carry: these are actions the
        /// wire DID carry, whose behaviour lives in the host. Empty for every
        /// program whose witness declares no opaque leaf.
        OpaqueLeaves: OpaqueLeaf list
        /// The values the planned state holds that a `Let` over ops resolves
        /// at run time (Phase 2186, D42), each by the name that spells its
        /// reads, with the absolute targets its body writes — the value
        /// channel on the state axis, named so a reader tells a computed
        /// write from a literal one. "Writes THESE from THIS" is what the
        /// signed envelope then says. Empty for every program with none,
        /// which is every program before this phase.
        Values: ValueDemand list
        /// The named quantities the program's leaves declare they spend (Phase
        /// 2261, D54), each with its WORST CASE priced by D35's rules
        /// (`Budget.quantityCost`): "spends at most N of THIS, in THIS unit" is
        /// what the signed envelope then says, and what a host's ceiling
        /// refuses before the first stage. One entry per (name, unit). Empty
        /// for every program whose leaves declare none, which is every program
        /// before this phase.
        Quantities: QuantityDemand list
    }

    /// The closure share of the document's CLIENT tier (Phase 2446, D71) —
    /// its top-level members, which at the server placement include what the
    /// handlers' compute stages demand. The server tier's is `Server`'s own
    /// `Closure`, and the two are never blended: a document with no server walk
    /// has this one alone, and its `Server = None` says so.
    ///
    /// Carried on the wire beside `quantities` (`closure`), so no consumer
    /// recomputes it; counted over DISTINCT names, so a projection that is not
    /// yet normalised counts what its normal form counts.
    member this.Closure: ClosureShare =
        { Inside =
            (this.Effects |> List.distinct |> List.length)
            + (this.StateNamespaces |> List.map _.Namespace |> List.distinct |> List.length)
          Exits =
            (this.HostCalls |> List.distinct |> List.length)
            + (this.OpaqueHandlers |> List.distinct |> List.length)
            + (this.OpaqueLeaves |> List.distinct |> List.length) }

/// One quantity the program can spend, as the document carries it (Phase
/// 2261): the name and unit the leaves declared it under, and the worst case
/// of one run — a tree's dearest interaction, a handler's stages together.
and QuantityDemand =
    {
        /// The quantity's declared name — the string a ceiling is declared on.
        Name: string
        /// Its unit, typed by the Core algebra; written as `Unit.render` and
        /// read back by `Unit.parse`.
        Unit: UnitOfMeasure
        /// The worst case, in that unit, saturating at `Int32.MaxValue`.
        WorstCase: int
    }


///
/// The same posture the rest of this subsystem takes: "my reader threw" and "my
/// reader applied the rule" are different facts, and only the second is
/// something a producer can act on. A caller branches on the class; the `Detail`
/// beside it is for a human reading a log and is never compared.
[<RequireQualifiedAccess>]
type DemandedDefect =
    /// The bytes are not readable JSON under the wire's own parsing discipline.
    | NotJson
    /// The document's root is not an object.
    | NotAnObject
    /// The document's `kind` is not this document's kind.
    | UnknownKind
    /// The document declares a version this reader does not read. REFUSED, and
    /// never read through an earlier version's lens — a shape read under the
    /// wrong lens produces a value that looks right and is not, which is the one
    /// failure a coverage consumer has no way to detect downstream.
    | UnknownVersion
    /// A member this version requires is absent.
    | MissingMember
    /// A member is present carrying the wrong JSON type.
    | WrongType
    /// The document carries a member this version does not declare.
    | UndeclaredMember
    /// Every member read, but the document's lists are not in the distinct,
    /// sorted order the document's own contract promises — so two such documents
    /// would not compare by value, which is the property the whole encoding
    /// exists to provide. Also a tier's `closure` whose counts disagree with
    /// the lists they are a projection of (Phase 2446): the canonical document
    /// carries the counts its lists give, and no other. Also, in a signed
    /// record, a binding no signer writes (Phase 2905, D77): an empty audience,
    /// or an interval holding no instant.
    | NotCanonical

/// One refusal: the class, the member it is at, the version it was read under,
/// and a human detail.
///
/// `Field` is a DERIVED path — dotted, with array positions as ordinals
/// (`server.replay[0].reasons[1].defect`) — so it names a place in the document
/// without echoing a string the document chose. `Version` is present from the
/// moment one has been read, which is the point at which every later refusal
/// becomes a statement about a particular version rather than about documents in
/// general.
type DemandedDecodeFailure =
    { Defect: DemandedDefect
      Field: string
      Version: int option
      Detail: string }


module internal DemandedParser =

    // ─── the projection as a wire document ───────────────────────────────────

    /// The document's own `kind`. A `Literal` rather than two string constants,
    /// so the writer and the reader cannot come to disagree about what this
    /// document is called — the same discipline the effect names take from
    /// `ClientEffect.kind` rather than from a spelling.
    [<Literal>]
    let Kind = "demanded"

    /// The version this encoder emits, and — see `decodableVersions` — the only
    /// one this reader reads.
    [<Literal>]
    let Version = 16

    // The policy clause's discriminator, written once and read once. A literal
    // spelled at the encoder and again at the reader is the drift this document
    // otherwise has no detector for.
    [<Literal>]
    let ClauseAllowList = "allowList"

    [<Literal>]
    let ClauseCeiling = "ceiling"

    [<Literal>]
    let ClauseLabel = "label"

    [<Literal>]
    let ClauseDenyList = "denyList"

    [<Literal>]
    let ClauseAtMost = "atMost"

    [<Literal>]
    let ClausePerWindow = "perWindow"

    [<Literal>]
    let ClauseQuantityPerWindow = "quantityPerWindow"

    [<Literal>]
    let ClauseDwell = "dwell"

    [<Literal>]
    let ClauseAtLeast = "atLeast"

    [<Literal>]
    let ClauseRequired = "required"

    [<Literal>]
    let ClauseAllowPrefix = "allowPrefix"

    /// The three common control characters keep their short escapes; every other
    /// control character (U+0000–U+001F) is escaped as `\u00XX`. A raw control
    /// byte inside a JSON string is invalid JSON, so this is a validity
    /// requirement rather than a style choice: the five-character escape set this
    /// replaced could emit a document its own decoder then refused as not-JSON,
    /// which is the one failure a self-describing projection must not have.
    ///
    /// No name this encoder writes carries a control character today — the
    /// projection's strings are effect names, host-call names, state namespaces
    /// and handler ids — so this moves no byte of any existing document. It
    /// closes the case where a host registers one, which nothing structurally
    /// prevents.
    let internal esc (s: string) : string =
        let sb = System.Text.StringBuilder(s.Length)

        for ch in s do
            match ch with
            | '\\' -> sb.Append "\\\\" |> ignore
            | '"' -> sb.Append "\\\"" |> ignore
            | '\n' -> sb.Append "\\n" |> ignore
            | '\r' -> sb.Append "\\r" |> ignore
            | '\t' -> sb.Append "\\t" |> ignore
            | c when c < ' ' -> sb.Append(sprintf "\\u%04x" (int c)) |> ignore
            | c -> sb.Append c |> ignore

        sb.ToString()

    let internal q (s: string) : string = "\"" + esc s + "\""

    let private arr (items: string list) : string =
        "[" + (items |> String.concat ",") + "]"

    /// Encode the projection as a self-describing JSON document — the same wire
    /// discipline the effect vocabulary uses (tagged object, camelCase keys,
    /// `FSharp.Core`-only, Fable-clean).
    ///
    /// `kind` and `version` are carried IN the document rather than agreed out
    /// of band, so a consumer that finds one of these on disk can tell what it
    /// is and whether it understands it, without knowing who wrote it.
    /// Deterministic: the projection's lists are already distinct and sorted, so
    /// the same tree encodes to the same bytes every time.
    ///
    /// **Version 2 adds the server tier**, and the bump is deliberate rather
    /// than incidental: the `server` key is present on EVERY document from here
    /// on — `null` where no server walk ran — so a v1 reader meets a shape it
    /// was not written for. Emitting the key only when a tier exists would have
    /// let v1 readers keep working on client-only documents and fail on the
    /// others, which is a worse contract than one honest number: a consumer
    /// could not tell "this producer is older than the server tier" from "this
    /// program has no server side", and those need different answers.
    ///
    /// **Version 3 adds the replay posture**, on exactly that argument rather
    /// than by analogy to it. The `replay` key is present on EVERY server tier
    /// from here on — `[]` where the walk contributed no posture — so the same
    /// two facts stay distinguishable one level down: an ABSENT `replay` says
    /// "this producer predates the posture", an EMPTY one says "this
    /// registration was walked and no handler contributed". Emitting the key
    /// only when a posture exists would collapse those, and a consumer deciding
    /// whether a session may be resumed is the last consumer that should have to
    /// guess which of the two it is holding. The number is in-band and cheap;
    /// the ambiguity would not have been.
    ///
    /// **Version 4 adds the declared argument policy**, on that same argument a
    /// third time rather than by analogy to it. The `constraints` key is present
    /// on EVERY server tier from here on — `[]` where no reachable capability
    /// was constrained — so an ABSENT `constraints` says "this producer predates
    /// the policy" and an EMPTY one says "this registration was read and nothing
    /// bounds these capabilities". Those need different answers, and this is the
    /// one member where reading the first as the second is actively dangerous: a
    /// deployer who takes "no clause" for "no bound" when the truth is "I could
    /// not see the bounds" has been told the opposite of the safe thing.
    ///
    /// **Version 5 adds the op reach** (Phase 1967), the fourth time on the
    /// same argument. The `reach` key is present on EVERY server tier from here
    /// on — `[]` where no reachable op named anything — so an ABSENT `reach`
    /// says "this producer predates the member" and an EMPTY one says "this
    /// registration was walked and its ops name nothing". A deployer reading a
    /// handler that writes files cannot be allowed to take the first for the
    /// second. The cost, stated: a signed envelope is verified by recomputing
    /// the document, so every envelope signed under version 4 reports
    /// `Unreadable` drift under this reader, naming the version — the honest
    /// refusal, and a re-sign is the remedy (STABILITY.md, 0.7.0).
    ///
    /// **The `denyList` clause rides version 5 rather than moving it** (Phase
    /// 1975), and the difference from every move above is the argument each one
    /// made. A move exists so a reader cannot take "predates the member" for
    /// "walked and empty"; a deny-list cannot be absent for the first reason,
    /// because no producer of a version-5 document before this clause could
    /// declare one, so a document's silence about deny-lists is true under every
    /// producer that wrote version 5. What a reader built before it does with a
    /// document that CARRIES one is refuse it — an unknown discriminator is a
    /// refusal at the clause, never a misreading — and version 5 belongs to a
    /// draft slot that no released reader reads. A move here would buy no
    /// reader a truer answer and would cost every envelope signed under the
    /// draft a re-sign.
    ///
    /// **The `atMost` clause rides version 6 on exactly that argument** (Phase
    /// 1982): no producer of a version-6 document before it could declare one,
    /// a reader built before it refuses a document that carries one at the
    /// clause, and version 6 belongs to the same unreleased draft slot.
    ///
    /// **Version 6 adds the undo posture** (Phase 1977), the fifth time on the
    /// argument version 3 made for the replay posture, and for the same
    /// member shape. The `undo` key is present on EVERY server tier from here
    /// on — `[]` where the walk contributed no posture — so an ABSENT `undo`
    /// says "this producer predates the posture" and an EMPTY one says "this
    /// registration was walked and no handler contributed". A deployer
    /// deciding whether a run can be rolled back is the last reader that should
    /// take the first for the second: "I could not see whether this can be
    /// undone" and "nothing here needs undoing" are the two answers that must
    /// never share a spelling. The cost is the one version 5 paid: every
    /// envelope signed under version 5 reports `Unreadable` drift naming the
    /// version, and a re-sign is the remedy (STABILITY.md, 0.7.0).
    ///
    /// **Version 10 widens the two defect vocabularies the postures carry**
    /// (Phase 2187, D44): `staged-query` joins both the replay and the undo
    /// reasons, for a read the host answers through an evaluator it could not
    /// declare a pure read. No member moves. The version moves anyway, because
    /// a reason's `defect` is a token from a CLOSED vocabulary and a reader
    /// pinned to version 9 holds a vocabulary that cannot name it; the number
    /// is what tells it which vocabulary it is reading. A document for a host
    /// with no evaluator, or a pure-read one, differs from its version-9 bytes
    /// in the version alone.
    ///
    /// **Version 11 widens the server-effect vocabulary the server tier names**
    /// (Phase 2195, D45): `Report` joins `effects` and `capabilities`, and a
    /// finding's `code` and `severity` join `reach` under it. No member moves.
    /// The version moves on version 10's argument: the server tier's effect
    /// kinds are the closed vocabulary of D3, read here as strings, so a reader
    /// pinned to version 10 would carry the new arm without being told the
    /// vocabulary grew. A document for a registration that reports nothing
    /// differs from its version-10 bytes in the version alone.
    ///
    /// **Version 12 widens the policy-clause vocabulary** (Phase 2260, D52):
    /// `perWindow`, `quantityPerWindow` and `dwell` join the clause
    /// discriminators — the host's limits over TIME, which a deployer reads
    /// beside the allow-lists and ceilings. No member moves. The version moves
    /// because a discriminator SELECTS a shape: a reader pinned to version 11
    /// refuses the three at the clause, so a document carrying one is unreadable
    /// to it whatever number it carried, and the number is what tells it why. A
    /// document for a host declaring no windowed limit differs from its
    /// version-11 bytes in the version alone.
    ///
    /// **Version 13 adds the declared quantities** (Phase 2261, D54): the
    /// `quantities` member, one entry per (name, unit) some leaf declares, each
    /// with its worst case priced before the run. Present on EVERY document
    /// from here on — `[]` where the leaves declare none — so an ABSENT member
    /// says "this producer predates the quantities" and an EMPTY one says
    /// "priced, and the program spends nothing but steps": a host holding a
    /// ceiling on heater-minutes is the last reader that should take the first
    /// for the second. A document for a program declaring no quantity differs
    /// from its version-12 bytes in the version and the empty member.
    ///
    /// **Version 14 widens the policy-clause vocabulary again** (Phase 2262,
    /// D55): `atLeast` and `required` join the clause discriminators. No member
    /// moves. The version moves on version 12's argument — a discriminator
    /// selects a shape, so a reader pinned to version 13 refuses either at the
    /// clause — and a document for a host declaring neither differs from its
    /// version-13 bytes in the version alone.
    ///
    /// **Version 15 adds the closure share** (Phase 2446, D71): a `closure`
    /// member on the document, after `quantities`, and on every server tier,
    /// after `constraints` — `{"inside":n,"exits":m,"shareBasisPoints":b}`,
    /// each a projection of the tier's own lists. Present on EVERY document
    /// and every tier from here on, on version 13's argument: an absent member
    /// says the producer predates the share, a present one that it was
    /// counted. The members are derived, so a reader checks them rather than
    /// trusting them: one that disagrees with the lists is refused
    /// `NotCanonical`. No other byte moves.
    ///
    /// **Version 16 widens the policy-clause vocabulary** (Phase 2830, D80):
    /// `allowPrefix` joins the clause discriminators, `{"clause":"allowPrefix",
    /// "argument":a,"prefixes":[…]}`, the prefixes distinct and sorted as a
    /// permitted set is. No member moves. The version moves on version 12's
    /// argument — a discriminator selects a shape, so a reader pinned to
    /// version 15 refuses it at the clause — and a document for a host
    /// declaring no prefix differs from its version-15 bytes in the version
    /// alone.
    let encode (projection: DemandedProjection) : string =
        let closure (share: ClosureShare) : string =
            $"""{{"inside":{share.Inside},"exits":{share.Exits},"shareBasisPoints":{share.BasisPoints}}}"""

        let effects = projection.Effects |> List.map q |> arr

        let hostCalls =
            projection.HostCalls
            |> List.map (fun c -> $"""{{"channel":{q c.Channel},"name":{q c.Name}}}""")
            |> arr

        let namespaces =
            projection.StateNamespaces
            |> List.map (fun n ->
                let w = if n.Written then "true" else "false"
                let r = if n.Read then "true" else "false"
                $"""{{"namespace":{q n.Namespace},"written":{w},"read":{r}}}""")
            |> arr

        let opaque = projection.OpaqueHandlers |> List.map q |> arr

        let iterations =
            projection.Iterations
            |> List.map (fun i -> $"""{{"collection":{q i.Collection},"ceiling":{i.Ceiling}}}""")
            |> arr

        let opaqueLeaves =
            projection.OpaqueLeaves
            |> List.map (fun o -> $"""{{"reason":{q o.Reason},"name":{q o.Name}}}""")
            |> arr

        let values =
            projection.Values
            |> List.map (fun v ->
                let targets = v.Targets |> List.map q |> arr
                $"""{{"value":{q v.Value},"targets":{targets}}}""")
            |> arr

        let quantities =
            projection.Quantities
            |> List.map (fun d ->
                $"""{{"name":{q d.Name},"unit":{q (Unit.render d.Unit)},"worstCase":{d.WorstCase}}}""")
            |> arr

        let server =
            match projection.Server with
            | None -> "null"
            | Some s ->
                let se = s.Effects |> List.map q |> arr
                let sc = s.Capabilities |> List.map q |> arr

                let fns =
                    s.Functions
                    |> List.map (fun f -> $"""{{"function":{q f.Function},"capability":{q f.Capability}}}""")
                    |> arr

                let channels =
                    s.Channels
                    |> List.map (fun c -> $"""{{"channel":{q c.Channel},"name":{q c.Name}}}""")
                    |> arr

                let reach =
                    s.Reach
                    |> List.map (fun r ->
                        $"""{{"capability":{q r.Capability},"argument":{q r.Argument},"name":{q r.Name}}}""")
                    |> arr

                let replay =
                    s.Replay
                    |> List.map (fun p ->
                        let reasons =
                            p.Reasons
                            |> List.map (fun r -> $"""{{"stage":{r.Stage},"defect":{q r.Defect}}}""")
                            |> arr

                        $"""{{"handler":{q p.Handler},"safety":{q p.Safety},"reasons":{reasons}}}""")
                    |> arr

                let undo =
                    s.Undo
                    |> List.map (fun p ->
                        let reasons =
                            p.Reasons
                            |> List.map (fun r -> $"""{{"stage":{r.Stage},"defect":{q r.Defect}}}""")
                            |> arr

                        $"""{{"handler":{q p.Handler},"undo":{q p.Undo},"reasons":{reasons}}}""")
                    |> arr

                let constraints =
                    s.Constraints
                    |> List.map (fun c ->
                        let clauses =
                            c.Clauses
                            |> List.map (fun clause ->
                                match clause with
                                | ServerConstraintClause.AllowList(argument, permitted) ->
                                    let values = permitted |> List.map q |> arr

                                    $"""{{"clause":{q ClauseAllowList},"argument":{q argument},"permitted":{values}}}"""
                                | ServerConstraintClause.Ceiling bytes ->
                                    $"""{{"clause":{q ClauseCeiling},"bytes":{bytes}}}"""
                                | ServerConstraintClause.Label label ->
                                    $"""{{"clause":{q ClauseLabel},"label":{q label}}}"""
                                | ServerConstraintClause.DenyList(argument, refused) ->
                                    let values = refused |> List.map q |> arr

                                    $"""{{"clause":{q ClauseDenyList},"argument":{q argument},"refused":{values}}}"""
                                | ServerConstraintClause.AtMost(argument, limit) ->
                                    $"""{{"clause":{q ClauseAtMost},"argument":{q argument},"limit":{limit}}}"""
                                | ServerConstraintClause.PerWindow(count, window) ->
                                    $"""{{"clause":{q ClausePerWindow},"count":{count},"window":{window}}}"""
                                | ServerConstraintClause.QuantityPerWindow(argument, quantity, window) ->
                                    $"""{{"clause":{q ClauseQuantityPerWindow},"argument":{q argument},"quantity":{quantity},"window":{window}}}"""
                                | ServerConstraintClause.Dwell window ->
                                    $"""{{"clause":{q ClauseDwell},"window":{window}}}"""
                                | ServerConstraintClause.AtLeast(argument, limit) ->
                                    $"""{{"clause":{q ClauseAtLeast},"argument":{q argument},"limit":{limit}}}"""
                                | ServerConstraintClause.Required argument ->
                                    $"""{{"clause":{q ClauseRequired},"argument":{q argument}}}"""
                                | ServerConstraintClause.AllowPrefix(argument, prefixes) ->
                                    let values = prefixes |> List.map q |> arr

                                    $"""{{"clause":{q ClauseAllowPrefix},"argument":{q argument},"prefixes":{values}}}""")
                            |> arr

                        $"""{{"capability":{q c.Capability},"clauses":{clauses}}}""")
                    |> arr

                $"""{{"effects":{se},"capabilities":{sc},"functions":{fns},"channels":{channels},"reach":{reach},"replay":{replay},"undo":{undo},"constraints":{constraints},"closure":{closure s.Closure}}}"""

        $"""{{"kind":{q Kind},"version":{Version},"effects":{effects},"hostCalls":{hostCalls},"stateNamespaces":{namespaces},"opaqueHandlers":{opaque},"iterations":{iterations},"opaqueLeaves":{opaqueLeaves},"values":{values},"quantities":{quantities},"closure":{closure projection.Closure},"server":{server}}}"""

    // ─── the projection as a wire document: reading one back ─────────────────
    //
    //  `encode` had no inverse, and every consumer that wanted one wrote its
    //  own. Two of them exist already and a third is planned, each independently
    //  re-deriving an envelope this file is the only authority on — which is a
    //  drift risk with no detector: a reader that gets the envelope subtly wrong
    //  produces a projection that looks like a projection, and the coverage
    //  verdict computed from it is wrong in a way nothing downstream can see.
    //  `decode` is the pinned target those readers can point at instead.
    //
    //  ── What this reader claims, and what it deliberately refuses ────────────
    //  TOTAL over its input: every string is either a projection or a typed
    //  failure naming the member and the version, and no input throws.
    //
    //  NEVER PARTIAL: a document is read whole or refused whole. Every member of
    //  the version is required, every member the version does not declare is
    //  refused, and nothing is defaulted — a reader that quietly supplied `[]`
    //  for a member it could not find would report "this program demands
    //  nothing" for a document that says no such thing.
    //
    //  ONE VERSION, and the refusal of the others is the point. `encode` has
    //  emitted version 4 since the declared argument policy landed, and no
    //  encoder in this package emits 1, 2 or 3 — so "read every version still
    //  emitted" is, honestly read, "read 4". An older document meets
    //  `UnknownVersion` NAMING the version, never a v4 lens applied to a v3
    //  shape: reading a v3 document as v4 would find no `constraints` key and
    //  could only either fail on a well-formed document or invent an empty
    //  policy, and inventing one is exactly the collapse of "predates the
    //  member" into "read and empty" that the version numbers exist to prevent
    //  — the collapse that, for THIS member, turns "I cannot see the bounds"
    //  into "there are none".
    //
    //  DISCRIMINATORS ARE CARRIED, NOT INTERPRETED. An effect name, a safety
    //  word, a defect token: each is read as the string the document holds and
    //  handed back unchanged. A reader that dropped one it did not recognise
    //  would silently narrow the demand set — which is a coverage check reporting
    //  that a host covers something it does not.
    //
    //  FORWARD-COUPLING: a new member, a new version, or a new tier extends
    //  `encode` AND this reader AND the round-trip suite, in one change-set. The
    //  suite is what makes that couple hold — it asserts both directions, so
    //  extending one side alone goes red.

    /// The document versions this reader reads. Data rather than a match arm, so
    /// a caller can ask before it hands over a document, and so the round-trip
    /// suite can enumerate rather than restate.
    let decodableVersions: int list = [ Version ]

    let internal failWith
        (defect: DemandedDefect)
        (version: int option)
        (field: string)
        (detail: string)
        : Result<'T, DemandedDecodeFailure> =
        Error
            { Defect = defect
              Field = field
              Version = version
              Detail = detail }

    /// A child member's path within its parent's.
    let private child (path: string) (name: string) : string =
        if path = "" then name else path + "." + name

    /// An array element's path — an ORDINAL, which addresses a position without
    /// echoing anything the document chose.
    let private at (path: string) (index: int) : string = path + "[" + string index + "]"

    let private fieldsOf (value: Fuaran.Core.JVal) : (string * Fuaran.Core.JVal) list option =
        match value with
        | Fuaran.Core.JObj fields -> Some fields
        | _ -> None

    let private memberOf (name: string) (value: Fuaran.Core.JVal) : Fuaran.Core.JVal option =
        fieldsOf value
        |> Option.bind (List.tryFind (fun (k, _) -> k = name))
        |> Option.map snd

    /// The upper bound on member-nulls this reader will erase before refusing.
    ///
    /// A well-formed document carries at most one — the server tier's absence
    /// marker.
    [<Literal>]
    let private MaxErasedNulls = 8

    /// Parse a demanded document through Core's lossless `JDoc` AST and erase
    /// object-member `null` values to absence in one walk (Phase 3039, D95).
    ///
    /// Parsing through `JDoc.read` enforces `DuplicateMember` across all keys
    /// (including null-valued and JSON-escaped keys), decodes JSON string
    /// escapes on member names, and enforces the strict depth cap in one pass.
    /// The second component is the path-qualified names of erased members
    /// (`"server"` at the root, `"a.b"` when nested), so a top-level absent
    /// tier (`"server": null`) is distinguishable from both a missing member
    /// and a nested member that happens to share the name. Bare root `null`
    /// and array-element `null` remain `NotJson`.
    let internal parseDocument (json: string) : Result<Fuaran.Core.JVal * string list, DemandedDecodeFailure> =
        if isNull json then
            failWith DemandedDefect.NotJson None "" "the document is null"
        else
            match Fuaran.Core.JDoc.read Fuaran.Core.ReadOptions.strict.Limits json with
            | Error err -> failWith DemandedDefect.NotJson None "" (Fuaran.Core.DecodeError.render err)
            | Ok doc ->
                let erased = ResizeArray<string>()

                let rec strip
                    (path: string)
                    (node: Fuaran.Core.JDoc)
                    : Result<Fuaran.Core.JDoc, DemandedDecodeFailure> =
                    match node with
                    | Fuaran.Core.DNull ->
                        failWith
                            DemandedDefect.NotJson
                            None
                            ""
                            "null is not representable at the document root or inside an array"
                    | Fuaran.Core.DBool _
                    | Fuaran.Core.DNum _
                    | Fuaran.Core.DStr _ -> Ok node
                    | Fuaran.Core.DArr items ->
                        let rec walkItems (i: int) (acc: Fuaran.Core.JDoc list) (rest: Fuaran.Core.JDoc list) =
                            match rest with
                            | [] -> Ok(Fuaran.Core.DArr(List.rev acc))
                            | item :: tail ->
                                match strip (at path i) item with
                                | Error e -> Error e
                                | Ok clean -> walkItems (i + 1) (clean :: acc) tail

                        walkItems 0 [] items
                    | Fuaran.Core.DObj fields ->
                        let rec walkFields
                            (acc: (string * Fuaran.Core.JDoc) list)
                            (rest: (string * Fuaran.Core.JDoc) list)
                            =
                            match rest with
                            | [] -> Ok(Fuaran.Core.DObj(List.rev acc))
                            | (k, Fuaran.Core.DNull) :: tail ->
                                if erased.Count >= MaxErasedNulls then
                                    failWith
                                        DemandedDefect.NotJson
                                        None
                                        ""
                                        ("the document carries more than "
                                         + string MaxErasedNulls
                                         + " members spelled null; this document declares one")
                                else
                                    erased.Add(child path k)
                                    walkFields acc tail
                            | (k, v) :: tail ->
                                match strip (child path k) v with
                                | Error e -> Error e
                                | Ok clean -> walkFields ((k, clean) :: acc) tail

                        walkFields [] fields

                strip "" doc
                |> Result.bind (fun clean ->
                    match Fuaran.Core.JDoc.toJVal clean with
                    | Ok value -> Ok(value, List.ofSeq erased)
                    | Error err -> failWith DemandedDefect.NotJson None "" (Fuaran.Core.DecodeError.render err))

    // ─── member readers ──────────────────────────────────────────────────────

    let private requireMember
        (version: int option)
        (path: string)
        (name: string)
        (value: Fuaran.Core.JVal)
        : Result<Fuaran.Core.JVal, DemandedDecodeFailure> =
        match memberOf name value with
        | Some v -> Ok v
        | None -> failWith DemandedDefect.MissingMember version path ("required member '" + path + "' is absent")

    let internal requireString version path name value : Result<string, DemandedDecodeFailure> =
        requireMember version path name value
        |> Result.bind (fun v ->
            match v with
            | Fuaran.Core.JStr s -> Ok s
            | _ -> failWith DemandedDefect.WrongType version path ("member '" + path + "' is not a string"))

    let private requireBool version path name value : Result<bool, DemandedDecodeFailure> =
        requireMember version path name value
        |> Result.bind (fun v ->
            match v with
            | Fuaran.Core.JBool b -> Ok b
            | _ -> failWith DemandedDefect.WrongType version path ("member '" + path + "' is not a boolean"))

    let internal requireInt version path name value : Result<int, DemandedDecodeFailure> =
        requireMember version path name value
        |> Result.bind (fun v ->
            match v with
            | Fuaran.Core.JInt i -> Ok i
            | _ -> failWith DemandedDefect.WrongType version path ("member '" + path + "' is not an integer"))

    let private requireArray version path name value : Result<Fuaran.Core.JVal list, DemandedDecodeFailure> =
        requireMember version path name value
        |> Result.bind (fun v ->
            match v with
            | Fuaran.Core.JArr xs -> Ok xs
            | _ -> failWith DemandedDefect.WrongType version path ("member '" + path + "' is not an array"))

    /// Refuse any member this version does not declare.
    ///
    /// Stricter than a must-ignore rule, and deliberately: this document is
    /// untrusted, and a member the reader does not understand means the producer
    /// and the reader disagree about what this version IS. Ignoring it is
    /// precisely reading the document through the wrong lens with the version
    /// number agreeing all the way.
    let internal declaredOnly
        (version: int option)
        (path: string)
        (allowed: string list)
        (value: Fuaran.Core.JVal)
        : Result<unit, DemandedDecodeFailure> =
        match fieldsOf value with
        | None ->
            failWith
                (if path = "" then
                     DemandedDefect.NotAnObject
                 else
                     DemandedDefect.WrongType)
                version
                path
                (if path = "" then
                     "the document's root is not an object"
                 else
                     "member '" + path + "' is not an object")
        | Some fields ->
            match fields |> List.map fst |> List.filter (fun k -> not (List.contains k allowed)) with
            | [] -> Ok()
            | extra ->
                failWith
                    DemandedDefect.UndeclaredMember
                    version
                    (child path (List.head extra))
                    ("this version declares no member(s): " + String.concat ", " extra)

    /// Traverse a list positionally, short-circuiting on the first refusal so a
    /// document with two defects reports the first rather than an aggregate the
    /// caller has to unpick.
    let private traverseIndexed
        (f: int -> 'a -> Result<'b, DemandedDecodeFailure>)
        (items: 'a list)
        : Result<'b list, DemandedDecodeFailure> =
        (Ok [], List.indexed items)
        ||> List.fold (fun acc (i, item) -> acc |> Result.bind (fun ok -> f i item |> Result.map (fun v -> v :: ok)))
        |> Result.map List.rev

    /// A required array of strings, each element addressed by its ordinal.
    let private requireStrings version path name value : Result<string list, DemandedDecodeFailure> =
        requireArray version path name value
        |> Result.bind (
            traverseIndexed (fun i x ->
                match x with
                | Fuaran.Core.JStr s -> Ok s
                | _ ->
                    failWith
                        DemandedDefect.WrongType
                        version
                        (at path i)
                        ("element '" + at path i + "' is not a string"))
        )

    /// A required array of objects, each decoded under its own indexed path.
    let private requireObjects
        version
        (path: string)
        (name: string)
        (value: Fuaran.Core.JVal)
        (decodeOne: int option -> string -> Fuaran.Core.JVal -> Result<'T, DemandedDecodeFailure>)
        : Result<'T list, DemandedDecodeFailure> =
        requireArray version path name value
        |> Result.bind (traverseIndexed (fun i x -> decodeOne version (at path i) x))

    // ─── element readers ─────────────────────────────────────────────────────

    let private decodeHostCall version path value : Result<HostCallDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "channel"; "name" ] value
        |> Result.bind (fun () -> requireString version (child path "channel") "channel" value)
        |> Result.bind (fun channel ->
            requireString version (child path "name") "name" value
            |> Result.map (fun name -> { Channel = channel; Name = name }))

    /// An iteration demand (Phase 1991): the collection, and the ceiling as an
    /// integer — read as the replay reasons' `stage` is.
    let private decodeIteration version path value : Result<IterationDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "collection"; "ceiling" ] value
        |> Result.bind (fun () -> requireString version (child path "collection") "collection" value)
        |> Result.bind (fun collection ->
            requireInt version (child path "ceiling") "ceiling" value
            |> Result.map (fun ceiling ->
                { Collection = collection
                  Ceiling = ceiling }))

    /// A value demand (Phase 2186): the value by name, and its targets as
    /// strings — each an absolute address the op witness answered, carried
    /// as written.
    let private decodeValue version path value : Result<ValueDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "value"; "targets" ] value
        |> Result.bind (fun () -> requireString version (child path "value") "value" value)
        |> Result.bind (fun name ->
            requireStrings version (child path "targets") "targets" value
            |> Result.map (fun targets -> { Value = name; Targets = targets }))

    /// A quantity demand (Phase 2261): the name, the unit as `Unit.render`
    /// wrote it — read back through `Unit.parse`, and a text the algebra
    /// refuses is the wrong TYPE for the member, not a unit this reader has
    /// never heard of — and the worst case.
    let private decodeQuantity version path value : Result<QuantityDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "name"; "unit"; "worstCase" ] value
        |> Result.bind (fun () -> requireString version (child path "name") "name" value)
        |> Result.bind (fun name ->
            requireString version (child path "unit") "unit" value
            |> Result.bind (fun text ->
                match Unit.parse text with
                | Ok unit -> Ok unit
                | Error refusal ->
                    failWith
                        DemandedDefect.WrongType
                        version
                        (child path "unit")
                        ("'" + text + "' is not a unit the algebra reads: " + string refusal))
            |> Result.bind (fun unit ->
                requireInt version (child path "worstCase") "worstCase" value
                |> Result.map (fun worstCase ->
                    { Name = name
                      Unit = unit
                      WorstCase = worstCase })))

    /// An opaque leaf (Phase 2130): the reason class and the act's name, both
    /// carried as written — a reason class this reader has never heard of is
    /// handed back, never dropped, on the discriminators' terms above.
    let private decodeOpaqueLeaf version path value : Result<OpaqueLeaf, DemandedDecodeFailure> =
        declaredOnly version path [ "reason"; "name" ] value
        |> Result.bind (fun () -> requireString version (child path "reason") "reason" value)
        |> Result.bind (fun reason ->
            requireString version (child path "name") "name" value
            |> Result.map (fun name -> { Reason = reason; Name = name }))

    let private decodeNamespace version path value : Result<StateNamespaceDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "namespace"; "written"; "read" ] value
        |> Result.bind (fun () -> requireString version (child path "namespace") "namespace" value)
        |> Result.bind (fun ns ->
            requireBool version (child path "written") "written" value
            |> Result.bind (fun written ->
                requireBool version (child path "read") "read" value
                |> Result.map (fun read ->
                    { Namespace = ns
                      Written = written
                      Read = read })))

    let private decodeFunction version path value : Result<ServerFunctionDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "function"; "capability" ] value
        |> Result.bind (fun () -> requireString version (child path "function") "function" value)
        |> Result.bind (fun fn ->
            requireString version (child path "capability") "capability" value
            |> Result.map (fun capability ->
                { Function = fn
                  Capability = capability }))

    let private decodeReach version path value : Result<OpReachDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "capability"; "argument"; "name" ] value
        |> Result.bind (fun () -> requireString version (child path "capability") "capability" value)
        |> Result.bind (fun capability ->
            requireString version (child path "argument") "argument" value
            |> Result.bind (fun argument ->
                requireString version (child path "name") "name" value
                |> Result.map (fun name ->
                    { Capability = capability
                      Argument = argument
                      Name = name })))

    let private decodeReason version path value : Result<ReplayReasonDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "stage"; "defect" ] value
        |> Result.bind (fun () -> requireInt version (child path "stage") "stage" value)
        |> Result.bind (fun stage ->
            requireString version (child path "defect") "defect" value
            |> Result.map (fun defect -> { Stage = stage; Defect = defect }))

    let private decodePosture version path value : Result<ReplayPosture, DemandedDecodeFailure> =
        declaredOnly version path [ "handler"; "safety"; "reasons" ] value
        |> Result.bind (fun () -> requireString version (child path "handler") "handler" value)
        |> Result.bind (fun handler ->
            // The safety word is carried, not judged. It is a discriminator of a
            // closed set, and a reader that refused one it did not know would be
            // making a claim about the producer's vocabulary from inside a
            // document reader; one that silently normalised it would be worse.
            requireString version (child path "safety") "safety" value
            |> Result.bind (fun safety ->
                requireObjects version (child path "reasons") "reasons" value decodeReason
                |> Result.map (fun reasons ->
                    { Handler = handler
                      Safety = safety
                      Reasons = reasons })))

    let private decodeUndoReason version path value : Result<UndoReasonDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "stage"; "defect" ] value
        |> Result.bind (fun () -> requireInt version (child path "stage") "stage" value)
        |> Result.bind (fun stage ->
            requireString version (child path "defect") "defect" value
            |> Result.map (fun defect ->
                { UndoReasonDemand.Stage = stage
                  Defect = defect }))

    let private decodeUndoPosture version path value : Result<UndoPosture, DemandedDecodeFailure> =
        declaredOnly version path [ "handler"; "undo"; "reasons" ] value
        |> Result.bind (fun () -> requireString version (child path "handler") "handler" value)
        |> Result.bind (fun handler ->
            // Carried, not judged — the replay posture's reading of its own
            // discriminator, for the same reason.
            requireString version (child path "undo") "undo" value
            |> Result.bind (fun undo ->
                requireObjects version (child path "reasons") "reasons" value decodeUndoReason
                |> Result.map (fun reasons ->
                    { UndoPosture.Handler = handler
                      Undo = undo
                      Reasons = reasons })))

    /// One policy clause.
    ///
    /// The discriminator is read FIRST and decides which members this object
    /// declares, so a `ceiling` carrying a `permitted` array is refused as an
    /// undeclared member rather than read as an allow-list with a stray bound.
    /// An unknown discriminator is refused outright — unlike the safety word and
    /// the defect token above, which are carried uninterpreted, this one selects
    /// a SHAPE, so a reader that carried it could not have read the object it
    /// introduces.
    let private decodeClause version path value : Result<ServerConstraintClause, DemandedDecodeFailure> =
        requireString version (child path "clause") "clause" value
        |> Result.bind (fun clause ->
            match clause with
            | ClauseAllowList ->
                declaredOnly version path [ "clause"; "argument"; "permitted" ] value
                |> Result.bind (fun () -> requireString version (child path "argument") "argument" value)
                |> Result.bind (fun argument ->
                    requireStrings version (child path "permitted") "permitted" value
                    |> Result.map (fun permitted -> ServerConstraintClause.AllowList(argument, permitted)))
            | ClauseCeiling ->
                declaredOnly version path [ "clause"; "bytes" ] value
                |> Result.bind (fun () -> requireInt version (child path "bytes") "bytes" value)
                |> Result.map ServerConstraintClause.Ceiling
            | ClauseLabel ->
                declaredOnly version path [ "clause"; "label" ] value
                |> Result.bind (fun () -> requireString version (child path "label") "label" value)
                |> Result.map ServerConstraintClause.Label
            | ClauseDenyList ->
                declaredOnly version path [ "clause"; "argument"; "refused" ] value
                |> Result.bind (fun () -> requireString version (child path "argument") "argument" value)
                |> Result.bind (fun argument ->
                    requireStrings version (child path "refused") "refused" value
                    |> Result.map (fun refused -> ServerConstraintClause.DenyList(argument, refused)))
            | ClauseAtMost ->
                declaredOnly version path [ "clause"; "argument"; "limit" ] value
                |> Result.bind (fun () -> requireString version (child path "argument") "argument" value)
                |> Result.bind (fun argument ->
                    requireInt version (child path "limit") "limit" value
                    |> Result.map (fun limit -> ServerConstraintClause.AtMost(argument, limit)))
            | ClausePerWindow ->
                declaredOnly version path [ "clause"; "count"; "window" ] value
                |> Result.bind (fun () -> requireInt version (child path "count") "count" value)
                |> Result.bind (fun count ->
                    requireInt version (child path "window") "window" value
                    |> Result.map (fun window -> ServerConstraintClause.PerWindow(count, window)))
            | ClauseQuantityPerWindow ->
                declaredOnly version path [ "clause"; "argument"; "quantity"; "window" ] value
                |> Result.bind (fun () -> requireString version (child path "argument") "argument" value)
                |> Result.bind (fun argument ->
                    requireInt version (child path "quantity") "quantity" value
                    |> Result.bind (fun quantity ->
                        requireInt version (child path "window") "window" value
                        |> Result.map (fun window ->
                            ServerConstraintClause.QuantityPerWindow(argument, quantity, window))))
            | ClauseDwell ->
                declaredOnly version path [ "clause"; "window" ] value
                |> Result.bind (fun () -> requireInt version (child path "window") "window" value)
                |> Result.map ServerConstraintClause.Dwell
            | ClauseAtLeast ->
                declaredOnly version path [ "clause"; "argument"; "limit" ] value
                |> Result.bind (fun () -> requireString version (child path "argument") "argument" value)
                |> Result.bind (fun argument ->
                    requireInt version (child path "limit") "limit" value
                    |> Result.map (fun limit -> ServerConstraintClause.AtLeast(argument, limit)))
            | ClauseRequired ->
                declaredOnly version path [ "clause"; "argument" ] value
                |> Result.bind (fun () -> requireString version (child path "argument") "argument" value)
                |> Result.map ServerConstraintClause.Required
            | ClauseAllowPrefix ->
                declaredOnly version path [ "clause"; "argument"; "prefixes" ] value
                |> Result.bind (fun () -> requireString version (child path "argument") "argument" value)
                |> Result.bind (fun argument ->
                    requireStrings version (child path "prefixes") "prefixes" value
                    |> Result.map (fun prefixes -> ServerConstraintClause.AllowPrefix(argument, prefixes)))
            | other ->
                failWith
                    DemandedDefect.WrongType
                    version
                    (child path "clause")
                    ("'"
                     + other
                     + "' is not a policy clause this version declares; the discriminator selects the members, so an unknown one cannot be carried"))

    let private decodeConstraint version path value : Result<ServerConstraintDemand, DemandedDecodeFailure> =
        declaredOnly version path [ "capability"; "clauses" ] value
        |> Result.bind (fun () -> requireString version (child path "capability") "capability" value)
        |> Result.bind (fun capability ->
            requireObjects version (child path "clauses") "clauses" value decodeClause
            |> Result.map (fun clauses ->
                { Capability = capability
                  Clauses = clauses }))

    let private decodeServer version path value : Result<ServerDemand, DemandedDecodeFailure> =
        declaredOnly
            version
            path
            [ "effects"
              "capabilities"
              "functions"
              "channels"
              "reach"
              "replay"
              "undo"
              "constraints"
              "closure" ]
            value
        |> Result.bind (fun () -> requireStrings version (child path "effects") "effects" value)
        |> Result.bind (fun effects ->
            requireStrings version (child path "capabilities") "capabilities" value
            |> Result.bind (fun capabilities ->
                requireObjects version (child path "functions") "functions" value decodeFunction
                |> Result.bind (fun functions ->
                    requireObjects version (child path "channels") "channels" value decodeHostCall
                    |> Result.bind (fun channels ->
                        requireObjects version (child path "reach") "reach" value decodeReach
                        |> Result.bind (fun reach ->
                            requireObjects version (child path "replay") "replay" value decodePosture
                            |> Result.bind (fun replay ->
                                requireObjects version (child path "undo") "undo" value decodeUndoPosture
                                |> Result.bind (fun undo ->
                                    requireObjects
                                        version
                                        (child path "constraints")
                                        "constraints"
                                        value
                                        decodeConstraint
                                    |> Result.map (fun constraints ->
                                        { Effects = effects
                                          Capabilities = capabilities
                                          Functions = functions
                                          Channels = channels
                                          Reach = reach
                                          Replay = replay
                                          Undo = undo
                                          Constraints = constraints }))))))))

    /// The four members every version of this document has carried, the
    /// fifth version 7 added (`iterations`, Phase 1991), the sixth version 8
    /// added (`opaqueLeaves`, Phase 2130), the seventh version 9 added
    /// (`values`, Phase 2186) and the eighth version 13 added (`quantities`,
    /// Phase 2261).
    let private decodeClientTier version root : Result<DemandedProjection, DemandedDecodeFailure> =
        requireStrings version "effects" "effects" root
        |> Result.bind (fun effects ->
            requireObjects version "hostCalls" "hostCalls" root decodeHostCall
            |> Result.bind (fun hostCalls ->
                requireObjects version "stateNamespaces" "stateNamespaces" root decodeNamespace
                |> Result.bind (fun namespaces ->
                    requireStrings version "opaqueHandlers" "opaqueHandlers" root
                    |> Result.bind (fun opaque ->
                        requireObjects version "iterations" "iterations" root decodeIteration
                        |> Result.bind (fun iterations ->
                            requireObjects version "opaqueLeaves" "opaqueLeaves" root decodeOpaqueLeaf
                            |> Result.bind (fun opaqueLeaves ->
                                requireObjects version "values" "values" root decodeValue
                                |> Result.bind (fun values ->
                                    requireObjects version "quantities" "quantities" root decodeQuantity
                                    |> Result.map (fun quantities ->
                                        { Effects = effects
                                          HostCalls = hostCalls
                                          StateNamespaces = namespaces
                                          OpaqueHandlers = opaque
                                          Iterations = iterations
                                          OpaqueLeaves = opaqueLeaves
                                          Values = values
                                          Quantities = quantities
                                          Server = None }))))))))

    /// The first member whose read value is not in the canonical order the
    /// document promises. Compared against `normalise` rather than against a
    /// second sorting rule spelled here, so "canonical" has one definition and
    /// the writer and the reader share it.
    let private nonCanonicalField
        (normalise: DemandedProjection -> DemandedProjection)
        (projection: DemandedProjection)
        : string option =
        let n = normalise projection

        if n.Effects <> projection.Effects then
            Some "effects"
        elif n.HostCalls <> projection.HostCalls then
            Some "hostCalls"
        elif n.StateNamespaces <> projection.StateNamespaces then
            Some "stateNamespaces"
        elif n.OpaqueHandlers <> projection.OpaqueHandlers then
            Some "opaqueHandlers"
        elif n.Iterations <> projection.Iterations then
            Some "iterations"
        elif n.OpaqueLeaves <> projection.OpaqueLeaves then
            Some "opaqueLeaves"
        elif n.Values <> projection.Values then
            Some "values"
        elif n.Quantities <> projection.Quantities then
            Some "quantities"
        elif n.Server <> projection.Server then
            Some "server"
        else
            None

    /// The `closure` member `holder` carries at `path`, read and held to the
    /// share `derived` that the tier's own lists project (Phase 2446, D71).
    ///
    /// The member is required on every tier, and a closure that disagrees with
    /// its lists is refused `NotCanonical` at the member: its counts are
    /// derived, so the canonical document is the one whose carried counts are
    /// the ones its lists give, and a consumer reading the carried figure must
    /// be able to trust it without recounting.
    let private checkClosure
        (version: int option)
        (path: string)
        (holder: Fuaran.Core.JVal)
        (derived: ClosureShare)
        : Result<unit, DemandedDecodeFailure> =
        requireMember version path "closure" holder
        |> Result.bind (fun closure ->
            declaredOnly version path [ "inside"; "exits"; "shareBasisPoints" ] closure
            |> Result.bind (fun () -> requireInt version (child path "inside") "inside" closure)
            |> Result.bind (fun inside ->
                requireInt version (child path "exits") "exits" closure
                |> Result.bind (fun exits ->
                    requireInt version (child path "shareBasisPoints") "shareBasisPoints" closure
                    |> Result.bind (fun basisPoints ->
                        if
                            inside = derived.Inside
                            && exits = derived.Exits
                            && basisPoints = derived.BasisPoints
                        then
                            Ok()
                        else
                            failWith
                                DemandedDefect.NotCanonical
                                version
                                path
                                ($"member '{path}' carries inside {inside}, exits {exits}, share {basisPoints}; "
                                 + $"the tier's lists project inside {derived.Inside}, exits {derived.Exits}, share {derived.BasisPoints}")))))

    /// Read a demanded document back into the projection that produced it.
    ///
    /// The inverse of `encode` in both directions, and the round-trip suite
    /// pins both: `decode (encode p)` is `p`, and `encode` of a decoded document
    /// is the document's own bytes.
    let decode
        (normalise: DemandedProjection -> DemandedProjection)
        (json: string)
        : Result<DemandedProjection, DemandedDecodeFailure> =
        parseDocument json
        |> Result.bind (fun (root, erasedNulls) ->
            // The root's SHAPE is answered before its members, so a document
            // that is not an object is told what is wrong with it rather than
            // being reported as missing every member it could not have had.
            (match fieldsOf root with
             | Some _ -> Ok()
             | None -> failWith DemandedDefect.NotAnObject None "" "the document's root is not an object")
            // `kind` and `version` are read BEFORE anything else, and the version
            // gates everything after it: which members are declared, which are
            // required, and what a refusal is a statement about.
            |> Result.bind (fun () -> requireString None "kind" "kind" root)
            |> Result.bind (fun kind ->
                if kind <> Kind then
                    failWith
                        DemandedDefect.UnknownKind
                        None
                        "kind"
                        ("'" + kind + "' is not a demanded-effect projection")
                else
                    requireInt None "version" "version" root)
            |> Result.bind (fun version ->
                if not (List.contains version decodableVersions) then
                    failWith
                        DemandedDefect.UnknownVersion
                        (Some version)
                        "version"
                        ("version "
                         + string version
                         + " is not one this reader reads ("
                         + (decodableVersions |> List.map string |> String.concat ", ")
                         + "); it is refused rather than read through another version's lens")
                else
                    Ok version)
            |> Result.bind (fun version ->
                let v = Some version

                declaredOnly
                    v
                    ""
                    [ "kind"
                      "version"
                      "effects"
                      "hostCalls"
                      "stateNamespaces"
                      "opaqueHandlers"
                      "iterations"
                      "opaqueLeaves"
                      "values"
                      "quantities"
                      "closure"
                      "server" ]
                    root
                |> Result.bind (fun () -> decodeClientTier v root)
                |> Result.bind (fun projection ->
                    // The server tier's three readings, and they are three
                    // FACTS rather than degrees of the same one. An object is a
                    // walk that ran; `null` — erased to absence above — is a
                    // walk that did not; and a member that is simply gone is a
                    // document this version does not describe. `parseDocument`
                    // records path-qualified names (Phase 3039, D95), so only a
                    // top-level `"server": null` matches `"server"`.
                    match memberOf "server" root with
                    | Some(Fuaran.Core.JObj _ as tier) ->
                        decodeServer v "server" tier
                        |> Result.map (fun server -> { projection with Server = Some server })
                    | Some _ ->
                        failWith
                            DemandedDefect.WrongType
                            v
                            "server"
                            "member 'server' is neither an object nor absent"
                    | None when List.contains "server" erasedNulls -> Ok projection
                    | None ->
                        failWith
                            DemandedDefect.MissingMember
                            v
                            "server"
                            "required member 'server' is absent; this version carries it on every document, null where no server walk ran")
                |> Result.bind (fun projection ->
                    match nonCanonicalField normalise projection with
                    | None -> Ok projection
                    | Some field ->
                        failWith
                            DemandedDefect.NotCanonical
                            v
                            field
                            ("member '"
                             + field
                             + "' is not distinct and sorted; two documents that compare by value is the property this encoding provides"))
                // The closure shares are read LAST: they are projections of the
                // lists above, so they are checked against lists already known
                // to be canonical, the client tier's first and the server
                // tier's where a walk ran (Phase 2446).
                |> Result.bind (fun projection ->
                    checkClosure v "closure" root projection.Closure
                    |> Result.bind (fun () ->
                        match projection.Server, memberOf "server" root with
                        | Some server, Some tier -> checkClosure v "server.closure" tier server.Closure
                        | _ -> Ok())
                    |> Result.map (fun () -> projection))))
