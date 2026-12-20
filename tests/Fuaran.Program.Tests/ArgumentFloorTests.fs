module Fuaran.Program.Tests.ArgumentFloorTests

// ─── A floor and an opt-in Required clause (Phase 2262, D55) ─────────
//
// `AtMost` gave a number a ceiling and nothing gave it a floor, and an
// argument the effect never named passed every clause vacuously — so a device
// read "no duration given" as "no limit". `AtLeast(argument, limit)` is
// `AtMost`'s reading with the other end bounded; `Required(argument)` is the
// one clause that is not vacuous over an absent argument, and it decides
// presence alone.

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.VerbDomain

let private bounded (clauses: ServerConstraintClause list) (capability: string) : ServerEffectRegistry =
    ServerEffectRegistry.permissive ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.constrain capability clauses

let private checkArgs (registry: ServerEffectRegistry) (args: (string * JVal) list) =
    ServerArgumentPolicy.check witness.State registry (ServerEffect.HostCall("heat", JObj args, None))

let private runIn (registry: ServerEffectRegistry) (world: World) (handler: Handler<Nothing, FileOp>) =
    Handler.runWith
        witness
        registry
        (OpPerformance.performedWithDetail (world.Performer None))
        DataFrame.noResolve
        "verb"
        handler
        { Tree = { Files = world.Files; Published = [] }
          Bindings = () }

let private handlerOf (ops: FileOp list) : Handler<Nothing, FileOp> =
    { Name = "poll"
      Stages = [ Effect(ServerEffect.ApplyOps ops) ] }

let private required =
    testList
        "Required and AtLeast — decided in the handler's planning phase"
        [ test "a handler run refuses while planning, before anything performs" {
              let registry =
                  bounded
                      [ ServerConstraintClause.Required "count"
                        ServerConstraintClause.AtLeast("count", 2) ]
                      "ApplyOps"

              let world = World()
              let absent = runIn registry world (handlerOf [ Publish "origin" ])
              Expect.isFalse absent.Committed "no count named"
              Expect.isEmpty world.Invocations "the performer was never asked"

              Expect.equal
                  absent.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", "argument-required:count") ]
                  "refused naming the Required clause's argument"

              let world' = World()
              let low = runIn registry world' (handlerOf [ Times(1, [ Publish "origin" ]) ])
              Expect.isFalse low.Committed "one is below the floor"
              Expect.isEmpty world'.Invocations "the performer was never asked"

              Expect.equal
                  low.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", "argument-not-allowed:count") ]
                  "refused under the floor's token"

              let world'' = World()
              let admitted = runIn registry world'' (handlerOf [ Times(2, [ Publish "origin" ]) ])
              Expect.isTrue admitted.Committed "two is at the floor"
              Expect.equal world''.Published.Length 2 "and both ran"
          } ]

let private document =
    testList
        "the demanded document carries both clauses"
        [ test "both ride the document at version 14 and read back clause for clause" {
              let projection =
                  ServerDemanded.ofHandler witness (handlerOf [ Times(3, [ Publish "origin" ]) ])
                  |> ServerDemanded.withConstraints (
                      bounded
                          [ ServerConstraintClause.Required "count"
                            ServerConstraintClause.AtLeast("count", 1) ]
                          "ApplyOps"
                  )

              let encoded = Demanded.encode projection

              Expect.equal
                  Demanded.Version
                  16
                  "the version: 14 when the two clauses moved it, 16 since the prefix clause (Phase 2830)"

              Expect.stringContains encoded "\"version\":16" "carried in the document"

              Expect.stringContains
                  encoded
                  "[{\"clause\":\"atLeast\",\"argument\":\"count\",\"limit\":1},{\"clause\":\"required\",\"argument\":\"count\"}]"
                  "both clauses, in the canonical clause order rather than the declared one"

              match Demanded.decode encoded with
              | Ok read -> Expect.equal read projection "read back to the same projection"
              | Error failure -> failtestf "the document does not read back: %A" failure
          }

          test "a malformed clause is refused at its member" {
              let projection =
                  ServerDemanded.ofHandler witness (handlerOf [ Times(3, [ Publish "origin" ]) ])
                  |> ServerDemanded.withConstraints (
                      bounded
                          [ ServerConstraintClause.Required "count"
                            ServerConstraintClause.AtLeast("count", 1) ]
                          "ApplyOps"
                  )

              let encoded = Demanded.encode projection

              let stringLimit = encoded.Replace("\"limit\":1}", "\"limit\":\"1\"}")

              match Demanded.decode stringLimit with
              | Ok _ -> failtest "a floor that is not an integer was read"
              | Error failure -> Expect.stringContains failure.Field "limit" "refused at the limit"

              let strayMember =
                  encoded.Replace(
                      "{\"clause\":\"required\",\"argument\":\"count\"}",
                      "{\"clause\":\"required\",\"argument\":\"count\",\"limit\":1}"
                  )

              match Demanded.decode strayMember with
              | Ok _ -> failtest "a required clause carrying a limit was read"
              | Error failure -> Expect.stringContains failure.Field "limit" "refused at the undeclared member"
          } ]

/// Phase 2440 (D59): the server placement's check reads the effect and decides
/// it with `Fuaran.Program.Bounded.ArgumentPolicy.check` — the check a leaf
/// witness calls directly. Over every clause set below and every argument
/// object, the two answer the same verdict, so the same token.
let private sameCheck =
    testList
        "the server placement decides with the check beside the clauses (Phase 2440)"
        [ test "the server's verdict is the Bounded check's, clause set by clause set and argument by argument" {
              let clauseSets =
                  [ [ ServerConstraintClause.Required "minutes"
                      ServerConstraintClause.AtLeast("minutes", 1) ]
                    [ ServerConstraintClause.AtMost("minutes", 5)
                      ServerConstraintClause.AtLeast("minutes", 2) ]
                    [ ServerConstraintClause.AllowList("minutes", [ "1"; "3" ])
                      ServerConstraintClause.DenyList("minutes", [ "3" ]) ]
                    [ ServerConstraintClause.Ceiling 12; ServerConstraintClause.Label "heat" ]
                    [ ServerConstraintClause.PerWindow(1, 60) ]
                    [ ServerConstraintClause.Required "minutes"; ServerConstraintClause.Dwell 0 ] ]

              let argumentSets =
                  [ []
                    [ "minutes", JInt 0 ]
                    [ "minutes", JInt 1 ]
                    [ "minutes", JInt 3 ]
                    [ "minutes", JInt 6 ]
                    [ "minutes", JStr "05" ]
                    [ "minutes", JStr "ten" ]
                    [ "minutes", JBool true ]
                    [ "other", JStr "a long enough value" ] ]

              for clauses in clauseSets do
                  for args in argumentSets do
                      let server = checkArgs (bounded clauses "host:heat") args
                      let payload = JObj args

                      let core =
                          ArgumentPolicy.check
                              WindowedLimiter.unjudgeable
                              "host:heat"
                              clauses
                              (ArgumentPolicy.ofObject payload)
                              (System.Text.Encoding.UTF8.GetByteCount(ProgramWire.render payload))

                      Expect.equal server core $"%A{clauses} over %A{args}"
          } ]

[<Tests>]
let tests =
    testList "a floor and an opt-in Required clause (Phase 2262, D55)" [ required; document; sameCheck ]
