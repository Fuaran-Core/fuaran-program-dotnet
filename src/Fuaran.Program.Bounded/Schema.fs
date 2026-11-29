namespace Fuaran.Program.Bounded

open Fuaran.Core
open Fuaran.Compute

// ============================================================================
//  The query-schema check: a handler's query held against the readers of the
//  slot it lands in, before anything runs.
//
//  A handler declares a query as a `DataSource` plus an ordered `Transform`
//  list, and lands the result in a named slot; some node in the domain tree
//  reads that slot. Nothing connected the two. A pipeline whose output cannot
//  satisfy its reader was a RUNTIME failure — and a deliberately thin one,
//  because the engine's own error quotes column names taken from the pipeline,
//  and a pipeline is host-declared today but wire-carried after the wire cut, so
//  surfacing that message verbatim would become a payload leak the day the cut
//  lands. The refusal therefore carries the error's DISCRIMINATOR only, and the
//  cost — `UnknownColumn` without the column name — was recorded rather than
//  argued away.
//
//  This file is the other half of that trade. `Transform` is data, so a
//  pipeline's output schema is derivable from its input schema WITHOUT
//  evaluating anything, and a mismatch can therefore be found before the
//  untrusted tree is involved at all. An error raised there can afford to be
//  detailed, so these findings name the column, the reader and what the query
//  actually provides. The runtime posture is untouched: it still says
//  `UnknownColumn` and nothing more.
//
//  ── Whose knowledge this is (fuaran#2878, DECISIONS.md D75) ─────────────────
//  What a step ANSWERS, what it READS and what it is CALLED are the evaluator
//  package's facts, and this file asks for them rather than keeping a copy:
//  `SchemaWalk.ofTransform` (the knowledge after a step), `SchemaWalk.readsOf`
//  (the columns a step requires of its input) and `Transform.verbName` (the
//  name a finding gives the step). The check below therefore names no step: it
//  walks the knowledge forward, holds each step's reads against the knowledge
//  before it, and holds the readers against the knowledge at the end. A new
//  step the evaluator admits is checked here the day it is released, with
//  nothing to edit — and a source test (`DecouplingTests`) refuses the first
//  line that would make this file learn about one. ONE block is still pending
//  on the evaluator package (marked `TODO(compute-gap …)` in `stepFindings`):
//  the checks of a step's second table, whose facts it does not yet publish.
//
//  What the walk cannot see — a value the data decides, a source the host
//  declares no schema for — it says in the shape of its answer: `Closed` is the
//  ONLY knowledge from which "that column is absent" follows; `AtLeast` can
//  confirm a reader and never refute one. A check that cannot refute reports
//  itself as underivable and produces no finding — see `QuerySchemaReport`.
//
//  FORWARD-COUPLING: a new reading node kind extends `readersOfTree` through
//  the walk axis; that catch-all is deliberate, and is the one to remember.
// ============================================================================

/// The schemas of the named `Ref` sources a host serves — declared at
/// registration, beside the resolver that serves the rows.
///
/// The alternative was to READ the schema by resolving the source at validation
/// time. It was refused: this whole family exists to answer a question BEFORE
/// anything external runs, and a check that reaches a host's data resolver to
/// decide whether a handler may run has already run half the handler. An
/// undeclared name degrades to "unknown" and is reported as such — never to a
/// guess, and never to a refusal, because refusing a handler on the strength of
/// a schema nobody declared would punish the host for not answering a question
/// it was never asked.
type SourceSchemas = Map<string, Schema>

module SourceSchemas =

    /// No source schema declared. The default, and honest: a walk over a `Ref`
    /// under it derives nothing and says so.
    let none: SourceSchemas = Map.empty

    /// Declare the schema a named `Ref` source resolves to.
    let declare (name: string) (schema: Schema) (sources: SourceSchemas) : SourceSchemas = Map.add name schema sources

    /// The knowledge the walk starts from: what is known of `source` before any
    /// step runs, under the declared schemas.
    let knowledgeOf (sources: SourceSchemas) (source: DataSource) : SchemaKnowledge =
        SchemaWalk.ofSource (SchemaWalk.ofMap sources) source

    /// The knowledge of a whole query's output — the walk's general form over
    /// the declared schemas.
    let outputOf (sources: SourceSchemas) (source: DataSource) (pipeline: Transform list) : SchemaKnowledge =
        SchemaWalk.ofPipelineFrom (SchemaWalk.ofMap sources) (knowledgeOf sources source) pipeline

// ============================================================================
//  The validator family.
// ============================================================================

/// A mismatch the walk could PROVE. Every case names the query, and every case
/// carries the detail the runtime diagnostic deliberately withholds — this side
/// runs before the untrusted tree does, so it can.
[<RequireQualifiedAccess>]
type QuerySchemaFinding =
    /// A pipeline step reads a column its input does not carry. This is the
    /// runtime's `UnknownColumn`, moved forward and given back its name.
    /// `step` is the 0-based position in the declared pipeline, and `verb` is
    /// the step's name as the evaluator package spells it (`Transform.verbName`).
    | UnknownColumn of query: QueryOrigin * step: int * verb: string * column: string * available: string list
    /// A `Union`'s two sides do not present the same columns in the same order,
    /// which the evaluator refuses. Order matters: it compares the two name
    /// lists, not the two name sets.
    | UnionColumnMismatch of query: QueryOrigin * step: int * left: string list * right: string list
    /// A reader needs a column the query's output does not provide. The finding
    /// this family exists for.
    | ReaderColumnMissing of query: QueryOrigin * reader: string * column: string * available: string list

/// What the static walk decided, and what it declined to decide.
///
/// The split is load-bearing. `Findings` are proofs, and a strict construction
/// refuses on them. `Underivable` and `OpaqueReaders` are DATA — a query whose
/// output is not statically closed and a reader whose projection is closure-held
/// are both perfectly legitimate, and raising them as failures would fire on
/// ordinary trees until the whole check learned to be ignored. It is the same
/// choice `DemandedProjection.OpaqueHandlers` makes, for the same reason.
type QuerySchemaReport =
    { Findings: QuerySchemaFinding list
      Underivable: (QueryOrigin * string) list
      OpaqueReaders: (QueryOrigin * string) list }

module QuerySchemaReport =

    let empty: QuerySchemaReport =
        { Findings = []
          Underivable = []
          OpaqueReaders = [] }

    let append (a: QuerySchemaReport) (b: QuerySchemaReport) : QuerySchemaReport =
        { Findings = a.Findings @ b.Findings
          Underivable = a.Underivable @ b.Underivable
          OpaqueReaders = a.OpaqueReaders @ b.OpaqueReaders }

    let concat (reports: QuerySchemaReport seq) : QuerySchemaReport = reports |> Seq.fold append empty

module QuerySchema =

    // ─── the reader side ─────────────────────────────────────────────────────

    /// Every query-slot reader in a tree, in traversal order.
    ///
    /// Walks the whole traversal surface (the walk axis's `Traverse` — the
    /// structural children AND every other position a node holds, such as a
    /// state-behaviour branch), so a reader parked in a loading state is not
    /// missed. Which nodes read a slot, and which columns they name, is the
    /// walk axis's `QueryReaders`. Reads the walk axis and nothing else.
    let readersOfTree
        (witness: ProgramWitness<'Node, 'Op, WalkWitness<'Node>, 'Dispatch>)
        (root: 'Node)
        : QueryReader list =
        let rec walk (node: 'Node) =
            witness.Walk.QueryReaders node
            @ (witness.Walk.Traverse node |> List.collect walk)

        walk root

    // ─── the check ───────────────────────────────────────────────────────────

    /// Human-readable, detailed description of a finding. Unlike the runtime
    /// diagnostics beside it, this quotes names — that is the point.
    let describe (finding: QuerySchemaFinding) : string =
        let list (names: string list) =
            if List.isEmpty names then
                "<none>"
            else
                String.concat ", " names

        match finding with
        | QuerySchemaFinding.UnknownColumn(query, step, verb, column, available) ->
            $"query '%s{query.Slot}' (handler '%s{query.Handler}'): step %d{step} (%s{verb}) reads column '%s{column}', "
            + $"which its input does not carry — available: %s{list available}"
        | QuerySchemaFinding.UnionColumnMismatch(query, step, left, right) ->
            $"query '%s{query.Slot}' (handler '%s{query.Handler}'): step %d{step} (Union) joins schemas that do not match — "
            + $"left: %s{list left}; right: %s{list right}"
        | QuerySchemaFinding.ReaderColumnMissing(query, reader, column, available) ->
            $"node '%s{reader}' reads column '%s{column}' from query '%s{query.Slot}' (handler '%s{query.Handler}'), "
            + $"which the query does not produce — available: %s{list available}"

    /// The findings ONE step contributes, given what is known of its input.
    ///
    /// A column the step requires (`SchemaWalk.readsOf`) that the input cannot
    /// be seen to carry is a finding only when the input is CLOSED. On an open
    /// input the column may well be there, and a check that guessed would
    /// refuse working handlers.
    let private stepFindings
        (sources: SourceSchemas)
        (origin: QueryOrigin)
        (index: int)
        (input: SchemaKnowledge)
        (step: Transform)
        : QuerySchemaFinding list =
        let missing =
            if SchemaWalk.isClosed input then
                SchemaWalk.readsOf step
                |> List.filter (fun column -> not (SchemaWalk.has column input))
                |> List.map (fun column ->
                    QuerySchemaFinding.UnknownColumn(
                        origin,
                        index,
                        Transform.verbName step,
                        column,
                        SchemaWalk.names input
                    ))
            else
                []

        // TODO(compute-gap: the step's peer table) — PENDING ON COMPUTE, and
        // the only place this file still names a step. The two checks below
        // hold a step's SECOND table: a join's right-hand keys against the
        // right source, and a union's ordered column names against its peer's.
        // What a step reads of its peer, and whether a set operation's peer
        // agrees, are the evaluator package's facts, not yet published; when
        // they are, this block becomes a call and `DecouplingTests` drops its
        // pending entry for this file.
        let againstRight =
            match step with
            | Transform.Join(source, on, _) ->
                let right = SourceSchemas.knowledgeOf sources source

                if SchemaWalk.isClosed right then
                    on
                    |> List.map snd
                    |> List.distinct
                    |> List.filter (fun column -> not (SchemaWalk.has column right))
                    |> List.map (fun column ->
                        QuerySchemaFinding.UnknownColumn(
                            origin,
                            index,
                            Transform.verbName step,
                            column,
                            SchemaWalk.names right
                        ))
                else
                    []

            | Transform.Union source ->
                let right = SourceSchemas.knowledgeOf sources source

                // Both sides closed, or there is nothing to compare: the
                // evaluator compares the ORDERED name lists, so two schemas
                // carrying the same names in a different order are a refusal.
                if
                    SchemaWalk.isClosed input
                    && SchemaWalk.isClosed right
                    && SchemaWalk.names input <> SchemaWalk.names right
                then
                    [ QuerySchemaFinding.UnionColumnMismatch(
                          origin,
                          index,
                          SchemaWalk.names input,
                          SchemaWalk.names right
                      ) ]
                else
                    []

            | _ -> []

        missing @ againstRight

    /// Check one query — a source, a pipeline, and the slot it lands in —
    /// against the readers of that slot.
    ///
    /// Readers of OTHER slots are filtered out here rather than by the caller,
    /// so a caller cannot accidentally check a reader against the wrong query.
    let checkQuery
        (sources: SourceSchemas)
        (origin: QueryOrigin)
        (source: DataSource)
        (pipeline: Transform list)
        (readers: QueryReader list)
        : QuerySchemaReport =
        let mine = readers |> List.filter (fun r -> r.Slot = origin.Slot)
        let lookup = SchemaWalk.ofMap sources

        let output, _, pipelineFindings =
            pipeline
            |> List.fold
                (fun (input, index, acc) step ->
                    SchemaWalk.ofTransform lookup input step,
                    index + 1,
                    acc @ stepFindings sources origin index input step)
                (SourceSchemas.knowledgeOf sources source, 0, [])

        let readerFindings =
            if SchemaWalk.isClosed output then
                mine
                |> List.collect (fun reader ->
                    reader.Fields
                    |> List.filter (fun column -> not (SchemaWalk.has column output))
                    |> List.map (fun column ->
                        QuerySchemaFinding.ReaderColumnMissing(origin, reader.NodeId, column, SchemaWalk.names output)))
            else
                []

        { Findings = pipelineFindings @ readerFindings
          Underivable =
            SchemaWalk.reason output
            |> Option.map (fun reason -> origin, reason)
            |> Option.toList
          OpaqueReaders = mine |> List.filter _.ClosureHeld |> List.map (fun r -> origin, r.NodeId) }
