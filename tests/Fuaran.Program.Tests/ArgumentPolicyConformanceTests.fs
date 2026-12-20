module Fuaran.Program.Tests.ArgumentPolicyConformanceTests

// ─── Argument-policy conformance, certified from the specification corpus (Phase 3203, D107) ─
//
// `PROGRAM_WIRE.md` §10.11 specifies the eleven-clause argument-policy
// evaluator, its fail-closed reading of every JSON shape, `underPrefix`'s
// refusal of `..`, empty segments and NUL, saturating `quantityOf` arithmetic,
// fixed-window precedence and the eight log-safe refusal tokens, and carries
// the shared vectors in `wire-fixtures/argument-policy/vectors.json`
// (`manifest.json` `policyFamilies` / `policyVectors`).
//
// Every assertion here is driven by `manifest.json` and `vectors.json`:
//
//   1. the manifest declares `argument-policy` in `policyFamilies` and indexes
//      `argument-policy/vectors.json` with its exact SHA-256 digest and vector
//      count, with no trailing newline or CR;
//   2. `vectors.json` parses through `ProgramWire.parseDocument` (§2 strict
//      JSON + §2.5 no-null discipline);
//   3. every vector reproduces the declared admission verdict, refusal token
//      and probed `int64` quantity through `ArgumentPolicy.check` — and, for
//      every host-call `args` vector, identically through
//      `ServerArgumentPolicy.check`;
//   4. the number of vectors run equals the manifest's `count`, every one of
//      the eleven clauses and eight refusal-token prefixes is exercised, and
//   5. mutating an expectation (flipping admission, altering a refusal token,
//      or shifting an expected quantity) turns the certification red.

open System
open System.IO
open System.Security.Cryptography
open System.Text
open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server

type private VectorInput =
    | HostArgs of JVal
    | TextPairs of (string * string) list

type private WindowMode =
    | Unjudgeable
    | Probe
    | Clock of now: int64 * counter: WindowCounter

type private ExpectedOutcome =
    | Admitted of expectedQuantity: int64 option
    | Refused of token: string

type private PolicyVector =
    { Id: string
      Capability: string
      Clauses: ServerConstraintClause list
      Input: VectorInput
      Window: WindowMode
      Outcome: ExpectedOutcome }

type private ManifestPolicyEntry =
    { Id: string
      Family: string
      Witnesses: string list
      Kind: string
      Requires: string
      File: string
      Sha256: string
      Count: int }

let private fieldsOf (what: string) (value: JVal) : (string * JVal) list =
    match value with
    | JObj fields -> fields
    | _ -> failwithf "%s must be a JSON object" what

let private requireAllowed (what: string) (allowed: string list) (fields: (string * JVal) list) : unit =
    for key, _ in fields do
        if not (List.contains key allowed) then
            failwithf "%s carries undeclared member '%s'" what key

let private reqString (what: string) (name: string) (value: JVal) : string =
    match ProgramWire.tryString name value with
    | Some s -> s
    | None -> failwithf "%s has no string '%s'" what name

let private reqInt (what: string) (name: string) (value: JVal) : int =
    match ProgramWire.tryMember name value with
    | Some(JInt n) -> n
    | _ -> failwithf "%s has no 32-bit integer '%s'" what name

let private reqBool (what: string) (name: string) (value: JVal) : bool =
    match ProgramWire.tryMember name value with
    | Some(JBool b) -> b
    | _ -> failwithf "%s has no boolean '%s'" what name

let private reqStrings (what: string) (name: string) (value: JVal) : string list =
    match ProgramWire.tryMember name value with
    | Some(JArr items) ->
        items
        |> List.map (function
            | JStr s -> s
            | _ -> failwithf "%s member '%s' carries a non-string" what name)
    | _ -> failwithf "%s has no string array '%s'" what name

let private reqInt64Text (what: string) (name: string) (value: JVal) : int64 =
    let text = reqString what name value

    match ArgumentPolicy.integerOf text with
    | Some n -> n
    | None ->
        match Int64.TryParse text with
        | true, n when string n = text -> n
        | _ -> failwithf "%s member '%s' ('%s') is not canonical int64 text" what name text

let private decodeClause (where: string) (value: JVal) : ServerConstraintClause =
    let fields = fieldsOf where value
    let kind = reqString where "clause" value

    match kind with
    | "allowList" ->
        requireAllowed where [ "clause"; "argument"; "permitted" ] fields
        ServerConstraintClause.AllowList(reqString where "argument" value, reqStrings where "permitted" value)
    | "denyList" ->
        requireAllowed where [ "clause"; "argument"; "refused" ] fields
        ServerConstraintClause.DenyList(reqString where "argument" value, reqStrings where "refused" value)
    | "ceiling" ->
        requireAllowed where [ "clause"; "bytes" ] fields
        ServerConstraintClause.Ceiling(reqInt where "bytes" value)
    | "label" ->
        requireAllowed where [ "clause"; "label" ] fields
        ServerConstraintClause.Label(reqString where "label" value)
    | "atMost" ->
        requireAllowed where [ "clause"; "argument"; "limit" ] fields
        ServerConstraintClause.AtMost(reqString where "argument" value, reqInt where "limit" value)
    | "atLeast" ->
        requireAllowed where [ "clause"; "argument"; "limit" ] fields
        ServerConstraintClause.AtLeast(reqString where "argument" value, reqInt where "limit" value)
    | "required" ->
        requireAllowed where [ "clause"; "argument" ] fields
        ServerConstraintClause.Required(reqString where "argument" value)
    | "allowPrefix" ->
        requireAllowed where [ "clause"; "argument"; "prefixes" ] fields
        ServerConstraintClause.AllowPrefix(reqString where "argument" value, reqStrings where "prefixes" value)
    | "perWindow" ->
        requireAllowed where [ "clause"; "count"; "window" ] fields
        ServerConstraintClause.PerWindow(reqInt where "count" value, reqInt where "window" value)
    | "quantityPerWindow" ->
        requireAllowed where [ "clause"; "argument"; "quantity"; "window" ] fields

        ServerConstraintClause.QuantityPerWindow(
            reqString where "argument" value,
            reqInt where "quantity" value,
            reqInt where "window" value
        )
    | "dwell" ->
        requireAllowed where [ "clause"; "window" ] fields
        ServerConstraintClause.Dwell(reqInt where "window" value)
    | other -> failwithf "%s names unknown clause '%s'" where other

let private decodeWindow (where: string) (value: JVal option) : WindowMode =
    match value with
    | None -> WindowMode.Unjudgeable
    | Some win ->
        let fields = fieldsOf (where + ".window") win

        match reqString (where + ".window") "mode" win with
        | "probe" ->
            requireAllowed (where + ".window") [ "mode" ] fields
            WindowMode.Probe
        | "clock" ->
            requireAllowed (where + ".window") [ "mode"; "now"; "counter" ] fields
            let now = reqInt64Text (where + ".window") "now" win

            let counterVal =
                match ProgramWire.tryMember "counter" win with
                | Some c -> c
                | None -> failwithf "%s.window missing counter" where

            let cWhere = where + ".window.counter"
            let cFields = fieldsOf cWhere counterVal
            requireAllowed cWhere [ "since"; "count"; "quantitySince"; "quantity"; "last" ] cFields

            let last =
                match ProgramWire.tryMember "last" counterVal with
                | None -> None
                | Some _ -> Some(reqInt64Text cWhere "last" counterVal)

            let counter: WindowCounter =
                { Since = reqInt64Text cWhere "since" counterVal
                  Count = reqInt cWhere "count" counterVal
                  QuantitySince = reqInt64Text cWhere "quantitySince" counterVal
                  Quantity = reqInt64Text cWhere "quantity" counterVal
                  Last = last }

            WindowMode.Clock(now, counter)
        | other -> failwithf "%s.window names unknown mode '%s'" where other

let private decodeOutcome (where: string) (value: JVal) : ExpectedOutcome =
    let oWhere = where + ".outcome"
    let fields = fieldsOf oWhere value

    if reqBool oWhere "admitted" value then
        requireAllowed oWhere [ "admitted"; "expectedQuantity" ] fields

        let expectedQty =
            match ProgramWire.tryMember "expectedQuantity" value with
            | None -> None
            | Some _ -> Some(reqInt64Text oWhere "expectedQuantity" value)

        ExpectedOutcome.Admitted expectedQty
    else
        requireAllowed oWhere [ "admitted"; "refusal" ] fields
        ExpectedOutcome.Refused(reqString oWhere "refusal" value)

let private decodeVector (value: JVal) : PolicyVector =
    let id = reqString "policy vector" "id" value
    let where = "argument-policy/" + id
    let fields = fieldsOf where value
    requireAllowed where [ "id"; "capability"; "clauses"; "args"; "pairs"; "window"; "outcome" ] fields
    let capability = reqString where "capability" value

    if String.IsNullOrEmpty capability then
        failwithf "%s has empty capability" where

    let clauses =
        match ProgramWire.tryMember "clauses" value with
        | Some(JArr items) -> items |> List.mapi (fun i item -> decodeClause $"{where}.clauses[{i}]" item)
        | _ -> failwithf "%s has no clauses array" where

    let input =
        match ProgramWire.tryMember "args" value, ProgramWire.tryMember "pairs" value with
        | Some(JObj _ as args), None -> VectorInput.HostArgs args
        | None, Some(JArr items) ->
            items
            |> List.mapi (fun i item ->
                let pWhere = $"{where}.pairs[{i}]"
                requireAllowed pWhere [ "argument"; "value" ] (fieldsOf pWhere item)
                reqString pWhere "argument" item, reqString pWhere "value" item)
            |> VectorInput.TextPairs
        | Some _, Some _ -> failwithf "%s declares both args and pairs" where
        | _ -> failwithf "%s must declare either an args object or a pairs array" where

    let window = decodeWindow where (ProgramWire.tryMember "window" value)

    let outcome =
        match ProgramWire.tryMember "outcome" value with
        | Some o -> decodeOutcome where o
        | None -> failwithf "%s has no outcome" where

    { Id = id
      Capability = capability
      Clauses = clauses
      Input = input
      Window = window
      Outcome = outcome }

let private loadCorpus () : ManifestPolicyEntry * byte array * PolicyVector list =
    let manifestPath = Path.Combine(ToyCorpus.fixturesRoot, "manifest.json")

    if not (File.Exists manifestPath) then
        failwithf
            "the conformance corpus is not present at '%s'. Set FUARAN_PROGRAM_SPEC or clone fuaran-program-spec beside this repository."
            ToyCorpus.fixturesRoot

    let manifestDoc =
        match Json.parse (File.ReadAllText manifestPath) with
        | Ok v -> v
        | Error e -> failwithf "manifest.json does not parse: %s" e

    let families = reqStrings "manifest" "policyFamilies" manifestDoc

    if not (List.contains "argument-policy" families) then
        failwith "manifest.policyFamilies does not declare 'argument-policy'"

    let entryVal =
        match ProgramWire.tryMember "policyVectors" manifestDoc with
        | Some(JArr items) ->
            items
            |> List.tryFind (fun item -> ProgramWire.tryString "id" item = Some "argument-policy/vectors")
            |> Option.defaultWith (fun () -> failwith "manifest.policyVectors has no 'argument-policy/vectors' entry")
        | _ -> failwith "manifest.json has no policyVectors array"

    let entry =
        { Id = reqString "policyVectors entry" "id" entryVal
          Family = reqString "policyVectors entry" "family" entryVal
          Witnesses = reqStrings "policyVectors entry" "witnesses" entryVal
          Kind = reqString "policyVectors entry" "kind" entryVal
          Requires = reqString "policyVectors entry" "requires" entryVal
          File = reqString "policyVectors entry" "file" entryVal
          Sha256 = reqString "policyVectors entry" "sha256" entryVal
          Count = reqInt "policyVectors entry" "count" entryVal }

    let vectorPath = Path.Combine(ToyCorpus.fixturesRoot, entry.File)

    if not (File.Exists vectorPath) then
        failwithf "enumerated policy vector file '%s' is missing at '%s'" entry.File vectorPath

    let rawBytes = File.ReadAllBytes vectorPath
    let text = Encoding.UTF8.GetString rawBytes

    let root =
        match ProgramWire.parseDocument text with
        | Ok v -> v
        | Error refusal ->
            failwithf "%s failed §2 strict document parse (%A: %s)" entry.File refusal.Class refusal.Detail

    requireAllowed entry.File [ "specification"; "family"; "vectors" ] (fieldsOf entry.File root)

    if reqString entry.File "specification" root <> "program-wire" then
        failwithf "%s names unexpected specification" entry.File

    if reqString entry.File "family" root <> "argument-policy" then
        failwithf "%s names unexpected family" entry.File

    let vectors =
        match ProgramWire.tryMember "vectors" root with
        | Some(JArr items) -> items |> List.map decodeVector
        | _ -> failwithf "%s has no vectors array" entry.File

    entry, rawBytes, vectors

let private corpus = lazy (loadCorpus ())

/// Evaluate one vector against `ArgumentPolicy.check` (and, for host-call
/// `args` vectors, verify `ServerArgumentPolicy.check` produces the identical
/// result), returning `Ok ()` when every expectation matches and `Error why`
/// on any divergence so the go-red probe can test this function directly.
let private certify (vector: PolicyVector) : Result<unit, string> =
    let mutable probeSeen: (string * WindowedLimit * int64) option = None

    let limiter: WindowedLimiter =
        match vector.Window with
        | WindowMode.Unjudgeable -> WindowedLimiter.unjudgeable
        | WindowMode.Probe ->
            fun capability limit quantity ->
                probeSeen <- Some(capability, limit, quantity)
                Ok()
        | WindowMode.Clock(now, counter) ->
            fun _ limit quantity ->
                match WindowedLimits.decide limit now quantity counter with
                | WindowDecision.Admitted _ -> Ok()
                | WindowDecision.Refused defect -> Error defect

    let arguments, payloadBytes =
        match vector.Input with
        | VectorInput.HostArgs args -> ArgumentPolicy.ofObject args, Encoding.UTF8.GetByteCount(ProgramWire.render args)
        | VectorInput.TextPairs pairs -> ArgumentPolicy.ofPairs pairs, 0

    let direct =
        ArgumentPolicy.check limiter vector.Capability vector.Clauses arguments payloadBytes
        |> Result.mapError ArgumentPolicy.describe

    // Every host-call vector is also run through `ServerArgumentPolicy.check`
    // over a registry carrying the same clauses and limiter, pinning the server
    // placement's wrapper to the bounded check on the corpus itself.
    let serverMatches =
        match vector.Input with
        | VectorInput.TextPairs _ -> Ok()
        | VectorInput.HostArgs args ->
            let fnName =
                if vector.Capability.StartsWith("host:", StringComparison.Ordinal) then
                    vector.Capability.Substring 5
                else
                    vector.Capability

            let hostCap = "host:" + fnName

            let registry =
                { ServerEffectRegistry.permissive ServerEffectRegistry.denyAll with
                    Limiter =
                        match vector.Window with
                        | WindowMode.Unjudgeable -> WindowedLimiter.unjudgeable
                        | WindowMode.Probe -> fun _ _ _ -> Ok()
                        | WindowMode.Clock(now, counter) ->
                            fun _ limit quantity ->
                                match WindowedLimits.decide limit now quantity counter with
                                | WindowDecision.Admitted _ -> Ok()
                                | WindowDecision.Refused defect -> Error defect }
                |> ServerEffectRegistry.constrain hostCap vector.Clauses

            let viaServer =
                ServerArgumentPolicy.check ToyDomain.witness.State registry (ServerEffect.HostCall(fnName, args, None))
                |> Result.mapError ArgumentPolicy.describe

            if viaServer = direct then
                Ok()
            else
                Error
                    $"ServerArgumentPolicy.check answered %A{viaServer} while ArgumentPolicy.check answered %A{direct}"

    match serverMatches with
    | Error e -> Error e
    | Ok() ->
        match vector.Outcome, direct with
        | ExpectedOutcome.Admitted expectedQty, Ok() ->
            match vector.Window, expectedQty, probeSeen with
            | WindowMode.Probe, Some want, Some(seenCap, _, got) ->
                if seenCap <> vector.Capability then
                    Error $"probe limiter saw capability '%s{seenCap}', expected '%s{vector.Capability}'"
                elif got <> want then
                    Error $"probe limiter saw quantity %d{got}, expected %d{want}"
                else
                    Ok()
            | WindowMode.Probe, Some want, None ->
                Error $"expected probe quantity %d{want}, but the limiter was not asked"
            | _ -> Ok()
        | ExpectedOutcome.Admitted _, Error token -> Error $"expected admission, got refusal '%s{token}'"
        | ExpectedOutcome.Refused want, Error got ->
            if got <> want then
                Error $"expected refusal '%s{want}', got '%s{got}'"
            elif vector.Window = WindowMode.Probe && probeSeen.IsSome then
                Error $"refused with '%s{got}', yet the probe limiter was still asked (%A{probeSeen})"
            else
                Ok()
        | ExpectedOutcome.Refused want, Ok() -> Error $"expected refusal '%s{want}', got admission"

let private clauseTag (clause: ServerConstraintClause) : string =
    match clause with
    | ServerConstraintClause.AllowList _ -> "allowList"
    | ServerConstraintClause.Ceiling _ -> "ceiling"
    | ServerConstraintClause.Label _ -> "label"
    | ServerConstraintClause.DenyList _ -> "denyList"
    | ServerConstraintClause.AtMost _ -> "atMost"
    | ServerConstraintClause.PerWindow _ -> "perWindow"
    | ServerConstraintClause.QuantityPerWindow _ -> "quantityPerWindow"
    | ServerConstraintClause.Dwell _ -> "dwell"
    | ServerConstraintClause.AtLeast _ -> "atLeast"
    | ServerConstraintClause.Required _ -> "required"
    | ServerConstraintClause.AllowPrefix _ -> "allowPrefix"

[<Tests>]
let tests =
    let entry, rawBytes, vectors = corpus.Value

    let perVector =
        vectors
        |> List.map (fun vector ->
            testCase $"argument-policy/%s{vector.Id}" (fun () ->
                match certify vector with
                | Ok() -> ()
                | Error why -> failtestf "%s: %s" vector.Id why))

    let invariants =
        [ test "manifest indexes argument-policy/vectors.json with exact digest, LF discipline, and count" {
              Expect.equal entry.Family "argument-policy" "family"
              Expect.equal entry.Kind "policy-vectors" "kind"
              Expect.equal entry.Requires "argument-policy" "requires obligation"
              Expect.equal entry.Witnesses [ "toy"; "ui" ] "witnesses"
              Expect.equal entry.File "argument-policy/vectors.json" "file"
              Expect.isNonEmpty rawBytes "vectors.json is non-empty"

              Expect.isFalse (rawBytes.[rawBytes.Length - 1] = byte '\n') "a corpus fixture carries no trailing newline"

              Expect.isFalse (Array.contains (byte '\r') rawBytes) "a corpus fixture carries no CR byte"

              let digest = SHA256.HashData rawBytes |> Convert.ToHexString |> _.ToLowerInvariant()

              Expect.equal digest entry.Sha256 "file SHA-256 matches manifest.policyVectors"
              Expect.equal vectors.Length entry.Count "run count equals manifest count"

              let distinctIds = vectors |> List.map _.Id |> List.distinct
              Expect.equal distinctIds.Length vectors.Length "every vector id is unique"
          }

          test "the vector family exercises every one of §10.11's eleven clauses and eight refusal tokens" {
              let seenClauses =
                  vectors |> List.collect (fun v -> v.Clauses |> List.map clauseTag) |> Set.ofList

              let allClauses =
                  Set.ofList
                      [ "allowList"
                        "denyList"
                        "ceiling"
                        "label"
                        "atMost"
                        "atLeast"
                        "required"
                        "allowPrefix"
                        "perWindow"
                        "quantityPerWindow"
                        "dwell" ]

              Expect.equal seenClauses allClauses "all eleven clauses are exercised"

              let refusals =
                  vectors
                  |> List.choose (fun v ->
                      match v.Outcome with
                      | ExpectedOutcome.Refused token -> Some token
                      | ExpectedOutcome.Admitted _ -> None)

              for prefix in
                  [ "argument-not-allowed:"
                    "argument-required:"
                    "argument-type-unexpected:"
                    "payload-over-ceiling:"
                    "limit-unjudgeable:window-not-positive"
                    "limit-unjudgeable:no-clock"
                    "admissions-over-window:"
                    "quantity-over-window:"
                    "within-dwell:" ] do
                  Expect.isTrue
                      (refusals
                       |> List.exists (fun r -> r.StartsWith(prefix, StringComparison.Ordinal)))
                      $"corpus covers refusal token '%s{prefix}'"
          }

          test "go-red probe: mutating an admission, a refusal token, or a probed quantity fails certification" {
              let admittedSample =
                  vectors
                  |> List.find (fun v ->
                      match v.Outcome with
                      | ExpectedOutcome.Admitted None -> true
                      | _ -> false)

              let refusedSample =
                  vectors
                  |> List.find (fun v ->
                      match v.Outcome with
                      | ExpectedOutcome.Refused _ -> true
                      | _ -> false)

              let qtySample =
                  vectors
                  |> List.find (fun v ->
                      match v.Outcome with
                      | ExpectedOutcome.Admitted(Some _) -> true
                      | _ -> false)

              Expect.isError
                  (certify
                      { admittedSample with
                          Outcome = ExpectedOutcome.Refused "argument-not-allowed:mutated" })
                  "an admitted vector expected to refuse fails"

              Expect.isError
                  (certify
                      { refusedSample with
                          Outcome = ExpectedOutcome.Admitted None })
                  "a refused vector expected to admit fails"

              Expect.isError
                  (certify
                      { refusedSample with
                          Outcome = ExpectedOutcome.Refused "argument-not-allowed:__wrong__" })
                  "a refused vector with the wrong refusal token fails"

              Expect.isError
                  (certify
                      { qtySample with
                          Outcome = ExpectedOutcome.Admitted(Some -1L) })
                  "a quantity probe vector with a mutated expectedQuantity fails"
          } ]

    testList
        "ArgumentPolicy conformance against wire-fixtures/argument-policy/vectors.json (Phase 3203)"
        (invariants @ perVector)
