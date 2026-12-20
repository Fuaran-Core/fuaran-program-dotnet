module Fuaran.Program.Tests.AtMostTests

// ─── R2: a ceiling clause bounds a number via host-installed Fuaran.Policy (Phase 1982; Phase 3080, D108) ───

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

let private polling (count: int) : Handler<Nothing, FileOp> =
    { Name = "poll"
      Stages = [ Effect(ServerEffect.ApplyOps [ Times(count, [ Publish "origin" ]) ]) ] }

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

[<Tests>]
let tests =
    let ninety = bounded [ PolicyClause.AtMost("count", 90L) ] "ApplyOps"

    testList
        "a ceiling clause on a number (Phase 1982, R2; Phase 3080)"
        [ test "AtMost(count, 90) admits a repeat of 90 and refuses 91 before anything performs" {
              let world = World()
              let admitted = runIn ninety world (polling 90)
              Expect.isTrue admitted.Committed "90 is at the limit"
              Expect.equal world.Published.Length 90 "and all ninety ran"

              let world' = World()
              let refused = runIn ninety world' (polling 91)
              Expect.isFalse refused.Committed "91 is over it"
              Expect.isEmpty world'.Invocations "the performer was never asked"

              Expect.equal
                  refused.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", "argument-not-allowed:count") ]
                  "refused while planning, naming the argument and never the value"
          }

          test "the canonical Fuaran.Policy document rides the demanded document and round-trips through PolicyCodec" {
              let projection =
                  ServerDemanded.ofHandler witness (polling 3) |> ServerDemanded.withPolicy ninety

              let document = Demanded.encode projection

              Expect.stringContains
                  document
                  "{\"$type\":\"atMost\",\"argument\":\"count\",\"limit\":90}"
                  "the Fuaran.Policy atMost clause, canonically encoded"

              match Demanded.decode document with
              | Ok read ->
                  Expect.equal read projection "read back to the same projection"

                  match read.Server with
                  | Some srv ->
                      match PolicyCodec.decodeDocument srv.Policies.[0] with
                      | Ok decodedDoc ->
                          Expect.equal
                              decodedDoc.Actions.[0].Clauses
                              [ PolicyClause.AtMost("count", 90L) ]
                              "PolicyCodec decodes the exact AtMost clause back"
                      | Error e -> failtestf "PolicyCodec refused: %s" e
                  | None -> failtest "missing server tier"
              | Error failure -> failtestf "the document does not read back: %A" failure

              let malformed =
                  document.Replace(
                      "{\"$type\":\"atMost\",\"argument\":\"count\",\"limit\":90}",
                      "{\"$type\":\"atMost\",\"argument\":\"count\",\"limit\":\"90\"}"
                  )

              match Demanded.decode malformed with
              | Ok read ->
                  match read.Server with
                  | Some srv ->
                      Expect.isError
                          (PolicyCodec.decodeDocument srv.Policies.[0])
                          "host's PolicyCodec refuses a string max on the carried opaque policy document"
                  | None -> failtest "missing server tier"
              | Error _ -> ()
          } ]
