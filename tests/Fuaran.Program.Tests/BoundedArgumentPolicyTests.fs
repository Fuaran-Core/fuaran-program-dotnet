module Fuaran.Program.Tests.BoundedArgumentPolicyTests

// ─── Host-installed Fuaran.Policy over Core's context+grant seam (Phase 2440, Phase 3203, Phase 3080 / D108) ─
//
// Cross-host §10.11 clause, shape, prefix and windowed vectors live in
// `wire-fixtures/argument-policy/vectors.json` (`ArgumentPolicyConformanceTests`).
// This suite certifies the .NET-specific and 3-way Core seam contracts over
// host-installed `Fuaran.Policy` (`0.1.0`):
//
//   1. in-process IEEE-754 non-finite floats (`nan`, `infinity`, `-infinity`)
//      fail closed (`argument-type-unexpected`) on every argument clause;
//   2. client `EffectRegistry` with host-installed `Fuaran.Policy` egress
//      policy projects destination denials onto §5.3 `DestinationRefused` and
//      non-destination denials onto `GateRefused`;
//   3. three-way `PolicyDecision.NeedsApproval` + single-use Core `Grant`
//      (`Grant.ofInvocation`) on both `ServerEffectRegistry` (`Handler.runWith`)
//      and client `EffectRegistry` (`decideWith` / `performWith`), including
//      injective invocation binding, `Grant` inability to lift `Deny`, and
//      monotone `addPolicyGate` tightening;
//   4. `Fuaran.Program.Bounded`'s standalone assembly reference boundary.

open Expecto
open Fuaran.Core
open Fuaran.Compute
open Fuaran.Policy
open Fuaran.Program.Bounded
open Fuaran.Program.Runtime
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

type private ClientFetch =
    | Fetch of url: string * destination: RequestDestination * originLabel: string option
    | BeepClient of volume: int

let private clientWitness: EffectWitness<ClientFetch> =
    { Kind =
        function
        | Fetch _ -> "Fetch"
        | BeepClient _ -> "Beep"
      Destination =
        function
        | Fetch(_, _, label) -> label
        | BeepClient _ -> None
      Encode =
        function
        | Fetch(url, _, _) -> Canonical.write Rendering.CrossHost (JObj [ "kind", JStr "Fetch"; "url", JStr url ])
        | BeepClient v -> Canonical.write Rendering.CrossHost (JObj [ "kind", JStr "Beep"; "volume", JInt v ])
      Decode =
        fun _ ->
            Error
                { Class = "unknown-effect-arm"
                  Detail = "test witness decodes nothing" } }

let private inProcess =
    testList
        "in-process non-JSON IEEE-754 floats and host-argument normalization"
        [ test "normalizeHostArguments converts whole-integer floats in int64 range and preserves uncheckable shapes" {
              let normalized =
                  ServerEffectInvocation.normalizeHostArguments (
                      JObj
                          [ "a", JStr "x"
                            "b", JInt 7
                            "c", JBool true
                            "d", JFloat 1.5
                            "g", JFloat 3e9 ]
                  )

              Expect.equal
                  normalized
                  (JObj
                      [ "a", JStr "x"
                        "b", JInt 7
                        "c", JBool true
                        "d", JFloat 1.5
                        "g", JStr "3000000000" ])
                  "whole-integer float outside int32 becomes canonical decimal string"

              Expect.equal
                  (PolicyHost.prepareHostArgs (JArr [ JInt 1 ]))
                  (JObj [])
                  "a non-object prepares to an empty argument object for Fuaran.Policy"
          }

          test "in-process IEEE-754 non-finite floats (NaN, +Infinity, -Infinity) fail closed on every argument clause" {
              let nonFinite = [ JFloat nan; JFloat infinity; JFloat -infinity ]

              let clauses =
                  [ [ PolicyClause.AtMost("n", 100L) ]
                    [ PolicyClause.AtLeast("n", 0L) ]
                    [ PolicyClause.AllowList("n", [ "NaN"; "Infinity" ]) ]
                    [ PolicyClause.DenyList("n", [ "admin" ]) ]
                    [ PolicyClause.AllowPrefix("n", [ "safe/" ]) ]
                    [ PolicyClause.Required "n" ]
                    [ PolicyClause.QuantityPerWindow("host:heat", "n", 100L, 3600) ] ]

              for declared in clauses do
                  let registry =
                      ServerEffectRegistry.denyAll
                      |> ServerEffectRegistry.permissive
                      |> PolicyHost.constrain "host:heat" declared
                      |> ServerEffectRegistry.withStatePort (fun _ validate _ -> validate None)

                  for value in nonFinite do
                      let verdict =
                          ServerEffectRegistry.decideEffect
                              witness.State
                              registry
                              (ServerEffect.HostCall("heat", JObj [ "n", value ], None))

                      Expect.equal verdict (Error "argument-type-unexpected:n") $"%A{declared} over %A{value}"
          } ]

let private clientEgress =
    testList
        "client EffectRegistry with host-installed Fuaran.Policy egress rules"
        [ test "ExactHost, HostSuffix, Local, NonNetwork, and Rejected URLs project onto §5.3 DestinationRefused" {
              let policy: PolicyDocument =
                  { FormatVersion = 1
                    PolicyId = "client-egress-test"
                    PermitUndeclared = false
                    HostCeiling = EffectCeiling.Unbounded
                    RequireApprovalClasses = []
                    PrincipalCeilings = []
                    Egress =
                      { AllowAnyOrigin = false
                        AllowLocal = true
                        AllowNonNetwork = false
                        Rules =
                          [ { Actions = [ "Fetch" ]
                              Origin = DestinationPattern.ExactHost "api.example.test" }
                            { Actions = [ "Fetch" ]
                              Origin = DestinationPattern.HostSuffix "cdn.example.test" } ] }
                    Actions =
                      [ { ActionId = "Fetch"
                          Classes = []
                          RequireApproval = false
                          Clauses = [] } ] }

              let registry =
                  EffectRegistry.denyAll<unit, ClientFetch>
                  |> EffectRegistry.register "Fetch" ignore
                  |> PolicyHost.installClientDocument
                      (fun () kind eff ->
                          let dest =
                              match eff with
                              | Fetch(_, d, _) -> d
                              | BeepClient _ -> RequestDestination.Absent

                          { Principal = PolicyHost.defaultPrincipal
                            Action = { Id = kind; Classes = [] }
                            Resource = PolicyHost.defaultResource
                            Context =
                              { Arguments = JObj []
                                Destination = dest
                                PayloadBytes = 0
                                Now = None
                                ProgramAuthor = None }
                            WindowCounters = Map.empty
                            Grant = None
                            ConsumedGrantIds = Set.empty })
                      policy

              Expect.isNone
                  (EffectRegistry.decide
                      clientWitness
                      registry
                      (Fetch(
                          "https://api.example.test/v1",
                          RequestDestination.Remote "api.example.test",
                          Some "api.example.test"
                      )))
                  "exact host admitted"

              Expect.isNone
                  (EffectRegistry.decide
                      clientWitness
                      registry
                      (Fetch(
                          "https://img.cdn.example.test/a.png",
                          RequestDestination.Remote "img.cdn.example.test",
                          Some "img.cdn.example.test"
                      )))
                  "host suffix admitted"

              Expect.isNone
                  (EffectRegistry.decide
                      clientWitness
                      registry
                      (Fetch("/items", RequestDestination.Local, Some "local")))
                  "local destination admitted"

              let evilDenial =
                  EffectRegistry.decide
                      clientWitness
                      registry
                      (Fetch("https://evil.test/steal", RequestDestination.Remote "evil.test", Some "evil.test"))

              Expect.equal
                  evilDenial
                  (Some(EffectDenial.DestinationRefused("Fetch", "evil.test")))
                  "undeclared remote host projects onto DestinationRefused carrying only the origin label"

              Expect.equal
                  (EffectDenial.encodeWire (Option.get evilDenial))
                  "{\"$type\":\"GateRefused\",\"capability\":\"Fetch\",\"origin\":\"evil.test\"}"
                  "§5.3 canonical wire projection preserved"

              Expect.equal
                  (EffectRegistry.decide
                      clientWitness
                      registry
                      (Fetch("mailto:ops@example.test", RequestDestination.NonNetwork "mailto", Some "mailto")))
                  (Some(EffectDenial.DestinationRefused("Fetch", "mailto")))
                  "disallowed non-network scheme projects onto DestinationRefused"

              Expect.equal
                  (EffectRegistry.decide
                      clientWitness
                      registry
                      (Fetch("javascript:alert(1)", RequestDestination.Rejected, Some "rejected")))
                  (Some(EffectDenial.DestinationRefused("Fetch", "rejected")))
                  "rejected URL floor projects onto DestinationRefused"

              Expect.equal
                  (EffectRegistry.decide clientWitness registry (BeepClient 3))
                  (Some(EffectDenial.Unregistered "Beep"))
                  "unregistered capability stays Unregistered"
          } ]

let private threeWayAndGrants =
    testList
        "Core 3-way NeedsApproval and single-use Grant over Fuaran.Policy (fuaran-core#638)"
        [ test
              "ServerEffectRegistry: NeedsApproval halts without Grant, lifts to Allow with matching Grant, refuses wrong-invocation Grant, and Grant never lifts Deny" {
              let policy: PolicyDocument =
                  { FormatVersion = 1
                    PolicyId = "server-approval-test"
                    PermitUndeclared = false
                    HostCeiling = EffectCeiling.Unbounded
                    RequireApprovalClasses = [ "destructive" ]
                    PrincipalCeilings = []
                    Egress =
                      { AllowAnyOrigin = true
                        AllowLocal = true
                        AllowNonNetwork = true
                        Rules = [] }
                    Actions =
                      [ { ActionId = "host:purge"
                          Classes = [ "destructive" ]
                          RequireApproval = true
                          Clauses = [ PolicyClause.AllowList("bucket", [ "temp"; "staging" ]) ] } ] }

              let performed = ref 0

              let baseRegistry =
                  ServerEffectRegistry.denyAll
                  |> ServerEffectRegistry.register "purge" (fun _ ->
                      performed.Value <- performed.Value + 1
                      Ok(JStr "purged"))
                  |> ServerEffectRegistry.permissive
                  |> PolicyHost.installDocument
                      (fun _ -> RequestDestination.Absent)
                      (fun cap -> if cap = "host:purge" then [ "destructive" ] else [])
                      policy

              let emptyStore: ServerStore<ToyNode, ToyStore> =
                  { Tree =
                      { Id = "root"
                        Label = Const(JStr "root")
                        Handlers = []
                        Children = [] }
                    Bindings = Map.empty }

              let purgeTempEff =
                  ServerEffect.HostCall("purge", JObj [ "bucket", JStr "temp" ], None)

              let purgeStagingEff =
                  ServerEffect.HostCall("purge", JObj [ "bucket", JStr "staging" ], None)

              let purgeProdEff =
                  ServerEffect.HostCall("purge", JObj [ "bucket", JStr "prod" ], None)

              let mkHandler eff : Handler<ToyAction, ToyOp> =
                  { Name = "purge-handler"
                    Stages = [ Effect eff ] }

              let runWith reg eff =
                  Handler.runWith
                      witness
                      reg
                      OpPerformance.InMemory
                      DataFrame.noResolve
                      "root"
                      (mkHandler eff)
                      emptyStore

              // 1. Ungranted NeedsApproval halts during planning before any performer runs.
              let ungranted = runWith baseRegistry purgeTempEff
              Expect.isFalse ungranted.Committed "ungranted NeedsApproval halts"
              Expect.equal performed.Value 0 "no performer ran"

              Expect.equal
                  ungranted.Diagnostics
                  [ ServerDiagnostic.Failed("host:purge", "approval-required:server-approval-test") ]
                  "names the policy requiring approval"

              // 2. Grant minted for a DIFFERENT invocation (bucket=staging) does NOT lift bucket=temp.
              let stagingGrant = PolicyHost.grantForServerEffect witness.State purgeStagingEff

              let mismatched =
                  runWith (ServerEffectRegistry.withGrant stagingGrant baseRegistry) purgeTempEff

              Expect.isFalse mismatched.Committed "grant for another invocation refuses"
              Expect.equal performed.Value 0 "still zero performs"

              // 3. Matching Grant for bucket=temp lifts NeedsApproval to Allow and commits.
              let tempGrant = PolicyHost.grantForServerEffect witness.State purgeTempEff

              let approved =
                  runWith (ServerEffectRegistry.withGrant tempGrant baseRegistry) purgeTempEff

              Expect.isTrue approved.Committed "matching single-use Grant lifts NeedsApproval to Allow"
              Expect.equal performed.Value 1 "performer ran once"

              // 4. Grant NEVER lifts a Deny (bucket=prod violates AllowList -> Deny).
              let prodGrant = PolicyHost.grantForServerEffect witness.State purgeProdEff

              let deniedDespiteGrant =
                  runWith (ServerEffectRegistry.withGrant prodGrant baseRegistry) purgeProdEff

              Expect.isFalse deniedDespiteGrant.Committed "Grant never lifts a Deny"
              Expect.equal performed.Value 1 "performer did not run on denied invocation"

              // 5. Secondary addPolicyGate only tightens (Allow + Deny = Deny even with Grant).
              let tightened =
                  baseRegistry
                  |> ServerEffectRegistry.withGrant tempGrant
                  |> ServerEffectRegistry.addPolicyGate (
                      PolicyGate.ignoringContext "emergency-freeze" (fun _ _ -> PolicyDecision.deny "frozen")
                  )

              let frozenOut = runWith tightened purgeTempEff
              Expect.isFalse frozenOut.Committed "secondary gate tightens over primary Allow"

              Expect.equal
                  frozenOut.Diagnostics
                  [ ServerDiagnostic.Failed("host:purge", "frozen") ]
                  "secondary denial surfaces"
          }

          test "Client EffectRegistry: NeedsApproval refuses without Grant and performs with matching Grant" {
              let policy: PolicyDocument =
                  { FormatVersion = 1
                    PolicyId = "client-approval-test"
                    PermitUndeclared = false
                    HostCeiling = EffectCeiling.Unbounded
                    RequireApprovalClasses = []
                    PrincipalCeilings = []
                    Egress =
                      { AllowAnyOrigin = true
                        AllowLocal = true
                        AllowNonNetwork = true
                        Rules = [] }
                    Actions =
                      [ { ActionId = "Beep"
                          Classes = []
                          RequireApproval = true
                          Clauses = [] } ] }

              let mutable ran = 0
              let denials = System.Collections.Generic.List<EffectDenial>()

              let registry =
                  EffectRegistry.denyAll<unit, ClientFetch>
                  |> EffectRegistry.register "Beep" (fun _ -> ran <- ran + 1)
                  |> EffectRegistry.onDenied denials.Add
                  |> PolicyHost.installClientDocument
                      (fun () kind _ ->
                          { Principal = PolicyHost.defaultPrincipal
                            Action = { Id = kind; Classes = [] }
                            Resource = PolicyHost.defaultResource
                            Context =
                              { Arguments = JObj []
                                Destination = RequestDestination.Absent
                                PayloadBytes = 0
                                Now = None
                                ProgramAuthor = None }
                            WindowCounters = Map.empty
                            Grant = None
                            ConsumedGrantIds = Set.empty })
                      policy

              let beep2 = BeepClient 2
              let beep5 = BeepClient 5

              EffectRegistry.perform clientWitness registry beep2
              Expect.equal ran 0 "ungranted client NeedsApproval did not perform"
              Expect.equal (List.ofSeq denials) [ EffectDenial.GateRefused "Beep" ] "recorded GateRefused"

              let wrongGrant = PolicyHost.grantForClientEffect clientWitness beep5
              EffectRegistry.performWith clientWitness () (Some wrongGrant) registry beep2
              Expect.equal ran 0 "wrong-payload grant did not lift"

              let rightGrant = PolicyHost.grantForClientEffect clientWitness beep2
              EffectRegistry.performWith clientWitness () (Some rightGrant) registry beep2
              Expect.equal ran 1 "matching grant lifted client NeedsApproval and performed"
          } ]

let private placement =
    testList
        "the Bounded package stands alone"
        [ test "Fuaran.Program.Bounded references no other Fuaran.Program package and no Policy/Trust/UI package" {
              let referenced =
                  typeof<DemandedProjection>.Assembly.GetReferencedAssemblies()
                  |> Array.map (fun name -> name.Name)
                  |> Array.filter (fun name ->
                      name.StartsWith "Fuaran.Program"
                      || name.StartsWith "Fuaran.Policy"
                      || name.StartsWith "Fuaran.Trust"
                      || name.StartsWith "Fuaran.UI")

              Expect.isEmpty referenced "Fuaran.Program.Bounded depends only on substrate packages"
          } ]

[<Tests>]
let tests =
    testList
        "host-installed Fuaran.Policy over Core's context+grant seam (Phase 2440, Phase 3203, Phase 3080)"
        [ inProcess; clientEgress; threeWayAndGrants; placement ]
