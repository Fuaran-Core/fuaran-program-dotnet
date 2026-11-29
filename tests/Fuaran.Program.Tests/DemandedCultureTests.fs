/// DECISIONS.md D76 — the demanded document is the same bytes under every
/// culture.
///
/// `Demanded.encode` wrote its integers through bare interpolation holes, which
/// on .NET is `ToString()` under the CURRENT culture: a negative integer took
/// the culture's negative sign. Under `sv-SE`, `nb-NO` and `fi-FI` that is
/// U+2212, under `ar-SA` U+061C before the sign — so a host of such a culture
/// wrote a document that is not JSON, that its own reader refused, and whose
/// signed pre-image no host of another culture recomputes. What is pinned here:
///
///   * the vectors (`DemandedIntegerVectors`, which the Fable parity leg holds
///     too) — a negative integer in every member that carries one, written as
///     the recorded bytes and read back, under each culture;
///   * the walk — a registration whose host declared a negative floor, taken
///     through `ServerDemanded`, encodes to its invariant-culture bytes and
///     reads back to the same projection under each culture;
///   * the envelope — signed under one culture, it verifies under another;
///   * the premise — that a culture here really does spell a negative integer
///     differently, so none of the above passes for want of one that does.
///
/// The cultures by name need the platform's culture data (ICU); a host built
/// without it reads every one of them as the invariant culture. The CONSTRUCTED
/// culture below does not: it is the invariant culture with its negative sign
/// replaced, so the property is exercised on every host, and the premise test
/// fails rather than passes where it would not be.
module Fuaran.Program.Tests.DemandedCultureTests

open System.Globalization
open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.VerbDomain

/// The invariant culture with `~` for its negative sign: culture-sensitive
/// formatting under it writes minus forty as `~40`, with or without ICU.
let private constructed: CultureInfo =
    let culture = CultureInfo.InvariantCulture.Clone() :?> CultureInfo
    culture.NumberFormat.NegativeSign <- "~"
    culture

/// The invariant culture, the one most hosts run under, the three whose
/// negative sign is U+2212, the one that writes U+061C before it, and the
/// constructed one.
let private cultures: (string * CultureInfo) list =
    [ "invariant", CultureInfo.InvariantCulture
      "en-US", CultureInfo.GetCultureInfo "en-US"
      "sv-SE", CultureInfo.GetCultureInfo "sv-SE"
      "nb-NO", CultureInfo.GetCultureInfo "nb-NO"
      "fi-FI", CultureInfo.GetCultureInfo "fi-FI"
      "ar-SA", CultureInfo.GetCultureInfo "ar-SA"
      "constructed (negative sign '~')", constructed ]

/// Run `work` with `culture` as the current culture, and put the caller's back.
/// The current culture is the calling thread's, and a test body here is
/// synchronous, so no other test observes the change.
let private under (culture: CultureInfo) (work: unit -> 'a) : 'a =
    let before = CultureInfo.CurrentCulture
    CultureInfo.CurrentCulture <- culture

    try
        work ()
    finally
        CultureInfo.CurrentCulture <- before

/// A registration whose op stage the host bounded from below, at a negative
/// floor — the declaration `AtLeast` is documented to carry, through the walk
/// a server host takes it through.
let private projection: DemandedProjection =
    ServerDemanded.ofHandler
        witness
        { Name = "poll"
          Stages = [ Effect(ServerEffect.ApplyOps [ Times(3, [ Publish "origin" ]) ]) ] }
    |> ServerDemanded.withConstraints (
        ServerEffectRegistry.permissive ServerEffectRegistry.denyAll
        |> ServerEffectRegistry.constrain "ApplyOps" [ ServerConstraintClause.AtLeast("count", -40) ]
    )

/// A signer whose signature is a digest of the head, and the verifier that
/// recomputes it: enough to say whether two hosts made the same pre-image,
/// which is the only thing a culture could change.
let private sink: IAttestationSink =
    { new IAttestationSink with
        member _.Sign head =
            Some(
                { Head = head
                  KeyId = "operator"
                  Signature = Hash.sha256Hex head }
                : Attestation
            )

        member _.Verify attestation head =
            attestation.Head = head && attestation.Signature = Hash.sha256Hex head }

let private verifier: ClaimVerifier<string> =
    { KeyId = id
      Verify = fun head signature _ -> async { return signature = Hash.sha256Hex head } }

[<Tests>]
let tests =
    testList
        "the demanded document is the same bytes under every culture (D76)"
        [ test "the premise: culture-sensitive formatting spells minus forty differently here" {
              let spelled = under constructed (fun () -> (-40).ToString())

              Expect.equal
                  spelled
                  "~40"
                  "the constructed culture is in force where the encoder runs, so a culture-sensitive hole would show"
          }

          test "every negative-integer vector holds under every culture" {
              for name, culture in cultures do
                  Expect.equal (under culture DemandedIntegerVectors.failures) [] $"under %s{name}"
          }

          test "a negative AtLeast limit encodes to the invariant-culture bytes and reads back, under every culture" {
              let invariant =
                  under CultureInfo.InvariantCulture (fun () -> Demanded.encode projection)

              Expect.stringContains
                  invariant
                  "{\"clause\":\"atLeast\",\"argument\":\"count\",\"limit\":-40}"
                  "the floor, written with the JSON minus sign"

              for name, culture in cultures do
                  let written, read =
                      under culture (fun () ->
                          let written = Demanded.encode projection
                          written, Demanded.decode written)

                  Expect.equal written invariant $"the bytes under %s{name}"

                  match read with
                  | Ok read -> Expect.equal read projection $"read back to the same projection under %s{name}"
                  | Error failure -> failtestf "under %s the host refused the document it wrote: %A" name failure
          }

          test "an envelope signed under one culture verifies under another" {
              let address = "sha256:" + Hash.sha256Hex "the registration"

              for signerName, signer in cultures do
                  let signed =
                      match under signer (fun () -> SignedEnvelope.signAddressed sink address projection) with
                      | Ok signed -> signed
                      | Error refusal -> failtestf "sign refused under %s: %A" signerName refusal

                  for checkerName, checker in cultures do
                      let verdict =
                          under checker (fun () ->
                              SignedEnvelope.verifyAddressed verifier (Some "operator") address projection signed
                              |> Async.RunSynchronously)

                      match verdict with
                      | Ok verified -> Expect.equal verified.Projection projection "the projection it was signed over"
                      | Error refusal ->
                          failtestf "signed under %s, refused under %s: %A" signerName checkerName refusal
          } ]
