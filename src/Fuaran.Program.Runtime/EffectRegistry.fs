namespace Fuaran.Program.Runtime

open Fuaran.Core
open Fuaran.Program.Bounded

// ============================================================================
//  The client host-effect seam — closed vocabulary, registered performers,
//  default-deny gate over Core's context+grant registry (`fuaran-core#638`).
//
//  This is DECISIONS.md D3 and D108 as code, for the browser placement:
//
//    - The effect vocabulary is a CLOSED DU — a domain's, reached through its
//      effect witness (DECISIONS.md D18): the witness names each effect's
//      discriminator, optional log-safe destination label, and wire encoding.
//    - Extensibility is a HOST act: an embedding host registers a named
//      performer. Until it does, the effect has nowhere to go.
//    - Every dispatch passes Core's policy-gate seam FIRST (`PolicyGate`,
//      three-way `Allow | NeedsApproval | Deny`, and optional single-use
//      `Grant`). The registry defaults to refusing everything, and a host
//      installs its policy evaluator (such as `Fuaran.Policy`) at the gate
//      slot without this package depending on any policy vocabulary.
//    - A refusal is RECORDED, never silently dropped.
// ============================================================================

/// Why an effect did not run. Every arm is recorded through `OnDenied`; the
/// distinctions matter to whoever is debugging an emission — "this host does
/// not offer that capability", "this host has it and refused this use of it",
/// and "this host has it, permits it, and does not send it THERE".
[<RequireQualifiedAccess>]
type EffectDenial =
    /// No performer is registered under this effect's name — the capability is
    /// absent from this host, so the program's reach never extended to it.
    | Unregistered of effect: string
    /// A performer exists, and the policy gate refused this dispatch (or
    /// required an approval grant that was not presented).
    | GateRefused of effect: string
    /// A performer exists, and the policy gate refused the payload's
    /// destination. Carries the log-safe destination label from
    /// `EffectWitness.Destination` and never the full URL.
    | DestinationRefused of effect: string * origin: string

module EffectDenial =

    /// The specification's §5.3 document for this denial, canonically encoded.
    /// `$type` first, then `capability`, then `origin` where the refusal's
    /// ground was a destination.
    let encodeWire (d: EffectDenial) : string =
        let doc =
            match d with
            | EffectDenial.Unregistered name -> Canonical.typed "Unregistered" [ "capability", JStr name ]
            | EffectDenial.GateRefused name -> Canonical.typed "GateRefused" [ "capability", JStr name ]
            | EffectDenial.DestinationRefused(name, origin) ->
                Canonical.typed "GateRefused" [ "capability", JStr name; "origin", JStr origin ]

        Canonical.write Rendering.CrossHost doc

    /// Read a denial back from the three positions §5.3 declares — the arm, the
    /// capability, and the origin where one is present.
    let ofWire (arm: string) (capability: string) (origin: string option) : Result<EffectDenial, string> =
        match arm, origin with
        | "Unregistered", None -> Ok(EffectDenial.Unregistered capability)
        | "Unregistered", Some _ ->
            Error
                "an Unregistered denial carries an origin: the capability was never reachable, so no destination was ever consulted (§5.3)"
        | "GateRefused", None -> Ok(EffectDenial.GateRefused capability)
        | "GateRefused", Some o -> Ok(EffectDenial.DestinationRefused(capability, o))
        | other, _ -> Error(sprintf "'%s' is not an arm of the denial vocabulary (§5.3)" other)

    /// Human-readable, log-safe description. Carries the effect's discriminator
    /// only (and log-safe destination label on `DestinationRefused`), never its
    /// payload.
    let describe (d: EffectDenial) : string =
        match d with
        | EffectDenial.Unregistered name ->
            sprintf "effect '%s' was not performed: no performer is registered for it on this host" name
        | EffectDenial.GateRefused name -> sprintf "effect '%s' was not performed: the policy gate refused it" name
        | EffectDenial.DestinationRefused(name, origin) ->
            sprintf "effect '%s' was not performed: destination '%s' is not declared for it on this host" name origin

/// Arguments handed to Core's `Seam` for one client effect: the effect value
/// paired with its canonical wire encoding (for injective `Grant` binding) and
/// optional log-safe destination label.
type ClientEffectInvocation<'Effect> =
    { Effect: 'Effect
      Encoded: string
      Destination: string option }

module ClientEffectInvocation =

    /// Injective invocation identity for single-use Core `Grant` presentation:
    /// binds the resolved effect discriminator and its canonical wire bytes.
    let preimage (kind: string) (inv: ClientEffectInvocation<'Effect>) : string =
        Canonical.write Rendering.CrossHost (JObj [ "effect", JStr inv.Encoded; "kind", JStr kind ])

/// A closed, default-deny registry of host-performed client effects, backed by
/// Core's context+grant `Seam` (`fuaran-core#638`).
type EffectRegistry<'Ctx, 'Effect> =
    { Performers: Map<string, 'Effect -> unit>
      PrimaryGate: PolicyGate<'Ctx, string, 'Effect>
      SecondaryGates: PolicyGate<'Ctx, string, 'Effect> list
      OnDenied: EffectDenial -> unit }

module EffectRegistry =

    let private isDestinationGuidance (guidance: RejectionGuidance) : bool =
        not (isNull guidance.Message)
        && (guidance.Message.StartsWith "[destination-"
            || guidance.Message.StartsWith "destination-")

    let private buildSeam<'Ctx, 'Effect>
        (registry: EffectRegistry<'Ctx, 'Effect>)
        : Seam<'Ctx, string, ClientEffectInvocation<'Effect>, EffectDenial> =
        let vocab: SeamVocabulary<string, ClientEffectInvocation<'Effect>, EffectDenial> =
            { Id = id
              NoSuch = fun kind _ -> EffectDenial.Unregistered kind
              Duplicate = fun kind -> EffectDenial.GateRefused kind
              Admission = fun _ -> None
              Validate = fun _ _ -> Ok()
              Refused =
                fun _ guidance ->
                    // Overridden per invocation in `decideWith` when a destination
                    // label is present and the denial code is destination-grounded.
                    EffectDenial.GateRefused guidance.Message
              Approval = fun _ -> EffectDenial.GateRefused "approval-required"
              Invocation = ClientEffectInvocation.preimage
              Describe = EffectDenial.describe }

        let registered =
            registry.Performers
            |> Map.fold
                (fun s kind _ ->
                    match Seam.register kind s with
                    | Ok next -> next
                    | Error _ -> s)
                (Seam.create vocab)

        let liftGate
            (gate: PolicyGate<'Ctx, string, 'Effect>)
            : PolicyGate<'Ctx, string, ClientEffectInvocation<'Effect>> =
            { Policy = gate.Policy
              Decide = fun ctx kind inv -> gate.Decide ctx kind inv.Effect }

        (liftGate registry.PrimaryGate :: (registry.SecondaryGates |> List.map liftGate))
        |> List.fold (fun s g -> Seam.withGate g s) registered

    /// The empty registry: no performers, default-deny primary gate, denials dropped.
    let denyAll<'Ctx, 'Effect> : EffectRegistry<'Ctx, 'Effect> =
        { Performers = Map.empty
          PrimaryGate = PolicyGate.ignoringContext "default-deny" (fun _ _ -> PolicyDecision.deny "default-deny")
          SecondaryGates = []
          OnDenied = ignore }

    /// Register a performer for one effect discriminator. Registering does NOT
    /// permit — the installed policy gate still decides.
    let register
        (name: string)
        (performer: 'Effect -> unit)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        : EffectRegistry<'Ctx, 'Effect> =
        { registry with
            Performers = Map.add name performer registry.Performers }

    /// Install a Core `PolicyGate` (such as `Fuaran.Policy.PolicyEvaluator.toCoreGate`)
    /// as the primary policy gate.
    let withPolicyGate
        (gate: PolicyGate<'Ctx, string, 'Effect>)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        : EffectRegistry<'Ctx, 'Effect> =
        { registry with PrimaryGate = gate }

    /// Compose an additional tighten-only secondary `PolicyGate` via Core's
    /// monotone three-way `PolicyDecision.join` (`Allow < NeedsApproval < Deny`).
    let addPolicyGate
        (gate: PolicyGate<'Ctx, string, 'Effect>)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        : EffectRegistry<'Ctx, 'Effect> =
        { registry with
            SecondaryGates = registry.SecondaryGates @ [ gate ] }

    /// Install a capability-name boolean predicate as the primary gate.
    let withGate (gate: string -> bool) (registry: EffectRegistry<'Ctx, 'Effect>) : EffectRegistry<'Ctx, 'Effect> =
        withPolicyGate
            (PolicyGate.ignoringContext "host-gate" (fun kind _ ->
                if gate kind then
                    PolicyDecision.Allow
                else
                    PolicyDecision.deny ("gate-refused:" + kind)))
            registry

    /// Allow every REGISTERED effect under the primary gate (any tighten-only
    /// secondary gates added via `addPolicyGate` still apply; unregistered
    /// effects remain `Unregistered`).
    let permissive (registry: EffectRegistry<'Ctx, 'Effect>) : EffectRegistry<'Ctx, 'Effect> =
        withPolicyGate (PolicyGate.ignoringContext "permissive" (fun _ _ -> PolicyDecision.Allow)) registry

    /// Set the denial sink.
    let onDenied
        (sink: EffectDenial -> unit)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        : EffectRegistry<'Ctx, 'Effect> =
        { registry with OnDenied = sink }

    /// The registered effect names, in ordinal map order.
    let registered (registry: EffectRegistry<'Ctx, 'Effect>) : string list =
        registry.Performers |> Map.toList |> List.map fst

    /// Decide one effect under decision context `ctx` and optional single-use
    /// `grant` through Core's `Seam.decideNamed`: `None` permits it, `Some denial`
    /// declines it. Pure — performs nothing and records nothing.
    let decideWith
        (effects: EffectWitness<'Effect>)
        (ctx: 'Ctx)
        (grant: Grant option)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        (effect: 'Effect)
        : EffectDenial option =
        let name = effects.Kind effect

        match Map.tryFind name registry.Performers with
        | None -> Some(EffectDenial.Unregistered name)
        | Some _ ->
            let destination = effects.Destination effect

            let inv: ClientEffectInvocation<'Effect> =
                { Effect = effect
                  Encoded = effects.Encode effect
                  Destination = destination }

            let seam = buildSeam registry

            match Seam.decideNamed seam ctx grant name inv with
            | Error denial -> Some denial
            | Ok(_, PolicyDecision.Allow) -> None
            | Ok(_, PolicyDecision.NeedsApproval) -> Some(EffectDenial.GateRefused name)
            | Ok(_, PolicyDecision.Deny guidance) ->
                match destination with
                | Some origin when isDestinationGuidance guidance -> Some(EffectDenial.DestinationRefused(name, origin))
                | _ -> Some(EffectDenial.GateRefused name)

    /// Decide one effect under `unit` context with no grant presented.
    let decide
        (effects: EffectWitness<'Effect>)
        (registry: EffectRegistry<unit, 'Effect>)
        (effect: 'Effect)
        : EffectDenial option =
        decideWith effects () None registry effect

    /// Perform one effect under decision context `ctx` and optional `grant`.
    let performWith
        (effects: EffectWitness<'Effect>)
        (ctx: 'Ctx)
        (grant: Grant option)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        (effect: 'Effect)
        : unit =
        match decideWith effects ctx grant registry effect with
        | Some denial -> registry.OnDenied denial
        | None ->
            match Map.tryFind (effects.Kind effect) registry.Performers with
            | Some performer -> performer effect
            | None -> ()

    /// Perform one effect under `unit` context with no grant presented.
    let perform (effects: EffectWitness<'Effect>) (registry: EffectRegistry<unit, 'Effect>) (effect: 'Effect) : unit =
        performWith effects () None registry effect

    /// Perform a sequence of effects in order under `ctx` and optional `grant`,
    /// returning every denial in order.
    let performAllWith
        (effects: EffectWitness<'Effect>)
        (ctx: 'Ctx)
        (grant: Grant option)
        (registry: EffectRegistry<'Ctx, 'Effect>)
        (performed: 'Effect list)
        : EffectDenial list =
        performed
        |> List.choose (fun effect ->
            match decideWith effects ctx grant registry effect with
            | Some denial ->
                registry.OnDenied denial
                Some denial
            | None ->
                match Map.tryFind (effects.Kind effect) registry.Performers with
                | Some performer -> performer effect
                | None -> ()

                None)

    /// Perform a sequence of effects in order under `unit` context with no grant presented.
    let performAll
        (effects: EffectWitness<'Effect>)
        (registry: EffectRegistry<unit, 'Effect>)
        (performed: 'Effect list)
        : EffectDenial list =
        performAllWith effects () None registry performed
