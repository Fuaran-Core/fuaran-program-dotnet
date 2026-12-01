namespace Fuaran.Program.Bounded

open Fuaran.Core

// ============================================================================
//  The signed effect envelope — proof-carrying data an operator verifies before
//  load (Phase 1744).
//
//  `Demanded.ofTree` answers "what can this program EVER ask for" as a document
//  that can be stored where the tree never travels. Nothing signed it, so a
//  deployer handed a tree and an envelope held a claim, not evidence. This file
//  adds the binding: the PAIR (canonical tree hash, canonical envelope bytes) is
//  signed, and verification is by RECOMPUTATION.
//
//  ── Why recomputation, and what the signature therefore attests ────────────
//  A verifier does not read the envelope and believe it. It decodes the tree,
//  re-derives the envelope through the same total walk, compares, and only then
//  checks the signature — over the preimage it just RECOMPUTED, never over the
//  bytes it was handed. So the envelope is proof-carrying data: its contents
//  need no trust in whoever wrote them, because the verifier can produce them
//  itself. What the signature adds is exactly the thing recomputation cannot
//  give — that a named key vouched for THIS tree paired with THIS envelope —
//  and nothing else. It does not say the effects are safe; it says the pairing
//  is the signer's. Whether the demanded effects are acceptable is
//  `Demanded.check`'s question, asked of a host's coverage, afterwards.
//
//  ── Three failures, named distinctly ────────────────────────────────────────
//  A bare boolean would collapse three facts that demand different responses:
//
//    EnvelopeDrift   the recomputed envelope is not the signed one. A tree
//                    whose effects EXCEED its signed envelope is this, with the
//                    excess enumerated — the case verify-before-load exists for.
//    BadSignature    the envelope describes the tree exactly, but the signature
//                    does not verify over the recomputed pair under the offered
//                    key: the tree is not the one the signer paired (its hash
//                    moved without moving a demand), or the bytes are forged.
//    ForeignKey      the signature names a key the verifier was not offered. A
//                    signature cannot be checked under a key it was not made
//                    with, so this is refused before anything is recomputed.
//
//  And one refusal that is not a tamper case: NoKey. A verify with no public key
//  REFUSES rather than skipping the signature check — a check that quietly
//  degrades to "the envelope matches" when no key is supplied is the check an
//  operator believes they ran and did not.
//
//  ── The signer is the host's, by shape ──────────────────────────────────────
//  Signing goes through `Fuaran.Core.IAttestationSink`, the synchronous
//  attestation seam the substrate already carries: it signs an opaque string
//  and answers with a key id and a signature, or `None` for the no-op posture.
//  The key never crosses it. Verification takes the PUBLIC key as a value of
//  the host's own key type and the crypto as a `ClaimVerifier` over that type
//  (DECISIONS.md D18 §3.6) — a host supplies the pair, exactly as it supplies
//  an effect performer, and the verifier reads nothing from a key but its id.
//  This package holds no cryptography: the tree hash is Core's Fable-clean
//  SHA-256 (`Fuaran.Core.Hash.sha256Hex`) over the domain's canonical tree
//  encoding (the STATE axis's `Canonical` — Phase 1974: a signed envelope
//  binds the state's canonical bytes and reads no other member of the
//  witness), so the same preimage is computed on every runtime the
//  interpreter runs on.
//
//  ── Where and when (Phase 2905, DECISIONS.md D77) ───────────────────────────
//  An unbound pair verifies on any host that holds the key, at any time: a
//  pair signed for a test host verifies in production, and one signed last
//  year verifies today. A signer may therefore BIND the pair to an audience
//  (the host or deployment it vouched for) and a validity interval (a
//  not-before and an exclusive not-after instant, in seconds since the Unix
//  epoch), and the binding rides INSIDE the preimage — as version 2 of the
//  record, so a bound preimage and an unbound one differ in a member every
//  reader reads first and can never be the same bytes. Verification takes
//  what the host expects as one value (`BindingCheck`): neither check, or the
//  audience this host is together with its own clock reading. The binding is
//  judged only after the signature has made it the signer's, so a tampered
//  audience or interval is a bad signature, never a wrong audience. An
//  unbound record verifies as before when the host asks for neither check; a
//  host that asks for a check an unbound record cannot answer is refused, and
//  so is a bound record verified by a host that supplied neither value. No
//  clock is read here: the instant is the host's, handed in as a number.
//
//  ── What it replaces (Phase 2906, DECISIONS.md D78) ─────────────────────────
//  Two signed pairs for two versions of one program were unrelated documents:
//  nothing said the second replaced the first. A bound pair may therefore NAME
//  the pair it replaces, by the digest of that pair's preimage (`digest`: the
//  tree's own SHA-256, in the same `sha256:` form), as an optional last member
//  of the binding — inside the preimage, so a tampered predecessor is a bad
//  signature. `lineage` answers whether a successor names exactly the
//  predecessor a host holds. It reads carried members only and verifies
//  neither signature: each pair is `verify`'s, first. Which pair is current,
//  and any chain longer than one step, are the host's.
//
//  ── What this deliberately is not ───────────────────────────────────────────
//  A new envelope shape. `Demanded.encode` / `decode` are unchanged and the
//  signed record carries the demanded document's bytes VERBATIM beside the
//  signature, so a consumer that ignores the signature reads what it read
//  before. Nor is it a trust decision about the key: whether the offered key is
//  one to believe — its lifecycle, its revocation, who it belongs to — is the
//  host's key directory's question, answered before the key is handed here.
// ============================================================================

/// Where and when a signed pair is valid (Phase 2905, D77): the audience the
/// signer vouched for, and the half-open interval `[NotBefore, NotAfter)`;
/// and, optionally, the signed pair it replaces (Phase 2906, D78).
///
/// Instants are SECONDS since the Unix epoch, UTC. The unit is fixed here
/// rather than left to the host, because the signer and the verifier are
/// different hosts and must read one number the same way. Within ±(10^18 - 1),
/// the range the wire's canonical decimal text carries; the audience is
/// compared as an exact string and is never empty.
///
/// `Predecessor` is the `digest` of the pair this one replaces, a `sha256:`
/// content address, or `None` when the signer names none — which says only
/// that this record claims to replace nothing, never that nothing came before.
/// Only a bound pair can name one: a replacement is a statement to an audience
/// from an instant on (D78).
type EnvelopeBinding =
    { Audience: string
      NotBefore: int64
      NotAfter: int64
      Predecessor: string option }

/// The signed pair, with the signature beside it.
///
/// `Envelope` is the demanded document's bytes exactly as `Demanded.encode`
/// produced them — a consumer that wants the projection and nothing else calls
/// `Demanded.decode` on it and is none the wiser. `TreeHash` is the content
/// address of the tree's canonical encoding, carried so a reader can tell WHICH
/// tree the record is about without holding it; it is diagnostic, never
/// trusted — `verify` recomputes it.
///
/// `Binding` is the audience and interval the signer vouched for (Phase 2905),
/// or `None` for an unbound pair. Unlike the tree hash it cannot be recomputed:
/// it is the signer's statement, and the signature is what makes it so.
type SignedEnvelope =
    { TreeHash: string
      Envelope: string
      Binding: EnvelopeBinding option
      KeyId: string
      Signature: string }

/// Why a sign produced no record.
[<RequireQualifiedAccess>]
type SignRefusal =
    /// The sink answered `None` — the named unattested posture. Nothing was
    /// signed, and this says so rather than handing back an empty signature.
    | SinkDeclined
    /// The sink answered, but for a head other than the preimage it was given.
    /// A signature over something else is not a signature over this pair, and
    /// recording it would be recording a claim the bytes do not cover.
    | SinkAnsweredForAnotherHead
    /// The binding could never verify (Phase 2905): an empty audience, an
    /// interval that holds no instant (`NotAfter` at or before `NotBefore`), an
    /// instant beyond the range the record carries, or a predecessor that is
    /// not a `sha256:` content address (Phase 2906). Refused before the sink
    /// is asked, so no key vouches for a record no host could accept.
    | BindingUnusable of binding: EnvelopeBinding

/// What a host asks of a pair's binding when it verifies (Phase 2905, D77).
/// The request and the value it needs are ONE argument, so a host cannot ask
/// for a check and omit what the check reads.
[<RequireQualifiedAccess>]
type BindingCheck =
    /// Neither check is asked for. An unbound record verifies as it did
    /// before the binding existed; a BOUND record is refused, because it
    /// names an audience and an interval this host supplied nothing to check.
    | Neither
    /// This host is `audience`, and its clock reads `now` (seconds since the
    /// Unix epoch, UTC). Only a record bound to that audience, inside its
    /// interval at that instant, verifies.
    | Within of audience: string * now: int64

/// What the tree demands beyond its signed envelope, and what the envelope
/// names that the tree does not — both as projections, so a reader sees the
/// EXCESS in the vocabulary the envelope itself uses.
///
/// The server tier's `None`-versus-empty distinction is carried through:
/// `Excess.Server = Some` empty-tier means the recomputation walked a server
/// tier the signed document says was never walked, and `Shortfall.Server` says
/// the converse. Neither is silently read as "nothing".
type EnvelopeDrift =
    {
        /// Demanded by the tree, absent from the signed envelope. The dangerous
        /// direction: an effect the envelope's reader was never told about.
        Excess: DemandedProjection
        /// Named by the signed envelope, not demanded by the tree. Over-declared
        /// rather than dangerous, and drift all the same — the document does not
        /// describe this tree.
        Shortfall: DemandedProjection
        /// `Some` when the signed bytes are not a demanded document at all. The
        /// excess is then the WHOLE recomputation — everything the tree demands
        /// is beyond an envelope that says nothing readable — and the shortfall
        /// is empty, since nothing could be read to fall short.
        Unreadable: DemandedDecodeFailure option
    }

/// Why a signed pair did not verify. Checked in the order declared, and the
/// first refusal is the answer: a key must be offered before anything is
/// checked, the key must be the signer's before the signature can mean
/// anything, the envelope must describe the tree before the pairing is worth
/// attesting, then the signature itself is examined, and only over a verified
/// signature is the binding judged against what the host asked (Phase 2905).
[<RequireQualifiedAccess>]
type VerifyRefusal =
    /// No public key was offered. REFUSED, never skipped — see the header.
    | NoKey
    /// The record was signed under one key id and the verifier was offered
    /// another. Nothing was recomputed: a signature cannot be checked under a
    /// key it was not made with, and reporting drift here would tell the
    /// operator something about a document nobody has vouched for.
    | ForeignKey of signedBy: string * offered: string
    /// The recomputed envelope is not the signed one; the difference is
    /// enumerated. A tree whose effects exceed its envelope is this case.
    | EnvelopeDrift of drift: EnvelopeDrift
    /// The envelope describes the tree exactly, but the signature does not
    /// verify over the RECOMPUTED preimage under the offered key. Both tree
    /// hashes are carried so a reader can tell "the tree moved without moving a
    /// demand" (they differ) from "the bytes are forged" (they agree).
    | BadSignature of carriedTreeHash: string * recomputedTreeHash: string
    /// The host asked to check an audience and an instant, and the record is
    /// unbound: it names neither, so neither can be checked. Carries what the
    /// host expected. REFUSED, as `NoKey` is — never read as "nothing to check".
    | Unbound of expectedAudience: string * now: int64
    /// The record is bound and the host asked for neither check
    /// (`BindingCheck.Neither`), so the audience and interval the signer named
    /// would go unchecked. Carries what was signed.
    | UncheckedBinding of signed: EnvelopeBinding
    /// The record was signed for another audience than the one this host is.
    | WrongAudience of expected: string * signedFor: string
    /// The host's clock reads before the record's interval opens.
    | NotYetValid of now: int64 * notBefore: int64
    /// The host's clock reads at or after the record's interval closes.
    | Expired of now: int64 * notAfter: int64

/// Why a successor's lineage did not hold against the predecessor a host
/// holds (Phase 2906, D78). Both carry the digest of the pair the host holds.
[<RequireQualifiedAccess>]
type LineageRefusal =
    /// The successor names no predecessor: it is unbound, or bound without
    /// one, so it claims to replace nothing.
    | NoPredecessor of held: string
    /// The successor names a predecessor, and not the one the host holds.
    | WrongPredecessor of named: string * held: string

/// A pair that verified: the RECOMPUTED facts, never the carried ones. A
/// consumer that goes on to check coverage does so against `Projection`, which
/// the verifier derived from the tree itself. `Binding` is the one carried
/// fact here, and it is here only because the signature verified over it and
/// the host's check accepted it (Phase 2905).
type VerifiedEnvelope =
    { TreeHash: string
      Projection: DemandedProjection
      Binding: EnvelopeBinding option
      KeyId: string }

module SignedEnvelope =

    /// The signed record's own kind and version — carried IN the record, on the
    /// same argument `Demanded.encode` makes: a consumer that finds one on disk
    /// can tell what it is without knowing who wrote it.
    [<Literal>]
    let Kind = "signed-demanded"

    /// The UNBOUND record's version: the record as Phase 1744 wrote it, byte
    /// for byte, so every pair signed before the binding existed still reads
    /// and still verifies.
    [<Literal>]
    let Version = 1

    /// The BOUND record's version (Phase 2905, D77): version 1's members, then
    /// the binding's three. A pair is written at this version exactly when it
    /// carries a binding, so the version a reader reads first already says
    /// which preimage it is.
    [<Literal>]
    let BoundVersion = 2

    /// The content address of a tree: the tier's SHA-256 over the tier's
    /// canonical encoding, rendered in the `sha256:` form `ProgramWire` pins.
    /// Fable-clean on both counts, so the preimage is the same bytes on every
    /// runtime the interpreter runs on.
    let treeHash (state: StateWitness<'Node, 'Op>) (root: 'Node) : string =
        ProgramWire.ContentAddressPrefix + Hash.sha256Hex (state.Canonical root)

    /// The largest instant magnitude the record carries: eighteen decimal
    /// digits, the canonical integer text `ArgumentPolicy.integerOf` reads.
    let private maxInstant = 999999999999999999L

    /// A binding some host could accept: a named audience, an interval holding
    /// at least one instant, and both instants in the range the record carries.
    let private usable (binding: EnvelopeBinding) : bool =
        let inRange (instant: int64) =
            instant >= -maxInstant && instant <= maxInstant

        binding.Audience <> ""
        && binding.NotBefore < binding.NotAfter
        && inRange binding.NotBefore
        && inRange binding.NotAfter
        && binding.Predecessor |> Option.forall ProgramWire.isContentAddress

    /// The members the signature covers, rendered once so the preimage and the
    /// record it sits in cannot spell them differently. Instants ride as
    /// canonical decimal TEXT, because the document's integer is 32-bit and a
    /// clock reading is not (the windowed limit's counters made the same call).
    /// A predecessor (Phase 2906) is the binding's optional LAST member, so a
    /// bound pair that names none renders version 2's bytes exactly as Phase
    /// 2905 wrote them.
    let private signedMembers (treeHash: string) (envelope: string) (binding: EnvelopeBinding option) : string =
        let version, bound =
            match binding with
            | None -> Version, ""
            | Some binding ->
                BoundVersion,
                ",\"audience\":"
                + Demanded.q binding.Audience
                + ",\"notBefore\":"
                + Demanded.q (string binding.NotBefore)
                + ",\"notAfter\":"
                + Demanded.q (string binding.NotAfter)
                + (match binding.Predecessor with
                   | None -> ""
                   | Some predecessor -> ",\"predecessor\":" + Demanded.q predecessor)

        "\"kind\":"
        + Demanded.q Kind
        + ",\"version\":"
        + string version
        + ",\"treeHash\":"
        + Demanded.q treeHash
        + ",\"envelope\":"
        + Demanded.q envelope
        + bound

    /// The canonical preimage of a pair — the string the sink signs and the
    /// verifier recomputes. Self-describing (kind and version ride in it), so
    /// the bytes cannot be mistaken for any other attestation this seam is
    /// asked to sign. An unbound pair's preimage is version 1's, unchanged; a
    /// bound pair's is version 2's, so the two can never be the same string.
    let preimage (treeHash: string) (envelope: string) (binding: EnvelopeBinding option) : string =
        "{" + signedMembers treeHash envelope binding + "}"

    /// The digest a successor names its predecessor by (Phase 2906, D78): the
    /// SHA-256 of the pair's preimage — the members its signature covers, as
    /// the record carries them — in the tree hash's own `sha256:` form. Not
    /// over the key id or the signature, which the preimage does not cover:
    /// the digest names WHAT was vouched for; whether it was, and by whom, is
    /// `verify`'s answer.
    let digest (signed: SignedEnvelope) : string =
        ProgramWire.ContentAddressPrefix
        + Hash.sha256Hex (preimage signed.TreeHash signed.Envelope signed.Binding)

    /// Does `successor` name exactly `predecessor` as the pair it replaces?
    /// Total over both records (Phase 2906, D78).
    ///
    /// It verifies NEITHER signature: it compares the predecessor named inside
    /// the successor's binding with the `digest` of the predecessor's carried
    /// members, and nothing else. A host verifies each pair with `verify`
    /// first — the successor's signature is what makes the name it carries the
    /// signer's, and the predecessor's is what makes the digest name a pair
    /// someone vouched for. Nor does it say which pair is current, or follow a
    /// chain: those are the host's.
    let lineage (successor: SignedEnvelope) (predecessor: SignedEnvelope) : Result<unit, LineageRefusal> =
        let held = digest predecessor

        match successor.Binding |> Option.bind (fun binding -> binding.Predecessor) with
        | None -> Error(LineageRefusal.NoPredecessor held)
        | Some named when named <> held -> Error(LineageRefusal.WrongPredecessor(named, held))
        | Some _ -> Ok()

    /// Sign a CONTENT ADDRESS paired with a demanded projection (Phase 1982,
    /// H1): `sign` without the tree, for a program whose identity is a
    /// document rather than a tree — a handler registration under a domain
    /// that fills only the state axis, addressed by
    /// `HandlerWire.contentAddress`. The preimage, the record and the sink's
    /// obligations are `sign`'s exactly; only where the address comes from
    /// differs, and `sign` is this with the tree's hash.
    let signAddressed
        (sink: Fuaran.Core.IAttestationSink)
        (binding: EnvelopeBinding option)
        (address: string)
        (projection: DemandedProjection)
        : Result<SignedEnvelope, SignRefusal> =
        match binding with
        | Some unusable when not (usable unusable) -> Error(SignRefusal.BindingUnusable unusable)
        | _ ->
            let envelope = Demanded.encode projection
            let head = preimage address envelope binding

            match sink.Sign head with
            | None -> Error SignRefusal.SinkDeclined
            | Some attestation when attestation.Head <> head -> Error SignRefusal.SinkAnsweredForAnotherHead
            | Some attestation ->
                Ok
                    { TreeHash = address
                      Envelope = envelope
                      Binding = binding
                      KeyId = attestation.KeyId
                      Signature = attestation.Signature }

    /// Sign a tree paired with its demanded envelope, through a host-supplied
    /// sink. `project` is the walk that produces the envelope — `Demanded.ofTree`
    /// for the client tier, or a placement's own two-tier walk — so the same
    /// function serves every placement and the walk is named at the call site.
    /// `binding` is the audience and interval the signer vouches for, or `None`
    /// for an unbound pair (Phase 2905).
    let sign
        (state: StateWitness<'Node, 'Op>)
        (sink: Fuaran.Core.IAttestationSink)
        (binding: EnvelopeBinding option)
        (project: 'Node -> DemandedProjection)
        (root: 'Node)
        : Result<SignedEnvelope, SignRefusal> =
        signAddressed sink binding (treeHash state root) (project root)

    // ─── drift ───────────────────────────────────────────────────────────────

    let private except (xs: 'a list) (ys: 'a list) : 'a list =
        xs |> List.filter (fun x -> not (List.contains x ys))

    let private serverExcept (a: ServerDemand) (b: ServerDemand) : ServerDemand =
        { Effects = except a.Effects b.Effects
          Capabilities = except a.Capabilities b.Capabilities
          Functions = except a.Functions b.Functions
          Channels = except a.Channels b.Channels
          Reach = except a.Reach b.Reach
          Replay = except a.Replay b.Replay
          Undo = except a.Undo b.Undo
          // Whole clause-set per capability, never clause by clause: a host that
          // RELAXED a bound and a host that never declared one are both "this
          // capability's policy is no longer what was signed", and the drift
          // report's job is to hand the verifier the signed policy and the
          // recomputed one rather than a diff of bounds it would have to
          // reassemble.
          Constraints = except a.Constraints b.Constraints }

    /// Everything `a` demands that `b` does not. On the server tier the option
    /// is preserved: `a` carrying a tier `b` does not is reported as that whole
    /// tier — an empty one included, because "walked and found nothing" beyond
    /// "never walked" is a difference in facts, not in demands.
    let private projectionExcept (a: DemandedProjection) (b: DemandedProjection) : DemandedProjection =
        { Effects = except a.Effects b.Effects
          HostCalls = except a.HostCalls b.HostCalls
          StateNamespaces = except a.StateNamespaces b.StateNamespaces
          OpaqueHandlers = except a.OpaqueHandlers b.OpaqueHandlers
          Iterations = except a.Iterations b.Iterations
          OpaqueLeaves = except a.OpaqueLeaves b.OpaqueLeaves
          Values = except a.Values b.Values
          // A quantity is in excess when `a` spends MORE of it than `b` says
          // (Phase 2261) — a dearer worst case under the same name and unit,
          // or a quantity `b` never priced — carried with `a`'s figure so the
          // reader sees the number the signed one no longer bounds.
          Quantities =
            a.Quantities
            |> List.filter (fun q ->
                not (
                    b.Quantities
                    |> List.exists (fun o -> o.Name = q.Name && o.Unit = q.Unit && o.WorstCase >= q.WorstCase)
                ))
          Server =
            match a.Server, b.Server with
            | None, _ -> None
            | Some tier, None -> Some tier
            | Some tier, Some other -> Some(serverExcept tier other) }

    /// The drift between the recomputed projection and the signed bytes, or
    /// `None` when the signed bytes read back as exactly the recomputation.
    ///
    /// Compared as DOCUMENTS, not as bytes: the signature is over the
    /// recomputed bytes regardless, so a re-serialised copy that still says the
    /// same thing is not drift — it is the same document, and the signature
    /// check decides whether the pair was signed.
    let private driftOf (recomputed: DemandedProjection) (signed: string) : EnvelopeDrift option =
        match Demanded.decode signed with
        | Ok carried when carried = recomputed -> None
        | Ok carried ->
            Some
                { Excess = projectionExcept recomputed carried
                  Shortfall = projectionExcept carried recomputed
                  Unreadable = None }
        | Error failure ->
            Some
                { Excess = recomputed
                  Shortfall = Demanded.empty
                  Unreadable = Some failure }

    /// Verify a record signed over a CONTENT ADDRESS (Phase 1982, H1), by
    /// recomputation: the caller hands the address and the projection it
    /// RECOMPUTED from the registration it holds — never the carried bytes —
    /// and the record is checked against them exactly as `verify` checks a
    /// tree's. `verify` is this with the tree's hash and its walk.
    let verifyAddressed
        (crypto: ClaimVerifier<'Key>)
        (key: 'Key option)
        (check: BindingCheck)
        (address: string)
        (projection: DemandedProjection)
        (signed: SignedEnvelope)
        : Async<Result<VerifiedEnvelope, VerifyRefusal>> =
        async {
            match key with
            | None -> return Error VerifyRefusal.NoKey
            | Some key when crypto.KeyId key <> signed.KeyId ->
                return Error(VerifyRefusal.ForeignKey(signed.KeyId, crypto.KeyId key))
            | Some key ->
                let hash = address

                match driftOf projection signed.Envelope with
                | Some drift -> return Error(VerifyRefusal.EnvelopeDrift drift)
                | None ->
                    // Over the RECOMPUTED preimage — the carried tree hash and
                    // envelope bytes have no say in what is checked. The
                    // binding cannot be recomputed, so the carried one goes
                    // into the preimage and the signature decides whether it
                    // is the signer's: a tampered one fails HERE.
                    let head = preimage hash (Demanded.encode projection) signed.Binding
                    let! verified = crypto.Verify head signed.Signature key

                    if not verified then
                        return Error(VerifyRefusal.BadSignature(signed.TreeHash, hash))
                    else
                        // Only now is the binding the signer's, so only now is
                        // it judged against what the host asked.
                        let judged =
                            match check, signed.Binding with
                            | BindingCheck.Neither, None -> Ok None
                            | BindingCheck.Neither, Some binding -> Error(VerifyRefusal.UncheckedBinding binding)
                            | BindingCheck.Within(audience, now), None -> Error(VerifyRefusal.Unbound(audience, now))
                            | BindingCheck.Within(audience, _), Some binding when audience <> binding.Audience ->
                                Error(VerifyRefusal.WrongAudience(audience, binding.Audience))
                            | BindingCheck.Within(_, now), Some binding when now < binding.NotBefore ->
                                Error(VerifyRefusal.NotYetValid(now, binding.NotBefore))
                            | BindingCheck.Within(_, now), Some binding when now >= binding.NotAfter ->
                                Error(VerifyRefusal.Expired(now, binding.NotAfter))
                            | BindingCheck.Within _, Some binding -> Ok(Some binding)

                        return
                            judged
                            |> Result.map (fun binding ->
                                { TreeHash = hash
                                  Projection = projection
                                  Binding = binding
                                  KeyId = crypto.KeyId key })
        }

    /// Verify a signed pair by recomputation, under a public key.
    ///
    /// COLD: no host, no performer, no model — the tree, the walk, the key and
    /// the crypto are everything it reads. `project` must be the walk the
    /// signer used; a client-tier walk over a server-signed record reports the
    /// server tier as shortfall, which is the honest answer rather than a
    /// defect. `key` is optional only so that its absence can be REFUSED: there
    /// is no path through this function that checks the envelope and not the
    /// signature. Asynchronous because the crypto seam is — browser crypto is —
    /// and a synchronous host adapts trivially. `check` is what the host asks
    /// of the binding (Phase 2905): `BindingCheck.Neither` verifies an unbound
    /// pair exactly as before the binding existed.
    let verify
        (state: StateWitness<'Node, 'Op>)
        (crypto: ClaimVerifier<'Key>)
        (key: 'Key option)
        (check: BindingCheck)
        (project: 'Node -> DemandedProjection)
        (root: 'Node)
        (signed: SignedEnvelope)
        : Async<Result<VerifiedEnvelope, VerifyRefusal>> =
        verifyAddressed crypto key check (treeHash state root) (project root) signed

    // ─── the record as a wire document ───────────────────────────────────────

    /// Encode the signed record as a self-describing JSON document: the signed
    /// members exactly as the preimage renders them (four, seven for a bound
    /// record, or eight when it names a predecessor), then the key id and the signature beside them. Deterministic,
    /// and the demanded document rides inside as a string so its bytes survive
    /// verbatim.
    let encode (signed: SignedEnvelope) : string =
        "{"
        + signedMembers signed.TreeHash signed.Envelope signed.Binding
        + ",\"keyId\":"
        + Demanded.q signed.KeyId
        + ",\"signature\":"
        + Demanded.q signed.Signature
        + "}"

    let private declared =
        [ "kind"; "version"; "treeHash"; "envelope"; "keyId"; "signature" ]

    let private declaredBound =
        declared @ [ "audience"; "notBefore"; "notAfter"; "predecessor" ]

    /// A bound record's predecessor (Phase 2906): an optional member, absent
    /// when the signer named none, and a `sha256:` content address when present.
    let private predecessorOf root : Result<string option, DemandedDecodeFailure> =
        match root with
        | JObj fields when fields |> List.exists (fun (name, _) -> name = "predecessor") ->
            Demanded.requireString (Some BoundVersion) "predecessor" "predecessor" root
            |> Result.bind (fun predecessor ->
                if ProgramWire.isContentAddress predecessor then
                    Ok(Some predecessor)
                else
                    Demanded.failWith
                        DemandedDefect.WrongType
                        (Some BoundVersion)
                        "predecessor"
                        ("member 'predecessor' is not a '"
                         + ProgramWire.ContentAddressPrefix
                         + "' content address"))
        | _ -> Ok None

    /// A bound record's instant, in canonical decimal text only — the reading
    /// the windowed limit's counters use, so one number has one spelling.
    let private requireInstant (name: string) root : Result<int64, DemandedDecodeFailure> =
        Demanded.requireString (Some BoundVersion) name name root
        |> Result.bind (fun text ->
            match ArgumentPolicy.integerOf text with
            | Some instant -> Ok instant
            | None ->
                Demanded.failWith
                    DemandedDefect.WrongType
                    (Some BoundVersion)
                    name
                    ("member '" + name + "' is not an instant in canonical decimal text"))

    /// The binding a record of `version` carries: none at version 1, and at
    /// version 2 the three members and an optional predecessor, refused whole when no host could accept
    /// them — a record no signer here writes.
    let private bindingOf (version: int) root : Result<EnvelopeBinding option, DemandedDecodeFailure> =
        if version = Version then
            Ok None
        else
            Demanded.requireString (Some BoundVersion) "audience" "audience" root
            |> Result.bind (fun audience ->
                requireInstant "notBefore" root
                |> Result.bind (fun notBefore ->
                    requireInstant "notAfter" root
                    |> Result.bind (fun notAfter ->
                        predecessorOf root
                        |> Result.map (fun predecessor ->
                            { Audience = audience
                              NotBefore = notBefore
                              NotAfter = notAfter
                              Predecessor = predecessor }))))
            |> Result.bind (fun binding ->
                if usable binding then
                    Ok(Some binding)
                elif binding.Audience = "" then
                    Demanded.failWith
                        DemandedDefect.NotCanonical
                        (Some BoundVersion)
                        "audience"
                        "the binding names an empty audience; no signer writes one"
                else
                    Demanded.failWith
                        DemandedDefect.NotCanonical
                        (Some BoundVersion)
                        "notAfter"
                        "the binding's interval holds no instant; no signer writes one")

    /// Read a signed record back. Total over its input, never partial, two
    /// versions (unbound and bound, each with its own member set), every
    /// undeclared member refused — the discipline
    /// `Demanded.decode` sets, under its failure vocabulary, because this record
    /// is the same class of untrusted document.
    ///
    /// The demanded document inside is NOT decoded here: the wire is unchanged,
    /// and reading it is `Demanded.decode`'s job — `verify` does so, and reports
    /// an unreadable one as drift rather than refusing the record.
    let decode (json: string) : Result<SignedEnvelope, DemandedDecodeFailure> =
        Demanded.parseDocument json
        |> Result.bind (fun (root, erased) ->
            // `kind` and `version` are answered FIRST, exactly as the demanded
            // reader answers them: a document of another kind is told that,
            // rather than being refused for a member shape it was never
            // required to have.
            Demanded.requireString None "kind" "kind" root
            |> Result.bind (fun kind ->
                if kind <> Kind then
                    Demanded.failWith
                        DemandedDefect.UnknownKind
                        None
                        "kind"
                        ("this reader reads '" + Kind + "' documents; this one is '" + kind + "'")
                else
                    Demanded.requireInt None "version" "version" root)
            |> Result.bind (fun version ->
                if version <> Version && version <> BoundVersion then
                    Demanded.failWith
                        DemandedDefect.UnknownVersion
                        (Some version)
                        "version"
                        ("this reader reads versions "
                         + string Version
                         + " and "
                         + string BoundVersion
                         + "; the document declares "
                         + string version)
                else
                    // The parser erases a member spelled `null` so the demanded
                    // document's absent tier can be read; this record declares
                    // no such member, so an erased one is a member of the wrong
                    // shape rather than a document this reader can read whole.
                    match erased with
                    | [] -> Ok version
                    | key :: _ ->
                        Demanded.failWith
                            DemandedDefect.WrongType
                            (Some version)
                            key
                            ("member '" + key + "' is null; this document declares no nullable member"))
            |> Result.bind (fun version ->
                // Version 1 declares no binding member, so a version-1 record
                // carrying one is refused rather than read as unbound: the
                // binding would otherwise be dropped unseen.
                Demanded.declaredOnly (Some version) "" (if version = Version then declared else declaredBound) root
                |> Result.bind (fun () -> Demanded.requireString (Some version) "treeHash" "treeHash" root)
                |> Result.bind (fun hash ->
                    if ProgramWire.isContentAddress hash then
                        Ok hash
                    else
                        Demanded.failWith
                            DemandedDefect.WrongType
                            (Some version)
                            "treeHash"
                            ("member 'treeHash' is not a '"
                             + ProgramWire.ContentAddressPrefix
                             + "' content address"))
                |> Result.bind (fun hash ->
                    Demanded.requireString (Some version) "envelope" "envelope" root
                    |> Result.bind (fun envelope ->
                        bindingOf version root
                        |> Result.bind (fun binding ->
                            Demanded.requireString (Some version) "keyId" "keyId" root
                            |> Result.bind (fun keyId ->
                                Demanded.requireString (Some version) "signature" "signature" root
                                |> Result.map (fun signature ->
                                    { TreeHash = hash
                                      Envelope = envelope
                                      Binding = binding
                                      KeyId = keyId
                                      Signature = signature })))))))
