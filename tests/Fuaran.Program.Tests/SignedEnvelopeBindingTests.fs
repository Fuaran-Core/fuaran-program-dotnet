module Fuaran.Program.Tests.SignedEnvelopeBindingTests

// ─── the signed envelope says where and when it is valid (Phase 2905, D77) ───
//
// A signed pair bound nothing but the tree hash and the demanded bytes, so it
// verified on any host holding the key, at any time. A signer may now bind the
// pair to an AUDIENCE and a validity INTERVAL inside the preimage, and a host
// verifies with the audience it is and its own clock reading. This pins:
//
//  1. The premise: an unbound pair names no host and no instant, so it
//     verifies alike for two hosts a year apart.
//  2. A bound and an unbound pair never share a preimage, and neither
//     signature stands for the other.
//  3. The right audience inside the interval verifies; a wrong audience, an
//     early reading and an expired one each refuse by name, carrying what was
//     expected and what was signed.
//  4. A tampered audience or interval fails the SIGNATURE.
//  5. An unbound pair verifies as before when neither check is asked for, and
//     refuses when one is; a bound pair verified with neither check refuses.
//  6. A binding no host could accept is refused at sign, before the sink.
//  7. The record's two versions on the wire, and the server placement.

open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

/// A keyed test signature: the SHA-256 of the key's secret and the head. Not
/// cryptography worth the name, and it does not need to be: what is under test
/// is WHICH bytes are signed and recomputed, and any change to them changes
/// this signature exactly as it would change a real one.
let private signatureOf (secret: string) (head: string) = Hash.sha256Hex (secret + "\n" + head)

/// A signer whose sink records every head it was asked to sign.
let private signer (keyId: string) (secret: string) =
    let asked = ResizeArray<string>()

    let sink =
        { new IAttestationSink with
            member _.Sign head =
                asked.Add head

                Some(
                    { Head = head
                      KeyId = keyId
                      Signature = signatureOf secret head }
                    : Attestation
                )

            member _.Verify attestation head =
                attestation.Head = head && attestation.Signature = signatureOf secret head }

    sink, asked

/// A host's verifier over the same key. Two calls build two independent
/// verifiers — two hosts that hold one public key.
let private verifierFor () : ClaimVerifier<string * string> =
    { KeyId = fst
      Verify = fun head signature (_, secret) -> async { return signature = signatureOf secret head } }

let private key = "operator", "secret"

let private tree: ToyNode =
    { Id = "root"
      Label = Const(JStr "root")
      Handlers = [ "tap", Beep 2 ]
      Children = [] }

let private project (root: ToyNode) = Demanded.ofTree witness root

/// 2025-12-01T00:00:00Z, in seconds since the Unix epoch.
let private t0 = 1764547200L
let private day = 86400L
let private year = 365L * day

let private binding: EnvelopeBinding =
    { Audience = "deploy:production"
      NotBefore = t0
      NotAfter = t0 + 30L * day
      Predecessor = None }

let private signTree (binding: EnvelopeBinding option) (root: ToyNode) =
    let sink, _ = signer "operator" "secret"

    match SignedEnvelope.sign witness.State sink binding project root with
    | Ok signed -> signed
    | Error refusal -> failtestf "sign refused: %A" refusal

let private signWith (binding: EnvelopeBinding option) = signTree binding tree

let private verifyTree (check: BindingCheck) (root: ToyNode) (signed: SignedEnvelope) =
    SignedEnvelope.verify witness.State (verifierFor ()) (Some key) check project root signed
    |> Async.RunSynchronously

let private verifyWith (check: BindingCheck) (signed: SignedEnvelope) = verifyTree check tree signed

let private refusalOf (result: Result<VerifiedEnvelope, VerifyRefusal>) =
    match result with
    | Error refusal -> refusal
    | Ok verified -> failtestf "expected a refusal; it verified: %A" verified

[<Tests>]
let tests =
    testList
        "the signed envelope's binding (Phase 2905, D77)"
        [ test "the premise: an unbound pair names no host and no instant, so two hosts a year apart both accept it" {
              let signed = signWith None
              let head = SignedEnvelope.preimage signed.TreeHash signed.Envelope None

              Expect.stringStarts head "{\"kind\":\"signed-demanded\",\"version\":1," "version 1's preimage, unchanged"
              Expect.isFalse (head.Contains "audience") "no audience is signed"
              Expect.isFalse (head.Contains "notBefore" || head.Contains "notAfter") "no instant is signed"

              // Two hosts, each with its own verifier over the one key: a test
              // host now, and production a year later. Neither has anything
              // of its own to offer an unbound pair, and both accept it.
              for _host, _clock in [ "deploy:test", t0; "deploy:production", t0 + year ] do
                  match
                      SignedEnvelope.verify
                          witness.State
                          (verifierFor ())
                          (Some key)
                          BindingCheck.Neither
                          project
                          tree
                          signed
                      |> Async.RunSynchronously
                  with
                  | Ok verified -> Expect.isNone verified.Binding "the pair is unbound"
                  | Error refusal -> failtestf "an unbound pair refused under neither check: %A" refusal
          }

          test "a bound pair and an unbound pair never share a preimage, and neither signature stands for the other" {
              let unbound = signWith None
              let bound = signWith (Some binding)

              Expect.equal bound.TreeHash unbound.TreeHash "one tree"
              Expect.equal bound.Envelope unbound.Envelope "one demanded document"

              let unboundHead = SignedEnvelope.preimage unbound.TreeHash unbound.Envelope None
              let boundHead = SignedEnvelope.preimage bound.TreeHash bound.Envelope (Some binding)

              Expect.notEqual boundHead unboundHead "the binding is inside the preimage"
              Expect.stringStarts boundHead "{\"kind\":\"signed-demanded\",\"version\":2," "a bound pair is version 2"
              Expect.notEqual bound.Signature unbound.Signature "so the signatures differ"

              // An audience spelled to imitate the members after it is still one
              // escaped string: no binding renders as another binding's bytes.
              let imitating =
                  { binding with
                      Audience = "a\",\"notBefore\":\"0" }

              Expect.notEqual
                  (SignedEnvelope.preimage bound.TreeHash bound.Envelope (Some imitating))
                  boundHead
                  "an audience cannot forge an interval"

              // Grafting a binding onto an unbound signature, or stripping one
              // from a bound signature, is a bad signature — never a pass.
              match
                  refusalOf (
                      verifyWith (BindingCheck.Within(binding.Audience, t0)) { unbound with Binding = Some binding }
                  )
              with
              | VerifyRefusal.BadSignature _ -> ()
              | other -> failtestf "a grafted binding: %A" other

              match refusalOf (verifyWith BindingCheck.Neither { bound with Binding = None }) with
              | VerifyRefusal.BadSignature _ -> ()
              | other -> failtestf "a stripped binding: %A" other
          }

          test "the right audience inside the interval verifies, at both of its edges" {
              let signed = signWith (Some binding)

              for now in [ binding.NotBefore; t0 + day; binding.NotAfter - 1L ] do
                  match verifyWith (BindingCheck.Within(binding.Audience, now)) signed with
                  | Ok verified ->
                      Expect.equal verified.Binding (Some binding) "the verified binding is the signed one"
                      Expect.equal verified.KeyId "operator" "under the signer's key"
                  | Error refusal -> failtestf "refused at %d: %A" now refusal
          }

          test "a wrong audience, an early reading and an expired one each refuse by name" {
              let signed = signWith (Some binding)

              Expect.equal
                  (refusalOf (verifyWith (BindingCheck.Within("deploy:test", t0 + day)) signed))
                  (VerifyRefusal.WrongAudience("deploy:test", binding.Audience))
                  "a pair signed for production is refused by the test host"

              Expect.equal
                  (refusalOf (verifyWith (BindingCheck.Within(binding.Audience, t0 - 1L)) signed))
                  (VerifyRefusal.NotYetValid(t0 - 1L, binding.NotBefore))
                  "one second before the interval opens"

              Expect.equal
                  (refusalOf (verifyWith (BindingCheck.Within(binding.Audience, binding.NotAfter)) signed))
                  (VerifyRefusal.Expired(binding.NotAfter, binding.NotAfter))
                  "the not-after instant is exclusive"

              Expect.equal
                  (refusalOf (verifyWith (BindingCheck.Within(binding.Audience, t0 + year)) signed))
                  (VerifyRefusal.Expired(t0 + year, binding.NotAfter))
                  "a pair signed last year is refused today"
          }

          test "a tampered audience or interval fails the signature, even when the tamper would pass the check" {
              let signed = signWith (Some binding)

              let tampered =
                  [ "audience",
                    { binding with
                        Audience = "deploy:test" },
                    "deploy:test",
                    t0 + day
                    "notBefore", { binding with NotBefore = t0 - year }, binding.Audience, t0 - day
                    "notAfter",
                    { binding with
                        NotAfter = t0 + 2L * year },
                    binding.Audience,
                    t0 + year ]

              for name, forged, audience, now in tampered do
                  match
                      refusalOf (verifyWith (BindingCheck.Within(audience, now)) { signed with Binding = Some forged })
                  with
                  | VerifyRefusal.BadSignature(carried, recomputed) ->
                      Expect.equal carried recomputed "the tree did not move; the bytes are forged"
                  | other -> failtestf "a tampered %s: %A" name other
          }

          test "an unbound pair verifies as before under neither check, and refuses when a check is asked for" {
              let signed = signWith None

              match verifyWith BindingCheck.Neither signed with
              | Ok verified -> Expect.equal verified.TreeHash signed.TreeHash "the pair verifies as it did"
              | Error refusal -> failtestf "an unbound pair refused under neither check: %A" refusal

              Expect.equal
                  (refusalOf (verifyWith (BindingCheck.Within("deploy:production", t0)) signed))
                  (VerifyRefusal.Unbound("deploy:production", t0))
                  "a host that asks for a check an unbound pair cannot answer is refused"
          }

          test "a bound pair verified with neither check is refused, carrying what was signed" {
              let signed = signWith (Some binding)

              Expect.equal
                  (refusalOf (verifyWith BindingCheck.Neither signed))
                  (VerifyRefusal.UncheckedBinding binding)
                  "the audience and interval would go unchecked"
          }

          test "the binding is judged only after the key, the drift and the signature" {
              let signed = signWith (Some binding)
              let wrongHost = BindingCheck.Within("deploy:test", t0 + year)

              Expect.equal
                  (SignedEnvelope.verify witness.State (verifierFor ()) None wrongHost project tree signed
                   |> Async.RunSynchronously
                   |> refusalOf)
                  VerifyRefusal.NoKey
                  "no key is refused first"

              let moved =
                  { tree with
                      Handlers = [ "tap", Beep 2; "hold", Hush ] }

              match
                  SignedEnvelope.verify witness.State (verifierFor ()) (Some key) wrongHost project moved signed
                  |> Async.RunSynchronously
                  |> refusalOf
              with
              | VerifyRefusal.EnvelopeDrift _ -> ()
              | other -> failtestf "drift is answered before the binding: %A" other
          }

          test "a binding no host could accept is refused at sign, before the sink is asked" {
              for unusable in
                  [ { binding with Audience = "" }
                    { binding with
                        NotAfter = binding.NotBefore }
                    { binding with
                        NotAfter = binding.NotBefore - 1L }
                    { binding with
                        NotAfter = 1000000000000000000L } ] do
                  let sink, asked = signer "operator" "secret"

                  match SignedEnvelope.sign witness.State sink (Some unusable) project tree with
                  | Error(SignRefusal.BindingUnusable refused) -> Expect.equal refused unusable "the binding is named"
                  | other -> failtestf "an unusable binding signed: %A" other

                  Expect.isEmpty asked "the sink was never asked"
          }

          test "the record's two versions on the wire" {
              let unbound = signWith None
              let bound = signWith (Some binding)

              Expect.equal (SignedEnvelope.decode (SignedEnvelope.encode bound)) (Ok bound) "a bound record round-trips"

              Expect.equal
                  (SignedEnvelope.decode (SignedEnvelope.encode unbound))
                  (Ok unbound)
                  "an unbound record round-trips"

              let unboundText = SignedEnvelope.encode unbound

              Expect.isFalse (unboundText.Contains "audience") "an unbound record carries no binding member"

              Expect.stringContains
                  (SignedEnvelope.encode bound)
                  "\"notBefore\":\"1764547200\""
                  "instants are decimal text"

              let defectOf (text: string) =
                  match SignedEnvelope.decode text with
                  | Error failure -> failure.Defect, failure.Field
                  | Ok signed -> failtestf "decoded: %A" signed

              let boundText = SignedEnvelope.encode bound

              Expect.equal
                  (defectOf (unboundText.Replace(",\"keyId\"", ",\"audience\":\"x\",\"keyId\"")))
                  (DemandedDefect.UndeclaredMember, "audience")
                  "a version-1 record carrying a binding member is refused, never read as unbound"

              Expect.equal
                  (defectOf (boundText.Replace(",\"notAfter\":\"" + string binding.NotAfter + "\"", "")))
                  (DemandedDefect.MissingMember, "notAfter")
                  "a version-2 record carries the whole binding"

              Expect.equal
                  (defectOf (boundText.Replace("\"notBefore\":\"1764547200\"", "\"notBefore\":\"01764547200\"")))
                  (DemandedDefect.WrongType, "notBefore")
                  "an instant has one spelling"

              Expect.equal
                  (defectOf (boundText.Replace("\"notBefore\":\"1764547200\"", "\"notBefore\":1764547200")))
                  (DemandedDefect.WrongType, "notBefore")
                  "an instant is text, never the document's 32-bit number"

              Expect.equal
                  (defectOf (
                      boundText.Replace(
                          "\"notAfter\":\"" + string binding.NotAfter + "\"",
                          "\"notAfter\":\"" + string binding.NotBefore + "\""
                      )
                  ))
                  (DemandedDefect.NotCanonical, "notAfter")
                  "an interval holding no instant is no signer's record"

              Expect.equal
                  (defectOf (boundText.Replace("\"version\":2", "\"version\":3")))
                  (DemandedDefect.UnknownVersion, "version")
                  "a version this reader does not read is refused"
          }

          test "the server placement binds and checks the same way" {
              let handler: Handler<ToyAction, ToyOp> =
                  { Name = "tap"
                    Stages = [ Effect(ServerEffect.ApplyOps [ Relabel("root", "renamed") ]) ] }

              let handlers = Map.ofList [ "tap", handler ]
              let sink, _ = signer "operator" "secret"

              let signed =
                  match ServerDemanded.sign witness sink (Some binding) handlers tree with
                  | Ok signed -> signed
                  | Error refusal -> failtestf "sign refused: %A" refusal

              let verify check =
                  ServerDemanded.verify witness (verifierFor ()) (Some key) check handlers tree signed
                  |> Async.RunSynchronously

              match verify (BindingCheck.Within(binding.Audience, t0 + day)) with
              | Ok verified -> Expect.equal verified.Binding (Some binding) "verified for its audience, in its interval"
              | Error refusal -> failtestf "refused: %A" refusal

              Expect.equal
                  (refusalOf (verify (BindingCheck.Within("deploy:test", t0 + day))))
                  (VerifyRefusal.WrongAudience("deploy:test", binding.Audience))
                  "and refused for another"

              Expect.equal
                  (refusalOf (verify BindingCheck.Neither))
                  (VerifyRefusal.UncheckedBinding binding)
                  "and refused unchecked"

              let registry = ServerEffectRegistry.permissive ServerEffectRegistry.denyAll
              let sink, _ = signer "operator" "secret"

              let withPolicy =
                  match ServerDemanded.signWithRegistry witness sink (Some binding) registry handlers tree with
                  | Ok signed -> signed
                  | Error refusal -> failtestf "sign refused: %A" refusal

              Expect.equal
                  (ServerDemanded.verifyWithRegistry
                      witness
                      (verifierFor ())
                      (Some key)
                      (BindingCheck.Within(binding.Audience, t0 + year))
                      registry
                      handlers
                      tree
                      withPolicy
                   |> Async.RunSynchronously
                   |> refusalOf)
                  (VerifyRefusal.Expired(t0 + year, binding.NotAfter))
                  "the registry form judges the interval too"
          } ]

// ─── a signed envelope names the one it replaces (Phase 2906, D78) ───────────
//
// Two signed pairs for two versions of one program were unrelated documents. A
// bound pair may now name the pair it replaces, by the digest of that pair's
// preimage, inside its own preimage; `lineage` answers whether a successor
// names exactly the predecessor a host holds. This pins:
//
//  1. Pairs signed before this phase, at version 1 and version 2, verify
//     unchanged: their preimages are pinned as Phase 2905 wrote them.
//  2. A successor passes the lineage check against its predecessor and is
//     refused against any other, and one naming none is refused by name.
//  3. A tampered, grafted or stripped predecessor fails the SIGNATURE.
//  4. A pair with a predecessor and one without never share a preimage.
//  5. The check verifies neither signature, and the digest is the tree's hash
//     over the preimage.
//  6. Only a bound pair names one: the wire, and the sign-time refusal.

/// JSON string escaping for the hand-built preimages below: the toy tree's
/// strings carry quotes and nothing else that needs escaping.
let private quoted (s: string) =
    "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""

/// A replanned tree: the same root with one more handler.
let private replanned: ToyNode =
    { tree with
        Handlers = [ "tap", Beep 2; "hold", Hush ] }

/// The successor's binding: the next thirty days, naming `predecessor`.
let private successorBinding (predecessor: SignedEnvelope) : EnvelopeBinding =
    { binding with
        NotBefore = binding.NotAfter
        NotAfter = binding.NotAfter + 30L * day
        Predecessor = Some(SignedEnvelope.digest predecessor) }

[<Tests>]
let lineageTests =
    testList
        "a signed envelope names the one it replaces (Phase 2906, D78)"
        [ test "pairs signed before this phase verify unchanged, at version 1 and version 2" {
              let address = SignedEnvelope.treeHash witness.State tree
              let envelope = Demanded.encode (project tree)

              let v1 =
                  "{\"kind\":\"signed-demanded\",\"version\":1,\"treeHash\":"
                  + quoted address
                  + ",\"envelope\":"
                  + quoted envelope
                  + "}"

              let v2 =
                  "{\"kind\":\"signed-demanded\",\"version\":2,\"treeHash\":"
                  + quoted address
                  + ",\"envelope\":"
                  + quoted envelope
                  + ",\"audience\":\"deploy:production\",\"notBefore\":\"1764547200\",\"notAfter\":\"1767139200\"}"

              Expect.equal (SignedEnvelope.preimage address envelope None) v1 "version 1's preimage, byte for byte"

              Expect.equal
                  (SignedEnvelope.preimage address envelope (Some binding))
                  v2
                  "version 2's preimage without a predecessor, byte for byte as Phase 2905 wrote it"

              // Records as a signer wrote them before this phase: the signature
              // over the pinned bytes, not over anything this phase renders.
              let old (binding: EnvelopeBinding option) (head: string) =
                  { TreeHash = address
                    Envelope = envelope
                    Binding = binding
                    KeyId = "operator"
                    Signature = signatureOf "secret" head }

              match verifyWith BindingCheck.Neither (old None v1) with
              | Ok verified -> Expect.isNone verified.Binding "the version-1 pair verifies, unbound"
              | Error refusal -> failtestf "a version-1 pair refused: %A" refusal

              match verifyWith (BindingCheck.Within(binding.Audience, t0 + day)) (old (Some binding) v2) with
              | Ok verified -> Expect.equal verified.Binding (Some binding) "the version-2 pair verifies, naming none"
              | Error refusal -> failtestf "a version-2 pair refused: %A" refusal

              for record in [ old None v1; old (Some binding) v2 ] do
                  let text = SignedEnvelope.encode record
                  Expect.isFalse (text.Contains "predecessor") "neither record carries a predecessor member"
                  Expect.equal (SignedEnvelope.decode text) (Ok record) "and each reads back as it was"
          }

          test "a successor naming its predecessor passes against that predecessor and is refused against any other" {
              let predecessor = signWith (Some binding)
              let successor = signTree (Some(successorBinding predecessor)) replanned

              Expect.equal (SignedEnvelope.lineage successor predecessor) (Ok()) "the predecessor it names"

              match verifyTree (BindingCheck.Within(binding.Audience, binding.NotAfter + day)) replanned successor with
              | Ok verified ->
                  Expect.equal
                      (verified.Binding |> Option.bind (fun b -> b.Predecessor))
                      (Some(SignedEnvelope.digest predecessor))
                      "the verified binding names the predecessor"
              | Error refusal -> failtestf "the successor refused: %A" refusal

              let others =
                  [ "an unbound pair of the same tree", signWith None
                    "a pair bound for another audience",
                    signWith (
                        Some
                            { binding with
                                Audience = "deploy:test" }
                    )
                    "a pair of the replanned tree", signTree (Some binding) replanned
                    "the successor itself", successor ]

              for name, other in others do
                  Expect.equal
                      (SignedEnvelope.lineage successor other)
                      (Error(
                          LineageRefusal.WrongPredecessor(
                              SignedEnvelope.digest predecessor,
                              SignedEnvelope.digest other
                          )
                      ))
                      name
          }

          test "a successor that names no predecessor is refused when one is expected" {
              let predecessor = signWith (Some binding)
              let held = SignedEnvelope.digest predecessor

              Expect.equal
                  (SignedEnvelope.lineage (signTree None replanned) predecessor)
                  (Error(LineageRefusal.NoPredecessor held))
                  "an unbound pair names none"

              Expect.equal
                  (SignedEnvelope.lineage (signTree (Some binding) replanned) predecessor)
                  (Error(LineageRefusal.NoPredecessor held))
                  "nor does a bound pair that does not say"
          }

          test "a tampered, grafted or stripped predecessor fails the signature" {
              let predecessor = signWith (Some binding)
              let other = signWith None
              let named = successorBinding predecessor
              let successor = signTree (Some named) replanned
              let check = BindingCheck.Within(binding.Audience, binding.NotAfter + day)

              let forged =
                  [ "tampered",
                    { successor with
                        Binding =
                            Some
                                { named with
                                    Predecessor = Some(SignedEnvelope.digest other) } }
                    "stripped",
                    { successor with
                        Binding = Some { named with Predecessor = None } } ]

              for name, record in forged do
                  match verifyTree check replanned record with
                  | Error(VerifyRefusal.BadSignature(carried, recomputed)) ->
                      Expect.equal carried recomputed "the tree did not move; the bytes are forged"
                  | other -> failtestf "a %s predecessor: %A" name other

              // A tampered predecessor also fails the lineage check: the name the
              // signature no longer covers is not the predecessor's either.
              Expect.equal
                  (SignedEnvelope.lineage (snd forged.Head) predecessor)
                  (Error(
                      LineageRefusal.WrongPredecessor(SignedEnvelope.digest other, SignedEnvelope.digest predecessor)
                  ))
                  "the tampered name is refused by the lineage check too"

              let unnamed = signTree (Some { named with Predecessor = None }) replanned

              match verifyTree check replanned { unnamed with Binding = Some named } with
              | Error(VerifyRefusal.BadSignature _) -> ()
              | other -> failtestf "a grafted predecessor: %A" other
          }

          test "a pair with a predecessor and one without never share a preimage" {
              let predecessor = signWith (Some binding)
              let named = successorBinding predecessor
              let unnamed = { named with Predecessor = None }
              let address = SignedEnvelope.treeHash witness.State replanned
              let envelope = Demanded.encode (project replanned)

              let withHead = SignedEnvelope.preimage address envelope (Some named)
              let withoutHead = SignedEnvelope.preimage address envelope (Some unnamed)

              Expect.notEqual withHead withoutHead "the predecessor is inside the preimage"
              Expect.stringStarts withHead "{\"kind\":\"signed-demanded\",\"version\":2," "still version 2"

              Expect.stringEnds
                  withHead
                  (",\"predecessor\":" + quoted (SignedEnvelope.digest predecessor) + "}")
                  "the predecessor is the binding's last member"

              Expect.notEqual
                  (SignedEnvelope.preimage address envelope None)
                  withHead
                  "nor does an unbound pair's preimage"

              // An audience spelled to imitate a predecessor is still one
              // escaped string.
              let imitating =
                  { unnamed with
                      Audience = "a\",\"predecessor\":\"" + SignedEnvelope.digest predecessor }

              Expect.notEqual
                  (SignedEnvelope.preimage address envelope (Some imitating))
                  withHead
                  "an audience cannot forge a predecessor"
          }

          test "the lineage check verifies neither signature, and the digest is the tree's hash over the preimage" {
              let predecessor = signWith (Some binding)
              let successor = signTree (Some(successorBinding predecessor)) replanned

              Expect.equal
                  (SignedEnvelope.digest predecessor)
                  ("sha256:"
                   + Hash.sha256Hex (
                       SignedEnvelope.preimage predecessor.TreeHash predecessor.Envelope predecessor.Binding
                   ))
                  "the SHA-256 the tree hash uses, over the preimage"

              Expect.isTrue
                  (ProgramWire.isContentAddress (SignedEnvelope.digest predecessor))
                  "a content address in the tree hash's form"

              let unsigned (signed: SignedEnvelope) =
                  { signed with
                      KeyId = "nobody"
                      Signature = "not a signature" }

              Expect.equal
                  (SignedEnvelope.digest (unsigned predecessor))
                  (SignedEnvelope.digest predecessor)
                  "the digest covers neither the key id nor the signature"

              Expect.equal
                  (SignedEnvelope.lineage (unsigned successor) (unsigned predecessor))
                  (Ok())
                  "it pairs two records and nothing more: whether each was vouched for is verify's answer, asked first"
          }

          test "only a bound pair names a predecessor: the wire, and the refusal at sign" {
              let predecessor = signWith (Some binding)
              let successor = signTree (Some(successorBinding predecessor)) replanned
              let text = SignedEnvelope.encode successor

              Expect.equal (SignedEnvelope.decode text) (Ok successor) "a successor round-trips"

              let defectOf (text: string) =
                  match SignedEnvelope.decode text with
                  | Error failure -> failure.Defect, failure.Field
                  | Ok signed -> failtestf "decoded: %A" signed

              let unboundText = SignedEnvelope.encode (signWith None)

              Expect.equal
                  (defectOf (
                      unboundText.Replace(
                          ",\"keyId\"",
                          ",\"predecessor\":" + quoted (SignedEnvelope.digest predecessor) + ",\"keyId\""
                      )
                  ))
                  (DemandedDefect.UndeclaredMember, "predecessor")
                  "a version-1 record naming a predecessor is refused, never read as unbound"

              let named = quoted (SignedEnvelope.digest predecessor)

              Expect.equal
                  (defectOf (text.Replace("\"predecessor\":" + named, "\"predecessor\":\"replaces the last one\"")))
                  (DemandedDefect.WrongType, "predecessor")
                  "a predecessor is a content address"

              Expect.equal
                  (defectOf (text.Replace("\"predecessor\":" + named, "\"predecessor\":null")))
                  (DemandedDefect.WrongType, "predecessor")
                  "and never null"

              let sink, asked = signer "operator" "secret"

              let unusable =
                  { binding with
                      Predecessor = Some "the last one" }

              match SignedEnvelope.sign witness.State sink (Some unusable) project tree with
              | Error(SignRefusal.BindingUnusable refused) -> Expect.equal refused unusable "the binding is named"
              | other -> failtestf "a predecessor that is no digest signed: %A" other

              Expect.isEmpty asked "the sink was never asked"
          } ]
