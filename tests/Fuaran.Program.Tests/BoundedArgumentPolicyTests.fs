module Fuaran.Program.Tests.BoundedArgumentPolicyTests

// ─── The argument-policy check, beside its clauses (Phase 2440, D59; Phase 3203, D107) ─
//
// Cross-host clause, shape, prefix and windowed parity rows now live in the
// specification's shared `wire-fixtures/argument-policy/vectors.json` corpus
// and are certified in `ArgumentPolicyConformanceTests`. What remains here are
// the .NET-specific unit contracts that cannot ride a JSON fixture:
//
//   1. `ArgumentPolicy.ofObject`'s F# `EffectArguments` record (`Values` and
//      `Uncheckable`, in member order) and its non-object fallback;
//   2. `WindowedLimiter`'s F# `WindowedLimit` record handoff and direct
//      `ArgumentPolicy.quantityOf` saturation;
//   3. in-process IEEE-754 non-finite floats (`nan`, `infinity`, `-infinity`),
//      which RFC 8259 JSON text cannot spell, refused as `UnexpectedArgType`;
//   4. `Fuaran.Program.Bounded`'s standalone assembly reference boundary.

open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded

let private inProcess =
    testList
        "in-process F# contracts and non-JSON IEEE-754 floats"
        [ test "ofObject produces EffectArguments in member order and returns empty pairs for a non-object" {
              Expect.equal
                  (ArgumentPolicy.ofObject (
                      JObj
                          [ "a", JStr "x"
                            "b", JInt 7
                            "c", JBool true
                            "d", JFloat 1.5
                            "e", JObj [ "f", JInt 1 ]
                            "g", JFloat 3e9
                            "h", JArr [] ]
                  ))
                  { Values = [ "a", "x"; "b", "7"; "g", "3000000000" ]
                    Uncheckable = [ "c"; "d"; "e"; "h" ] }
                  "readable strings and whole numbers in Values, uncheckable member names in Uncheckable"

              Expect.equal
                  (ArgumentPolicy.ofObject (JArr [ JInt 1 ]))
                  (ArgumentPolicy.ofPairs [])
                  "a non-object names nothing"
          }

          test "the limiter receives the capability, the folded WindowedLimit record, and the summed quantity" {
              let mutable seen = None

              let limiter: WindowedLimiter =
                  fun capability limit quantity ->
                      seen <- Some(capability, limit, quantity)
                      Ok()

              let clauses =
                  [ ServerConstraintClause.QuantityPerWindow("kwh", 100, 3600)
                    ServerConstraintClause.PerWindow(2, 60) ]

              Expect.isOk
                  (ArgumentPolicy.check
                      limiter
                      "host:heat"
                      clauses
                      (ArgumentPolicy.ofPairs [ "kwh", "4"; "kwh", "6" ])
                      0)
                  "admitted"

              Expect.equal
                  seen
                  (Some(
                      "host:heat",
                      { Count = Some(2, 60)
                        Quantity = Some("kwh", 100, 3600)
                        Dwell = None },
                      10L
                  ))
                  "one call with the folded WindowedLimit record and summed quantity"

              let tenHuge = [ for _ in 1..10 -> "kwh", "999999999999999999" ]
              Expect.equal (ArgumentPolicy.quantityOf tenHuge "kwh") (Ok System.Int64.MaxValue) "quantityOf saturates"
          }

          test "in-process IEEE-754 non-finite floats (NaN, +Infinity, -Infinity) fail closed on every argument clause" {
              let nonFinite = [ JFloat nan; JFloat infinity; JFloat -infinity ]

              let clauses =
                  [ [ ServerConstraintClause.AtMost("n", 100) ]
                    [ ServerConstraintClause.AtLeast("n", 0) ]
                    [ ServerConstraintClause.AllowList("n", [ "NaN"; "Infinity" ]) ]
                    [ ServerConstraintClause.DenyList("n", [ "admin" ]) ]
                    [ ServerConstraintClause.AllowPrefix("n", [ "safe/" ]) ]
                    [ ServerConstraintClause.Required "n" ]
                    [ ServerConstraintClause.QuantityPerWindow("n", 100, 3600) ] ]

              for declared in clauses do
                  for value in nonFinite do
                      let verdict =
                          ArgumentPolicy.check
                              (fun _ _ _ -> Ok())
                              "host:heat"
                              declared
                              (ArgumentPolicy.ofObject (JObj [ "n", value ]))
                              0
                          |> Result.mapError ArgumentPolicy.describe

                      Expect.equal verdict (Error "argument-type-unexpected:n") $"%A{declared} over %A{value}"
          } ]

let private placement =
    testList
        "the check needs no server package"
        [ test "Fuaran.Program.Bounded references no other Fuaran.Program package" {
              let referenced =
                  typeof<ServerConstraintClause>.Assembly.GetReferencedAssemblies()
                  |> Array.map (fun name -> name.Name)
                  |> Array.filter (fun name -> name.StartsWith "Fuaran.Program")

              Expect.isEmpty referenced "the check's package stands alone, so a leaf witness can reference only it"
          } ]

[<Tests>]
let tests =
    testList "the argument-policy check beside its clauses (Phase 2440, D59; Phase 3203, D107)" [ inProcess; placement ]
