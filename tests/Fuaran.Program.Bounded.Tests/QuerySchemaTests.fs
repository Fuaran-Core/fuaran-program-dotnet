/// The query-schema check over the evaluator package's schema walk (fuaran#2878,
/// DECISIONS.md D75): a small committed corpus of queries, each with the verdict
/// the check gives it. The walk itself — what each step answers and reads — is
/// the evaluator package's, held to its evaluator by that package's own laws;
/// what is pinned here is what Program decides from it: which mismatches are
/// findings, which queries are underivable, and what a finding says.
module Fuaran.Program.Bounded.Tests.QuerySchemaTests

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Program.Bounded

/// A source the walk knows the columns of. The walk reads a table's schema and
/// never its rows, so the fixture carries none.
let private embedded (fields: (string * ColumnType) list) : DataSource =
    Embedded
        { Schema = fields |> List.map (fun (name, ty) -> Field.create name ty)
          Columns = [] }

let private orders =
    embedded [ "id", IntType; "region", StringType; "amount", FloatType ]

let private origin: QueryOrigin = { Handler = "report"; Slot = "totals" }

let private reader (node: string) (fields: string list) : QueryReader =
    { NodeId = node
      Slot = "totals"
      Fields = fields
      ClosureHeld = false }

let private check (source: DataSource) (pipeline: Transform list) (readers: QueryReader list) =
    QuerySchema.checkQuery SourceSchemas.none origin source pipeline readers

[<Tests>]
let tests =
    testList
        "the query-schema check over the schema walk"
        [ test "a query whose output carries what its reader names has no finding" {
              let report =
                  check
                      orders
                      [ GroupBy(
                            [ "region" ],
                            [ { Name = "total"
                                Fn = AggFn.Sum
                                Of = "amount" } ]
                        ) ]
                      [ reader "chart" [ "region"; "total" ] ]

              Expect.isEmpty report.Findings "nothing to refuse"
              Expect.isEmpty report.Underivable "and the output is closed"
          }

          test "a reader naming a column the query does not produce is a finding naming it" {
              let report =
                  check orders [ Project [ "id", "id"; "amount", "amount" ] ] [ reader "grid" [ "id"; "region" ] ]

              Expect.equal
                  report.Findings
                  [ QuerySchemaFinding.ReaderColumnMissing(origin, "grid", "region", [ "id"; "amount" ]) ]
                  "the reader, the column and what the query does provide"

              Expect.equal
                  (QuerySchema.describe (List.exactlyOne report.Findings))
                  "node 'grid' reads column 'region' from query 'totals' (handler 'report'), which the query does not produce — available: id, amount"
                  "the description quotes the names"
          }

          test "a step reading a column its closed input lacks is a finding at that step, named as the walk names it" {
              let report = check orders [ Filter(Binary(Gt, Col "discount", Lit(Int 0))) ] []

              Expect.equal
                  report.Findings
                  [ QuerySchemaFinding.UnknownColumn(
                        origin,
                        0,
                        Transform.verbName (Filter(Lit(Bool true))),
                        "discount",
                        [ "id"; "region"; "amount" ]
                    ) ]
                  "step 0, the evaluator package's name for the step, the column and the input's columns"
          }

          test "the step's name in a finding is the evaluator package's, for a step this repository never named" {
              // A clustering arrived in the evaluator package after Program last
              // enumerated its steps; the check reads it through the walk alone.
              let clustering = KMeans(KMeansSpec.create [ "x", Col "latitude" ] 3 7L)
              let report = check orders [ clustering ] []

              match report.Findings with
              | [ QuerySchemaFinding.UnknownColumn(_, 0, verb, "latitude", _) ] ->
                  Expect.equal verb (Transform.verbName clustering) "named by the package"
              | other -> failtestf "expected one UnknownColumn for 'latitude', got %A" other
          }

          test "an open output refutes no reader, and says why it is open" {
              let pivot =
                  Pivot
                      { Index = [ "id" ]
                        On = "region"
                        Values = "amount"
                        Agg = AggFn.Sum }

              let report = check orders [ pivot ] [ reader "grid" [ "id"; "north" ] ]

              Expect.isEmpty report.Findings "a pivot's value columns are the data's"
              Expect.equal (List.map fst report.Underivable) [ origin ] "the query is underivable"
          }

          test "a source with no declared schema checks nothing, and is reported" {
              let report =
                  check (Ref "orders") [ Filter(Col "anything") ] [ reader "grid" [ "x" ] ]

              Expect.isEmpty report.Findings "an absence on an open input is ignorance, not a fact"
              Expect.equal (List.map fst report.Underivable) [ origin ] "the query is underivable"
          }

          test "a declared source schema closes the walk" {
              let declared =
                  SourceSchemas.none
                  |> SourceSchemas.declare "orders" [ Field.create "id" IntType ]

              let report =
                  QuerySchema.checkQuery declared origin (Ref "orders") [] [ reader "grid" [ "id"; "amount" ] ]

              Expect.equal
                  report.Findings
                  [ QuerySchemaFinding.ReaderColumnMissing(origin, "grid", "amount", [ "id" ]) ]
                  "refuted against the declaration"
          }

          test "a join's right-hand key the declared right source lacks is a finding" {
              let declared =
                  SourceSchemas.none
                  |> SourceSchemas.declare "regions" [ Field.create "code" StringType ]

              let join = Join(Ref "regions", [ "region", "name" ], Inner)

              let report = QuerySchema.checkQuery declared origin orders [ join ] []

              Expect.equal
                  report.Findings
                  [ QuerySchemaFinding.UnknownColumn(origin, 0, Transform.verbName join, "name", [ "code" ]) ]
                  "the right key, against the right's columns"
          }

          test "a set operation whose sides order their columns differently is a finding, for each of the three" {
              let other = embedded [ "region", StringType; "id", IntType; "amount", FloatType ]

              for step in [ Union other; Intersect other; Except other ] do
                  let report = check orders [ step ] []

                  Expect.equal
                      report.Findings
                      [ QuerySchemaFinding.PeerColumnMismatch(
                            origin,
                            0,
                            Transform.verbName step,
                            [ "id"; "region"; "amount" ],
                            [ "region"; "id"; "amount" ]
                        ) ]
                      "the two ordered name lists, under the step's own name"

              Expect.equal
                  (QuerySchema.describe (List.exactlyOne (check orders [ Union other ] []).Findings))
                  "query 'totals' (handler 'report'): step 0 (union) combines schemas that do not match — left: id, region, amount; right: region, id, amount"
                  "the description quotes both lists"
          }

          test "a set operation whose peer carries the same names in the same order is no finding" {
              Expect.isEmpty (check orders [ Union orders ] []).Findings "same columns, same order"
          }

          test "a reader of another slot is not checked against this query" {
              let elsewhere =
                  { reader "grid" [ "nothing-here" ] with
                      Slot = "other" }

              Expect.isEmpty (check orders [] [ elsewhere ]).Findings "filtered by slot"
          } ]
