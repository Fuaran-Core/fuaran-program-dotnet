module Fuaran.Program.Tests.ArgumentPolicyConformanceTests

// ─── Argument-policy conformance through host-installed Fuaran.Policy (Phase 3203, D107; Phase 3080, D108) ─
//
// `PROGRAM_WIRE.md` §10.11 specifies the eleven-clause argument-policy
// behaviour, its fail-closed reading of every JSON shape, `underPrefix`'s
// refusal of `..`, empty segments and NUL, saturating quantity arithmetic,
// fixed-window precedence and the log-safe refusal tokens, and carries the
// shared vectors in `wire-fixtures/argument-policy/vectors.json`
// (`manifest.json` `policyFamilies` / `policyVectors`).
//
// Phase 3080 (P29–P31, D108) retires `Fuaran.Program`'s internal clause
// evaluator: every vector in `argument-policy/vectors.json` is certified here
// by installing published `Fuaran.Policy` (`0.1.0`) at Core's context+grant
// policy-gate seam on `ServerEffectRegistry` (`PolicyHost`).

open System
open System.IO
open System.Security.Cryptography
open System.Text
open Expecto
open Fuaran.Core
open Fuaran.Policy
open Fuaran.Program.Bounded
open Fuaran.Program.Server

type private VectorInput =
    | HostArgs of JVal
    | TextPairs of (string * string) list

type private WindowMode =
    | Unjudgeable
    | Probe
    | Clock of now: int64 * counter: Fuaran.Policy.WindowCounter

type private ExpectedOutcome =
    | Admitted of expectedQuantity: int64 option
    | Refused of token: string

type private PolicyVector =
    { Id: string
      Capability: string
      Clauses: PolicyClause list
      ClauseTags: string list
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

    match ProgramWire.tryParseCanonicalInt64 text with
    | Some n -> n
    | None ->
        match Int64.TryParse text with
        | true, n when string n = text -> n
        | _ -> failwithf "%s member '%s' ('%s') is not canonical int64 text" what name text

let private decodeClause (where: string) (capability: string) (value: JVal) : string * PolicyClause =
    let fields = fieldsOf where value
    let kind = reqString where "clause" value

    let clause =
        match kind with
        | "allowList" ->
            requireAllowed where [ "clause"; "argument"; "permitted" ] fields
            PolicyClause.AllowList(reqString where "argument" value, reqStrings where "permitted" value)
        | "denyList" ->
            requireAllowed where [ "clause"; "argument"; "refused" ] fields
            PolicyClause.DenyList(reqString where "argument" value, reqStrings where "refused" value)
        | "ceiling" ->
            requireAllowed where [ "clause"; "bytes" ] fields
            PolicyClause.ByteCeiling(reqInt where "bytes" value)
        | "label" ->
            requireAllowed where [ "clause"; "label" ] fields
            PolicyClause.Label(reqString where "label" value)
        | "atMost" ->
            requireAllowed where [ "clause"; "argument"; "limit" ] fields
            PolicyClause.AtMost(reqString where "argument" value, int64 (reqInt where "limit" value))
        | "atLeast" ->
            requireAllowed where [ "clause"; "argument"; "limit" ] fields
            PolicyClause.AtLeast(reqString where "argument" value, int64 (reqInt where "limit" value))
        | "required" ->
            requireAllowed where [ "clause"; "argument" ] fields
            PolicyClause.Required(reqString where "argument" value)
        | "allowPrefix" ->
            requireAllowed where [ "clause"; "argument"; "prefixes" ] fields
            PolicyClause.AllowPrefix(reqString where "argument" value, reqStrings where "prefixes" value)
        | "perWindow" ->
            requireAllowed where [ "clause"; "count"; "window" ] fields
            PolicyClause.CountPerWindow(capability, reqInt where "count" value, reqInt where "window" value)
        | "quantityPerWindow" ->
            requireAllowed where [ "clause"; "argument"; "quantity"; "window" ] fields

            PolicyClause.QuantityPerWindow(
                capability,
                reqString where "argument" value,
                int64 (reqInt where "quantity" value),
                reqInt where "window" value
            )
        | "dwell" ->
            requireAllowed where [ "clause"; "window" ] fields
            PolicyClause.MinDwell(capability, reqInt where "window" value)
        | other -> failwithf "%s names unknown clause '%s'" where other

    kind, clause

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

            let counter: Fuaran.Policy.WindowCounter =
                { Since = reqInt64Text cWhere "since" counterVal
                  Count = reqInt cWhere "count" counterVal
                  QuantitySince = reqInt64Text cWhere "quantitySince" counterVal
                  Quantity = reqInt64Text cWhere "quantity" counterVal
                  LastAt = last }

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

    let decodedClauses =
        match ProgramWire.tryMember "clauses" value with
        | Some(JArr items) ->
            items
            |> List.mapi (fun i item -> decodeClause $"{where}.clauses[{i}]" capability item)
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
      Clauses = decodedClauses |> List.map snd
      ClauseTags = decodedClauses |> List.map fst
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

let private buildStatePort (window: WindowMode) : ServerGateStatePort =
    match window with
    | WindowMode.Unjudgeable -> ServerGateStatePort.unjudgeable
    | WindowMode.Probe -> fun _ validate _ -> validate None
    | WindowMode.Clock(now, counter) ->
        let encoded = Some(PolicyHost.CounterCodec.encode counter)

        fun _ validate step ->
            match validate encoded with
            | Error e -> Error e
            | Ok() -> step now encoded |> Result.map ignore

/// Evaluate one vector strictly through `Fuaran.Policy` (`0.1.0`) installed on
/// `ServerEffectRegistry` (`PolicyHost.installClausesMapObserved` +
/// `ServerEffectRegistry.decideInvocation`, and `ServerEffectRegistry.decideEffect`
/// for every host-call `args` vector).
let private certify (vector: PolicyVector) : Result<unit, string> =
    let mutable probeSeen: (string * PolicyHost.FoldedWindow * int64) option = None

    let registry =
        ServerEffectRegistry.denyAll
        |> ServerEffectRegistry.permissive
        |> PolicyHost.installClausesMapObserved
            (fun (cap, win, qty) -> probeSeen <- Some(cap, win, qty))
            (Map.ofList [ vector.Capability, vector.Clauses ])
        |> ServerEffectRegistry.withStatePort (buildStatePort vector.Window)

    let inv: ServerEffectInvocation =
        match vector.Input with
        | VectorInput.HostArgs args ->
            { Capability = vector.Capability
              Arguments = ServerEffectInvocation.normalizeHostArguments args
              IsHostObject = true
              Pairs = []
              PayloadBytes = Encoding.UTF8.GetByteCount(ProgramWire.render args) }
        | VectorInput.TextPairs pairs ->
            { Capability = vector.Capability
              Arguments = JObj []
              IsHostObject = false
              Pairs = pairs
              PayloadBytes = 0 }

    let direct = ServerEffectRegistry.decideInvocation registry inv

    // Every host-call vector is also run through `ServerEffectRegistry.decideEffect`
    // on a real `ServerEffect.HostCall(fnName, args, None)`.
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

            let hostClauses =
                vector.Clauses
                |> List.map (function
                    | PolicyClause.CountPerWindow(_, c, w) -> PolicyClause.CountPerWindow(hostCap, c, w)
                    | PolicyClause.QuantityPerWindow(_, a, q, w) -> PolicyClause.QuantityPerWindow(hostCap, a, q, w)
                    | PolicyClause.MinDwell(_, d) -> PolicyClause.MinDwell(hostCap, d)
                    | other -> other)

            let hostRegistry =
                ServerEffectRegistry.denyAll
                |> ServerEffectRegistry.permissive
                |> PolicyHost.constrain hostCap hostClauses
                |> ServerEffectRegistry.withStatePort (buildStatePort vector.Window)

            let viaServer =
                ServerEffectRegistry.decideEffect
                    ToyDomain.witness.State
                    hostRegistry
                    (ServerEffect.HostCall(fnName, args, None))

            if viaServer = direct then
                Ok()
            else
                Error
                    $"ServerEffectRegistry.decideEffect answered %A{viaServer} while decideInvocation answered %A{direct}"

    match serverMatches with
    | Error e -> Error e
    | Ok() ->
        match vector.Outcome, direct with
        | ExpectedOutcome.Admitted expectedQty, Ok() ->
            match vector.Window, expectedQty, probeSeen with
            | WindowMode.Probe, Some want, Some(seenCap, _, got) ->
                if seenCap <> vector.Capability then
                    Error $"probe state-port saw capability '%s{seenCap}', expected '%s{vector.Capability}'"
                elif got <> want then
                    Error $"probe state-port saw quantity %d{got}, expected %d{want}"
                else
                    Ok()
            | WindowMode.Probe, Some want, None ->
                Error $"expected probe quantity %d{want}, but the state-port was not asked"
            | _ -> Ok()
        | ExpectedOutcome.Admitted _, Error token -> Error $"expected admission, got refusal '%s{token}'"
        | ExpectedOutcome.Refused want, Error got ->
            if got <> want then
                Error $"expected refusal '%s{want}', got '%s{got}'"
            elif vector.Window = WindowMode.Probe && probeSeen.IsSome then
                Error $"refused with '%s{got}', yet the probe state-port was still asked (%A{probeSeen})"
            else
                Ok()
        | ExpectedOutcome.Refused want, Ok() -> Error $"expected refusal '%s{want}', got admission"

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
              let seenClauses = vectors |> List.collect _.ClauseTags |> Set.ofList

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
        "ArgumentPolicy conformance against wire-fixtures/argument-policy/vectors.json via Fuaran.Policy (Phase 3203, Phase 3080)"
        (invariants @ perVector)
