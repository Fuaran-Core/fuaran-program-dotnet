namespace Fuaran.Program.Server


// ============================================================================
//  The SERVER placement's host-effect seam — closed vocabulary, registered
//  performers, default-deny gate.
//
//  This is DECISIONS.md D3 as code for a third placement, and it is deliberately
//  the same shape as the browser placement's registry rather than a new idea:
//  a closed DU the program can name, a policy gate consulted before anything
//  runs, and a denial that is RECORDED rather than silently dropped. What
//  differs is the vocabulary, because a server session can do things a browser
//  tab cannot.
//
//  ── The six arms ────────────────────────────────────────────────────────────
//    RunQuery    read: evaluate a declarative pipeline over a source and land
//                the result in the session's query slot. Reads only.
//    ApplyOps    the ONLY mutation of domain state — a `TreeOp` sequence
//                through the apply engine. Nothing else in this file, and
//                nothing in the shared interpreter, edits the domain tree.
//    HostCall    the named, registered, policy-gated escape to computation the
//                total algebra cannot express (D2). The one arm that needs a
//                performer as well as a permission.
//    EmitPatch   ops shipped to a connected client WITHOUT touching domain
//                state — a transport act, kept distinct from ApplyOps so
//                "what the client sees" and "what is durable" can never be
//                confused for one another.
//    Notify      an out-of-band host-channel message. Not the bounded
//                interpreter's `Action.Notify`, which stays a documented no-op
//                at every placement; this one is a handler's own declaration.
//    Report      a FINDING the program reports into its own trace (Phase 2195,
//                D45): a code, a severity and a message in the host's own
//                vocabulary. Not an act — nothing is delivered, nothing is
//                staged, nothing is undone — so a host derives the
//                invocation's outcome from the trace rather than from a record
//                it keeps beside the program.
//
//  The case names are the F# spelling of that vocabulary. They are NOT a wire
//  commitment — this placement has no wire form yet, and inventing one here
//  would be the expensive kind of premature decision.
//
//  ── What a denial may say ───────────────────────────────────────────────────
//  A denial carries the CAPABILITY, never the payload: a refused RunQuery must
//  not log the pipeline it wanted to run, and a refused Notify must not log the
//  message. That is the browser placement's rule, and it applies unchanged.
//
//  A capability name is safe to record here for a reason worth stating: a
//  handler's stages are registered by the HOST, so a host-function name is the
//  host's own vocabulary rather than anything a generated tree supplied. The one
//  string in this subsystem that DOES come off the wire — the endpoint a tree's
//  `Action.Call` names — is never echoed anywhere. See `ServerDiagnostic`.
// ============================================================================

/// A finding a program reports (Phase 2195, D45): the host's own tokens, carried
/// and never interpreted. `Code` and `Severity` are the HOST's vocabulary — a
/// host declares which it has as an allow-list on the `Report` capability's
/// `code` and `severity` arguments in its installed policy gate, so a program
/// cannot report one the host does not have, and the host types the tokens with
/// its own decoder when it reads the trace. Program fixes no code and no severity.
/// `Message` is the finding's text, which is payload: it is what the program
/// says, and like a notification's payload it never reaches a refusal.
type Finding =
    { Code: string
      Severity: string
      Message: string }

module Finding =

    /// The argument a finding's code is allow-listed under, and the member that
    /// carries it on the wire and in the journal.
    [<Literal>]
    let CodeMember = "code"

    /// The argument a finding's severity is allow-listed under, and its member.
    [<Literal>]
    let SeverityMember = "severity"

    /// The member a finding's message is carried under.
    [<Literal>]
    let MessageMember = "message"

    /// The finding's members, in canonical (ordinal) order — the body the wire
    /// form and the journal record share.
    let members (finding: Finding) : (string * Fuaran.Core.JVal) list =
        [ CodeMember, Fuaran.Core.JStr finding.Code
          MessageMember, Fuaran.Core.JStr finding.Message
          SeverityMember, Fuaran.Core.JStr finding.Severity ]

    /// The finding as the durable tier journals it: its three members.
    let encode (finding: Finding) : Fuaran.Core.JVal = Fuaran.Core.JObj(members finding)

    /// The tier's refusal of a served record that is not a finding — the
    /// journal holds, at a report's ordinal, something a report did not write.
    [<Literal>]
    let Malformed = "the journal's recorded finding is not a finding"

    /// The finding a journal record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<Finding, string> =
        match recorded with
        | Fuaran.Core.JObj [ c, Fuaran.Core.JStr code; m, Fuaran.Core.JStr message; s, Fuaran.Core.JStr severity ] when
            c = CodeMember && m = MessageMember && s = SeverityMember
            ->
            Ok
                { Code = code
                  Severity = severity
                  Message = message }
        | _ -> Error Malformed

    /// The finding's journal SUBJECT: the content address of its canonical
    /// form, on `Durable.opSubject`'s terms — log-safe (a digest, never the
    /// message), and moved by any change to the finding, so a resume that
    /// would report something else at a report's ordinal is the divergence
    /// the durable tier refuses rather than a record served for another
    /// finding.
    let subject (finding: Finding) : string =
        Fuaran.Program.Bounded.ProgramWire.ContentAddressPrefix
        + Fuaran.Core.Hash.sha256Hex (Fuaran.Program.Bounded.ProgramWire.render (encode finding))

/// How a plan RECORDS a finding it reached (Phase 2195, D45): handed the
/// finding, it answers the finding the run's trace should carry. Outside a
/// durable run that is the finding itself (`FindingRecorder.live`); the durable
/// interpreter replaces it with one that journals the finding at its ordinal
/// and serves the record on resume — the shape `ExtentReader` and
/// `EntryReader` already have, for the same reason: the report is the
/// program's, the record is Program's.
type FindingRecorder = Finding -> Result<Finding, string>

module FindingRecorder =

    /// The recorder outside a durable run: the finding, as reported.
    let live: FindingRecorder = Ok

    /// The capability a finding is gated, constrained and journaled under —
    /// the arm's own name, as every arm but a host call's is.
    [<Literal>]
    let Capability = "Report"

/// The closed vocabulary of effects the server placement's interpreter can emit.
/// Extensibility is a host act (`HostCall` + a registered performer), never a
/// widening of this DU — D3.
[<RequireQualifiedAccess>]
type ServerEffect<'Op> =
    /// Evaluate `pipeline` over `source` and land the resulting table in the
    /// session's query slot `name`. A read: it touches no domain state.
    | RunQuery of name: string * source: Fuaran.Core.DataSource * pipeline: Fuaran.Compute.Transform list
    /// Apply a `TreeOp` sequence to the domain tree through the apply engine.
    /// **The only domain-state mutation in the whole placement.**
    | ApplyOps of ops: 'Op list
    /// Call a named host performer with declarative arguments, optionally
    /// landing its result in the session's state slot `into`. The escape hatch
    /// the total algebra needs (D2), held behind registration and policy.
    | HostCall of fn: string * args: Fuaran.Core.JVal * into: string option
    /// Ship ops to the connected client without touching domain state.
    | EmitPatch of ops: 'Op list
    /// Send a host-channel message. The host performs the delivery; this
    /// placement records that the handler asked for it.
    | Notify of channel: string * payload: Fuaran.Core.JVal
    /// Report a finding into the handler's trace (Phase 2195, D45). A report,
    /// not an act: recorded in program order while planning, journaled at its
    /// ordinal by the durable interpreter, never staged, and with no inverse
    /// for an undo to run.
    | Report of finding: Finding

module ServerEffect =

    /// The effect's discriminator — log-safe, and the coarse unit a gate can
    /// reason about ("this session may read, but may not mutate").
    let kind (effect: ServerEffect<'Op>) : string =
        match effect with
        | ServerEffect.RunQuery _ -> "RunQuery"
        | ServerEffect.ApplyOps _ -> "ApplyOps"
        | ServerEffect.HostCall _ -> "HostCall"
        | ServerEffect.EmitPatch _ -> "EmitPatch"
        | ServerEffect.Notify _ -> "Notify"
        | ServerEffect.Report _ -> FindingRecorder.Capability

    /// The whole closed vocabulary, for host introspection — a host wiring a
    /// gate should be able to enumerate what it is deciding about rather than
    /// discovering the arms one refusal at a time.
    let kinds: string list =
        [ "RunQuery"
          "ApplyOps"
          "HostCall"
          "EmitPatch"
          "Notify"
          FindingRecorder.Capability ]

    /// The capability a gate is asked about. For five arms that is the
    /// discriminator; a `HostCall` is namespaced by its function name
    /// (`host:<fn>`), because "may this session call host functions at all" and
    /// "may it call THIS one" are different questions and a gate that could only
    /// ask the first would be useless the moment a host registered two.
    ///
    /// The `host:` prefix keeps the two namespaces disjoint, so a host function
    /// named `ApplyOps` can never be permitted by a rule about the built-in arm.
    let capability (effect: ServerEffect<'Op>) : string =
        match effect with
        | ServerEffect.HostCall(fn, _, _) -> "host:" + fn
        | other -> kind other

/// Why an effect did not run. Both arms carry the CAPABILITY only — never the
/// pipeline, the ops, the arguments or the message. One says "this host does not
/// offer that capability"; the other says "this host has it and refused this use
/// of it", and collapsing them would lose the more useful fact.
[<RequireQualifiedAccess>]
type ServerEffectDenial =
    /// A `HostCall` named a function no performer is registered under. The
    /// capability is absent from this host, so the handler's reach never
    /// extended to it.
    | Unregistered of capability: string
    /// The policy gate refused this capability.
    | GateRefused of capability: string

module ServerEffectDenial =
    /// Human-readable, log-safe description.
    let describe (denial: ServerEffectDenial) : string =
        match denial with
        | ServerEffectDenial.Unregistered capability ->
            sprintf "effect '%s' was not performed: no performer is registered for it on this host" capability
        | ServerEffectDenial.GateRefused capability ->
            sprintf "effect '%s' was not performed: the policy gate refused it" capability

/// A host-declared post-condition on a performer's RESULT — SCIO*'s `import`
/// wrapper in this estate's shape (Phase 1759). A performer is unverified code;
/// what the handler can do about that is check what it ANSWERS before the
/// answer re-enters the interpreter's state, and that check is this: a name,
/// which is the host's own vocabulary and so safe to surface, and the
/// predicate. `ServerEffectRegistry.registerChecked` composes it with a
/// performer at registration, so the handler's perform phase never sees a
/// result the contract rejected — it sees a refusal, and rolls back.
///
/// `proofs/EffectGate.fst` (`contract`, `check_return`) models this record and
/// the wrapper and proves `return_contract`: every result that reaches the
/// store honours its contract, and a rejected one is a typed `PerformFailed`
/// naming the capability and the contract's NAME, never the value.
type ReturnContract =
    {
        /// What the host calls this contract — the one thing a refusal says.
        Name: string
        /// Whether a result satisfies it.
        Holds: Fuaran.Core.JVal -> bool
    }

module ReturnContract =

    /// The refusal's text, on the terms a denial keeps: the NAME and never the
    /// value. A result the contract rejected is not echoed anywhere.
    let describe (contract: ReturnContract) : string = "return-contract:" + contract.Name

    /// The wrapper: a result the contract rejects becomes the host's own
    /// refusal, carrying the contract's name; a raw refusal passes through
    /// unchanged. `EffectGate.check_return` is this, clause for clause.
    let check
        (contract: ReturnContract)
        (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>)
        : Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string> =
        fun args ->
            match performer args with
            | Error reason -> Error reason
            | Ok result ->
                if contract.Holds result then
                    Ok result
                else
                    Error(describe contract)

// ============================================================================
//  The query evaluator seam (Phase 1905, DECISIONS.md D34).
//
//  `RunQuery` carries a source and a pipeline. Until this seam the handler
//  resolved the source BY NAME into a whole table and folded the pipeline in
//  memory, so a host that could answer the pipeline more cheaply — from a
//  database, a file with predicate pushdown, a remote service — had nothing to
//  work with. A registered evaluator receives the source, the pipeline and the
//  bound environment (the host's named-source resolver) TOGETHER and answers a
//  table.
//
//  Nothing in the seam says what the host does with them; that is what keeps
//  this domain general. What it does say:
//    * ABSENT is the in-memory fold, byte for byte — the default and the
//      reference (`QueryEvaluator.inMemory`).
//    * The gate and the argument policy decide before any evaluator is asked.
//    * The answer's schema is checked against the statically derived one when
//      the placement knows the host's source schemas
//      (`ServerEffectRegistry.checkingQueries`); a disagreement is a halt that
//      names both.
//    * A host that declares its evaluator a PURE READ keeps `RunQuery`
//      unstaged and idempotent. One that cannot say so is STAGED like a
//      `HostCall` (D8): asked only after the plan completed, journaled by the
//      durable interpreter, and one-way for undo. Staged is the default.
//    * `QueryEvaluatorLaws.certify` is what a host runs to hold its evaluator
//      to the fold, on the fixtures it declares.
// ============================================================================

/// Why a query produced no table.
[<RequireQualifiedAccess>]
type QueryFault =
    /// The evaluator's refusal in the in-memory fold's own vocabulary. The halt
    /// reports its DISCRIMINATOR only — see `ServerDiagnostic.Failed`.
    | Eval of Fuaran.Compute.EvalError
    /// A host evaluator's own failure. The text is the HOST's, so, as a host
    /// performer's reason is, it is safe to surface verbatim.
    | Host of reason: string
    /// The host answered a table the statically derived schema refutes. Both
    /// renderings name only columns and types — the host's declared vocabulary
    /// and the host's own answer — never a row.
    | SchemaMismatch of expected: string * answered: string

/// Whether answering a query reaches outside. A host DECLARES this; it is not
/// inferred, because nothing here can see what an evaluator does.
[<RequireQualifiedAccess>]
type QueryPosture =
    /// Answering reads and changes nothing, so repeating it is free. The query
    /// stays unstaged and `Idempotent`, exactly as the in-memory fold is.
    | PureRead
    /// The host cannot say the evaluator is a pure read. The query is staged
    /// like a `HostCall` (D8). The default for a registered evaluator.
    | Reaching

/// A host's query evaluator: the source, the pipeline and the bound
/// environment (the named-source resolver the in-memory fold would use)
/// together, answered as a table.
///
/// Synchronous, as every host seam of this placement is (`HostFunctions`, the
/// op performer, the named-source resolver): the handler is a two-phase fold
/// that decides before it performs, and it has no point at which a pending
/// answer could be awaited (D34).
type QueryEvaluator =
    { Evaluate:
        Fuaran.Core.DataSource
            -> Fuaran.Compute.Transform list
            -> (string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
            -> Result<Fuaran.Core.Table, QueryFault>
      Posture: QueryPosture }

module QueryFault =

    /// The halt-reason prefix of a schema disagreement.
    [<Literal>]
    let SchemaMismatchCode = "query-schema-mismatch"

    /// The halt reason a fault becomes. An `Eval` fault reads exactly as the
    /// in-memory fold's halt always has.
    let describe (fault: QueryFault) : string =
        match fault with
        // The error's discriminator, deliberately not the full error (see
        // `ServerDiagnostic.Failed`): the evaluator package's own spelling.
        | QueryFault.Eval error -> Fuaran.Compute.EvalError.kind error
        | QueryFault.Host reason -> reason
        | QueryFault.SchemaMismatch(expected, answered) ->
            sprintf "%s: expected %s, answered %s" SchemaMismatchCode expected answered

module QueryEvaluator =

    /// The in-memory fold: resolve the source through the environment, then
    /// fold the pipeline. The REFERENCE every host evaluator is held to.
    let fold
        (source: Fuaran.Core.DataSource)
        (pipeline: Fuaran.Compute.Transform list)
        (resolve: string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError>)
        : Result<Fuaran.Core.Table, QueryFault> =
        Fuaran.Compute.DataFrame.evalSource resolve source
        |> Result.bind (Fuaran.Compute.DataFrame.evalPipelineWith resolve pipeline)
        |> Result.mapError QueryFault.Eval

    /// The fold as an evaluator: a pure read. What an absent evaluator means.
    let inMemory: QueryEvaluator =
        { Evaluate = fold
          Posture = QueryPosture.PureRead }

    /// A host evaluator that cannot say it is a pure read: staged like a
    /// `HostCall`. The constructor to reach for when in doubt.
    let reaching evaluate : QueryEvaluator =
        { Evaluate = evaluate
          Posture = QueryPosture.Reaching }

    /// A host evaluator the host DECLARES a pure read: unstaged and idempotent.
    /// The declaration is the host's and is not checked — see D34.
    let pureRead evaluate : QueryEvaluator =
        { Evaluate = evaluate
          Posture = QueryPosture.PureRead }

    /// Whether a query answered by this evaluator is staged (D8).
    let isStaged (evaluator: QueryEvaluator) : bool =
        evaluator.Posture = QueryPosture.Reaching

    /// The posture a registry's evaluator member declares — the ONE input the
    /// static postures (`HandlerWire.replayReasons`, `Undo.postureOf`) take
    /// from the host rather than from the declared form (Phase 2187, D44).
    /// Absent is the in-memory fold, which `inMemory` declares a pure read, so
    /// a host with no evaluator publishes exactly what it published before the
    /// seam. Read off the same member the handler's own staging decision reads
    /// (`isStaged`), so the projection and the run cannot consult two facts.
    let postureOf (evaluator: QueryEvaluator option) : QueryPosture =
        (evaluator |> Option.defaultValue inMemory).Posture

    let private renderType (ty: Fuaran.Core.ColumnType) : string = Fuaran.Core.ColumnType.tag ty

    /// A statically derived schema, rendered: `[a:int, b]` for a closed set (a
    /// column with an undecidable type has no tag), `[a:int, …]` for an open one.
    let renderKnowledge (knowledge: Fuaran.Compute.SchemaKnowledge) : string =
        let columns =
            Fuaran.Compute.SchemaWalk.columns knowledge
            |> List.map (fun column ->
                match column.Type with
                | Some ty -> column.Name + ":" + renderType ty
                | None -> column.Name)

        match knowledge with
        | Fuaran.Compute.SchemaKnowledge.Closed _ -> "[" + String.concat ", " columns + "]"
        | Fuaran.Compute.SchemaKnowledge.AtLeast _ -> "[" + String.concat ", " (columns @ [ "…" ]) + "]"

    /// An answered table's schema, rendered on `renderKnowledge`'s terms.
    let renderSchema (schema: Fuaran.Core.Schema) : string =
        "["
        + (schema
           |> List.map (fun f -> f.Name + ":" + renderType f.Type)
           |> String.concat ", ")
        + "]"

    /// Whether an answered schema agrees with the statically derived one.
    ///
    /// A column the derivation names must be answered, with the derived type
    /// where the derivation states one; a CLOSED derivation also admits no
    /// column it does not name. Column ORDER is not compared: a reader addresses
    /// a column by name, so order is not part of the shape the seam promises.
    let conforms (expected: Fuaran.Compute.SchemaKnowledge) (answered: Fuaran.Core.Schema) : bool =
        let present (column: Fuaran.Compute.ColumnKnowledge) =
            answered
            |> List.exists (fun f ->
                f.Name = column.Name
                && (match column.Type with
                    | Some derived -> derived = f.Type
                    | None -> true))

        let named = Fuaran.Compute.SchemaWalk.columns expected
        let allPresent = named |> List.forall present

        match expected with
        | Fuaran.Compute.SchemaKnowledge.Closed _ ->
            allPresent
            && answered
               |> List.forall (fun f -> named |> List.exists (fun column -> column.Name = f.Name))
        | Fuaran.Compute.SchemaKnowledge.AtLeast _ -> allPresent

    /// The evaluator with the static query-schema check composed onto its
    /// answer: the schema the evaluator package's walk derives from `schemas`,
    /// the source and the pipeline (`SourceSchemas.outputOf`) is what the answer
    /// is held to, and a disagreement is a `SchemaMismatch` naming both. The
    /// posture is unchanged.
    ///
    /// The walk here is the package's general form, `SchemaWalk.ofPipelineFrom`,
    /// which reads the pipeline with its functions EXPANDED, as the evaluator
    /// runs it, so the types it states are the ones an answer carries. The
    /// pre-execution check (`QuerySchema.checkQuery`) folds
    /// `SchemaWalk.ofTransform` over the pipeline AS WRITTEN instead, because
    /// its findings name a step by its position in the declared pipeline. The
    /// two agree on every column NAME, which is all that check reads; they can
    /// differ on a TYPE (a `Derive` over a function call is typed only once
    /// expanded), and only this check reads types.
    let checkedAgainst (schemas: Fuaran.Program.Bounded.SourceSchemas) (evaluator: QueryEvaluator) : QueryEvaluator =
        { evaluator with
            Evaluate =
                fun source pipeline resolve ->
                    evaluator.Evaluate source pipeline resolve
                    |> Result.bind (fun table ->
                        let expected = Fuaran.Program.Bounded.SourceSchemas.outputOf schemas source pipeline

                        if conforms expected table.Schema then
                            Ok table
                        else
                            Error(QueryFault.SchemaMismatch(renderKnowledge expected, renderSchema table.Schema))) }

    /// The refusal a journaled answer that no longer decodes as a table meets.
    [<Literal>]
    let AnswerUndecodable = "query-answer-undecodable"

    /// An answer as the value a performer returns: the table as an embedded
    /// source in the column codec's canonical form, or the fault's halt reason.
    let encodeAnswer (answer: Result<Fuaran.Core.Table, QueryFault>) : Result<Fuaran.Core.JVal, string> =
        answer
        |> Result.map (fun table -> Fuaran.Core.ColumnCodec.encodeJson (Fuaran.Core.DataSource.Embedded table))
        |> Result.mapError QueryFault.describe

    /// `encodeAnswer` reversed. A reason comes back as a `Host` fault, whose
    /// halt reason is the same text.
    let decodeAnswer (answer: Result<Fuaran.Core.JVal, string>) : Result<Fuaran.Core.Table, QueryFault> =
        match answer with
        | Error reason -> Error(QueryFault.Host reason)
        | Ok value ->
            match Fuaran.Core.ColumnCodec.decodeJson value with
            | Ok(Fuaran.Core.DataSource.Embedded table) -> Ok table
            | Ok _
            | Error _ -> Error(QueryFault.Host AnswerUndecodable)

    /// A STAGED evaluator's answers routed through a performer wrapper — the
    /// durable interpreter's journal, which records a performer's value. A pure
    /// read is returned unchanged: it is not staged, so there is nothing for a
    /// journal to record.
    let through
        (perform: (Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>)
        (evaluator: QueryEvaluator)
        : QueryEvaluator =
        match evaluator.Posture with
        | QueryPosture.PureRead -> evaluator
        | QueryPosture.Reaching ->
            { evaluator with
                Evaluate =
                    fun source pipeline resolve ->
                        perform (fun _ -> encodeAnswer (evaluator.Evaluate source pipeline resolve))
                        |> decodeAnswer }

/// One fixture a host certifies its evaluator on: a source, a pipeline, and
/// the bound environment — the named tables both evaluators resolve against.
type QueryFixture =
    { Name: string
      Source: Fuaran.Core.DataSource
      Pipeline: Fuaran.Compute.Transform list
      Sources: Map<string, Fuaran.Core.Table> }

/// A fixture on which a host evaluator did not answer what the fold answered.
type QueryLawFinding =
    {
        Fixture: string
        /// The fold's answer, rendered: `table <canonical column-codec form>`
        /// or `fault <halt reason>`.
        Reference: string
        /// The host evaluator's answer, rendered the same way.
        Answered: string
    }

/// The law family a host runs to certify its own evaluator: on every fixture
/// it declares, the evaluator answers exactly what the in-memory fold answers —
/// the same table, byte for byte in the column codec's canonical form (rows in
/// the fold's order, since a reader may depend on it), or a fault with the same
/// halt reason. The fold itself passes trivially.
module QueryEvaluatorLaws =

    /// The bound environment a fixture declares, as the resolver the fold uses.
    let resolverOf
        (sources: Map<string, Fuaran.Core.Table>)
        : string -> Result<Fuaran.Core.Table, Fuaran.Compute.EvalError> =
        fun name ->
            match Map.tryFind name sources with
            | Some table -> Ok table
            | None -> Error(Fuaran.Compute.UnresolvedSource name)

    let private render (answer: Result<Fuaran.Core.Table, QueryFault>) : string =
        match answer with
        | Ok table ->
            "table "
            + Fuaran.Core.ColumnCodec.encode (Fuaran.Core.DataSource.Embedded table)
        | Error fault -> "fault " + QueryFault.describe fault

    /// The finding for one fixture, or `None` where the evaluator agrees.
    let check (evaluator: QueryEvaluator) (fixture: QueryFixture) : QueryLawFinding option =
        let resolve = resolverOf fixture.Sources
        let reference = render (QueryEvaluator.fold fixture.Source fixture.Pipeline resolve)
        let answered = render (evaluator.Evaluate fixture.Source fixture.Pipeline resolve)

        if reference = answered then
            None
        else
            Some
                { Fixture = fixture.Name
                  Reference = reference
                  Answered = answered }

    /// Every fixture the evaluator disagrees with the fold on, in fixture
    /// order. Empty is certified.
    let certify (evaluator: QueryEvaluator) (fixtures: QueryFixture list) : QueryLawFinding list =
        fixtures |> List.choose (check evaluator)

/// Extracted, domain-independent invocation view of one `ServerEffect<'Op>`
/// handed to Core's context+grant policy-gate seam (`PolicyGate<ServerGateContext, string, ServerEffectInvocation>`,
/// `fuaran-core#638`; Phase 3080, DECISIONS.md D108), and shared by
/// `ServerDemanded`, `HandlerWire.outline`, and `Durable`.
type ServerEffectInvocation =
    {
        /// The capability name (`"RunQuery"`, `"ApplyOps"`, `"host:<fn>"`, …).
        Capability: string
        /// For `HostCall`, the call's argument `JVal` (with whole-integer
        /// `JFloat` values in `[-2^63, 2^63)` normalized to canonical decimal
        /// `JStr` so downstream integer bounds see exact 64-bit decimal text
        /// while uncheckable JSON shapes remain untouched); `JObj []` for
        /// pair-extracted effects.
        Arguments: Fuaran.Core.JVal
        /// `true` when `Arguments` came from a `HostCall` JSON object; `false`
        /// when the effect's arguments are pre-extracted text `Pairs`.
        IsHostObject: bool
        /// Extracted `(argument, value)` reach pairs in effect order.
        Pairs: (string * string) list
        /// Canonical UTF-8 payload size in bytes (`0` for `RunQuery`).
        PayloadBytes: int
    }

module ServerEffectInvocation =

    /// Argument name under which a query's by-reference sources are extracted.
    [<Literal>]
    let SourceArgument = "source"

    /// Argument name under which a notification's channel is extracted.
    [<Literal>]
    let ChannelArgument = "channel"

    /// Reserved argument name under which an op's log-safe destination label is extracted.
    [<Literal>]
    let DestinationArgument = "destination"

    let private wholeInt64Text (number: float) : string option =
        if
            not (System.Double.IsNaN number)
            && not (System.Double.IsInfinity number)
            && number >= -9223372036854775808.0
            && number < 9223372036854775808.0
            && System.Math.Floor number = number
        then
            Some(string (int64 number))
        else
            None

    let private readScalar (value: Fuaran.Core.JVal) : string option =
        match value with
        | Fuaran.Core.JStr text -> Some text
        | Fuaran.Core.JInt number -> Some(string number)
        | Fuaran.Core.JFloat number -> wholeInt64Text number
        | Fuaran.Core.JBool _
        | Fuaran.Core.JArr _
        | Fuaran.Core.JObj _ -> None

    /// Normalize top-level whole-integer `JFloat` values in `[-2^63, 2^63)` on a
    /// `HostCall` argument object to canonical decimal `JStr` while preserving
    /// every uncheckable JSON shape (`JBool`, `JArr`, `JObj`, fractional or
    /// out-of-range `JFloat`) verbatim for fail-closed policy refusal.
    let normalizeHostArguments (arguments: Fuaran.Core.JVal) : Fuaran.Core.JVal =
        match arguments with
        | Fuaran.Core.JObj members ->
            members
            |> List.map (fun (key, value) ->
                match value with
                | Fuaran.Core.JFloat number ->
                    match wholeInt64Text number with
                    | Some text -> key, Fuaran.Core.JStr text
                    | None -> key, value
                | _ -> key, value)
            |> Fuaran.Core.JObj
        | other -> other

    /// What one op reaches, as `(argument, value)` pairs: its declared
    /// arguments plus its destination label where it names one, across the op
    /// itself and every op beneath it in its view.
    let reachOfOp (ops: Fuaran.Program.Bounded.StateWitness<'Node, 'Op>) (op: 'Op) : (string * string) list =
        let ofOne (op: 'Op) =
            let reach = ops.Reach op

            match reach.Destination with
            | None -> reach.Arguments
            | Some destination -> reach.Arguments @ [ DestinationArgument, destination ]

        op :: Fuaran.Program.Bounded.OpView.beneath ops.View ops.Substitute op
        |> List.collect ofOne

    /// The by-reference source names a data source reads.
    let internal refsOfSource (source: Fuaran.Core.DataSource) : string list =
        match source with
        | Fuaran.Core.Embedded _ -> []
        | Fuaran.Core.Ref name -> [ name ]

    /// The by-reference source names one pipeline stage reads besides the table
    /// it is handed (`Transform.sourcesOf`).
    let internal refsOfTransform (transform: Fuaran.Compute.Transform) : string list =
        Fuaran.Compute.Transform.sourcesOf transform |> List.collect refsOfSource

    /// The effect's named readable arguments, as `(argument, value)` pairs.
    let arguments
        (ops: Fuaran.Program.Bounded.StateWitness<'Node, 'Op>)
        (effect: ServerEffect<'Op>)
        : (string * string) list =
        match effect with
        | ServerEffect.HostCall(_, args, _) ->
            match args with
            | Fuaran.Core.JObj members ->
                members
                |> List.choose (fun (key, value) -> readScalar value |> Option.map (fun text -> key, text))
            | _ -> []
        | ServerEffect.Notify(channel, _) -> [ ChannelArgument, channel ]
        | ServerEffect.Report finding -> [ Finding.CodeMember, finding.Code; Finding.SeverityMember, finding.Severity ]
        | ServerEffect.RunQuery(_, source, pipeline) ->
            (refsOfSource source @ (pipeline |> List.collect refsOfTransform))
            |> List.map (fun name -> SourceArgument, name)
        | ServerEffect.ApplyOps opList
        | ServerEffect.EmitPatch opList -> opList |> List.collect (reachOfOp ops)

    /// The size of the effect's declarative payload, in bytes of its canonical encoding.
    let payloadBytes (ops: Fuaran.Program.Bounded.StateWitness<'Node, 'Op>) (effect: ServerEffect<'Op>) : int =
        let sizeOf (value: Fuaran.Core.JVal) =
            System.Text.Encoding.UTF8.GetByteCount(Fuaran.Program.Bounded.ProgramWire.render value)

        match effect with
        | ServerEffect.HostCall(_, args, _) -> sizeOf args
        | ServerEffect.Notify(_, payload) -> sizeOf payload
        | ServerEffect.Report finding -> sizeOf (Fuaran.Core.JStr finding.Message)
        | ServerEffect.ApplyOps opList
        | ServerEffect.EmitPatch opList ->
            opList
            |> List.sumBy (fun op -> System.Text.Encoding.UTF8.GetByteCount(ops.Stream.Encode op))
        | ServerEffect.RunQuery _ -> 0

    /// Extract the policy-gate invocation view of one `ServerEffect<'Op>`.
    let ofEffect
        (ops: Fuaran.Program.Bounded.StateWitness<'Node, 'Op>)
        (effect: ServerEffect<'Op>)
        : ServerEffectInvocation =
        let capability = ServerEffect.capability effect
        let pairs = arguments ops effect
        let bytes = payloadBytes ops effect

        match effect with
        | ServerEffect.HostCall(_, args, _) ->
            { Capability = capability
              Arguments = normalizeHostArguments args
              IsHostObject = true
              Pairs = pairs
              PayloadBytes = bytes }
        | _ ->
            { Capability = capability
              Arguments = Fuaran.Core.JObj []
              IsHostObject = false
              Pairs = pairs
              PayloadBytes = bytes }

    /// Injective canonical JSON identity of one `ServerEffectInvocation` for
    /// Core's `Grant` binding (`fuaran-core#638`): two invocations with one
    /// preimage carry the exact same capability, argument structure, reach
    /// pairs, and payload byte count.
    let preimage (capability: string) (inv: ServerEffectInvocation) : string =
        let encodeArgValue (v: Fuaran.Core.JVal) : Fuaran.Core.JVal =
            let rec sanitize (node: Fuaran.Core.JVal) =
                match node with
                | Fuaran.Core.JFloat f when System.Double.IsNaN f ->
                    Fuaran.Core.JObj [ "$nonFinite", Fuaran.Core.JStr "NaN" ]
                | Fuaran.Core.JFloat f when System.Double.IsPositiveInfinity f ->
                    Fuaran.Core.JObj [ "$nonFinite", Fuaran.Core.JStr "+Infinity" ]
                | Fuaran.Core.JFloat f when System.Double.IsNegativeInfinity f ->
                    Fuaran.Core.JObj [ "$nonFinite", Fuaran.Core.JStr "-Infinity" ]
                | Fuaran.Core.JArr xs -> Fuaran.Core.JArr(xs |> List.map sanitize)
                | Fuaran.Core.JObj fields -> Fuaran.Core.JObj(fields |> List.map (fun (k, x) -> k, sanitize x))
                | other -> other

            sanitize v

        let encodedPairs =
            inv.Pairs
            |> List.map (fun (a, v) -> Fuaran.Core.JObj [ "argument", Fuaran.Core.JStr a; "value", Fuaran.Core.JStr v ])
            |> Fuaran.Core.JArr

        Fuaran.Core.Canonical.write
            Fuaran.Core.Rendering.CrossHost
            (Fuaran.Core.JObj
                [ "arguments", encodeArgValue inv.Arguments
                  "capability", Fuaran.Core.JStr capability
                  "isHostObject", Fuaran.Core.JBool inv.IsHostObject
                  "pairs", encodedPairs
                  "payloadBytes", Fuaran.Core.JInt inv.PayloadBytes ])

/// Decision context passed into Core's `PolicyGate<ServerGateContext, string, ServerEffectInvocation>`
/// (`fuaran-core#638`). Carries optional host-supplied entity references, clock
/// instant, and opaque metadata without coupling this package to any policy vocabulary.
type ServerGateContext =
    { Principal: (string * string) option
      Resource: (string * string) option
      ProgramAuthor: (string * string) option
      Clock: int64 option
      Metadata: Map<string, Fuaran.Core.JVal> }

module ServerGateContext =

    /// Default empty decision context.
    let empty: ServerGateContext =
        { Principal = None
          Resource = None
          ProgramAuthor = None
          Clock = None
          Metadata = Map.empty }

/// What a host-installed stateful gate transition answers for one admitted
/// capability invocation:
///   - `NoState`: no per-capability clock/counter state applies (neither clock
///     nor reserved store is consulted or journaled);
///   - `PreClockError`: a declaration or argument defect caught before
///     consulting the clock or journaling a limit record;
///   - `NeedsClockAndState`: `validate` checks any persisted `JVal` state under
///     the host-reserved prefix before journaling, and `step now current`
///     computes the updated opaque `JVal` state or a log-safe refusal token.
[<RequireQualifiedAccess>]
type ServerGateStateCheck =
    | NoState
    | PreClockError of reason: string
    | NeedsClockAndState of
        validate: (Fuaran.Core.JVal option -> Result<unit, string>) *
        step: (int64 -> Fuaran.Core.JVal option -> Result<Fuaran.Core.JVal, string>)

/// Placement port executing a `NeedsClockAndState` transition: defaults on
/// `ServerEffectRegistry.denyAll` to refusing `"limit-unjudgeable:no-clock"`;
/// replaced by `Durable.run` with once-per-invocation journaled `ReadClock`,
/// per-decision journaled `Limit`, and `ReservedPrefix + "limit/" + capability`
/// persistence across runs.
type ServerGateStatePort =
    string
        -> (Fuaran.Core.JVal option -> Result<unit, string>)
        -> (int64 -> Fuaran.Core.JVal option -> Result<Fuaran.Core.JVal, string>)
        -> Result<unit, string>

module ServerGateStatePort =

    /// Default port for placements without a clock: refuses every stateful
    /// windowed transition fail-closed.
    let unjudgeable: ServerGateStatePort =
        fun _ _ _ -> Error "limit-unjudgeable:no-clock"

    /// Reserved binding-store key holding a capability's opaque gate state.
    let storeKey (reservedPrefix: string) (capability: string) : string = reservedPrefix + "limit/" + capability

/// A closed, default-deny registry of the server placement's effect
/// permissions, backed by Core's context+grant policy-gate seam (`fuaran-core#638`),
/// plus the performers for `HostCall`.
type ServerEffectRegistry =
    {
        /// Performers for `HostCall`, by function name.
        HostFunctions: Map<string, Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>>
        /// Capability-level permission predicate (`EffectGate.fst`'s `Π`),
        /// consulted first before inspecting arguments or looking up performers.
        Gate: string -> bool
        /// Decision context passed to every installed Core `PolicyGate`.
        Context: ServerGateContext
        /// Single-use Core `Grant`s presented for this run (`fuaran-core#638`).
        Grants: Fuaran.Core.Grant list
        /// Installed Core `PolicyGate`s evaluated through Core's `Seam` and
        /// combined under monotone three-way `PolicyDecision.join`
        /// (`Allow < NeedsApproval < Deny`).
        PolicyGates: Fuaran.Core.PolicyGate<ServerGateContext, string, ServerEffectInvocation> list
        /// Optional host-installed pure stateful gate check (such as
        /// `Fuaran.Policy`'s fixed-window / dwell counter evaluator), run only
        /// after all `PolicyGates` admit (`Allow`).
        StateCheck: string -> ServerEffectInvocation -> ServerGateStateCheck
        /// Placement port executing `NeedsClockAndState` transitions.
        StatePort: ServerGateStatePort
        /// Opaque canonical JSON policy documents attached by value for
        /// `ServerDemanded` and `SignedEnvelope` (`Demanded.Version = 17`).
        Policies: Fuaran.Core.JVal list
        /// Denial sink fired for every capability-level or unregistered denial.
        OnDenied: ServerEffectDenial -> unit
        /// Optional host query evaluator (Phase 1905, D34).
        QueryEvaluator: QueryEvaluator option
        /// Placement extent reader for store-bound `Each` (Phase 1991, D36).
        ReadExtent: Fuaran.Program.Bounded.ExtentReader
        /// Placement finding recorder for `Report` (Phase 2195, D45).
        RecordFinding: FindingRecorder
        /// Worst-case declared quantities spent by one performance of each capability (Phase 2438, D58).
        Quantities: Map<string, Fuaran.Program.Bounded.QuantityDeclaration list>
    }

module ServerEffectRegistry =

    /// The empty registry: no host functions, capability gate refuses everything,
    /// no policy gates or policy documents attached, stateful transitions
    /// unjudgeable (`no-clock`), denials dropped.
    let denyAll: ServerEffectRegistry =
        { HostFunctions = Map.empty
          Gate = fun _ -> false
          Context = ServerGateContext.empty
          Grants = []
          PolicyGates = []
          StateCheck = fun _ _ -> ServerGateStateCheck.NoState
          StatePort = ServerGateStatePort.unjudgeable
          Policies = []
          OnDenied = ignore
          QueryEvaluator = None
          ReadExtent = Fuaran.Program.Bounded.ExtentReader.live
          RecordFinding = FindingRecorder.live
          Quantities = Map.empty }

    /// Register a `HostCall` performer under a function name. Registering does
    /// NOT permit: the gate still decides, and it is asked about `host:<fn>`.
    let register
        (fn: string)
        (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        { registry with
            HostFunctions = Map.add fn performer registry.HostFunctions }

    /// Register a `HostCall` performer under a function name WITH a return contract.
    let registerChecked
        (fn: string)
        (contract: ReturnContract)
        (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        register fn (ReturnContract.check contract performer) registry

    /// Replace the capability-level boolean gate.
    let withGate (gate: string -> bool) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with Gate = gate }

    /// Allow every capability at the capability-name gate (installed Core
    /// `PolicyGate`s still decide arguments, destinations, approvals, and
    /// windows, and unregistered host functions remain `Unregistered`).
    let permissive (registry: ServerEffectRegistry) : ServerEffectRegistry = withGate (fun _ -> true) registry

    /// Replace the decision context passed to installed Core `PolicyGate`s (`fuaran-core#638`).
    let withContext (context: ServerGateContext) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with Context = context }

    /// Present single-use Core `Grant`s (`Grant.ofInvocation`) for `NeedsApproval`
    /// invocations on this registry (`fuaran-core#638`).
    let withGrants (grants: Fuaran.Core.Grant list) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with Grants = grants }

    /// Present one single-use Core `Grant` on this registry (`fuaran-core#638`).
    let withGrant (grant: Fuaran.Core.Grant) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with
            Grants = registry.Grants @ [ grant ] }

    /// Install a Core `PolicyGate` (such as `Fuaran.Policy`'s evaluator) as the
    /// registry's primary effect-argument/destination/approval policy gate (`fuaran-core#638`).
    let withPolicyGate
        (gate: Fuaran.Core.PolicyGate<ServerGateContext, string, ServerEffectInvocation>)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        { registry with PolicyGates = [ gate ] }

    /// Compose an additional tighten-only secondary Core `PolicyGate` via
    /// `Seam.withGate` and monotone three-way `PolicyDecision.join`
    /// (`Allow < NeedsApproval < Deny`).
    let addPolicyGate
        (gate: Fuaran.Core.PolicyGate<ServerGateContext, string, ServerEffectInvocation>)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        { registry with
            PolicyGates = registry.PolicyGates @ [ gate ] }

    /// Install a host's pure per-capability stateful gate transition (such as
    /// `Fuaran.Policy`'s fixed-window / dwell counter step), evaluated only
    /// after all `PolicyGates` admit (`Allow`).
    let withStateCheck
        (check: string -> ServerEffectInvocation -> ServerGateStateCheck)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        { registry with StateCheck = check }

    /// Replace the placement's clock/state execution port for stateful gate transitions.
    let withStatePort (port: ServerGateStatePort) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with StatePort = port }

    /// Attach one opaque canonical JSON policy document by value so
    /// `ServerDemanded` and `SignedEnvelope` carry it under the existing signature.
    let withPolicyDocument (policyJson: Fuaran.Core.JVal) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with
            Policies = [ policyJson ] }

    /// Attach opaque canonical JSON policy documents by value so `ServerDemanded`
    /// and `SignedEnvelope` carry them under the existing signature.
    let withPolicyDocuments (policies: Fuaran.Core.JVal list) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with Policies = policies }

    /// Set the denial sink.
    let onDenied (sink: ServerEffectDenial -> unit) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with OnDenied = sink }

    /// Register the host's query evaluator (Phase 1905, D34).
    let withQueryEvaluator (evaluator: QueryEvaluator) (registry: ServerEffectRegistry) : ServerEffectRegistry =
        { registry with
            QueryEvaluator = Some evaluator }

    /// The query posture this registry declares (D44).
    let queryPosture (registry: ServerEffectRegistry) : QueryPosture =
        QueryEvaluator.postureOf registry.QueryEvaluator

    /// Compose the static query-schema check onto any registered query evaluator.
    let checkingQueries
        (schemas: Fuaran.Program.Bounded.SourceSchemas)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        { registry with
            QueryEvaluator = registry.QueryEvaluator |> Option.map (QueryEvaluator.checkedAgainst schemas) }

    /// The registered host-function names, for host introspection.
    let registered (registry: ServerEffectRegistry) : string list =
        registry.HostFunctions |> Map.toList |> List.map fst

    /// Declare the quantities ONE performance of a capability spends (Phase 2438, D58).
    let spends
        (capability: string)
        (quantities: Fuaran.Program.Bounded.QuantityDeclaration list)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        { registry with
            Quantities = Map.add capability quantities registry.Quantities }

    /// What one performance of a capability spends, as declared.
    let quantitiesFor
        (capability: string)
        (registry: ServerEffectRegistry)
        : Fuaran.Program.Bounded.QuantityDeclaration list =
        registry.Quantities |> Map.tryFind capability |> Option.defaultValue []

    let private buildPolicySeam
        (capability: string)
        (registry: ServerEffectRegistry)
        : Fuaran.Core.Seam<ServerGateContext, string, ServerEffectInvocation, string> =
        let vocab: Fuaran.Core.SeamVocabulary<string, ServerEffectInvocation, string> =
            { Id = id
              NoSuch = fun cap _ -> "unregistered:" + cap
              Duplicate = fun cap -> "duplicate:" + cap
              Admission = fun _ -> None
              Validate = fun _ _ -> Ok()
              Refused = fun _ guidance -> guidance.Message
              Approval =
                fun policyName ->
                    if System.String.IsNullOrEmpty policyName then
                        "approval-required"
                    else
                        "approval-required:" + policyName
              Invocation = ServerEffectInvocation.preimage
              Describe = id }

        let seeded =
            match Fuaran.Core.Seam.register capability (Fuaran.Core.Seam.create vocab) with
            | Ok s -> s
            | Error _ -> Fuaran.Core.Seam.create vocab

        registry.PolicyGates
        |> List.fold (fun s gate -> Fuaran.Core.Seam.withGate gate s) seeded

    /// Evaluate an admitted capability's `ServerEffectInvocation` through Core's
    /// context+grant `Seam` (`PolicyGates` joined under `PolicyDecision.join` +
    /// single-use `Grant` lifting) followed by any host-installed stateful
    /// window/counter transition (`StateCheck` / `StatePort`).
    let decideInvocation (registry: ServerEffectRegistry) (inv: ServerEffectInvocation) : Result<unit, string> =
        let seamDecision =
            if List.isEmpty registry.PolicyGates then
                Ok()
            else
                let seam = buildPolicySeam inv.Capability registry
                let targetPreimage = ServerEffectInvocation.preimage inv.Capability inv

                let matchingGrant =
                    registry.Grants |> List.tryFind (fun g -> g.Invocation = targetPreimage)

                match Fuaran.Core.Seam.decideNamed seam registry.Context matchingGrant inv.Capability inv with
                | Ok(_, Fuaran.Core.PolicyDecision.Allow) -> Ok()
                | Ok(policyName, Fuaran.Core.PolicyDecision.NeedsApproval) ->
                    Error(
                        if System.String.IsNullOrEmpty policyName then
                            "approval-required"
                        else
                            "approval-required:" + policyName
                    )
                | Ok(_, Fuaran.Core.PolicyDecision.Deny guidance) -> Error guidance.Message
                | Error reason -> Error reason

        match seamDecision with
        | Error reason -> Error reason
        | Ok() ->
            match registry.StateCheck inv.Capability inv with
            | ServerGateStateCheck.NoState -> Ok()
            | ServerGateStateCheck.PreClockError reason -> Error reason
            | ServerGateStateCheck.NeedsClockAndState(validate, step) -> registry.StatePort inv.Capability validate step

    /// Evaluate an admitted capability's `ServerEffect<'Op>` through Core's
    /// context+grant `Seam` (`decideInvocation`).
    let decideEffect
        (ops: Fuaran.Program.Bounded.StateWitness<'Node, 'Op>)
        (registry: ServerEffectRegistry)
        (effect: ServerEffect<'Op>)
        : Result<unit, string> =
        decideInvocation registry (ServerEffectInvocation.ofEffect ops effect)

// ============================================================================
//  A performed write's RECEIPT is the performer's RETURN VALUE, typed (Phase
//  2197, D43): the target it wrote and a digest of the content it wrote there.
//  An invocation's changed set is the union of its receipts, so a commit stage
//  stages exactly its own writes and refuses a write no receipt accounts for —
//  without a receipt book kept beside the effect.
// ============================================================================

/// A digest of the CONTENT a write put at its target (Phase 2197, D43): SHA-256
/// over the exact bytes written, rendered `sha256:` + 64 lowercase hex — the
/// one digest convention the content address and the typed read's memo already
/// use. Text is digested as its UTF-8 bytes with no byte-order mark and no
/// newline or Unicode normalisation: the bytes the store holds, not a reading
/// of them. The representation is private, so a digest is either computed from
/// content or parsed from its rendering, never spelled by hand; equality and
/// order are the rendering's, ordinal.
type ContentDigest =
    private
    | ContentDigest of string

    /// The rendering: `sha256:` + 64 lowercase hex.
    member this.Text =
        let (ContentDigest text) = this
        text

    override this.ToString() = this.Text

module ContentDigest =

    /// The one algorithm a digest names, and the prefix its rendering carries.
    [<Literal>]
    let Algorithm = "sha256"

    let private prefix = Algorithm + ":"

    /// The digest of these exact bytes.
    let ofBytes (bytes: byte[]) : ContentDigest =
        let hash = System.Security.Cryptography.SHA256.HashData(bytes)
        ContentDigest(prefix + System.Convert.ToHexString(hash).ToLowerInvariant())

    /// The digest of this text's UTF-8 bytes, no byte-order mark.
    let ofText (text: string) : ContentDigest =
        ofBytes (System.Text.UTF8Encoding(false).GetBytes text)

    /// A digest from its rendering, refused unless it is `sha256:` and exactly
    /// 64 lowercase hex digits — an uppercase or abbreviated digest is not the
    /// same claim, and reading it as one would let two renderings of one
    /// content disagree.
    let parse (text: string) : Result<ContentDigest, string> =
        let isHex (c: char) =
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')

        if
            text.StartsWith(prefix, System.StringComparison.Ordinal)
            && text.Length = prefix.Length + 64
            && text.Substring(prefix.Length) |> Seq.forall isHex
        then
            Ok(ContentDigest text)
        else
            Error("not a sha256 content digest: " + text)

/// What one write did to its target (Phase 2223, D65, amending D43): the KIND
/// of the write, so the union and the check read it correctly. Closed: a write
/// either left whole content, added bytes after what was there, or removed the
/// target.
[<RequireQualifiedAccess>]
type WriteKind =
    /// The write left this content at the target, whole — the D43 receipt.
    | Replaced of content: ContentDigest
    /// The write ADDED these bytes after what the target held; what it held
    /// before, and so its final content, is not claimed.
    | Appended of addition: ContentDigest
    /// The write removed the target; nothing is there after it.
    | Deleted

module WriteKind =

    /// One kind, as refusal text: a replace as its bare digest (the D43
    /// rendering, so a replace-only refusal reads as it did), an append as
    /// `appended <digest>`, a delete as `deleted`.
    let describe (kind: WriteKind) : string =
        match kind with
        | WriteKind.Replaced content -> content.Text
        | WriteKind.Appended addition -> "appended " + addition.Text
        | WriteKind.Deleted -> "deleted"

/// One write a performer performed: the TARGET it wrote — the host's own name
/// for the place — and what the write did there (Phase 2197, D43; the kind
/// since Phase 2223, D65). A commit stage states what it would stage in the
/// same shape, so a staged write and a receipted one compare directly.
type WriteReceipt =
    {
        /// Where the write landed, in the host's vocabulary. Compared ordinally.
        Target: string
        /// What it did there.
        Kind: WriteKind
    }

module WriteReceipt =

    /// A receipt for these bytes written at `target`, replacing what was there.
    let ofBytes (target: string) (bytes: byte[]) : WriteReceipt =
        { Target = target
          Kind = WriteKind.Replaced(ContentDigest.ofBytes bytes) }

    /// A receipt for this text written at `target`, as its UTF-8 bytes,
    /// replacing what was there.
    let ofText (target: string) (text: string) : WriteReceipt =
        { Target = target
          Kind = WriteKind.Replaced(ContentDigest.ofText text) }

    /// A receipt for these bytes appended at `target`, after what it held.
    let appendedBytes (target: string) (bytes: byte[]) : WriteReceipt =
        { Target = target
          Kind = WriteKind.Appended(ContentDigest.ofBytes bytes) }

    /// A receipt for this text appended at `target`, as its UTF-8 bytes.
    let appendedText (target: string) (text: string) : WriteReceipt =
        { Target = target
          Kind = WriteKind.Appended(ContentDigest.ofText text) }

    /// A receipt for the removal of `target`.
    let deleted (target: string) : WriteReceipt =
        { Target = target
          Kind = WriteKind.Deleted }

/// What an op performer RETURNS (Phase 2197, D43): the writes it performed, in
/// the order it performed them, and the DETAIL — anything else it has to say,
/// the 0.8.0 receipt kept verbatim (a commit's sha, an id the store assigned),
/// which nothing in Program reads and a contract may. Only `Writes` is read by
/// the union: an op that writes nothing a commit stage should account for says
/// so with an empty list, and a performer registered without writes
/// (`OpPerformance.performedBy`) is exactly that.
type OpReceipt =
    {
        /// The writes, in perform order.
        Writes: WriteReceipt list
        /// Everything else the performer says it did; the inert empty object
        /// when it has nothing to say.
        Detail: Fuaran.Core.JVal
    }

module OpReceipt =

    /// The receipt of an op that wrote nothing and has nothing to say.
    let none: OpReceipt =
        { Writes = []
          Detail = Fuaran.Core.JObj [] }

    /// A receipt carrying only a detail — the 0.8.0 receipt, which named no
    /// typed write.
    let ofDetail (detail: Fuaran.Core.JVal) : OpReceipt = { Writes = []; Detail = detail }

    /// A receipt for these writes, with nothing else to say.
    let ofWrites (writes: WriteReceipt list) : OpReceipt =
        { Writes = writes
          Detail = Fuaran.Core.JObj [] }

    let private encodeWrite (write: WriteReceipt) : Fuaran.Core.JVal =
        let target = "target", Fuaran.Core.JStr write.Target

        match write.Kind with
        | WriteKind.Replaced content -> Fuaran.Core.JObj [ target; "digest", Fuaran.Core.JStr content.Text ]
        | WriteKind.Appended addition ->
            Fuaran.Core.JObj
                [ target
                  "kind", Fuaran.Core.JStr "append"
                  "digest", Fuaran.Core.JStr addition.Text ]
        | WriteKind.Deleted -> Fuaran.Core.JObj [ target; "kind", Fuaran.Core.JStr "delete" ]

    /// The receipt as the durable journal records it, as a stage's completed
    /// value: `{"writes":[…],"detail":…}`, the writes in perform order (D43). A
    /// replace is `{"target":…,"digest":…}` — the 0.9.0 form, unchanged, so a
    /// journal written before kinds existed reads as replaces; an append is
    /// `{"target":…,"kind":"append","digest":…}` and a delete
    /// `{"target":…,"kind":"delete"}` (D65).
    let encode (receipt: OpReceipt) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ "writes", Fuaran.Core.JArr(receipt.Writes |> List.map encodeWrite)
              "detail", receipt.Detail ]

    /// The refusal code a served value that is not an encoded receipt meets —
    /// a journal written before receipts were typed, or one not written by
    /// `encode`. Refused, never read as a receipt with no writes: a resumed
    /// run that silently lost the dead run's writes would refuse them at its
    /// commit as foreign, or worse, stage nothing.
    [<Literal>]
    let MalformedCode = "op-receipt-malformed"

    /// A receipt from its journaled form. Exactly the two members; each write
    /// exactly one of the three forms `encode` writes, the digest a
    /// well-formed rendering. Any other write — an unknown kind, a spelled-out
    /// `"replace"`, a delete carrying a digest — is malformed, never read as
    /// some other write or as none.
    let decode (value: Fuaran.Core.JVal) : Result<OpReceipt, string> =
        let malformed (why: string) = Error(MalformedCode + ": " + why)

        let withDigest (target: string) (kind: ContentDigest -> WriteKind) (text: string) =
            match ContentDigest.parse text with
            | Ok digest -> Ok { Target = target; Kind = kind digest }
            | Error why -> malformed why

        let write (value: Fuaran.Core.JVal) =
            match value with
            | Fuaran.Core.JObj members ->
                let find name =
                    List.tryFind (fst >> (=) name) members |> Option.map snd

                match List.length members, find "target", find "kind", find "digest" with
                | 2, Some(Fuaran.Core.JStr target), None, Some(Fuaran.Core.JStr digest) ->
                    withDigest target WriteKind.Replaced digest
                | 3, Some(Fuaran.Core.JStr target), Some(Fuaran.Core.JStr "append"), Some(Fuaran.Core.JStr digest) ->
                    withDigest target WriteKind.Appended digest
                | 2, Some(Fuaran.Core.JStr target), Some(Fuaran.Core.JStr "delete"), None ->
                    Ok
                        { Target = target
                          Kind = WriteKind.Deleted }
                | _ -> malformed "a write is not exactly a replace, an append or a delete"
            | _ -> malformed "a write is not an object"

        match value with
        | Fuaran.Core.JObj members when List.length members = 2 ->
            match List.tryFind (fst >> (=) "writes") members, List.tryFind (fst >> (=) "detail") members with
            | Some(_, Fuaran.Core.JArr writes), Some(_, detail) ->
                writes
                |> List.fold
                    (fun acc value ->
                        acc
                        |> Result.bind (fun decoded -> write value |> Result.map (fun write -> write :: decoded)))
                    (Ok [])
                |> Result.map (fun decoded ->
                    { Writes = List.rev decoded
                      Detail = detail })
            | _ -> malformed "not exactly a writes list and a detail"
        | _ -> malformed "not exactly a writes list and a detail"

/// How an op performer FAILS (Phase 2224, D68): the reason, which is what the
/// `PerformFailed` diagnostic surfaces verbatim, and the receipt of what it
/// DID perform before failing — the writes it had made when it gave up, in
/// perform order. A performer that fails before any effect answers
/// `OpFailure.plain`, whose partial is `OpReceipt.none`; one that fails
/// part-way through a multi-write op answers `OpFailure.partial`, and the
/// handler's perform fold keeps that receipt beside the stages' before it, so
/// the uncommitted outcome's `Receipts` name every effect performed and not
/// only every stage completed. The partial is the performer's CLAIM about
/// what it left, on the terms its completed receipt is (D43): nothing in
/// Program re-reads the world to check it.
type OpFailure =
    {
        /// The host performer's own text — the `PerformFailed` reason.
        Reason: string
        /// What the performer performed before it failed; `OpReceipt.none`
        /// when nothing.
        Performed: OpReceipt
    }

module OpFailure =

    /// A failure that performed nothing — the easy registration, and the one
    /// every `string`-refusing performer is lifted to.
    let plain (reason: string) : OpFailure =
        { Reason = reason
          Performed = OpReceipt.none }

    /// A failure part-way through an op: `performed` is the receipt of what
    /// the performer had done when it failed.
    let partial (reason: string) (performed: OpReceipt) : OpFailure =
        { Reason = reason
          Performed = performed }

    /// Lift a performer that refuses with a reason alone to one that refuses
    /// with a failure that performed nothing.
    let lift (result: Result<'T, string>) : Result<'T, OpFailure> = Result.mapError plain result

/// Why what a commit stage would stage at a target is FOREIGN to the invocation
/// (Phase 2197, D43; Phase 2223, D65). Two causes, kept apart because their
/// remedies differ.
[<RequireQualifiedAccess>]
type ForeignCause =
    /// No receipt of the invocation names the target at all.
    | Unreceipted
    /// Receipts name the target, and what the invocation left there
    /// (`Receipts.final`) is not what is being staged: other content, another
    /// kind (receipted deleted, staged present), or other additions.
    | Differs of receipted: WriteKind list

/// What a commit stage would stage at one target that no receipt accounts for —
/// the refusal a commit stage returns.
type ForeignWrite =
    {
        Target: string
        /// What the stage would stage there, in the order staged.
        Staged: WriteKind list
        Cause: ForeignCause
    }

module ForeignWrite =

    /// The code every foreign-write refusal text begins with.
    [<Literal>]
    let Code = "foreign-write"

    let private describeAll (kinds: WriteKind list) =
        kinds |> List.map WriteKind.describe |> String.concat " + "

    /// One foreign write, as text: the target and the cause, never the content.
    let describe (foreign: ForeignWrite) : string =
        match foreign.Cause with
        | ForeignCause.Unreceipted -> foreign.Target + " (unreceipted)"
        | ForeignCause.Differs receipted ->
            foreign.Target
            + " (staged "
            + describeAll foreign.Staged
            + ", receipted "
            + describeAll receipted
            + ")"

    /// The refusal a commit stage answers for these foreign writes:
    /// `foreign-write: <target> (<cause>); …`.
    let refusal (foreign: ForeignWrite list) : string =
        Code + ": " + (foreign |> List.map describe |> String.concat "; ")

/// The union of an invocation's receipts (Phase 2197, D43) — what it changed,
/// derived from what its performers RETURNED and from nothing kept beside them.
module Receipts =

    /// Every write, in perform order.
    let writes (receipts: OpReceipt list) : WriteReceipt list = receipts |> List.collect _.Writes

    /// What the invocation left at each target it wrote (D65): the LAST replace
    /// or delete of it, if any, then every append after that, in perform order.
    /// A replace or a delete supersedes everything before it; appends
    /// accumulate. So a target replaced twice holds `[Replaced last]`; replaced
    /// then deleted, `[Deleted]`; deleted then re-created, `[Replaced new]`, or
    /// `[Deleted; Appended …]` when it was re-created by appending; appended
    /// twice, `[Appended first; Appended second]`.
    let final (receipts: OpReceipt list) : Map<string, WriteKind list> =
        writes receipts
        |> List.fold
            (fun acc write ->
                let left =
                    match write.Kind with
                    | WriteKind.Appended _ -> (Map.tryFind write.Target acc |> Option.defaultValue []) @ [ write.Kind ]
                    | WriteKind.Replaced _
                    | WriteKind.Deleted -> [ write.Kind ]

                Map.add write.Target left acc)
            Map.empty

    /// The targets the invocation changed — replaced, appended to or deleted.
    let changed (receipts: OpReceipt list) : Set<string> =
        writes receipts |> List.map _.Target |> Set.ofList

    let private accountTarget
        (final: Map<string, WriteKind list>)
        (target: string)
        (staged: WriteKind list)
        : Result<unit, ForeignWrite> =
        match Map.tryFind target final with
        | None ->
            Error
                { Target = target
                  Staged = staged
                  Cause = ForeignCause.Unreceipted }
        | Some receipted when receipted = staged -> Ok()
        | Some receipted ->
            Error
                { Target = target
                  Staged = staged
                  Cause = ForeignCause.Differs receipted }

    /// Whether the receipts account for this one staged write: what the
    /// invocation left at its target (`final`) is exactly it.
    let account (receipts: OpReceipt list) (write: WriteReceipt) : Result<unit, ForeignWrite> =
        accountTarget (final receipts) write.Target [ write.Kind ]

    /// A commit stage's check over everything it would stage (D65). The staged
    /// writes are read PER TARGET, in the order staged, and a target's staged
    /// writes must be exactly what the invocation left there (`final`): its
    /// whole content when it was replaced, its absence when it was deleted,
    /// and each addition, in order, when it was appended to. Every foreign
    /// target, in the order first staged, or nothing. A commit stage that
    /// refuses on `Error` answers `ForeignWrite.refusal` as its performer's
    /// refusal.
    let accountAll (receipts: OpReceipt list) (staged: WriteReceipt list) : Result<unit, ForeignWrite list> =
        let final = final receipts

        match
            staged
            |> List.map _.Target
            |> List.distinct
            |> List.choose (fun target ->
                let kinds =
                    staged |> List.filter (fun write -> write.Target = target) |> List.map _.Kind

                match accountTarget final target kinds with
                | Ok() -> None
                | Error foreign -> Some foreign)
        with
        | [] -> Ok()
        | foreign -> Error foreign

/// How this placement PERFORMS an op (Phase 1967, the second witness's F2).
///
/// `ApplyOps` has always applied its ops to the in-memory tree while planning,
/// and for a placement whose tree IS its state — the UI tier — that apply is
/// the whole effect. A placement whose ops reach the world (a file written, a
/// branch pushed) needs the apply to be a PLAN and the world act to come
/// after, with the same two-phase discipline a host call gets: nothing outside
/// runs until the plan committed, and a failure part-way is reported as the
/// prefix that ran. Before this type existed that discipline was the
/// placement's to build beside Program; now it is Program's, by registration.
///
/// **The performer is handed the STATE as of the op (Phase 1974, the third
/// witness's F-PERFORM).** A verb whose op IS the act needs only the op; a
/// tail that persists what the plan produced — render the document, commit
/// the ops — needs the state, and before this it could have it only by
/// folding the ops itself from the entry state, in the trusted base: the plan
/// phase run twice, once inside Program and once outside it. The state handed
/// with an op is the planned state WITH THAT OP APPLIED, so the state handed
/// with the last op performed is the state the plan produced
/// (`performer_handed_the_plan` in `proofs/Staging.fst`) when no load follows
/// it; the state before an op is the state handed with the one before it, or
/// the entry state the host passed in, moved by any load planned between
/// them. A guard (`OpView.Require`) is never handed to the performer, and
/// neither is a load (`OpView.Load`, Phase 2829, D79): it moved the plan and
/// reached nothing a performer would have to do, so it is staged as no call,
/// named in no `Performed` entry and answered by no receipt.
///
/// **The performer is also handed the run's PREFIX (Phase 2165, D39).** The
/// state as of the op says what the plan produced; it does not say what the
/// run has DONE. A performer whose act is "commit the receipts before me",
/// and a contract that states "this op owed N effects", need the state the op
/// was applied TO and the receipts the earlier op stages answered — and until
/// this both had to be read back from the host's own journal beside Program.
/// `OpPrefix` carries them: the pre-op state, and the receipts of the op
/// stages performed before this one in the run, in perform order, a served
/// stage's recorded receipt standing in for a performed one's under the
/// durable interpreter, so a resumed run's performer sees the prefix the dead
/// run left exactly as an uninterrupted one would.
type OpPrefix<'Node> =
    {
        /// The planned state the op was applied TO — the state handed with the
        /// op before it, or the entry state the host passed in, with what any
        /// load planned since has loaded (Phase 2829).
        Before: 'Node
        /// The receipts the op stages before this one answered, in perform
        /// order; under the durable interpreter a served stage's recorded
        /// receipt is among them. Typed since Phase 2197 (D43): a commit
        /// stage reads what the run wrote from here (`Receipts.accountAll`).
        Receipts: OpReceipt list
    }

module OpPrefix =

    /// The prefix at the first op stage of a run from `entry`: nothing before
    /// it.
    let atEntry (entry: 'Node) : OpPrefix<'Node> = { Before = entry; Receipts = [] }

[<RequireQualifiedAccess>]
type OpPerformance<'Node, 'Op> =
    /// The in-memory apply is the whole effect, performed in the plan phase —
    /// the UI tier's placement, and every placement's default. `Performed`
    /// carries `ApplyOps` once per effect, at plan time, as it always has.
    | InMemory
    /// The in-memory apply is a plan; this performer performs it. Each edit of
    /// a committed plan is STAGED as its own call and performed in the perform
    /// phase, in plan order (a guard and a load are never staged; Phase
    /// 2829), interleaved with the host calls in stage order —
    /// so `Performed` carries `ApplyOps` once per op PERFORMED, in execution
    /// order, and a part-way failure reports exactly the ops that ran before it
    /// (D8's residual, unchanged in shape) under a `PerformFailed` naming the
    /// capability and the performer's own reason — and, since Phase 2224
    /// (D68), the failing op's PARTIAL receipt beside them when the performer
    /// answered one (`OpFailure.partial`), so the residual's receipts are
    /// per effect and not per stage. Handed the state as of the
    /// op, then the op, and answers a RECEIPT (Phase 1981), TYPED since Phase
    /// 2197 (D43): the writes it performed, each a target and a digest of the
    /// content written, and a detail for anything else it says it did (the
    /// sha it committed), the inert empty object when it has nothing to say.
    /// The receipt is the performer's RETURN VALUE, so what an invocation
    /// changed is the union of its receipts (`Receipts.changed`) and is kept
    /// nowhere beside the effect. It lands in no slot and reaches no wire; the
    /// durable journal records it, encoded (`OpReceipt.encode`), as the step's
    /// completed value (D23), and a contract declared at
    /// registration (`performedChecked`) checks it against the planned state
    /// and the op before the op is reported as performed. Constrained on the
    /// terms a host function is (D24): the gate and the policy decide what
    /// reaches it, and the contract decides what it may claim to have done.
    /// Handed the run's PREFIX first (Phase 2165, D39): the pre-op state and
    /// the receipts of the op stages before it.
    | Performed of (OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, OpFailure>)

/// A host-declared post-condition on an op performer's RECEIPT (Phase 1981) —
/// `ReturnContract` keyed by the state and the op: a name, which is the host's
/// own vocabulary and so safe to surface, and a predicate over the planned
/// state the performer was handed, the op, and what it answered. The op's
/// REACH (`StateWitness.Reach`, D19) is a declaration the policy enforces
/// against; a receipt is the domain's route to checking that the declaration
/// held — a contract that reads the paths a receipt names and the paths the
/// op's reach names is what turns "the reach covers what the performer
/// touches" from an obligation stated into one checked.
///
/// `proofs/EffectGate.fst` (`op_contract`, `check_op`) models this record and
/// the wrapper: `check_op_is_check_return` says it is the return contract at
/// the state and the op, and `op_return_contract` says every landed receipt
/// honours it there and a rejected one is a typed `PerformFailed` naming the
/// contract, never the receipt, with the op never reported as performed.
type OpContract<'Node, 'Op> =
    {
        /// What the host calls this contract — the one thing a refusal says.
        Name: string
        /// Whether a receipt satisfies it, at the run's prefix (Phase 2165,
        /// D39: the pre-op state and the earlier op stages' receipts), the
        /// planned state and the op. A contract with nothing to say about the
        /// prefix ignores its first argument — `OpContract.at` spells that.
        Holds: OpPrefix<'Node> -> 'Node -> 'Op -> OpReceipt -> bool
    }

module OpContract =

    /// A contract over the planned state, the op and the receipt alone — the
    /// shape every contract had before the prefix was handed (Phase 2165).
    let at (name: string) (holds: 'Node -> 'Op -> OpReceipt -> bool) : OpContract<'Node, 'Op> =
        { Name = name
          Holds = fun _ state op receipt -> holds state op receipt }

    /// The refusal's text, in the ONE vocabulary a return contract's refusal
    /// has (`ReturnContract.describe`): the NAME and never the receipt.
    let describe (contract: OpContract<'Node, 'Op>) : string = "return-contract:" + contract.Name

    /// The wrapper `OpPerformance.performedChecked` composes, one contract at
    /// a time: a receipt the contract rejects becomes the host's own refusal,
    /// carrying the contract's name; a raw refusal passes through unchanged,
    /// its partial receipt with it (Phase 2224, D68). A REJECTED receipt is
    /// not a partial: it is a claim the contract would not vouch for, so the
    /// refusal performs nothing on the record (`OpFailure.plain`) — the op is
    /// never reported as performed, and neither are its writes.
    /// `EffectGate.check_op` is this, clause for clause, at the planned state
    /// and the op — the prefix is handed through to the contract and is not
    /// in that model (`proofs.json`, `op-contract-prefix-out-of-model`).
    let check
        (contract: OpContract<'Node, 'Op>)
        (perform: OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, OpFailure>)
        : OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, OpFailure> =
        fun prefix state op ->
            match perform prefix state op with
            | Error failure -> Error failure
            | Ok receipt ->
                if contract.Holds prefix state op receipt then
                    Ok receipt
                else
                    Error(OpFailure.plain (describe contract))

    /// Several contracts over one performer, composed by Program (Phase 2165,
    /// D39, F-CONTRACTS): checked in declaration order, and the FIRST that
    /// rejects names the refusal — the nesting of `check` with the first
    /// declared innermost, so a host declares a list where it used to nest by
    /// hand. An empty list is the performer unchecked.
    let checkAll
        (contracts: OpContract<'Node, 'Op> list)
        (perform: OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, OpFailure>)
        : OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, OpFailure> =
        List.fold (fun inner contract -> check contract inner) perform contracts

module OpPerformance =

    /// **The op performer's registration key (Phase 1983, D26)** — the name an
    /// operator control withdraws it by: `Controls.revoke actor reason
    /// OpPerformance.RegistrationKey`. A host performer is revoked by the
    /// function name it was registered under; the op performer is revoked by
    /// this.
    ///
    /// FIXED and reserved rather than declared by the host at registration,
    /// because a placement registers at most one op performer (the slot
    /// `PerformerFacets.OpPerformer` is one slot for the same reason) and a
    /// control stream is scoped to one session, so the key has nothing to tell
    /// apart but the host's own function names. It is the capability the op
    /// performer's stages are already gated, throttled, journaled and reported
    /// under, so an operator meets one name for the arm everywhere. A host
    /// function registered under this same name is withdrawn with it by one
    /// revoke — the over-broad direction, which is the safe one for a kill
    /// switch.
    [<Literal>]
    let RegistrationKey = "ApplyOps"

    /// The default: ops are performed by being applied.
    let inMemory<'Node, 'Op> : OpPerformance<'Node, 'Op> = OpPerformance.InMemory

    /// Register an op performer: handed the state as of each op and the op,
    /// answering its typed receipt (Phase 2197, D43). No contract: the receipt
    /// is recorded and nothing checks it (`uncontracted_is_direct` in
    /// `proofs/EffectGate.fst`). The prefix is not handed —
    /// `performedWithPrefix` is the form that reads it.
    let performedBy (perform: 'Node -> 'Op -> Result<OpReceipt, string>) : OpPerformance<'Node, 'Op> =
        OpPerformance.Performed(fun _ state op -> perform state op |> OpFailure.lift)

    /// Register an op performer that answers only a DETAIL — the 0.8.0
    /// receipt shape (Phase 2197, D43): its receipt names no typed write, so
    /// nothing it does is in the invocation's changed set, and a commit stage
    /// that accounts its writes against the receipts refuses them as foreign.
    /// The form for a performer whose act is not a write a commit stage
    /// stages; a performer that writes says so with `performedBy`.
    let performedWithDetail (perform: 'Node -> 'Op -> Result<Fuaran.Core.JVal, string>) : OpPerformance<'Node, 'Op> =
        OpPerformance.Performed(fun _ state op -> perform state op |> Result.map OpReceipt.ofDetail |> OpFailure.lift)

    /// Register an op performer that reads the run's PREFIX (Phase 2165, D39):
    /// handed the pre-op state and the earlier op stages' receipts, then the
    /// state as of the op and the op. No contract.
    let performedWithPrefix
        (perform: OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, string>)
        : OpPerformance<'Node, 'Op> =
        OpPerformance.Performed(fun prefix state op -> perform prefix state op |> OpFailure.lift)

    /// Register an op performer that can fail PART-WAY (Phase 2224, D68):
    /// handed the prefix, the state as of the op and the op, it answers its
    /// receipt, or an `OpFailure` naming the reason and the receipt of what it
    /// performed before failing. The perform fold keeps that partial receipt
    /// in the uncommitted outcome's `Receipts` and the durable tier journals
    /// it with the stage's refusal, so a resume is served it. Every other
    /// registration is this one over a performer whose every failure
    /// performed nothing; a performer that wants contracts over its receipt
    /// as well composes them first — `performedWithFailure
    /// (OpContract.checkAll contracts perform)`.
    let performedWithFailure
        (perform: OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, OpFailure>)
        : OpPerformance<'Node, 'Op> =
        OpPerformance.Performed perform

    /// Register an op performer WITH contracts over its receipt (Phase 2165,
    /// D39: a list, composed by Program through `OpContract.checkAll`): the
    /// performer the placement holds is the performer under every contract in
    /// declaration order, so a receipt a contract rejects reaches the handler
    /// as a refusal naming THAT contract and never as a performed op — the
    /// `registerChecked` shape, on the op axis. The performer and each
    /// contract are handed the prefix.
    let performedChecked
        (contracts: OpContract<'Node, 'Op> list)
        (perform: OpPrefix<'Node> -> 'Node -> 'Op -> Result<OpReceipt, string>)
        : OpPerformance<'Node, 'Op> =
        OpPerformance.Performed(
            OpContract.checkAll contracts (fun prefix state op -> perform prefix state op |> OpFailure.lift)
        )

    /// Register an op performer with nothing to say: its receipt is
    /// `OpReceipt.none`, no write and the inert empty object — the honest
    /// spelling of "an op lands nothing", since the wire value has no null —
    /// which no contract can be declared over.
    let performedWithoutReceipt (perform: 'Node -> 'Op -> Result<unit, string>) : OpPerformance<'Node, 'Op> =
        OpPerformance.Performed(fun _ state op ->
            perform state op |> Result.map (fun () -> OpReceipt.none) |> OpFailure.lift)

// ============================================================================
//  A READ the plan makes of the world is TYPED (Phase 2175, D41): it is either
//  available, decoded through the store's OWN codec, or unavailable with a
//  reason — never a default standing in for a read that did not happen.
//
//  The arms the effect vocabulary already has are fail-closed and stay so: a
//  `RunQuery` the evaluator cannot answer halts the handler (`QueryFault`), and
//  a store-bound extent that cannot be read halts the fold before its first
//  element. Neither can be mistaken for "read, and found nothing", because an
//  empty table and an empty extent are answers of their own. The read this
//  vocabulary types is the one a domain makes INSIDE its plan — through the
//  run's `EntryReader` — where a host's own guard is free to turn a load error
//  into "no finding", and a protection that failed to parse is read as absent.
//  `Read<'T>` takes that conversion away: the plan meets `Unavailable` as a case
//  it must match, and the run's unavailable reads are enumerable before its
//  first performed op (`Reads`, beside the entry reader).
// ============================================================================

/// Why a read could not answer (Phase 2175, D41). The two causes are kept apart
/// because they have different remedies: the store could not be reached, or it
/// answered and its own codec refused what it answered.
[<RequireQualifiedAccess>]
type ReadCause =
    /// The store could not be read at all — absent, unreachable, refused. The
    /// reason is the HOST's, as a host performer's refusal is.
    | NotRead of reason: string
    /// The store answered, and the codec the read names refused the content.
    /// The reason is the CODEC's own, never a generic parser's.
    | Undecodable of codec: string * reason: string

/// A read that could not answer: WHICH read — the subject the journal records,
/// the host's own name for it — and why.
type ReadUnavailable = { Subject: string; Cause: ReadCause }

/// What a plan's read of the world answered (Phase 2175, D41): the value the
/// store's codec decoded, or `Unavailable` with the reason. There is no third
/// case: "could not read" is never spelled as an empty value.
[<RequireQualifiedAccess>]
type Read<'T> =
    | Available of 'T
    | Unavailable of ReadUnavailable

/// The codec a read decodes its answer through — the STORE's own, named, so a
/// refusal says which codec refused and a record the codec accepts is never
/// dropped by a generic reader that does not know the store's shape (a member
/// a generic JSON reader cannot represent, a `null`, is the recorded instance).
/// `Decode` is a pure function of the content: the same content decodes the
/// same way every time, which is what lets a run decode a content once.
type ReadCodec<'T> =
    { Name: string
      Decode: string -> Result<'T, string> }

module ReadCause =

    /// The cause as a log-safe line: every word in it is the host's or its
    /// codec's own.
    let describe (cause: ReadCause) : string =
        match cause with
        | ReadCause.NotRead reason -> "not-read: " + reason
        | ReadCause.Undecodable(codec, reason) -> "codec " + codec + ": " + reason

module ReadUnavailable =

    /// The code of the refusal a plan returns on its unavailable reads.
    [<Literal>]
    let Code = "read-unavailable"

    /// One unavailable read, named: `<subject> (<cause>)`.
    let describe (unavailable: ReadUnavailable) : string =
        unavailable.Subject + " (" + ReadCause.describe unavailable.Cause + ")"

    /// The refusal a plan returns for a run's unavailable reads, naming each
    /// and why in the order they were read — `None` when every read answered.
    /// It is in the canonical refusal form, class `unavailable` (Phase 2828,
    /// D73): `unavailable:read-unavailable: <subject> (<cause>); …`, so a
    /// branch whose condition met it halts rather than reading it as false.
    let refusal (degraded: ReadUnavailable list) : string option =
        match degraded with
        | [] -> None
        | reads ->
            Some(
                Fuaran.Program.Bounded.OpRefusal.render (
                    Fuaran.Program.Bounded.OpRefusal.unavailable Code (reads |> List.map describe |> String.concat "; ")
                )
            )

module Read =

    /// The value, when the read answered.
    let toOption (read: Read<'T>) : 'T option =
        match read with
        | Read.Available value -> Some value
        | Read.Unavailable _ -> None

    /// The decoded value mapped; an unavailable read stays unavailable.
    let map (f: 'T -> 'U) (read: Read<'T>) : Read<'U> =
        match read with
        | Read.Available value -> Read.Available(f value)
        | Read.Unavailable why -> Read.Unavailable why

/// A claim-check reference to a large read input (Phase 3071, D98): instead of
/// journaling megabytes of raw payload inline into `.journal`, the journal
/// records only the content's SHA-256 digest, its exact byte length, and the
/// host's log-safe locator (for example a repo-relative path or blob key). On
/// replay, `Reads.ReadByDigest` / `Reads.ReadBytesByDigest` invokes the host
/// resolver for `Locator` and verifies the returned content's SHA-256 and byte
/// length match what the dead run observed — refusing deterministically
/// (`Read.Unavailable`) if the source moved, vanished, or drifted.
type ReadRef =
    {
        /// The SHA-256 content digest (`sha256:` + 64 lowercase hex digits).
        Digest: string
        /// The exact byte length of the digested payload (non-negative).
        ByteLength: int64
        /// The host's log-safe locator used to re-read the payload on resume.
        Locator: string
    }

module ReadRef =

    let private utf8NoBom = System.Text.UTF8Encoding(false)

    /// Canonical `ReadCause.NotRead` reason prefix when a resumed `ReadRef`
    /// resolves to bytes whose SHA-256 or byte length differs from what the
    /// dead run observed.
    [<Literal>]
    let MovedSinceReadCode = "moved-since-read"

    /// Compute a `ReadRef` over exact raw bytes and a host `locator`.
    let ofBytes (locator: string) (bytes: byte[]) : ReadRef =
        { Digest = (ContentDigest.ofBytes bytes).Text
          ByteLength = int64 bytes.Length
          Locator = locator }

    /// Compute a `ReadRef` over text's UTF-8 bytes (no BOM) and a host
    /// `locator`.
    let ofText (locator: string) (text: string) : ReadRef =
        ofBytes locator (utf8NoBom.GetBytes text)

    /// Validate that `readRef` carries a well-formed `sha256:` digest,
    /// non-negative byte length, and non-empty locator.
    let validate (readRef: ReadRef) : Result<ReadRef, string> =
        if System.String.IsNullOrEmpty readRef.Locator then
            Error "read-ref locator must be non-empty"
        elif readRef.ByteLength < 0L then
            Error "read-ref byteLength must be non-negative"
        else
            ContentDigest.parse readRef.Digest |> Result.map (fun _ -> readRef)

    /// Canonical `ReadCause.NotRead` reason when a resumed `ReadRef` cannot
    /// be resolved from `Locator`.
    let unavailableReason (readRef: ReadRef) (reason: string) : string =
        sprintf "digest-ref unavailable (%s at %s): %s" readRef.Digest readRef.Locator reason

    /// Canonical `ReadCause.NotRead` reason when a resumed `ReadRef` resolves
    /// to bytes whose digest or byte length no longer matches what the dead
    /// run read.
    let movedSinceReadReason (expected: ReadRef) (actualDigest: string) (actualByteLength: int64) : string =
        sprintf
            "%s: expected %s (%d bytes) at %s, got %s (%d bytes)"
            MovedSinceReadCode
            expected.Digest
            expected.ByteLength
            expected.Locator
            actualDigest
            actualByteLength
