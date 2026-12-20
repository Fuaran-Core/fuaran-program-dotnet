module Fuaran.Program.Tests.AllowPrefixTests

// ─── A path bounded by its prefix (Phase 2830, D80; Phase 3203, D107) ─
//
// `AllowPrefix(argument, prefixes)`: a deployer says "anything under
// archive/" without listing a universe read before the run. The matching
// rule (`ArgumentPolicy.underPrefix`, including `..`, empty-segment and NUL
// refusals) and clause parity rows now live in the specification's shared
// `wire-fixtures/argument-policy/vectors.json` corpus (`ArgumentPolicyConformanceTests`);
// this file tests the server handler planning halt and the demanded document.

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.VerbDomain

let private bounded (clauses: ServerConstraintClause list) (capability: string) : ServerEffectRegistry =
    ServerEffectRegistry.permissive ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.constrain capability clauses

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
    { Name = "file"
      Stages = [ Effect(ServerEffect.ApplyOps ops) ] }

let private gate =
    testList
        "AllowPrefix — decided in the handler's planning phase"
        [ test "a handler run refuses while planning, before anything performs" {
              let registry =
                  bounded [ ServerConstraintClause.AllowPrefix("path", [ "notes/archive/" ]) ] "ApplyOps"

              let world = World()

              let refused =
                  runIn registry world (handlerOf [ Write("notes/archive-old/x.md", "archived") ])

              Expect.isFalse refused.Committed "a sibling directory"
              Expect.isEmpty world.Invocations "the performer was never asked"

              Expect.equal
                  refused.Diagnostics
                  [ ServerDiagnostic.Failed("ApplyOps", "argument-not-allowed:path") ]
                  "refused naming the argument"

              let world' = World()

              let admitted =
                  runIn registry world' (handlerOf [ Write("notes/archive/x.md", "archived") ])

              Expect.isTrue admitted.Committed "under the prefix"
          } ]

let private document =
    testList
        "the demanded document carries the clause"
        [ test "it rides the document at version 16, its prefixes sorted, and reads back" {
              let projection =
                  ServerDemanded.ofHandler witness (handlerOf [ Write("notes/archive/x.md", "x") ])
                  |> ServerDemanded.withConstraints (
                      bounded
                          [ ServerConstraintClause.AllowPrefix("path", [ "notes/inbox/"; "notes/archive/" ])
                            ServerConstraintClause.Required "path" ]
                          "ApplyOps"
                  )

              let encoded = Demanded.encode projection

              Expect.equal Demanded.Version 16 "the version the clause moved it to (Phase 2830)"
              Expect.stringContains encoded "\"version\":16" "carried in the document"

              Expect.stringContains
                  encoded
                  "[{\"clause\":\"required\",\"argument\":\"path\"},{\"clause\":\"allowPrefix\",\"argument\":\"path\",\"prefixes\":[\"notes/archive/\",\"notes/inbox/\"]}]"
                  "after every earlier clause, its prefixes a sorted set"

              match Demanded.decode encoded with
              | Ok read -> Expect.equal read projection "read back to the same projection"
              | Error failure -> failtestf "the document does not read back: %A" failure

              let unsorted =
                  encoded.Replace(
                      "\"prefixes\":[\"notes/archive/\",\"notes/inbox/\"]",
                      "\"prefixes\":[\"notes/inbox/\",\"notes/archive/\"]"
                  )

              match Demanded.decode unsorted with
              | Ok _ -> failtest "an unsorted prefix set was read"
              | Error failure -> Expect.equal failure.Defect DemandedDefect.NotCanonical "refused as not canonical"

              let stray =
                  encoded.Replace(
                      "\"prefixes\":[\"notes/archive/\",\"notes/inbox/\"]",
                      "\"prefixes\":[\"notes/archive/\",\"notes/inbox/\"],\"permitted\":[]"
                  )

              match Demanded.decode stray with
              | Ok _ -> failtest "a prefix clause carrying a permitted list was read"
              | Error failure -> Expect.stringContains failure.Field "permitted" "refused at the undeclared member"
          }

          test "a reader of the previous version refuses the document whole" {
              let encoded =
                  ServerDemanded.ofHandler witness (handlerOf [ Write("notes/archive/x.md", "x") ])
                  |> Demanded.encode

              match Demanded.decode (encoded.Replace("\"version\":16", "\"version\":15")) with
              | Ok _ -> failtest "a version-15 document was read"
              | Error failure -> Expect.equal failure.Defect DemandedDefect.UnknownVersion "refused by version"
          } ]

[<Tests>]
let tests = testList "Phase 2830 - AllowPrefix" [ gate; document ]
