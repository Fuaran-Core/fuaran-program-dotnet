module Fuaran.Program.Tests.ArgumentFloorTests

// ─── A floor and an opt-in Required clause via host-installed Fuaran.Policy (Phase 2262, D55; Phase 3080, D108) ───

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Policy
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.VerbDomain

let private bounded (clauses: PolicyClause list) (capability: string) : ServerEffectRegistry =
    ServerEffectRegistry.permissive ServerEffectRegistry.denyAll
    |> PolicyHost.constrain capability clauses

let private checkArgs (registry: ServerEffectRegistry) (args: (string * JVal) list) =
    ServerEffectRegistry.decideEffect witness.State registry (ServerEffect.HostCall("heat", JObj args, None))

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
        "Required and AtLeast — decided in the handler's planning phase via Fuaran.Policy"
        [ test "a handler run refuses while planning, before anything performs" {
              let registry =
                  bounded [ PolicyClause.Required "count"; PolicyClause.AtLeast("count", 2L) ] "ApplyOps"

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
        "the demanded document carries both clauses inside server.policies"
        [ test "both ride the document at version 17 and decode back through Fuaran.Policy.PolicyCodec" {
              let projection =
                  ServerDemanded.ofHandler witness (handlerOf [ Times(3, [ Publish "origin" ]) ])
                  |> ServerDemanded.withPolicy (
                      bounded [ PolicyClause.Required "count"; PolicyClause.AtLeast("count", 1L) ] "ApplyOps"
                  )

              let encoded = Demanded.encode projection

              Expect.equal Demanded.Version 17 "version 17 carries opaque canonical policy documents"
              Expect.stringContains encoded "\"version\":17" "carried in the document"

              Expect.stringContains
                  encoded
                  "{\"$type\":\"required\",\"argument\":\"count\"}"
                  "Required clause canonically encoded"

              Expect.stringContains
                  encoded
                  "{\"$type\":\"atLeast\",\"argument\":\"count\",\"limit\":1}"
                  "AtLeast clause canonically encoded"

              match Demanded.decode encoded with
              | Ok read ->
                  Expect.equal read projection "read back to the same projection"

                  match read.Server with
                  | Some srv ->
                      Expect.isOk (PolicyCodec.decodeDocument srv.Policies.[0]) "decodes cleanly through PolicyCodec"
                  | None -> failtest "missing server tier"
              | Error failure -> failtestf "the document does not read back: %A" failure
          }

          test "a policy document containing null is refused by Demanded.decode" {
              let projection =
                  ServerDemanded.ofHandler witness (handlerOf [ Times(3, [ Publish "origin" ]) ])
                  |> ServerDemanded.withPolicy (
                      bounded [ PolicyClause.Required "count"; PolicyClause.AtLeast("count", 1L) ] "ApplyOps"
                  )

              let encoded = Demanded.encode projection
              let withNull = encoded.Replace("\"limit\":1}", "\"limit\":null}")
              Expect.notEqual withNull encoded "probe replacement matched"

              match Demanded.decode withNull with
              | Ok _ -> failtest "a policy carrying null was read"
              | Error failure ->
                  Expect.stringContains failure.Field "server.policies[0]" "refused inside server.policies"
          } ]

let private sameDecision =
    testList
        "decideEffect and decideInvocation agree across every clause set and argument shape"
        [ test "decideEffect matches decideInvocation over HostCall arguments" {
              let clauseSets =
                  [ [ PolicyClause.Required "minutes"; PolicyClause.AtLeast("minutes", 1L) ]
                    [ PolicyClause.AtMost("minutes", 5L); PolicyClause.AtLeast("minutes", 2L) ]
                    [ PolicyClause.AllowList("minutes", [ "1"; "3" ])
                      PolicyClause.DenyList("minutes", [ "3" ]) ]
                    [ PolicyClause.ByteCeiling 12; PolicyClause.Label "heat" ]
                    [ PolicyClause.CountPerWindow("host:heat", 1, 60) ]
                    [ PolicyClause.Required "minutes"; PolicyClause.MinDwell("host:heat", 0) ] ]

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
                  let reg = bounded clauses "host:heat"

                  for args in argumentSets do
                      let eff = ServerEffect.HostCall("heat", JObj args, None)
                      let viaEffect = checkArgs reg args

                      let viaInv =
                          ServerEffectRegistry.decideInvocation reg (ServerEffectInvocation.ofEffect witness.State eff)

                      Expect.equal viaEffect viaInv $"%A{clauses} over %A{args}"
          } ]

[<Tests>]
let tests =
    testList
        "a floor and an opt-in Required clause via Fuaran.Policy (Phase 2262, Phase 3080)"
        [ required; document; sameDecision ]
