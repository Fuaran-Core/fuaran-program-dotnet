/// A plan's read of the world is TYPED (Phase 2175, D41), pinned at the toy
/// witness under the durable tier:
///
///   * **a typed unavailable read**: a read that could not answer reaches the
///     plan as `Read.Unavailable` naming the read and why — never a default
///     standing in for a read that did not happen;
///   * **through the store's own codec**: a record the codec accepts and a
///     generic reader refuses (a `null` member, which the wire value model
///     cannot represent) is READ; a record the codec refuses is unavailable,
///     naming the codec and its own reason;
///   * **degraded reads before the first op**: the plan's step that precedes
///     its first performed op enumerates the run's unavailable reads and
///     refuses on them, so nothing is performed; the unavailability is
///     journaled like any answer, so a resume meets it again;
///   * **content-keyed memoisation**: a run decodes a content once, keyed by a
///     digest of what it read, and a same-length rewrite inside one tick — which
///     a (length, write-time) key reads as unchanged — decodes the NEW content;
///     a resume decodes the journaled content, never the moved world's.
module Fuaran.Program.Tests.TypedReadTests

open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Runtime
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

// ─── fixtures ────────────────────────────────────────────────────────────────

exception private ProcessDied of string

let private crashing (f: unit -> 'T) : bool =
    try
        f () |> ignore
        false
    with ProcessDied _ ->
        true

let private leaf id label =
    { Id = id
      Label = Const(JStr label)
      Handlers = []
      Children = [] }

let private emptyStore: ServerStore<ToyNode, ToyStore> =
    { Tree =
        { Id = "root"
          Label = Const(JStr "root")
          Handlers = []
          Children = [ leaf "title" "Draft"; leaf "footer" "Plain" ] }
      Bindings = Map.empty }

let private labelOf (id: string) (root: ToyNode) : string option =
    let rec go (n: ToyNode) =
        if n.Id = id then
            match n.Label with
            | Const(JStr label) -> Some label
            | _ -> None
        else
            n.Children |> List.tryPick go

    go root

let private relabel (id: string) (label: string) (root: ToyNode) : ToyNode =
    let rec go (n: ToyNode) =
        if n.Id = id then
            { n with Label = Const(JStr label) }
        else
            { n with
                Children = n.Children |> List.map go }

    go root

let private registryOf (performers: (string * (JVal -> Result<JVal, string>)) list) =
    performers
    |> List.fold (fun r (fn, p) -> ServerEffectRegistry.register fn p r) ServerEffectRegistry.denyAll
    |> ServerEffectRegistry.permissive

let private counting (count: int ref) =
    fun (_: JVal) ->
        count.Value <- count.Value + 1
        Ok(JStr "recorded")

let private freshJournal () =
    Journal.declaringDurable (Journal.inMemory ())

let private dyingBeforeAttempting (step: int) (inner: EffectJournal) : EffectJournal =
    { inner with
        Append =
            fun entry ->
                match entry.Phase with
                | JournalPhase.Attempted when entry.Step = step -> raise (ProcessDied "between steps")
                | _ -> inner.Append entry }

/// A store of text records with a COARSE clock: `Tick` advances it, a rewrite
/// does not — so a same-length rewrite inside one tick leaves the metadata a
/// stat-keyed memo would read, (length, write-time), exactly as it was.
type private Store() =
    let records = System.Collections.Generic.Dictionary<string, string * int>()
    let mutable clock = 0
    let mutable reachable = true
    member _.Tick() = clock <- clock + 1
    member _.Write(key: string, content: string) = records[key] <- (content, clock)
    member _.Unreachable() = reachable <- false
    member _.Reachable() = reachable <- true

    /// The metadata a (path, length, write-time) memo key would read.
    member _.Metadata(key: string) : int * int =
        let content, written = records[key]
        content.Length, written

    /// The raw read: the content, or the host's reason there is none.
    member _.Read(key: string) : Result<string, string> =
        if not reachable then
            Error "the store is unreachable"
        else
            match records.TryGetValue key with
            | true, (content, _) -> Ok content
            | _ -> Error("no record " + key)

/// The STORE's own codec for a record: it knows a record's `note` may be
/// null, so it reads the record null-tolerantly, and it requires the node.
let private recordCodec: ReadCodec<string> =
    { Name = "record-v1"
      Decode =
        fun text ->
            match
                Decoder.parse ReadOptions.tolerantOfNull text
                |> Result.mapError DecodeError.describe
            with
            | Error reason -> Error("not a record: " + string reason)
            | Ok(JObj members) ->
                match List.tryFind (fun (name, _) -> name = "node") members with
                | Some(_, JStr node) -> Ok node
                | Some _ -> Error "node is not a string"
                | None -> Error "a record names its node"
            | Ok _ -> Error "a record is an object" }

/// A GENERIC reader of the same record, with the guard the finding describes:
/// a load error read as "no finding".
let private genericReader (text: string) : string option =
    match Json.parse text with
    | Ok(JObj members) ->
        match List.tryFind (fun (name, _) -> name = "node") members with
        | Some(_, JStr node) -> Some node
        | _ -> None
    | _ -> None

let private recordOne = """{"node":"n-1","note":null}"""
let private recordTwo = """{"node":"n-2","note":null}"""

let private readMarker = "@read:"
let private commitMarker = "@commit"

/// The toy witness whose `Apply` reads through the run's `Reads`:
/// `Relabel(id, "@read:<key>")` relabels `id` with the record's node, and
/// on an unavailable read DEGRADES — leaves the tree as it is and carries on —
/// so the refusal is the commit step's to make; `Relabel(id, "@commit")` is
/// that step, the plan's last before anything is performed, and refuses on the
/// run's unavailable reads.
let private readingWitness (store: Store) (seen: ResizeArray<Read<string>>) (reads: Reads) =
    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) when label = commitMarker ->
                                    match reads.Refusal() with
                                    | Some refusal -> Error refusal
                                    | None -> Ok(relabel id "Committed" tree)
                                | Relabel(id, label) when label.StartsWith readMarker ->
                                    let key = label.Substring readMarker.Length

                                    match reads.Read(recordCodec, key, (fun () -> store.Read key)) with
                                    | Error tier -> Error tier
                                    | Ok read ->
                                        seen.Add read

                                        match read with
                                        | Read.Available node -> Ok(relabel id node tree)
                                        | Read.Unavailable _ -> Ok tree
                                | Relabel(id, label) -> Ok(relabel id label tree) } } }

/// Build the witness over this run's reader, keeping the run's `Reads` so a
/// test can read its ledger and its decode count afterwards.
let private over (store: Store) (seen: ResizeArray<Read<string>>) (last: Reads option ref) =
    fun (reader: EntryReader) ->
        let reads = Reads.Over reader
        last.Value <- Some reads
        readingWitness store seen reads

/// Read the record, commit on what was read, then audit.
let private readThenCommitThenAudit: Handler<ToyAction, ToyOp> =
    { Name = "commit"
      Stages =
        [ Effect(ServerEffect.ApplyOps [ Relabel("title", readMarker + "bundle") ])
          Effect(ServerEffect.ApplyOps [ Relabel("footer", commitMarker) ])
          Effect(ServerEffect.HostCall("audit", JStr "committed", None)) ] }

/// The op performer: counts, and runs `sideEffect` per op it performs.
let private performing (performed: int ref) (sideEffect: unit -> unit) : OpPerformance<ToyNode, ToyOp> =
    OpPerformance.performedWithDetail (fun _ _ ->
        performed.Value <- performed.Value + 1
        sideEffect ()
        Ok(JObj []))

let private run witnessOf journal invocation audits performance =
    Durable.runReading
        witnessOf
        (DurableServices.create |> DurableServices.withJournal journal)
        invocation
        (registryOf [ "audit", counting audits ])
        performance
        Fuaran.Compute.DataFrame.noResolve
        "node"
        readThenCommitThenAudit
        emptyStore

let private stepZero (journal: EffectJournal) =
    journal.Read "inv" |> List.filter (fun e -> e.Step = 0) |> List.map _.Phase

// ─── through the store's own codec ───────────────────────────────────────────

let private codec =
    testList
        "a read decodes through the store's own codec"
        [ test "a record the codec accepts and a generic reader drops is READ" {
              Expect.isNone
                  (genericReader recordOne)
                  "premise: the generic reader refuses the null member and its guard reads 'no finding'"

              Expect.isError (Json.parse recordOne) "premise: the wire value model cannot represent the null"

              let reads = Reads.Over EntryReader.live

              Expect.equal
                  (reads.Read(recordCodec, "entry", (fun () -> Ok recordOne)))
                  (Ok(Read.Available "n-1"))
                  "the codec's decode reaches the plan"

              Expect.isEmpty reads.Degraded "nothing was unavailable"
              Expect.isNone (reads.Refusal()) "and nothing refuses"
          }

          test "a record the codec refuses is Unavailable, naming the codec and its own reason" {
              let reads = Reads.Over EntryReader.live

              let unavailable =
                  { Subject = "entry"
                    Cause = ReadCause.Undecodable("record-v1", "node is not a string") }

              Expect.equal
                  (reads.Read(recordCodec, "entry", (fun () -> Ok """{"node":42}""")))
                  (Ok(Read.Unavailable unavailable))
                  "never 'parsed some JSON and found nothing'"

              Expect.equal reads.Degraded [ unavailable ] "the ledger holds it"

              Expect.equal
                  (reads.Refusal())
                  (Some "unavailable:read-unavailable: entry (codec record-v1: node is not a string)")
                  "the refusal names the read, the codec and the codec's reason"
          }

          test "a store that could not be read is Unavailable with the host's reason, distinct from a codec refusal" {
              let reads = Reads.Over EntryReader.live

              Expect.equal
                  (reads.Read(recordCodec, "entry", (fun () -> Error "the store is unreachable")))
                  (Ok(
                      Read.Unavailable
                          { Subject = "entry"
                            Cause = ReadCause.NotRead "the store is unreachable" }
                  ))
                  "the cause says the store was not reached"

              Expect.equal (reads.Decodes) 0 "no codec ran over a content that was never read"
          } ]

// ─── degraded reads before the first op ──────────────────────────────────────

let private degraded =
    testList
        "an unavailable read surfaces to the plan, and the plan refuses before its first performed op"
        [ test "the plan meets Unavailable as a value, naming the read and why" {
              let store = Store()
              store.Write("bundle", recordOne)
              store.Unreachable()
              let seen = ResizeArray()

              run (over store seen (ref None)) (freshJournal ()) "inv" (ref 0) (performing (ref 0) ignore)
              |> ignore

              Expect.equal
                  (List.ofSeq seen)
                  [ Read.Unavailable
                        { Subject = "bundle"
                          Cause = ReadCause.NotRead "the store is unreachable" } ]
                  "the plan's read answered Unavailable — no default stood in for it"
          }

          test
              "the commit step refuses on the run's unavailable reads: nothing is performed, and the refusal names the read" {
              let store = Store()
              store.Write("bundle", recordOne)
              store.Unreachable()
              let journal = freshJournal ()
              let audits = ref 0
              let performed = ref 0

              let outcome =
                  run (over store (ResizeArray()) (ref None)) journal "inv" audits (performing performed ignore)

              Expect.isFalse outcome.Outcome.Committed "the run did not commit"

              Expect.equal
                  outcome.Outcome.Diagnostics
                  [ ServerDiagnostic.Failed(
                        "ApplyOps",
                        "unavailable:read-unavailable: bundle (not-read: the store is unreachable)"
                    ) ]
                  "the plan's own refusal, naming the read it could not make"

              Expect.equal performed.Value 0 "no op was performed"
              Expect.equal audits.Value 0 "the host call never ran"
              Expect.equal outcome.Invoked [ 0 ] "the read was the only step that reached outside"

              Expect.equal
                  (stepZero journal)
                  [ JournalPhase.Attempted
                    JournalPhase.Completed(JObj [ ReadRecord.UnavailableMember, JStr "the store is unreachable" ]) ]
                  "the unavailability is journaled like any answer — completed, not refused"
          }

          test
              "a resume serves the journaled unavailability: the store came back and the plan refuses as the dead run did" {
              let store = Store()
              store.Write("bundle", recordOne)
              store.Unreachable()
              let journal = freshJournal ()

              run (over store (ResizeArray()) (ref None)) journal "inv" (ref 0) (performing (ref 0) ignore)
              |> ignore

              store.Reachable()
              let performed = ref 0
              let seen = ResizeArray()

              let resumed =
                  run (over store seen (ref None)) journal "inv" (ref 0) (performing performed ignore)

              Expect.isFalse resumed.Outcome.Committed "the replay refuses as the recorded run did"
              Expect.equal resumed.Replayed [ 0 ] "the read was served"
              Expect.isEmpty resumed.Invoked "the live store was not consulted"
              Expect.equal performed.Value 0 "nothing was performed"

              Expect.equal
                  (List.ofSeq seen)
                  [ Read.Unavailable
                        { Subject = "bundle"
                          Cause = ReadCause.NotRead "the store is unreachable" } ]
                  "the plan met what the dead run met"
          }

          test "with every read available the commit step commits and the stages run" {
              let store = Store()
              store.Write("bundle", recordOne)
              let audits = ref 0
              let performed = ref 0

              let outcome =
                  run
                      (over store (ResizeArray()) (ref None))
                      (freshJournal ())
                      "inv"
                      audits
                      (performing performed ignore)

              Expect.isTrue outcome.Outcome.Committed "the run committed"
              Expect.equal (labelOf "title" outcome.Outcome.Store.Tree) (Some "n-1") "the plan read the record"
              Expect.equal (labelOf "footer" outcome.Outcome.Store.Tree) (Some "Committed") "and committed"
              Expect.equal performed.Value 2 "both ops were performed"
              Expect.equal audits.Value 1 "the host call ran"
          } ]

// ─── content-keyed memoisation ───────────────────────────────────────────────

let private memo =
    testList
        "a read's decode is memoised by the content it read"
        [ test
              "falsifier: a same-length rewrite inside one tick moves the content and not the metadata; the read decodes the NEW content" {
              let store = Store()
              store.Write("bundle", recordOne)
              let before = store.Metadata "bundle"
              let reads = Reads.Over EntryReader.live

              let read () =
                  reads.Read(recordCodec, "bundle", (fun () -> store.Read "bundle"))

              let first = read ()
              store.Write("bundle", recordTwo)

              Expect.equal
                  (store.Metadata "bundle")
                  before
                  "premise: (length, write-time) is unchanged — a metadata key would serve the first decode"

              let second = read ()
              store.Write("bundle", recordOne)
              let third = read ()

              Expect.equal first (Ok(Read.Available "n-1")) "the first content"
              Expect.equal second (Ok(Read.Available "n-2")) "the rewritten content, not a memo of the first"
              Expect.equal third (Ok(Read.Available "n-1")) "the first content again"
              Expect.equal reads.Decodes 2 "two distinct contents, two decodes: the third read decoded nothing"

              Expect.equal
                  reads.ContentHashes
                  3
                  "fuaran#2461: the moved read hashed both contents once, the third read hashed its own"
          }

          // fuaran#2461 — the content key is computed only when a second read
          // could use it. `ContentHashes` is the evidence: a hash nobody could
          // use is the cost the phase removed.
          test "fuaran#2461: a single read computes no content hash" {
              let reads = Reads.Over EntryReader.live

              Expect.equal
                  (reads.Read(recordCodec, "bundle", (fun () -> Ok recordOne)))
                  (Ok(Read.Available "n-1"))
                  "the read answers its decode"

              Expect.equal reads.Decodes 1 "the codec ran once"
              Expect.equal reads.ContentHashes 0 "and nothing was hashed: no second read could use a key yet"
          }

          test "fuaran#2461: a second read of an EQUAL content is served the decode and hashes nothing" {
              let reads = Reads.Over EntryReader.live
              // Another string instance with the same characters: the memo
              // compares content, never a reference.
              let copy = System.String(recordOne.ToCharArray())
              Expect.isFalse (obj.ReferenceEquals(copy, recordOne)) "premise: a distinct instance"

              let first = reads.Read(recordCodec, "bundle", (fun () -> Ok recordOne))
              let second = reads.Read(recordCodec, "bundle", (fun () -> Ok copy))

              Expect.equal first (Ok(Read.Available "n-1")) "the first read"
              Expect.equal second (Ok(Read.Available "n-1")) "the second read, served"
              Expect.equal reads.Decodes 1 "the second read decoded nothing"
              Expect.equal reads.ContentHashes 0 "an equal content is served without a hash"
          }

          test "fuaran#2461: a moved content decodes fresh, hashing each content once; a later read hashes only its own" {
              let reads = Reads.Over EntryReader.live

              let read (content: string) =
                  reads.Read(recordCodec, "bundle", (fun () -> Ok content))

              read recordOne |> ignore

              Expect.equal (read recordTwo) (Ok(Read.Available "n-2")) "the moved content's own decode"
              Expect.equal reads.Decodes 2 "decoded fresh"
              Expect.equal reads.ContentHashes 2 "the held content and the new one, each hashed once"

              Expect.equal (read recordTwo) (Ok(Read.Available "n-2")) "served"
              Expect.equal reads.Decodes 2 "served from the content-keyed memo"
              Expect.equal reads.ContentHashes 3 "one hash: this read's own content"
          }

          test
              "fuaran#2461: the memo is slotted by codec and subject; an equal content under another subject decodes again" {
              let reads = Reads.Over EntryReader.live
              reads.Read(recordCodec, "left", (fun () -> Ok recordOne)) |> ignore

              Expect.equal
                  (reads.Read(recordCodec, "right", (fun () -> Ok recordOne)))
                  (Ok(Read.Available "n-1"))
                  "the other subject's read"

              Expect.equal reads.Decodes 2 "each subject's first read decodes"
              Expect.equal reads.ContentHashes 0 "and neither hashed"
          }

          test "a resume decodes the JOURNALED content, never the moved world's or a memo of it" {
              let store = Store()
              store.Write("bundle", recordOne)
              let journal = freshJournal ()
              let performed = ref 0

              // The first op performed rewrites the record in place — same length,
              // same tick — and the process dies before the host call.
              let died =
                  crashing (fun () ->
                      run
                          (over store (ResizeArray()) (ref None))
                          (dyingBeforeAttempting 3 journal)
                          "inv"
                          (ref 0)
                          (performing performed (fun () -> store.Write("bundle", recordTwo))))

              Expect.isTrue died "the fixture's process died at the host call's attempt"
              Expect.equal performed.Value 2 "both ops performed before the death"

              let audits = ref 0
              let seen = ResizeArray()
              let last = ref None

              let resumed =
                  run (over store seen last) journal "inv" audits (performing (ref 0) ignore)

              Expect.isTrue resumed.Outcome.Committed "the resumed run committed"
              Expect.equal resumed.Replayed [ 0; 1; 2 ] "the read and both op stages were served"
              Expect.equal resumed.Invoked [ 3 ] "only the host call reached the world"
              Expect.equal audits.Value 1 "exactly once"
              Expect.equal (List.ofSeq seen) [ Read.Available "n-1" ] "the plan decoded what the dead run READ"

              Expect.equal (labelOf "title" resumed.Outcome.Store.Tree) (Some "n-1") "not the moved world's n-2"

              Expect.equal
                  (last.Value |> Option.map _.Decodes)
                  (Some 1)
                  "the resumed run decoded the journaled content once"
          } ]

// ─── claim-check digest-only reads (Phase 3071, D98) ─────────────────────────

let private digestWitness (store: Store) (seen: ResizeArray<Read<string>>) (reads: Reads) =
    { witness with
        State =
            { witness.State with
                Stream =
                    { witness.State.Stream with
                        Apply =
                            fun op tree ->
                                match op with
                                | Relabel(id, label) when label = commitMarker ->
                                    match reads.Refusal() with
                                    | Some refusal -> Error refusal
                                    | None -> Ok(relabel id "Committed" tree)
                                | Relabel(id, label) when label.StartsWith readMarker ->
                                    let key = label.Substring readMarker.Length

                                    match
                                        reads.ReadByDigest(
                                            recordCodec,
                                            key,
                                            "store/" + key,
                                            fun loc ->
                                                let suffix = loc.Substring "store/".Length
                                                store.Read suffix
                                        )
                                    with
                                    | Error tier -> Error tier
                                    | Ok read ->
                                        seen.Add read

                                        match read with
                                        | Read.Available node -> Ok(relabel id node tree)
                                        | Read.Unavailable _ -> Ok tree
                                | Relabel(id, label) -> Ok(relabel id label tree) } } }

let private overByDigest (store: Store) (seen: ResizeArray<Read<string>>) (last: Reads option ref) =
    fun (reader: EntryReader) ->
        let reads = Reads.Over reader
        last.Value <- Some reads
        digestWitness store seen reads

let private largeRecord (node: string) (padBytes: int) =
    // Includes escaped characters (quotes + newlines) to confirm raw payload
    // never enters the journal JSON under ReadByDigest.
    let pad = System.String('x', padBytes)
    sprintf "{\"node\":\"%s\",\"note\":null,\"blob\":\"%s\"}" node pad

let private digestRefTests =
    testList
        "Phase 3071 - claim-check ReadRef and Reads.ReadByDigest journal digests instead of raw payloads"
        [ test
              "ReadRef.ofBytes / ofText and ReadRecord.encodeDigestRef / decodeDigestRef round-trip, including 0-byte and large int64" {
              let empty = ReadRef.ofBytes "empty.bin" Array.empty
              Expect.equal empty.ByteLength 0L "0-byte length"

              Expect.equal
                  empty.Digest
                  "sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
                  "empty SHA-256"

              let encodedEmpty =
                  match ReadRecord.encodeDigestRef empty with
                  | Ok v -> v
                  | Error e -> failtestf "unexpected encode error: %s" e

              Expect.equal (ReadRecord.decodeDigestRef encodedEmpty) (Ok empty) "0-byte round-trip"
              Expect.equal (ReadRecord.decodeRecord encodedEmpty) (Ok(RecordedRead.DigestRef empty)) "decodeRecord"

              Expect.equal
                  (ReadRecord.decode encodedEmpty)
                  (Error ReadRecord.Malformed)
                  "legacy decode stays inline-only"

              let maxLenRef =
                  { Digest = empty.Digest
                    ByteLength = System.Int64.MaxValue
                    Locator = "store/huge" }

              let encodedMax =
                  match ReadRecord.encodeDigestRef maxLenRef with
                  | Ok v -> v
                  | Error e -> failtestf "unexpected encode error: %s" e

              Expect.equal
                  (ReadRecord.decodeDigestRef encodedMax)
                  (Ok maxLenRef)
                  "full int64 ByteLength round-trips via canonical decimal string"

              let textRef = ReadRef.ofText "docs/bundle.json" recordOne

              Expect.equal
                  textRef.ByteLength
                  (int64 (System.Text.UTF8Encoding(false).GetByteCount recordOne))
                  "UTF-8 byte length"

              let encodedText =
                  match ReadRecord.encodeRecord (RecordedRead.DigestRef textRef) with
                  | Ok v -> v
                  | Error e -> failtestf "unexpected encode error: %s" e

              let rendered = ProgramWire.render encodedText

              Expect.isLessThan
                  rendered.Length
                  200
                  (sprintf "compact digestRef JSON (~150 B), got %d bytes: %s" rendered.Length rendered)

              Expect.equal (ReadRecord.decodeRecord encodedText) (Ok(RecordedRead.DigestRef textRef)) "round-trip"
          }

          test
              "ReadRef.validate and ReadRecord.decodeDigestRef fail closed on malformed digest, length, locator or members" {
              let validDigest = (ContentDigest.ofText "ok").Text

              Expect.isError
                  (ReadRef.validate
                      { Digest = validDigest
                        ByteLength = 2L
                        Locator = "" })
                  "empty locator refused"

              Expect.isError
                  (ReadRef.validate
                      { Digest = validDigest
                        ByteLength = -1L
                        Locator = "a" })
                  "negative byteLength refused"

              Expect.isError
                  (ReadRef.validate
                      { Digest = "md5:1234"
                        ByteLength = 2L
                        Locator = "a" })
                  "non-sha256 digest refused"

              Expect.isError
                  (ReadRef.validate
                      { Digest = validDigest.ToUpperInvariant()
                        ByteLength = 2L
                        Locator = "a" })
                  "uppercase hex digest refused"

              let badRecords =
                  [ JObj [ ReadRecord.DigestRefMember, JStr "not-an-object" ]
                    JObj [ ReadRecord.DigestRefMember, JObj [ "digest", JStr validDigest; "byteLength", JStr "2" ] ]
                    JObj
                        [ ReadRecord.DigestRefMember,
                          JObj
                              [ "digest", JStr validDigest
                                "byteLength", JStr "2"
                                "locator", JStr "a"
                                "extra", JStr "nope" ] ]
                    JObj
                        [ ReadRecord.DigestRefMember,
                          JObj [ "digest", JStr validDigest; "digest", JStr validDigest; "locator", JStr "a" ] ]
                    JObj
                        [ ReadRecord.DigestRefMember,
                          JObj [ "digest", JStr validDigest; "byteLength", JStr "02"; "locator", JStr "a" ] ]
                    JObj
                        [ ReadRecord.DigestRefMember,
                          JObj [ "digest", JStr validDigest; "byteLength", JStr "-1"; "locator", JStr "a" ] ]
                    JObj
                        [ ReadRecord.DigestRefMember,
                          JObj
                              [ "digest", JStr validDigest
                                "byteLength", JStr "9223372036854775808"
                                "locator", JStr "a" ] ]
                    JObj
                        [ ReadRecord.DigestRefMember,
                          JObj [ "digest", JStr validDigest; "byteLength", JInt 2; "locator", JStr "a" ] ]
                    JObj
                        [ ReadRecord.DigestRefMember,
                          JObj [ "digest", JStr validDigest; "byteLength", JStr "2"; "locator", JStr "" ] ] ]

              for bad in badRecords do
                  Expect.equal (ReadRecord.decodeDigestRef bad) (Error ReadRecord.Malformed) (sprintf "refused: %A" bad)

                  Expect.equal
                      (ReadRecord.decodeRecord bad)
                      (Error ReadRecord.Malformed)
                      (sprintf "decodeRecord refused: %A" bad)
          }

          test "ReadRecord.decodeRecord stays 100% backwards-compatible with inline content and unavailable records" {
              let inlineOk = ReadRecord.encode (Ok recordOne)
              let inlineErr = ReadRecord.encode (Error "offline")

              Expect.equal (ReadRecord.decode inlineOk) (Ok(Ok recordOne)) "legacy decode content"
              Expect.equal (ReadRecord.decode inlineErr) (Ok(Error "offline")) "legacy decode unavailable"

              Expect.equal
                  (ReadRecord.decodeRecord inlineOk)
                  (Ok(RecordedRead.Content recordOne))
                  "decodeRecord content"

              Expect.equal
                  (ReadRecord.decodeRecord inlineErr)
                  (Ok(RecordedRead.Unavailable "offline"))
                  "decodeRecord unavailable"
          }

          test
              "Reads.ReadByDigest journals compact DigestRef instead of large payload, resolves once live, and memoises by digest" {
              let payload = largeRecord "n-big" 262144
              let journal = freshJournal ()
              let resolveCalls = ref 0
              let store = Store()
              store.Write("bundle", payload)

              let outcome =
                  run
                      (fun reader ->
                          let reads = Reads.Over reader

                          { witness with
                              State =
                                  { witness.State with
                                      Stream =
                                          { witness.State.Stream with
                                              Apply =
                                                  fun op tree ->
                                                      match op with
                                                      | Relabel(id, label) when label = commitMarker ->
                                                          match reads.Refusal() with
                                                          | Some r -> Error r
                                                          | None -> Ok(relabel id "Committed" tree)
                                                      | Relabel(id, label) when label.StartsWith readMarker ->
                                                          let key = label.Substring readMarker.Length

                                                          let r1 =
                                                              reads.ReadByDigest(
                                                                  recordCodec,
                                                                  key,
                                                                  "store/" + key,
                                                                  fun _ ->
                                                                      resolveCalls.Value <- resolveCalls.Value + 1
                                                                      store.Read key
                                                              )

                                                          let r2 =
                                                              reads.ReadByDigest(
                                                                  recordCodec,
                                                                  key,
                                                                  "store/" + key,
                                                                  fun _ ->
                                                                      resolveCalls.Value <- resolveCalls.Value + 1
                                                                      store.Read key
                                                              )

                                                          Expect.equal r1 r2 "both reads agree"
                                                          Expect.equal reads.Decodes 1 "digest-keyed memo decoded once"

                                                          match r1 with
                                                          | Error tier -> Error tier
                                                          | Ok(Read.Available node) -> Ok(relabel id node tree)
                                                          | Ok(Read.Unavailable _) -> Ok tree
                                                      | Relabel(id, label) -> Ok(relabel id label tree) } } })
                      journal
                      "inv"
                      (ref 0)
                      (performing (ref 0) ignore)

              Expect.isTrue outcome.Outcome.Committed "run committed"
              Expect.equal (labelOf "title" outcome.Outcome.Store.Tree) (Some "n-big") "decoded large record"
              Expect.equal resolveCalls.Value 2 "each ReadByDigest called live resolver once (never twice per read)"

              let completedRead =
                  journal.Read "inv"
                  |> List.pick (fun e ->
                      match e.Step, e.Phase with
                      | 0, JournalPhase.Completed v -> Some(e, v)
                      | _ -> None)

              let rendered = Journal.render (fst completedRead)

              Expect.isLessThan
                  rendered.Length
                  400
                  (sprintf "journaled entry is compact (<400 B vs >262 KB payload), got %d B" rendered.Length)

              Expect.isFalse (rendered.Contains "xxxx") "raw payload never enters journal JSON"

              Expect.equal
                  (ReadRecord.decodeDigestRef (snd completedRead))
                  (Ok(ReadRef.ofText "store/bundle" payload))
                  "journal holds exact DigestRef"
          }

          test "Reads.ReadByDigest resumes cleanly when source at Locator matches Digest" {
              let payload = largeRecord "n-1" 65536
              let store = Store()
              store.Write("bundle", payload)
              let journal = freshJournal ()
              let performed = ref 0

              let died =
                  crashing (fun () ->
                      run
                          (overByDigest store (ResizeArray()) (ref None))
                          (dyingBeforeAttempting 3 journal)
                          "inv"
                          (ref 0)
                          (performing performed ignore))

              Expect.isTrue died "killed before host call"
              Expect.equal performed.Value 2 "both ops performed before death"

              let audits = ref 0
              let seen = ResizeArray()
              let last = ref None

              let resumed =
                  run (overByDigest store seen last) journal "inv" audits (performing (ref 0) ignore)

              Expect.isTrue resumed.Outcome.Committed "resumed run committed"
              Expect.equal resumed.Replayed [ 0; 1; 2 ] "read and both op stages replayed"
              Expect.equal resumed.Invoked [ 3 ] "only host call invoked"
              Expect.equal audits.Value 1 "audit ran once"
              Expect.equal (List.ofSeq seen) [ Read.Available "n-1" ] "resolved and verified exact content"
              Expect.equal (labelOf "title" resumed.Outcome.Store.Tree) (Some "n-1") "exact plan state"
              Expect.equal (last.Value |> Option.map _.Decodes) (Some 1) "decoded once on resume"
          }

          test
              "Reads.ReadByDigest refuses deterministically with Unavailable on same-length tampered source during resume" {
              let original = largeRecord "n-1" 4096
              let tampered = largeRecord "n-2" 4096
              Expect.equal original.Length tampered.Length "premise: identical length, 1-byte content mutation"

              let store = Store()
              store.Write("bundle", original)
              let journal = freshJournal ()

              let died =
                  crashing (fun () ->
                      run
                          (overByDigest store (ResizeArray()) (ref None))
                          (dyingBeforeAttempting 3 journal)
                          "inv"
                          (ref 0)
                          (performing (ref 0) (fun () -> store.Write("bundle", tampered))))

              Expect.isTrue died "killed after source mutated in place"

              let audits = ref 0
              let seen = ResizeArray()
              let last = ref None

              let resumed =
                  run (overByDigest store seen last) journal "inv" audits (performing (ref 0) ignore)

              Expect.isFalse resumed.Outcome.Committed "mutated source must NOT silently commit"
              Expect.equal audits.Value 0 "host call never ran"
              Expect.equal (last.Value |> Option.map _.Decodes) (Some 0) "codec NEVER ran on drifted bytes"

              match List.ofSeq seen with
              | [ Read.Unavailable { Subject = "bundle"
                                     Cause = ReadCause.NotRead reason } ] ->
                  Expect.stringStarts reason ReadRef.MovedSinceReadCode "reason carries moved-since-read prefix"
                  Expect.stringContains reason (ReadRef.ofText "store/bundle" original).Digest "names expected digest"
                  Expect.stringContains reason (ReadRef.ofText "store/bundle" tampered).Digest "names actual digest"
              | other -> failtestf "expected Unavailable(NotRead moved-since-read), got %A" other
          }

          test "Reads.ReadByDigest refuses deterministically with Unavailable when Locator vanishes before resume" {
              let store = Store()
              store.Write("bundle", largeRecord "n-1" 4096)
              let journal = freshJournal ()

              let died =
                  crashing (fun () ->
                      run
                          (overByDigest store (ResizeArray()) (ref None))
                          (dyingBeforeAttempting 3 journal)
                          "inv"
                          (ref 0)
                          (performing (ref 0) (fun () -> store.Unreachable())))

              Expect.isTrue died "killed after source vanished"

              let audits = ref 0
              let seen = ResizeArray()
              let last = ref None

              let resumed =
                  run (overByDigest store seen last) journal "inv" audits (performing (ref 0) ignore)

              Expect.isFalse resumed.Outcome.Committed "missing source must NOT commit"
              Expect.equal audits.Value 0 "host call never ran"
              Expect.equal (last.Value |> Option.map _.Decodes) (Some 0) "codec never ran"

              match List.ofSeq seen with
              | [ Read.Unavailable { Subject = "bundle"
                                     Cause = ReadCause.NotRead reason } ] ->
                  Expect.stringContains reason "the store is unreachable" "names host resolver error"
              | other -> failtestf "expected Unavailable(NotRead), got %A" other
          }

          test "Reads.ReadByDigest replays legacy inline content and unavailable journal records unchanged" {
              let store = Store()
              store.Write("bundle", recordOne)
              let journal = freshJournal ()

              // Live run uses legacy inline Reads.Read, then crashes before host call.
              let died =
                  crashing (fun () ->
                      run
                          (over store (ResizeArray()) (ref None))
                          (dyingBeforeAttempting 3 journal)
                          "inv"
                          (ref 0)
                          (performing (ref 0) (fun () -> store.Write("bundle", recordTwo))))

              Expect.isTrue died "killed after inline journal write"

              // Resume uses Reads.ReadByDigest: inline record is decoded without
              // touching the now-mutated live store.
              let audits = ref 0
              let seen = ResizeArray()

              let resumed =
                  run (overByDigest store seen (ref None)) journal "inv" audits (performing (ref 0) ignore)

              Expect.isTrue resumed.Outcome.Committed "resumed inline record via ReadByDigest"
              Expect.equal audits.Value 1 "audit ran once"
              Expect.equal (List.ofSeq seen) [ Read.Available "n-1" ] "served inline n-1, ignoring moved live n-2"
          }

          test "Reads.ReadBytesByDigest hashes raw bytes directly, replays on match, and refuses 1-byte tamper" {
              let raw = System.Text.UTF8Encoding(false).GetBytes(largeRecord "n-bytes" 32768)

              let decodeBytes (bs: byte[]) =
                  recordCodec.Decode(System.Text.UTF8Encoding(false).GetString bs)

              let witnessFor (bytesNow: byte[]) (seen: ResizeArray<Read<string>>) (last: Reads option ref) =
                  fun (reader: EntryReader) ->
                      let reads = Reads.Over reader
                      last.Value <- Some reads

                      { witness with
                          State =
                              { witness.State with
                                  Stream =
                                      { witness.State.Stream with
                                          Apply =
                                              fun op tree ->
                                                  match op with
                                                  | Relabel(id, label) when label = commitMarker ->
                                                      match reads.Refusal() with
                                                      | Some r -> Error r
                                                      | None -> Ok(relabel id "Committed" tree)
                                                  | Relabel(id, label) when label.StartsWith readMarker ->
                                                      match
                                                          reads.ReadBytesByDigest(
                                                              "bytes-v1",
                                                              decodeBytes,
                                                              "bundle",
                                                              "blob/bundle",
                                                              fun _ -> Ok bytesNow
                                                          )
                                                      with
                                                      | Error e -> Error e
                                                      | Ok r ->
                                                          seen.Add r

                                                          match r with
                                                          | Read.Available n -> Ok(relabel id n tree)
                                                          | Read.Unavailable _ -> Ok tree
                                                  | Relabel(id, label) -> Ok(relabel id label tree) } } }

              // 1. Crash then resume on tampered bytes (same length, 1-byte flip): refused deterministically.
              let tamperedJournal = freshJournal ()

              let died1 =
                  crashing (fun () ->
                      run
                          (witnessFor raw (ResizeArray()) (ref None))
                          (dyingBeforeAttempting 3 tamperedJournal)
                          "inv"
                          (ref 0)
                          (performing (ref 0) ignore))

              Expect.isTrue died1 "killed before host call (tamper case)"

              let tampered = Array.copy raw
              tampered[tampered.Length - 3] <- byte 'y'
              let badSeen = ResizeArray()
              let badReads = ref None

              let badOutcome =
                  run (witnessFor tampered badSeen badReads) tamperedJournal "inv" (ref 0) (performing (ref 0) ignore)

              Expect.isFalse badOutcome.Outcome.Committed "tampered byte refused"
              Expect.equal (badReads.Value |> Option.map _.Decodes) (Some 0) "byte decoder never ran on tampered bytes"

              match List.ofSeq badSeen with
              | [ Read.Unavailable { Cause = ReadCause.NotRead reason } ] ->
                  Expect.stringStarts reason ReadRef.MovedSinceReadCode "moved-since-read prefix"
              | other -> failtestf "expected moved-since-read, got %A" other

              // 2. Crash then resume on matching bytes: commits and replays cleanly.
              let matchJournal = freshJournal ()

              let died2 =
                  crashing (fun () ->
                      run
                          (witnessFor raw (ResizeArray()) (ref None))
                          (dyingBeforeAttempting 3 matchJournal)
                          "inv"
                          (ref 0)
                          (performing (ref 0) ignore))

              Expect.isTrue died2 "killed before host call (match case)"

              let okSeen = ResizeArray()
              let okReads = ref None
              let audits = ref 0

              let okOutcome =
                  run (witnessFor (Array.copy raw) okSeen okReads) matchJournal "inv" audits (performing (ref 0) ignore)

              Expect.isTrue okOutcome.Outcome.Committed "matching raw bytes resumed and committed"
              Expect.equal audits.Value 1 "audit ran once"
              Expect.equal (List.ofSeq okSeen) [ Read.Available "n-bytes" ] "decoded matching raw bytes"
              Expect.equal (okReads.Value |> Option.map _.Decodes) (Some 1) "decoded once on resume"
          }

          test
              "Reads.ReadByDigest one-pass (read, resolve) overload computes once live, verifies on resume, and rejects malformed ReadRef" {
              let liveCalls = ref 0
              let resolveCalls = ref 0
              let expectedRef = ReadRef.ofText "store/side" "side-snapshot-v1"
              let journal = freshJournal ()

              // 1. Live run via durable EntryReader (journaled once, resolve never called).
              let died =
                  crashing (fun () ->
                      run
                          (fun reader ->
                              let reads = Reads.Over reader

                              { witness with
                                  State =
                                      { witness.State with
                                          Stream =
                                              { witness.State.Stream with
                                                  Apply =
                                                      fun op tree ->
                                                          match op with
                                                          | Relabel(id, label) when label = commitMarker ->
                                                              match reads.Refusal() with
                                                              | Some r -> Error r
                                                              | None -> Ok(relabel id "Committed" tree)
                                                          | Relabel(id, label) when label.StartsWith readMarker ->
                                                              match
                                                                  reads.ReadByDigest(
                                                                      "side",
                                                                      (fun () ->
                                                                          liveCalls.Value <- liveCalls.Value + 1
                                                                          Ok("v1", expectedRef)),
                                                                      (fun _ ->
                                                                          resolveCalls.Value <-
                                                                              resolveCalls.Value + 1

                                                                          Error "must not resolve live")
                                                                  )
                                                              with
                                                              | Error e -> Error e
                                                              | Ok(Read.Available v) -> Ok(relabel id v tree)
                                                              | Ok(Read.Unavailable _) -> Ok tree
                                                          | Relabel(id, label) -> Ok(relabel id label tree) } } })
                          (dyingBeforeAttempting 3 journal)
                          "inv"
                          (ref 0)
                          (performing (ref 0) ignore))

              Expect.isTrue died "killed before host call"
              Expect.equal liveCalls.Value 1 "live producer ran once"
              Expect.equal resolveCalls.Value 0 "resolver not called on live run"

              // 2. Resumed run from content-addressed cache (same digest+len, cache locator).
              let cachedRef =
                  { expectedRef with
                      Locator = "cache/" + expectedRef.Digest }

              let resumed =
                  run
                      (fun reader ->
                          let reads = Reads.Over reader

                          { witness with
                              State =
                                  { witness.State with
                                      Stream =
                                          { witness.State.Stream with
                                              Apply =
                                                  fun op tree ->
                                                      match op with
                                                      | Relabel(id, label) when label = commitMarker ->
                                                          match reads.Refusal() with
                                                          | Some r -> Error r
                                                          | None -> Ok(relabel id "Committed" tree)
                                                      | Relabel(id, label) when label.StartsWith readMarker ->
                                                          match
                                                              reads.ReadByDigest(
                                                                  "side",
                                                                  (fun () ->
                                                                      liveCalls.Value <- liveCalls.Value + 1
                                                                      Error "must not re-run live"),
                                                                  (fun r ->
                                                                      resolveCalls.Value <- resolveCalls.Value + 1

                                                                      Expect.equal
                                                                          r
                                                                          expectedRef
                                                                          "handed recorded ReadRef"

                                                                      Ok("v1", cachedRef))
                                                              )
                                                          with
                                                          | Error e -> Error e
                                                          | Ok(Read.Available v) -> Ok(relabel id v tree)
                                                          | Ok(Read.Unavailable _) -> Ok tree
                                                      | Relabel(id, label) -> Ok(relabel id label tree) } } })
                      journal
                      "inv"
                      (ref 0)
                      (performing (ref 0) ignore)

              Expect.isTrue resumed.Outcome.Committed "resumed one-pass read committed"
              Expect.equal liveCalls.Value 1 "live producer was not re-called"
              Expect.equal resolveCalls.Value 1 "resolver called once on resume"
              Expect.equal (labelOf "title" resumed.Outcome.Store.Tree) (Some "v1") "exact state replayed"

              // 3. Invalid ReadRef returned by live producer fails closed (never journals corrupt Completed).
              let badReads = Reads.Over EntryReader.live

              let bad =
                  badReads.ReadByDigest(
                      "side",
                      (fun () ->
                          Ok(
                              "v1",
                              { Digest = "not-a-digest"
                                ByteLength = 1L
                                Locator = "x" }
                          )),
                      (fun _ -> Error "unused")
                  )

              Expect.isError bad "malformed ReadRef fails closed"

              Expect.isError
                  (badReads.ReadByDigest(recordCodec, "side", "", fun _ -> Ok recordOne))
                  "empty locator refused"
          } ]

// ─── several independent reads at once (Phase 3072) ─────────────────────────

/// The record of node `n-<i>`.
let private recordOf (i: int) =
    sprintf """{"node":"n-%d","note":null}""" i

/// A read that answers `content` after `before` has run, noting the thread it
/// ran on.
let private readOn (threads: System.Collections.Concurrent.ConcurrentQueue<int * int>) (i: int) (before: unit -> unit) =
    fun () ->
        before ()
        threads.Enqueue((i, System.Environment.CurrentManagedThreadId))
        Ok(recordOf i)

let private readMany =
    testList
        "several independent reads at once answer what the reads one after another answer"
        [ test "the answers are in declared order, whatever order the live reads finish in" {
              let alone = Reads.Over EntryReader.live

              let expected =
                  [ for i in 0..3 -> alone.Read(recordCodec, sprintf "r%d" i, (fun () -> Ok(recordOf i))) ]
                  |> List.map (function
                      | Ok read -> read
                      | Error tier -> failtest tier)

              // Each read waits for the one after it to answer: they finish in
              // reverse order, which only reads running at once can do.
              let answered = Array.init 4 (fun _ -> ToyDurableReplayTests.Gate())
              let threads = System.Collections.Concurrent.ConcurrentQueue()

              let requests =
                  [ for i in 0..3 ->
                        ReadRequest.Read(
                            recordCodec,
                            sprintf "r%d" i,
                            (fun () ->
                                if i < 3 then
                                    answered[i + 1].Pass()

                                let answer = readOn threads i ignore ()
                                answered[i].Open()
                                answer)
                        ) ]

              let reads = Reads.Over(EntryReader.live, EntryBatchReader.live)

              Expect.equal (reads.ReadMany(4, requests)) (Ok expected) "the reads' answers, in declared order"
              Expect.equal (threads |> Seq.map fst |> List.ofSeq) [ 3; 2; 1; 0 ] "premise: they finished in reverse"
          }

          test "a degree of one reads on the calling thread, in declared order" {
              let threads = System.Collections.Concurrent.ConcurrentQueue()

              let requests =
                  [ for i in 0..3 -> ReadRequest.Read(recordCodec, sprintf "r%d" i, readOn threads i ignore) ]

              let reads = Reads.Over(EntryReader.live, EntryBatchReader.live)

              Expect.isOk (reads.ReadMany(1, requests)) "the batch answers"

              Expect.equal
                  (List.ofSeq threads)
                  [ for i in 0..3 -> i, System.Environment.CurrentManagedThreadId ]
                  "no read left the calling thread"
          }

          test "no more reads run at once than the degree, and the degree is reached" {
              let inFlight = ref 0
              let peak = ref 0
              let together = new System.Threading.CountdownEvent(2)
              let threads = System.Collections.Concurrent.ConcurrentQueue()

              let enter (i: int) () =
                  let now = System.Threading.Interlocked.Increment(&inFlight.contents)

                  let mutable seen = peak.Value

                  while now > seen
                        && System.Threading.Interlocked.CompareExchange(&peak.contents, now, seen) <> seen do
                      seen <- peak.Value

                  // The first two reads wait until both have started.
                  if i < 2 then
                      together.Signal() |> ignore

                      if not (together.Wait(System.TimeSpan.FromMinutes 1.0)) then
                          failwith "the first two reads did not run at once"

                  System.Threading.Interlocked.Decrement(&inFlight.contents) |> ignore

              let requests =
                  [ for i in 0..5 -> ReadRequest.Read(recordCodec, sprintf "r%d" i, readOn threads i (enter i)) ]

              let reads = Reads.Over(EntryReader.live, EntryBatchReader.live)

              Expect.isOk (reads.ReadMany(2, requests)) "the batch answers"
              Expect.equal peak.Value 2 "two at once, never more"
          }

          test "a degree below one reads one at a time" {
              let threads = System.Collections.Concurrent.ConcurrentQueue()

              let requests =
                  [ for i in 0..2 -> ReadRequest.Read(recordCodec, sprintf "r%d" i, readOn threads i ignore) ]

              let reads = Reads.Over(EntryReader.live, EntryBatchReader.live)

              Expect.equal
                  (reads.ReadMany(0, requests))
                  (Ok [ Read.Available "n-0"; Read.Available "n-1"; Read.Available "n-2" ])
                  "every read answers"

              Expect.equal
                  (threads |> Seq.map snd |> Seq.distinct |> List.ofSeq)
                  [ System.Environment.CurrentManagedThreadId ]
                  "on the calling thread"
          }

          test "a read that could not read, or that its codec refuses, is its own slot's and no other's" {
              let reads = Reads.Over(EntryReader.live, EntryBatchReader.live)

              let notRead =
                  { Subject = "r1"
                    Cause = ReadCause.NotRead "the store is unreachable" }

              let refused =
                  { Subject = "r3"
                    Cause = ReadCause.Undecodable("record-v1", "node is not a string") }

              Expect.equal
                  (reads.ReadMany(
                      4,
                      [ ReadRequest.Read(recordCodec, "r0", (fun () -> Ok(recordOf 0)))
                        ReadRequest.Read(recordCodec, "r1", (fun () -> Error "the store is unreachable"))
                        ReadRequest.Read(recordCodec, "r2", (fun () -> Ok(recordOf 2)))
                        ReadRequest.Read(recordCodec, "r3", (fun () -> Ok """{"node":42}""")) ]
                  ))
                  (Ok
                      [ Read.Available "n-0"
                        Read.Unavailable notRead
                        Read.Available "n-2"
                        Read.Unavailable refused ])
                  "each read's own answer in its own slot"

              Expect.equal reads.Degraded [ notRead; refused ] "the ledger holds the two, in declared order"
          }

          test "a request refused before it reads stops the batch there, as the reads one after another stop" {
              let journaled = ResizeArray<string>()

              let reader: EntryReader =
                  fun subject read ->
                      journaled.Add subject
                      read ()

              let reads =
                  Reads.Over(reader, EntryBatchReader.ahead (List.map (fun _ -> true)) reader)

              let laterRead = ref false

              let answer =
                  reads.ReadMany(
                      4,
                      [ ReadRequest.Read(recordCodec, "r0", (fun () -> Ok(recordOf 0)))
                        ReadRequest.ByDigest(recordCodec, "r1", "", (fun _ -> Ok(recordOf 1)))
                        ReadRequest.Read(
                            recordCodec,
                            "r2",
                            (fun () ->
                                laterRead.Value <- true
                                Ok(recordOf 2))
                        ) ]
                  )

              Expect.equal answer (Error "read-ref locator must be non-empty") "the request's refusal"
              Expect.equal (List.ofSeq journaled) [ "r0" ] "only the read before it reached the reader"
              Expect.isFalse laterRead.Value "the read after it was never read"
          }

          test "reads built without the run's batch reader read the batch one after another, none ahead of its turn" {
              let events = System.Collections.Concurrent.ConcurrentQueue<string>()

              let reader: EntryReader =
                  fun subject read ->
                      events.Enqueue("turn " + subject)
                      read ()

              let requests =
                  [ for i in 0..2 ->
                        ReadRequest.Read(
                            recordCodec,
                            sprintf "r%d" i,
                            (fun () ->
                                events.Enqueue(sprintf "read r%d" i)
                                Ok(recordOf i))
                        ) ]

              Expect.isOk ((Reads.Over reader).ReadMany(4, requests)) "the batch answers"

              Expect.equal
                  (List.ofSeq events)
                  [ "turn r0"; "read r0"; "turn r1"; "read r1"; "turn r2"; "read r2" ]
                  "each read is read at its turn, in declared order"
          } ]

[<Tests>]
let tests =
    testList
        "Phase 2175 - a read is typed Unavailable, decoded by the store's codec, memoised by content, and visible to the commit step"
        [ codec; degraded; memo; digestRefTests; readMany ]
