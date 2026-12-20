namespace Fuaran.Program.Tests

open System
open Fuaran.Core
open Fuaran.Policy
open Fuaran.Program.Bounded
open Fuaran.Program.Runtime
open Fuaran.Program.Server

/// Host-side integration installing published `Fuaran.Policy` (`0.1.0`) onto
/// `Fuaran.Program.Server.ServerEffectRegistry` and `Fuaran.Program.Runtime.EffectRegistry`
/// through Core's context+grant policy-gate seam (`fuaran-core#638`; Phase 3080, D108).
///
/// Zero policy-clause evaluation lives in `Fuaran.Program`: every stateless
/// clause, egress rule, ceiling, approval requirement, approval grant, and
/// fixed-window dwell/count/quantity decision here delegates directly to
/// `Fuaran.Policy.PolicyEvaluator` (`evaluate`, `evaluateWithCounters`, `toCoreGate`)
/// and `Fuaran.Policy.PolicyCodec`.
module PolicyHost =

    let defaultPrincipal: EntityRef =
        { EntityType = "Session"
          Id = "default" }

    let defaultResource: EntityRef =
        { EntityType = "Placement"
          Id = "server" }

    /// Encode a `Fuaran.Policy.WindowCounter` to a binding-store `JVal` supporting
    /// the full 64-bit signed integer clock and quantity range, and decode it
    /// strictly fail-closed.
    module CounterCodec =

        let private parseFullInt64 (text: string) : int64 option =
            if isNull text then
                None
            else
                match PolicyCodec.parseCanonicalInteger text with
                | Some n -> Some n
                | None ->
                    match Int64.TryParse text with
                    | true, n when string n = text -> Some n
                    | _ -> None

        let encode (counter: Fuaran.Policy.WindowCounter) : JVal =
            JObj
                [ "count", JInt counter.Count
                  "last",
                  (match counter.LastAt with
                   | Some last -> JStr(string last)
                   | None -> JObj [])
                  "quantity", JStr(string counter.Quantity)
                  "quantitySince", JStr(string counter.QuantitySince)
                  "since", JStr(string counter.Since) ]

        let decode (value: JVal) : Result<Fuaran.Policy.WindowCounter, string> =
            match value with
            | JObj members ->
                let field name =
                    members |> List.tryFind (fun (k, _) -> k = name) |> Option.map snd

                match field "since", field "count", field "quantitySince", field "quantity", field "last" with
                | Some(JStr sinceText), Some(JInt count), Some(JStr qSinceText), Some(JStr qtyText), Some lastVal when
                    count >= 0
                    ->
                    match parseFullInt64 sinceText, parseFullInt64 qSinceText, parseFullInt64 qtyText with
                    | Some since, Some qSince, Some qty when qty >= 0L ->
                        let lastRes =
                            match lastVal with
                            | JObj [] -> Ok None
                            | JStr lastText ->
                                match parseFullInt64 lastText with
                                | Some last -> Ok(Some last)
                                | None -> Error "limit-unjudgeable:window-counter-malformed"
                            | _ -> Error "limit-unjudgeable:window-counter-malformed"

                        lastRes
                        |> Result.map (fun lastAt ->
                            { Fuaran.Policy.WindowCounter.Since = since
                              Count = count
                              QuantitySince = qSince
                              Quantity = qty
                              LastAt = lastAt })
                    | _ -> Error "limit-unjudgeable:window-counter-malformed"
                | _ -> Error "limit-unjudgeable:window-counter-malformed"
            | _ -> Error "limit-unjudgeable:window-counter-malformed"

        let validateOpt (value: JVal option) : Result<unit, string> =
            match value with
            | None -> Ok()
            | Some v -> decode v |> Result.map ignore

    /// Sanitize non-JSON in-process IEEE-754 floats (`NaN`, `+/-Infinity`) into
    /// uncheckable JSON objects while normalizing whole-integer `JFloat` tokens
    /// in `[-2^63, 2^63)` to canonical decimal `JStr`, so `Fuaran.Policy`'s
    /// `previewDigest` can canonically encode unconstrained fields while
    /// constrained fields still fail closed with `argument-type-unexpected`.
    let prepareHostArgs (args: JVal) : JVal =
        let normalized = ServerEffectInvocation.normalizeHostArguments args

        let rec sanitize (v: JVal) : JVal =
            match v with
            | JFloat f when Double.IsNaN f || Double.IsInfinity f ->
                JObj
                    [ "$nonFinite",
                      JStr(
                          if Double.IsNaN f then "NaN"
                          elif f > 0.0 then "+Inf"
                          else "-Inf"
                      ) ]
            | JFloat f when f < -9007199254740991.0 || f > 9007199254740991.0 ->
                // Fractional or out-of-int64-range float (`1e300`, `-1e300`): keep
                // uncheckable to `Fuaran.Policy` while remaining canonically encodable
                // by `PolicyCodec.previewDigest` (`MaxSafeJsonInteger`).
                JObj [ "$outOfRangeNumber", JStr "out-of-safe-range" ]
            | JArr xs -> JArr(xs |> List.map sanitize)
            | JObj fields -> JObj(fields |> List.map (fun (k, x) -> k, sanitize x))
            | other -> other

        match normalized with
        | JObj _ as obj -> sanitize obj
        | _ -> JObj []

    /// Partition a multi-occurrence `(argument, value)` pair list into minimal
    /// unique-keyed `JObj` slices so every occurrence of every argument is
    /// evaluated through `Fuaran.Policy.PolicyEvaluator` without duplicate-key
    /// rejection or false `Required` omissions on later slices.
    let slicesOfPairs (pairs: (string * string) list) : JVal list =
        if List.isEmpty pairs then
            [ JObj [] ]
        else
            let keysInOrder = pairs |> List.map fst |> List.distinct

            let grouped =
                keysInOrder
                |> List.map (fun k ->
                    let vs = pairs |> List.choose (fun (a, v) -> if a = k then Some v else None)
                    k, vs)

            let maxLen = grouped |> List.map (fun (_, vs) -> vs.Length) |> List.max

            [ for i in 0 .. maxLen - 1 ->
                  grouped
                  |> List.map (fun (k, vs) ->
                      let chosen = if i < vs.Length then vs.[i] else List.last vs
                      k, JStr chosen)
                  |> JObj ]

    let private singleClausePolicy (actionId: string) (clause: PolicyClause) : PolicyDocument =
        let safeClause =
            match clause with
            | PolicyClause.Label l when String.IsNullOrEmpty l -> PolicyClause.Label "_"
            | other -> other

        { FormatVersion = 1
          PolicyId = "program-host-clause"
          PermitUndeclared = true
          HostCeiling = EffectCeiling.Unbounded
          RequireApprovalClasses = []
          PrincipalCeilings = []
          Egress =
            { AllowAnyOrigin = true
              AllowLocal = true
              AllowNonNetwork = true
              Rules = [] }
          Actions =
            [ { ActionId = actionId
                Classes = []
                RequireApproval = false
                Clauses = [ safeClause ] } ] }

    let private mkRequest
        (ctx: ServerGateContext)
        (actionId: string)
        (argsObj: JVal)
        (destination: RequestDestination)
        (payloadBytes: int)
        (now: int64 option)
        (counters: Map<string, Fuaran.Policy.WindowCounter>)
        : PolicyRequest =
        let entityOf (fallback: EntityRef) (opt: (string * string) option) =
            match opt with
            | Some(t, i) -> { EntityType = t; Id = i }
            | None -> fallback

        { Principal = entityOf defaultPrincipal ctx.Principal
          Action = { Id = actionId; Classes = [] }
          Resource = entityOf defaultResource ctx.Resource
          Context =
            { Arguments = argsObj
              Destination = destination
              PayloadBytes = payloadBytes
              Now = now
              ProgramAuthor = ctx.ProgramAuthor |> Option.map (fun (t, i) -> { EntityType = t; Id = i }) }
          WindowCounters = counters
          Grant = None
          ConsumedGrantIds = Set.empty }

    let private mapStatelessDenial (clause: PolicyClause) (guidance: DenialGuidance) : string =
        match clause, guidance.Code with
        | (PolicyClause.AllowList(arg, _) | PolicyClause.DenyList(arg, _) | PolicyClause.AllowPrefix(arg, _) | PolicyClause.AtMost(arg,
                                                                                                                                   _) | PolicyClause.AtLeast(arg,
                                                                                                                                                             _) | PolicyClause.Required arg),
          "argument-type-unexpected" -> "argument-type-unexpected:" + arg
        | PolicyClause.Required arg, "argument-required" -> "argument-required:" + arg
        | (PolicyClause.AllowList(arg, _) | PolicyClause.DenyList(arg, _) | PolicyClause.AllowPrefix(arg, _) | PolicyClause.AtMost(arg,
                                                                                                                                   _) | PolicyClause.AtLeast(arg,
                                                                                                                                                             _)),
          ("argument-not-allowed" | "argument-not-integer" | "integer-above-maximum" | "integer-below-minimum") ->
            "argument-not-allowed:" + arg
        | PolicyClause.ByteCeiling maxBytes, "payload-over-ceiling" -> "payload-over-ceiling:" + string maxBytes
        | _ -> "[" + guidance.Code + "] " + guidance.Message

    type FoldedWindow =
        { Dwell: int option
          Count: (int * int) option
          Quantity: (string * int64 * int) option }

    let private foldWindowClauses (clauses: PolicyClause list) : Result<FoldedWindow option, string> =
        let empty =
            { Dwell = None
              Count = None
              Quantity = None }

        clauses
        |> List.fold
            (fun state clause ->
                state
                |> Result.bind (fun accOpt ->
                    let cur = accOpt |> Option.defaultValue empty

                    match clause with
                    | PolicyClause.CountPerWindow(_, maxCount, windowTicks) ->
                        if windowTicks <= 0 then
                            Error "limit-unjudgeable:window-not-positive"
                        elif maxCount < 0 then
                            Error "limit-unjudgeable:window-invalid"
                        else
                            Ok(
                                Some
                                    { cur with
                                        Count = Some(maxCount, windowTicks) }
                            )
                    | PolicyClause.QuantityPerWindow(_, arg, maxQuantity, windowTicks) ->
                        if windowTicks <= 0 then
                            Error "limit-unjudgeable:window-not-positive"
                        elif maxQuantity < 0L then
                            Error "limit-unjudgeable:window-invalid"
                        else
                            Ok(
                                Some
                                    { cur with
                                        Quantity = Some(arg, maxQuantity, windowTicks) }
                            )
                    | PolicyClause.MinDwell(_, minTicks) ->
                        if minTicks <= 0 then
                            Error "limit-unjudgeable:window-not-positive"
                        else
                            Ok(Some { cur with Dwell = Some minTicks })
                    | _ -> Ok accOpt))
            (Ok None)

    let private isWindowedClause (clause: PolicyClause) : bool =
        match clause with
        | PolicyClause.CountPerWindow _
        | PolicyClause.QuantityPerWindow _
        | PolicyClause.MinDwell _ -> true
        | _ -> false

    /// Evaluate stateless clauses of `clauses` on `inv` strictly through
    /// `Fuaran.Policy.PolicyEvaluator.evaluate` in declaration order.
    let evaluateStatelessThroughPolicy
        (ctx: ServerGateContext)
        (capability: string)
        (clauses: PolicyClause list)
        (inv: ServerEffectInvocation)
        : Result<unit, string> =
        let stateless = clauses |> List.filter (isWindowedClause >> not)

        let slices =
            if inv.IsHostObject then
                [ prepareHostArgs inv.Arguments ]
            else
                slicesOfPairs inv.Pairs

        let rec checkClauses rem =
            match rem with
            | [] -> Ok()
            | clause :: rest ->
                let doc = singleClausePolicy capability clause

                let rec checkSlices sRem =
                    match sRem with
                    | [] -> Ok()
                    | slice :: sTail ->
                        let req =
                            mkRequest
                                ctx
                                capability
                                slice
                                RequestDestination.Absent
                                inv.PayloadBytes
                                ctx.Clock
                                Map.empty

                        match PolicyEvaluator.evaluate doc req with
                        | PolicyVerdict.Allow -> checkSlices sTail
                        | PolicyVerdict.NeedsApproval _ -> Error("approval-required:" + doc.PolicyId)
                        | PolicyVerdict.Deny g -> Error(mapStatelessDenial clause g)

                match checkSlices slices with
                | Ok() -> checkClauses rest
                | Error e -> Error e

        checkClauses stateless

    /// Validate any `QuantityPerWindow` argument through `Fuaran.Policy.PolicyEvaluator.evaluate`
    /// (`Now = None` checks argument type and non-negative canonical integer before
    /// `window-no-clock`) and return the saturated `int64` contribution (`0L` if absent).
    let extractQuantityThroughPolicy
        (ctx: ServerGateContext)
        (capability: string)
        (qArg: string)
        (qWin: int)
        (inv: ServerEffectInvocation)
        : Result<int64, string> =
        let probeDoc =
            singleClausePolicy capability (PolicyClause.QuantityPerWindow(capability, qArg, 1L, qWin))

        if inv.IsHostObject then
            let slice = prepareHostArgs inv.Arguments

            let req =
                mkRequest ctx capability slice RequestDestination.Absent inv.PayloadBytes None Map.empty

            match PolicyEvaluator.evaluate probeDoc req with
            | PolicyVerdict.Deny g when g.Code = "argument-type-unexpected" -> Error("argument-type-unexpected:" + qArg)
            | PolicyVerdict.Deny g when g.Code = "quantity-invalid" -> Error("argument-not-allowed:" + qArg)
            | PolicyVerdict.Deny g when g.Code = "window-no-clock" ->
                let qty =
                    match slice with
                    | JObj fields ->
                        fields
                        |> List.tryPick (fun (k, v) ->
                            if k = qArg then
                                match v with
                                | JStr t -> PolicyCodec.parseCanonicalInteger t
                                | JInt n -> Some(int64 n)
                                | _ -> None
                            else
                                None)
                        |> Option.defaultValue 0L
                    | _ -> 0L

                Ok qty
            | PolicyVerdict.Deny g -> Error("[" + g.Code + "] " + g.Message)
            | _ -> Ok 0L
        else
            let matching = inv.Pairs |> List.filter (fun (k, _) -> k = qArg)

            matching
            |> List.fold
                (fun acc (_, text) ->
                    acc
                    |> Result.bind (fun sum ->
                        let slice = JObj [ qArg, JStr text ]
                        let req = mkRequest ctx capability slice RequestDestination.Absent 0 None Map.empty

                        match PolicyEvaluator.evaluate probeDoc req with
                        | PolicyVerdict.Deny g when g.Code = "window-no-clock" ->
                            match PolicyCodec.parseCanonicalInteger text with
                            | Some n when n >= 0L ->
                                let next = if sum > Int64.MaxValue - n then Int64.MaxValue else sum + n

                                Ok next
                            | _ -> Error("argument-not-allowed:" + qArg)
                        | PolicyVerdict.Deny g when g.Code = "argument-type-unexpected" ->
                            Error("argument-type-unexpected:" + qArg)
                        | _ -> Error("argument-not-allowed:" + qArg)))
                (Ok 0L)

    /// Execute fixed-window `(dwell -> count -> quantity)` evaluation directly
    /// through `Fuaran.Policy.PolicyEvaluator.evaluateWithCounters`.
    let evaluateWindowThroughPolicy
        (ctx: ServerGateContext)
        (capability: string)
        (win: FoldedWindow)
        (summedQuantity: int64)
        (now: int64)
        (counter: Fuaran.Policy.WindowCounter)
        : Result<Fuaran.Policy.WindowCounter, string> =
        let safeCap (q: int64) = min q PolicyCodec.MaxSafeJsonInteger

        let winClauses =
            [ match win.Dwell with
              | Some d -> yield PolicyClause.MinDwell(capability, d)
              | None -> ()
              match win.Count with
              | Some(c, w) -> yield PolicyClause.CountPerWindow(capability, c, w)
              | None -> ()
              match win.Quantity with
              | Some(arg, maxQ, w) -> yield PolicyClause.QuantityPerWindow(capability, arg, safeCap maxQ, w)
              | None -> () ]

        let doc: PolicyDocument =
            { FormatVersion = 1
              PolicyId = "program-host-window"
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
                [ { ActionId = capability
                    Classes = []
                    RequireApproval = false
                    Clauses = winClauses } ] }

        let argsObj =
            match win.Quantity with
            | Some(qArg, _, _) ->
                // Cap wire text to 18 canonical decimal digits (`999999999999999999`),
                // which parses cleanly in `PolicyCodec.parseCanonicalInteger` and
                // still exceeds every 32-bit / safe-JSON `maxQuantity`.
                let capped = min summedQuantity 999999999999999999L
                JObj [ qArg, JStr(string capped) ]
            | None -> JObj []

        let req =
            mkRequest ctx capability argsObj RequestDestination.Absent 0 (Some now) (Map.ofList [ capability, counter ])

        let evaluation = PolicyEvaluator.evaluateWithCounters doc req

        match evaluation.Verdict with
        | PolicyVerdict.Allow ->
            let updated =
                Map.tryFind capability evaluation.UpdatedCounters |> Option.defaultValue counter

            Ok updated
        | PolicyVerdict.Deny g ->
            match g.Code, win.Dwell, win.Count, win.Quantity with
            | "within-dwell", Some d, _, _ -> Error("within-dwell:" + string d)
            | "count-over-window", _, Some(c, w), _ -> Error("admissions-over-window:" + string c + "/" + string w)
            | "quantity-over-window", _, _, Some(arg, maxQ, w) ->
                Error("quantity-over-window:" + arg + ":" + string maxQ + "/" + string w)
            | _ -> Error("[" + g.Code + "] " + g.Message)
        | PolicyVerdict.NeedsApproval _ -> Error("approval-required:" + doc.PolicyId)

    let private buildStateCheckForClauses
        (onWindowReady: (string * FoldedWindow * int64) -> unit)
        (ctx: ServerGateContext)
        (capability: string)
        (clauses: PolicyClause list)
        (inv: ServerEffectInvocation)
        : ServerGateStateCheck =
        match foldWindowClauses clauses with
        | Error reason -> ServerGateStateCheck.PreClockError reason
        | Ok None -> ServerGateStateCheck.NoState
        | Ok(Some win) ->
            let qtyRes =
                match win.Quantity with
                | None -> Ok 0L
                | Some(qArg, _, qWin) -> extractQuantityThroughPolicy ctx capability qArg qWin inv

            match qtyRes with
            | Error reason -> ServerGateStateCheck.PreClockError reason
            | Ok qty ->
                ServerGateStateCheck.NeedsClockAndState(
                    (fun currentOpt ->
                        onWindowReady (capability, win, qty)
                        CounterCodec.validateOpt currentOpt),
                    fun now currentOpt ->
                        let counterRes =
                            match currentOpt with
                            | None -> Ok Fuaran.Policy.WindowCounter.empty
                            | Some raw -> CounterCodec.decode raw

                        counterRes
                        |> Result.bind (fun counter ->
                            evaluateWindowThroughPolicy ctx capability win qty now counter
                            |> Result.map CounterCodec.encode)
                )

    /// Build a canonical `Fuaran.Policy.PolicyDocument` from a map of per-capability
    /// `PolicyClause list` declarations (`PermitUndeclared = true` so capabilities
    /// without declared clauses remain unconstrained unless `Gate` refuses them).
    let documentOfCapabilityClauses (policyId: string) (byCapability: Map<string, PolicyClause list>) : PolicyDocument =
        let actions =
            byCapability
            |> Map.toList
            |> List.filter (fun (_, cs) -> not (List.isEmpty cs))
            |> List.map (fun (cap, cs) ->
                { ActionId = cap
                  Classes = []
                  RequireApproval = false
                  Clauses =
                    cs
                    |> List.map (function
                        | PolicyClause.Label l when String.IsNullOrEmpty l -> PolicyClause.Label "_"
                        | other -> other) })

        { FormatVersion = 1
          PolicyId = policyId
          PermitUndeclared = true
          HostCeiling = EffectCeiling.Unbounded
          RequireApprovalClasses = []
          PrincipalCeilings = []
          Egress =
            { AllowAnyOrigin = true
              AllowLocal = true
              AllowNonNetwork = true
              Rules = [] }
          Actions = actions }

    /// Install a map of per-capability `Fuaran.Policy.PolicyClause list` declarations
    /// onto `ServerEffectRegistry` with an observer callback notified whenever a
    /// stateful window transition's `validate` step is entered by `StatePort`.
    let installClausesMapObserved
        (onWindowReady: (string * FoldedWindow * int64) -> unit)
        (byCapability: Map<string, PolicyClause list>)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        let gate: Fuaran.Core.PolicyGate<ServerGateContext, string, ServerEffectInvocation> =
            { Policy = "fuaran-policy-host"
              Decide =
                fun ctx cap inv ->
                    match Map.tryFind cap byCapability with
                    | None
                    | Some [] -> PolicyDecision.Allow
                    | Some clauses ->
                        match evaluateStatelessThroughPolicy ctx cap clauses inv with
                        | Ok() -> PolicyDecision.Allow
                        | Error reason -> PolicyDecision.deny reason }

        let stateCheck (cap: string) (inv: ServerEffectInvocation) : ServerGateStateCheck =
            match Map.tryFind cap byCapability with
            | None
            | Some [] -> ServerGateStateCheck.NoState
            | Some clauses -> buildStateCheckForClauses onWindowReady registry.Context cap clauses inv

        let withGates =
            registry
            |> ServerEffectRegistry.withPolicyGate gate
            |> ServerEffectRegistry.withStateCheck stateCheck

        if byCapability |> Map.forall (fun _ cs -> List.isEmpty cs) then
            ServerEffectRegistry.withPolicyDocuments [] withGates
        else
            let doc = documentOfCapabilityClauses "fuaran-policy-host" byCapability

            match PolicyCodec.encodeDocument doc with
            | Ok canonicalJson -> ServerEffectRegistry.withPolicyDocument canonicalJson withGates
            | Error _ -> withGates

    let installClausesMap
        (byCapability: Map<string, PolicyClause list>)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        installClausesMapObserved ignore byCapability registry

    let private readExistingClauseMap (registry: ServerEffectRegistry) : Map<string, PolicyClause list> =
        match registry.Policies with
        | [ single ] ->
            match PolicyCodec.decodeDocument single with
            | Ok doc -> doc.Actions |> List.map (fun a -> a.ActionId, a.Clauses) |> Map.ofList
            | Error _ -> Map.empty
        | _ -> Map.empty

    /// Ergonomic test-host helper: declare `Fuaran.Policy.PolicyClause list` for
    /// one capability on `ServerEffectRegistry` (merging with any prior
    /// capability clauses already attached to `registry.Policies`).
    let constrain
        (capability: string)
        (clauses: PolicyClause list)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        let existing = readExistingClauseMap registry
        let updated = Map.add capability clauses existing
        installClausesMap updated registry

    /// Install a full `Fuaran.Policy.PolicyDocument` (supporting `EgressPolicy`,
    /// `HostCeiling`, `PrincipalCeilings`, `RequireApprovalClasses`,
    /// `ActionPolicy.RequireApproval`, `PolicyClause`s, and Core 3-way `Grant`s)
    /// onto `ServerEffectRegistry` via `PolicyEvaluator.toCoreGate` and attach
    /// its canonical `JVal` to `registry.Policies`.
    let installDocument
        (classifyDestination: ServerEffectInvocation -> RequestDestination)
        (actionClasses: string -> string list)
        (doc: PolicyDocument)
        (registry: ServerEffectRegistry)
        : ServerEffectRegistry =
        let coreGate =
            PolicyEvaluator.toCoreGate<ServerGateContext, string, ServerEffectInvocation> doc (fun ctx cap inv ->
                let argsObj =
                    if inv.IsHostObject then
                        prepareHostArgs inv.Arguments
                    else
                        match slicesOfPairs inv.Pairs with
                        | first :: _ -> first
                        | [] -> JObj []

                let entityOf (fallback: EntityRef) (opt: (string * string) option) =
                    match opt with
                    | Some(t, i) -> { EntityType = t; Id = i }
                    | None -> fallback

                { Principal = entityOf defaultPrincipal ctx.Principal
                  Action =
                    { Id = cap
                      Classes = actionClasses cap }
                  Resource = entityOf defaultResource ctx.Resource
                  Context =
                    { Arguments = argsObj
                      Destination = classifyDestination inv
                      PayloadBytes = inv.PayloadBytes
                      Now = ctx.Clock
                      ProgramAuthor = ctx.ProgramAuthor |> Option.map (fun (t, i) -> { EntityType = t; Id = i }) }
                  WindowCounters = Map.empty
                  Grant = None
                  ConsumedGrantIds = Set.empty })

        let withGate = ServerEffectRegistry.withPolicyGate coreGate registry

        match PolicyCodec.encodeDocument doc with
        | Ok canonicalJson -> ServerEffectRegistry.withPolicyDocument canonicalJson withGate
        | Error _ -> withGate

    /// Install a `Fuaran.Policy.PolicyDocument` (supporting `EgressPolicy`,
    /// `RequireApprovalClasses`, `ActionPolicy.RequireApproval`, `PolicyClause`s,
    /// and Core 3-way `Grant`s) onto a client `EffectRegistry<'Ctx, 'Effect>`
    /// through `PolicyEvaluator.toCoreGate`.
    let installClientDocument<'Ctx, 'Effect>
        (projectRequest: 'Ctx -> string -> 'Effect -> PolicyRequest)
        (doc: PolicyDocument)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        : EffectRegistry<'Ctx, 'Effect> =
        let coreGate = PolicyEvaluator.toCoreGate<'Ctx, string, 'Effect> doc projectRequest

        EffectRegistry.withPolicyGate coreGate registry

    /// Mint a single-use Core `Grant` bound to one specific server effect invocation
    /// (`ServerEffectInvocation.preimage`).
    let grantForServerEffect<'Node, 'Op> (ops: StateWitness<'Node, 'Op>) (effect: ServerEffect<'Op>) : Grant =
        let cap = ServerEffect.capability effect
        let inv = ServerEffectInvocation.ofEffect ops effect
        Grant.ofInvocation (ServerEffectInvocation.preimage cap inv)

    /// Mint a single-use Core `Grant` bound to one specific client effect
    /// (`ClientEffectInvocation.preimage`).
    let grantForClientEffect<'Effect> (effects: EffectWitness<'Effect>) (effect: 'Effect) : Grant =
        let kind = effects.Kind effect

        let inv: ClientEffectInvocation<'Effect> =
            { Effect = effect
              Encoded = effects.Encode effect
              Destination = effects.Destination effect }

        Grant.ofInvocation (ClientEffectInvocation.preimage kind inv)
