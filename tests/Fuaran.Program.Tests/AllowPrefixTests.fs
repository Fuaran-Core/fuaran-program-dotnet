module Fuaran.Program.Tests.AllowPrefixTests

// ─── A path bounded by its prefix (Phase 2830, D80) ──────────────────
//
// `AllowPrefix(argument, prefixes)`: a deployer says "anything under
// archive/" without listing a universe read before the run. The matching
// rule is `ArgumentPolicy.underPrefix`: ordinal on the value as carried, the
// prefix ending at a `/`, and a `..` segment refused rather than normalised.

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.VerbDomain

let private bounded (clauses: ServerConstraintClause list) (capability: string) : ServerEffectRegistry =
    ServerEffectRegistry.permissive ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.constrain capability clauses

let private archive =
    bounded [ ServerConstraintClause.AllowPrefix("path", [ "archive/" ]) ] "host:store"

let private checkArgs (registry: ServerEffectRegistry) (args: (string * JVal) list) =
    ServerArgumentPolicy.check witness.State registry (ServerEffect.HostCall("store", JObj args, None))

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

let private matching =
    testList
        "underPrefix — the matching rule"
        [ test "a value under the prefix is admitted; a sibling, a traversal and an absent separator are not" {
              for prefix, value, expected in
                  [ "archive/", "archive/x", true
                    "archive/", "archive/2026/x.md", true
                    "archive/", "archive/", true
                    "archive", "archive/x", true
                    "archive", "archive", true
                    "archive/", "archive", false
                    "archive/", "archive-old/x", false
                    "archive", "archive-old/x", false
                    "archive", "archivex", false
                    "archive/", "archive/../secrets/x", false
                    "archive/", "archive/x/../../secrets", false
                    "archive/", "archive/..", false
                    "archive/", "archive/x\\..\\..\\secrets", false
                    "archive/", "archive/..x/y", true
                    "archive/", "Archive/x", false
                    "archive/", "/archive/x", false
                    "", "archive/x", false
                    "", "", false ] do
                  Expect.equal (ArgumentPolicy.underPrefix prefix value) expected $"%s{prefix} over %s{value}"
          } ]

/// Phase 3031: the two spellings `..` refusal did not reach. A NUL byte ends
/// the path a C-string performer opens, and an empty segment (`//`) is a
/// second spelling a resolver collapses; both are refused, never cleaned.
/// The same rows are asserted against the Rust port (`tests/server_gate.rs`).
let private canonical =
    testList
        "underPrefix refuses a NUL byte and an empty segment (Phase 3031)"
        [ test "a value with a NUL or two adjacent separators is under no prefix" {
              for prefix, value, expected in
                  [ "/safe/", "/safe//../secret", false
                    "/safe/", "/safe//secret", false
                    "/safe/", "//safe/x", false
                    "/safe/", "/safe/x//y", false
                    "/safe/", "/safe/x\\\\y", false
                    "/safe/", "/safe/x/\\y", false
                    "/safe", "/safe//x", false
                    "/safe/", "/safe/x\u0000", false
                    "/safe/", "/safe/x\u0000/../../secret", false
                    "/safe/", "/safe/\u0000", false
                    "/safe/", "/safe/x/", true
                    "/safe/", "/safe/x/y", true
                    "/", "/x", true
                    "/", "/", true ] do
                  Expect.equal (ArgumentPolicy.underPrefix prefix value) expected $"%s{prefix} over %A{value}"
          }

          test "a NUL or an empty segment is refused under the allow-list's token, naming the argument" {
              let safe =
                  bounded [ ServerConstraintClause.AllowPrefix("path", [ "/safe/" ]) ] "host:store"

              for value in [ "/safe//../secret"; "/safe//x"; "/safe/x\u0000.txt" ] do
                  Expect.equal
                      (checkArgs safe [ "path", JStr value ])
                      (Error(ServerConstraintDefect.OffList "path"))
                      value
          } ]

let private gate =
    testList
        "AllowPrefix — decided in the argument policy's position"
        [ test "under the prefix admits; outside it refuses naming the argument, never the value" {
              Expect.isOk (checkArgs archive [ "path", JStr "archive/2026/x.md" ]) "under archive/"

              for value in [ "archive-old/x"; "archive/../secrets/x"; "archives"; "secrets/x" ] do
                  let verdict = checkArgs archive [ "path", JStr value ]
                  Expect.equal verdict (Error(ServerConstraintDefect.OffList "path")) value

                  match verdict with
                  | Error defect ->
                      let token = ArgumentPolicy.describe defect
                      Expect.equal token "argument-not-allowed:path" "the argument's token"
                      Expect.isFalse (token.Contains value) "the value is never named"
                  | Ok() -> ()
          }

          test "an absent argument is vacuously satisfied, as for AllowList" {
              Expect.isOk (checkArgs archive []) "nothing named"
              Expect.isOk (checkArgs archive [ "other", JStr "secrets/x" ]) "another argument"
          }

          test "every value must be under some prefix; an empty declaration admits none" {
              let two =
                  bounded [ ServerConstraintClause.AllowPrefix("path", [ "archive/"; "inbox/" ]) ] "host:store"

              Expect.isOk (checkArgs two [ "path", JStr "inbox/a"; "path", JStr "archive/b" ]) "both under one"

              Expect.isError
                  (checkArgs two [ "path", JStr "inbox/a"; "path", JStr "secrets/b" ])
                  "one value outside refuses the effect"

              let none = bounded [ ServerConstraintClause.AllowPrefix("path", []) ] "host:store"
              Expect.isError (checkArgs none [ "path", JStr "archive/x" ]) "nothing is under no prefix"
              Expect.isOk (checkArgs none []) "and an absent argument still passes"
          }

          test "a handler run refuses while planning, before anything performs" {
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
let tests =
    testList "Phase 2830 - AllowPrefix" [ matching; canonical; gate; document ]
