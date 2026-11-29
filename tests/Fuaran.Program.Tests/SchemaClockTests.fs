/// The evaluator's clock in the query-schema check (Phase 1896, raising the
/// substrate to Core-Compute 0.34.0, which added `ColExpr.Now`). Since fuaran#2878
/// what a step reads is the schema walk's (`SchemaWalk.readsOf`); what is pinned
/// here is the check's verdict over a step that reads the clock.
module Fuaran.Program.Tests.SchemaClockTests

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Program.Bounded

let private origin: QueryOrigin = { Handler = "due"; Slot = "overdue" }

let private source (fields: string list) : DataSource =
    Embedded
        { Schema = fields |> List.map (fun name -> Field.create name DateType)
          Columns = [] }

let private overdue = Filter(Binary(Lt, Col "due", Now NowGrain.Date))

let private findings (fields: string list) (step: Transform) : string list =
    (QuerySchema.checkQuery SourceSchemas.none origin (source fields) [ step ] []).Findings
    |> List.map (function
        | QuerySchemaFinding.UnknownColumn(_, _, _, column, _) -> column
        | other -> failtestf "expected only UnknownColumn findings, got %A" other)

[<Tests>]
let tests =
    testList
        "the query-schema check: the clock reads no column"
        [ test "Now names no column of the input row, at either grain" {
              Expect.isEmpty (findings [] (Derive("today", Now NowGrain.Date))) "a date clock"
              Expect.isEmpty (findings [] (Derive("now", Now NowGrain.Timestamp))) "a timestamp clock"
          }

          test "a step comparing a column with the clock reads exactly that column" {
              Expect.isEmpty (findings [ "due" ] overdue) "the column is there, and the clock asks for nothing"
              Expect.equal (findings [] overdue) [ "due" ] "the column, and nothing for the clock"
          } ]
