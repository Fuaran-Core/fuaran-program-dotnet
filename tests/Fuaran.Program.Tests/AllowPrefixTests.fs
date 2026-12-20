module Fuaran.Program.Tests.AllowPrefixTests

// ─── A path bounded by its prefix via host-installed Fuaran.Policy (Phase 2830, D80; Phase 3080, D108) ─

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
        "AllowPrefix — decided in the handler's planning phase via Fuaran.Policy"
        [ test "a handler run refuses while planning, before anything performs" {
              let registry =
                  bounded [ PolicyClause.AllowPrefix("path", [ "notes/archive/" ]) ] "ApplyOps"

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
        "the demanded document carries the canonical Fuaran.Policy document by value"
        [ test
              "it rides the document at version 17 under server.policies, its prefixes sorted, and decodes back through PolicyCodec" {
              let registry =
                  bounded
                      [ PolicyClause.AllowPrefix("path", [ "notes/inbox/"; "notes/archive/" ])
                        PolicyClause.Required "path" ]
                      "ApplyOps"

              let projection =
                  ServerDemanded.ofHandler witness (handlerOf [ Write("notes/archive/x.md", "x") ])
                  |> ServerDemanded.withPolicy registry

              let encoded = Demanded.encode projection

              Expect.equal
                  Demanded.Version
                  17
                  "Phase 3080 opaque canonical policy documents move Demanded to version 17"

              Expect.stringContains encoded "\"version\":17" "carried in the document"

              Expect.stringContains
                  encoded
                  "{\"$type\":\"allowPrefix\",\"argument\":\"path\",\"prefixes\":[\"notes/inbox/\",\"notes/archive/\"]}"
                  "allowPrefix clause canonically encoded by Fuaran.Policy.PolicyCodec"

              match Demanded.decode encoded with
              | Ok read ->
                  Expect.equal read projection "read back to the same projection"

                  match read.Server with
                  | Some srv ->
                      Expect.hasLength srv.Policies 1 "one canonical policy document carried"
                      Expect.isOk (PolicyCodec.decodeDocument srv.Policies.[0]) "decodes cleanly through Fuaran.Policy"
                  | None -> failtest "missing server tier"
              | Error failure -> failtestf "the document does not read back: %A" failure

              // Reordering object keys inside an opaque policy violates CrossHost canonical JSON.
              let uncanonicalKeys =
                  encoded.Replace(
                      "\"formatVersion\":1,\"hostCeiling\"",
                      "\"hostCeiling\":{\"kind\":\"unbounded\"},\"formatVersion\":1,\"_dup\""
                  )

              if uncanonicalKeys <> encoded then
                  match Demanded.decode uncanonicalKeys with
                  | Ok _ -> failtest "a non-canonical policy object was read"
                  | Error failure -> Expect.equal failure.Defect DemandedDefect.NotCanonical "refused as not canonical"

              let nonObjectPolicy =
                  match projection.Server with
                  | Some srv ->
                      let firstJson = Canonical.write Rendering.CrossHost srv.Policies.[0]
                      encoded.Replace("\"policies\":[" + firstJson + "]", "\"policies\":[\"not-an-object\"]")
                  | None -> failwith "expected server tier"

              match Demanded.decode nonObjectPolicy with
              | Ok _ -> failtest "a string entry in server.policies was read"
              | Error failure ->
                  Expect.equal failure.Defect DemandedDefect.WrongType "non-object policy entry refused"
                  Expect.equal failure.Field "server.policies[0]" "at server.policies[0]"
          }

          test "a reader of the previous version refuses the document whole" {
              let encoded =
                  ServerDemanded.ofHandler witness (handlerOf [ Write("notes/archive/x.md", "x") ])
                  |> Demanded.encode

              match Demanded.decode (encoded.Replace("\"version\":17", "\"version\":16")) with
              | Ok _ -> failtest "a version-16 document was read"
              | Error failure -> Expect.equal failure.Defect DemandedDefect.UnknownVersion "refused by version"
          } ]

[<Tests>]
let tests =
    testList "Phase 2830 / Phase 3080 - AllowPrefix via Fuaran.Policy" [ gate; document ]
