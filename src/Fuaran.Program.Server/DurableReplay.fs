namespace Fuaran.Program.Server

open Fuaran.Program.Bounded

//  delivering the wrong result.
// ============================================================================

module DurableCode =

    /// A step the journal shows as ATTEMPTED with no recorded result. The effect
    /// may have happened and may not, and nothing here can tell the difference —
    /// the effect and the record are not one transaction. Refused under the
    /// default policy, until the host reconciles it (`Journal.reconcile`,
    /// Phase 2904).
    [<Literal>]
    let IndeterminateStep = "durable-indeterminate-step"

    /// The replay reached an ordinal holding a DIFFERENT capability from the one
    /// the recorded run held there. The recomputation diverged, so no recorded
    /// answer is safe to serve. Also the answer, on a replay of a run that has
    /// COMPLETED, at an ordinal where the run recorded nothing (D94): the
    /// replay reaches no performer, and there is no recorded answer to serve.
    [<Literal>]
    let ReplayDivergence = "durable-replay-divergence"

    /// The resumed PLAN reached an ordinal with an entry read the recorded run
    /// did not hold there, or reached another call where the recorded run read
    /// (Phase 2165, D39): the resume would plan differently from the run it
    /// resumes. Refused before any stage, with the read named after the
    /// colon — `durable-entry-read-diverged:<subject>` — so the refusal says
    /// which read moved rather than the domain's own "nothing matched".
    [<Literal>]
    let EntryReadDiverged = "durable-entry-read-diverged"

    /// The refusal text for an entry read that diverged, naming the read.
    let entryReadDiverged (subject: string) : string = EntryReadDiverged + ":" + subject

    /// The resumed PLAN reached an ordinal with a plan-phase ACT the recorded
    /// run did not perform there, or reached another call where the recorded
    /// run acted (Phase 2222, D63). Refused before the act is performed, with
    /// the act named after the colon — `durable-plan-act-diverged:<subject>` —
    /// so the refusal says an act changed, never that the world moved.
    [<Literal>]
    let PlanActDiverged = "durable-plan-act-diverged"

    /// The refusal text for a plan-phase act that diverged, naming the act.
    let planActDiverged (subject: string) : string = PlanActDiverged + ":" + subject

    /// A resume reached a step its run had planned, in a run that has begun
    /// GIVING BACK what it took (Phase 2852, D87): its exit performed a
    /// compensation, so the run goes on with nothing it planned. Refused
    /// before the step is attempted, with nothing recorded; what the journal
    /// answered is still served.
    [<Literal>]
    let RunCompensated = "durable-run-compensated"

/// How a plan READS THE WORLD at entry (Phase 2165, D39): handed the read's
/// NAME — the subject the journal records, a host's own vocabulary, log-safe
/// — and the live read, it answers the value the plan should see. Under the
/// direct interpreter, and under the durable one outside a run, that is the
/// live read (`EntryReader.live`); `Durable.runReading` hands the witness one
/// bound to the run, which journals the read at its ordinal and serves the
/// record on replay. The same shape as `ExtentReader` (Phase 1991), for the
/// same reason: the read is the host's, the record is Program's.
///
/// A domain uses it inside its state witness — `Apply` of the op that reads
/// — so Program never sees the read's type: the host encodes the answer as a
/// `JVal` for the journal and decodes the served one, and a value the host
/// cannot decode is the host's own refusal of the plan.
type EntryReader = string -> (unit -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>

module EntryReader =

    /// The reader that performs the live read — every non-durable placement,
    /// and a witness built outside a durable run.
    let live: EntryReader = fun _ read -> read ()

    /// The capability an entry read is journaled under.
    [<Literal>]
    let Capability = "ReadEntry"

/// How a plan reads SEVERAL independent subjects at once (Phase 3072, D100):
/// handed the most reads that may run at once and the reads in declared order
/// — each its name and its live read, as `EntryReader` is handed one — it
/// answers each read's answer in that order, and stops after the first
/// `Error`, which is the last answer it gives.
///
/// The batch is the same reads, one after another, with only the live reads
/// moved: every read the run would PERFORM runs first, up to the degree at
/// once, and each is then handed to the run's entry reader in declared order
/// on the calling thread, which journals it at its ordinal exactly as a read
/// on its own would be journaled. A read the journal already holds is served
/// from it and its live read never runs. So the journal a batch leaves is the
/// journal the reads one after another leave, whatever order the live reads
/// finished in, and a resume cannot tell which wrote it.
///
/// The reads must be independent: none reads through the run's recorders,
/// and any two may run at once on different threads. An exception a live read
/// throws is held in its slot and thrown on the calling thread when the
/// journal reaches that read, after every read before it is journaled — where
/// the reads one after another would have thrown it.
type EntryBatchReader =
    int -> (string * (unit -> Result<Fuaran.Core.JVal, string>)) list -> Result<Fuaran.Core.JVal, string> list

/// What a live read left, run ahead of its turn.
[<RequireQualifiedAccess>]
type internal Fetched =
    | Answered of Result<Fuaran.Core.JVal, string>
    | Threw of System.Runtime.ExceptionServices.ExceptionDispatchInfo

module EntryBatchReader =

    /// Run the reads `live` marks, up to `maxDegree` at once (at least one,
    /// at most one per read), and hold what each left in its slot. The calling
    /// thread is one of the workers, so a degree of one starts no task; each
    /// worker takes the next read in declared order. Nothing a read throws
    /// escapes here: it is held, so no read's failure loses another's answer.
    let internal fetch
        (maxDegree: int)
        (reads: (unit -> Result<Fuaran.Core.JVal, string>) array)
        (live: bool array)
        : Fetched option array =
        let fetched: Fetched option array = Array.zeroCreate reads.Length
        let due = Array.init reads.Length id |> Array.filter (fun i -> live[i])
        let workers = min (max 1 maxDegree) due.Length

        if workers > 0 then
            let next = ref -1

            let work () =
                let mutable taken = System.Threading.Interlocked.Increment(&next.contents)

                while taken < due.Length do
                    let i = due[taken]

                    fetched[i] <-
                        Some(
                            try
                                Fetched.Answered(reads[i]())
                            with error ->
                                Fetched.Threw(System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture error)
                        )

                    taken <- System.Threading.Interlocked.Increment(&next.contents)

            let others =
                Array.init (workers - 1) (fun _ -> System.Threading.Tasks.Task.Run(System.Action work))

            work ()
            System.Threading.Tasks.Task.WaitAll others

        fetched

    /// The batch over `reader`, where `performs` answers, for the reads'
    /// names in declared order, which reads the run would perform rather than
    /// serve, and `fetching` runs those reads ahead of their turns — `fetch`
    /// under the synchronous runner, and the async runner's own, which awaits
    /// them together rather than blocking on them (Phase 3089, D101). A read
    /// it wrongly says is served is read on the calling thread when its turn
    /// comes, as a read on its own is; the journal is the reader's either way.
    let internal aheadWith
        (fetching: int -> (unit -> Result<Fuaran.Core.JVal, string>) array -> bool array -> Fetched option array)
        (performs: string list -> bool list)
        (reader: EntryReader)
        : EntryBatchReader =
        fun maxDegree reads ->
            let reads = Array.ofList reads
            let live = performs (reads |> Array.map fst |> List.ofArray) |> Array.ofList

            let fetched =
                fetching
                    maxDegree
                    (reads |> Array.map snd)
                    (Array.init reads.Length (fun i -> i < live.Length && live[i]))

            let answers = ResizeArray<Result<Fuaran.Core.JVal, string>>()
            let mutable i = 0

            while i < reads.Length do
                let subject, read = reads[i]

                let turn =
                    match fetched[i] with
                    | Some(Fetched.Answered answer) -> fun () -> answer
                    | Some(Fetched.Threw thrown) ->
                        fun () ->
                            thrown.Throw()
                            Unchecked.defaultof<_>
                    | None -> read

                let answer = reader subject turn
                answers.Add answer
                i <- if Result.isError answer then reads.Length else i + 1

            List.ofSeq answers

    /// `aheadWith` over `fetch`: the live reads run ahead on the calling
    /// thread and up to `maxDegree - 1` tasks.
    let internal ahead (performs: string list -> bool list) (reader: EntryReader) : EntryBatchReader =
        aheadWith fetch performs reader

    /// The batch outside a durable run: every read is live, so all of them
    /// run ahead, up to the degree at once.
    let live: EntryBatchReader = ahead (List.map (fun _ -> true)) EntryReader.live

    /// The batch over `reader` with nothing run ahead: each read in turn,
    /// on the calling thread — what `Reads.ReadMany` does over a `Reads` built
    /// without the run's batch reader.
    let internal sequential (reader: EntryReader) : EntryBatchReader =
        ahead (List.map (fun _ -> false)) reader

/// How a plan PERFORMS AN ACT that is not a read (Phase 2222, D63): handed
/// the act's NAME — the subject the journal records, a host's own vocabulary,
/// log-safe — and the act itself, it answers what the act answered. Outside a
/// durable run that is the act, performed (`PlanActor.live`);
/// `Durable.runPlanning` hands the witness one bound to the run, which
/// journals the act at its ordinal under `PlanAct`, the act's answer as its
/// completed value, and SERVES that answer on a resume without performing the
/// act again. The shape `EntryReader` has, kept apart from it so the journal
/// says what the plan did: a wait between two peeks, or a fold-first merge an
/// entry read then reads, is an act and never a read.
///
/// An act is the host's, as a read is: Program never sees what it does, and
/// the answer — the empty object where the act has nothing to say — is encoded by the
/// host for the journal. An act is performed in the PLAN phase, before any
/// stage, so it is outside the handler's staging and its rollback: a run that
/// halts afterwards does not undo it, which is why the journal serving it is
/// the only thing that keeps a resume from performing it twice.
type PlanActor = string -> (unit -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>

module PlanActor =

    /// The actor that performs the act — every non-durable placement, and a
    /// witness built outside a durable run. It journals nothing, so a
    /// re-planned invocation performs the act again.
    let live: PlanActor = fun _ act -> act ()

    /// The capability a plan-phase act is journaled under — never `ReadEntry`:
    /// an act may read nothing, and the journal says so.
    [<Literal>]
    let Capability = "PlanAct"

/// What a REFRESHING read moves before it is served (Phase 2579, D86): the
/// named cache or ref, in the host's own log-safe vocabulary, and the refresh
/// itself. A `git fetch` that moves a remote-tracking ref before the read of
/// what it tracks, or a cache fill before the read of its content: the world
/// moves, and nothing a reader of the run observes does, so it is neither an
/// effect nor a plain read.
type Refresh =
    {
        /// What the refresh moves — journaled on the read's entry.
        Target: string
        /// The refresh, performed immediately before the read and only where
        /// the read is performed; its failure is the read's.
        Perform: unit -> Result<unit, string>
    }

/// How a plan reads the world through a REFRESH (Phase 2579, D86): handed the
/// read's NAME, what it refreshes and the live read, it answers the value the
/// plan should see — `EntryReader`'s shape with the refresh declared beside
/// the read rather than hidden inside it. Outside a durable run the refresh
/// is performed and then the read (`RefreshingReader.live`);
/// `Durable.runPlanning` hands the witness one bound to the run, which
/// journals ONE record at the read's ordinal, under `ReadRefreshed`, carrying
/// the target beside the answer, and serves that answer on a resume WITHOUT
/// refreshing: the journaled answer stands, which is what keeps the run
/// replayable. A refresh that fails is the read's failure, recorded as the
/// read's refusal.
type RefreshingReader =
    string -> Refresh -> (unit -> Result<Fuaran.Core.JVal, string>) -> Result<Fuaran.Core.JVal, string>

module RefreshingReader =

    /// The reader that refreshes and then reads, live — every non-durable
    /// placement, and a witness built outside a durable run.
    let live: RefreshingReader =
        fun _ refresh read -> refresh.Perform() |> Result.bind read

    /// The capability a refreshing read is journaled under: a read, of its own
    /// kind, so a reader of the journal tells it from a plain `ReadEntry`.
    [<Literal>]
    let Capability = "ReadRefreshed"

    /// The tier's refusal of a refreshing typed read made through `Reads`
    /// built over an entry reader alone: there is no reader to journal the
    /// refresh, and performing it unjournaled would hide it in the read.
    [<Literal>]
    let Unbound =
        "a refreshing read needs the run's refreshing reader: Reads.Over(reader, refreshing)"

/// A typed read's journaled record (Phase 2175, D41; extended with claim-check
/// `DigestRef` by Phase 3071, D98): either the raw content inline, the host's
/// unavailability reason, or a compact digest reference (`ReadRef`) verified on
/// resume.
[<RequireQualifiedAccess>]
type RecordedRead =
    | Content of content: string
    | Unavailable of reason: string
    | DigestRef of readRef: ReadRef

/// How a TYPED read is journaled through the entry reader (Phase 2175, D41):
/// the raw read's answer — the content read, the host's reason there was none,
/// or (Phase 3071, D98) a compact claim-check `DigestRef` — as the read's
/// completed value, so an unavailability is journaled like any answer and a
/// resume meets it again. Never the decoded value: the codec is a pure function
/// of the content, so a resume decodes the recorded (or digest-verified)
/// content and the memo's key and the journal's record are one thing.
module ReadRecord =

    /// The member a recorded read's content is journaled under.
    [<Literal>]
    let ContentMember = "content"

    /// The member a recorded unavailability's reason is journaled under.
    [<Literal>]
    let UnavailableMember = "unavailable"

    /// The member a recorded claim-check digest reference is journaled under
    /// (Phase 3071, D98).
    [<Literal>]
    let DigestRefMember = "digestRef"

    /// The tier's refusal of a served record that is not a typed read — the
    /// journal holds, at this read's ordinal, something a `Reads` did not
    /// write.
    [<Literal>]
    let Malformed = "the journal's recorded read is not a typed read"

    let private parseNonNegativeInt64 (text: string) : int64 option =
        if
            System.String.IsNullOrEmpty text
            || (text.Length > 1 && text[0] = '0')
            || not (text |> Seq.forall (fun c -> c >= '0' && c <= '9'))
        then
            None
        else
            match
                System.Int64.TryParse(
                    text,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture
                )
            with
            | true, n when n >= 0L -> Some n
            | _ -> None

    /// The record of a raw inline read (D41; wire shape unchanged).
    let encode (raw: Result<string, string>) : Fuaran.Core.JVal =
        match raw with
        | Ok content -> Fuaran.Core.JObj [ ContentMember, Fuaran.Core.JStr content ]
        | Error reason -> Fuaran.Core.JObj [ UnavailableMember, Fuaran.Core.JStr reason ]

    /// The raw inline read a record holds, or `Malformed` (D41; unchanged).
    let decode (recorded: Fuaran.Core.JVal) : Result<Result<string, string>, string> =
        match recorded with
        | Fuaran.Core.JObj [ name, Fuaran.Core.JStr content ] when name = ContentMember -> Ok(Ok content)
        | Fuaran.Core.JObj [ name, Fuaran.Core.JStr reason ] when name = UnavailableMember -> Ok(Error reason)
        | _ -> Error Malformed

    /// The record of a claim-check digest reference (Phase 3071, D98). Validates
    /// `readRef` before encoding so a malformed digest, negative byte length or
    /// empty locator is never written to the journal.
    let encodeDigestRef (readRef: ReadRef) : Result<Fuaran.Core.JVal, string> =
        ReadRef.validate readRef
        |> Result.map (fun valid ->
            Fuaran.Core.JObj
                [ DigestRefMember,
                  Fuaran.Core.JObj
                      [ "byteLength", Fuaran.Core.JStr(string valid.ByteLength)
                        "digest", Fuaran.Core.JStr valid.Digest
                        "locator", Fuaran.Core.JStr valid.Locator ] ])

    /// The claim-check digest reference a record holds, or `Malformed` (Phase
    /// 3071, D98). Refuses missing, extra, duplicate or invalid members.
    let decodeDigestRef (recorded: Fuaran.Core.JVal) : Result<ReadRef, string> =
        match recorded with
        | Fuaran.Core.JObj [ name, Fuaran.Core.JObj members ] when name = DigestRefMember && members.Length = 3 ->
            let mutable digest = None
            let mutable byteLength = None
            let mutable locator = None
            let mutable ok = true

            for key, value in members do
                match key, value with
                | "digest", Fuaran.Core.JStr d when digest.IsNone -> digest <- Some d
                | "byteLength", Fuaran.Core.JStr b when byteLength.IsNone -> byteLength <- parseNonNegativeInt64 b
                | "locator", Fuaran.Core.JStr l when locator.IsNone -> locator <- Some l
                | _ -> ok <- false

            if not ok then
                Error Malformed
            else
                match digest, byteLength, locator with
                | Some d, Some b, Some l ->
                    ReadRef.validate
                        { Digest = d
                          ByteLength = b
                          Locator = l }
                    |> Result.mapError (fun _ -> Malformed)
                | _ -> Error Malformed
        | _ -> Error Malformed

    /// Encode any `RecordedRead` (`Content`, `Unavailable`, or `DigestRef`).
    let encodeRecord (record: RecordedRead) : Result<Fuaran.Core.JVal, string> =
        match record with
        | RecordedRead.Content content -> Ok(encode (Ok content))
        | RecordedRead.Unavailable reason -> Ok(encode (Error reason))
        | RecordedRead.DigestRef readRef -> encodeDigestRef readRef

    /// Decode any `RecordedRead` (`Content`, `Unavailable`, or `DigestRef`),
    /// backwards-compatible with all inline `content` and `unavailable` records.
    let decodeRecord (recorded: Fuaran.Core.JVal) : Result<RecordedRead, string> =
        match recorded with
        | Fuaran.Core.JObj [ name, Fuaran.Core.JStr content ] when name = ContentMember ->
            Ok(RecordedRead.Content content)
        | Fuaran.Core.JObj [ name, Fuaran.Core.JStr reason ] when name = UnavailableMember ->
            Ok(RecordedRead.Unavailable reason)
        | Fuaran.Core.JObj [ name, Fuaran.Core.JObj _ ] when name = DigestRefMember ->
            decodeDigestRef recorded |> Result.map RecordedRead.DigestRef
        | _ -> Error Malformed

/// How a REFRESHING read is journaled (Phase 2579, D86): the refresh's target
/// beside the read's answer, as the completed value of the read's one entry
/// under `ReadRefreshed`. The answer is whatever the plain read would have
/// recorded — a raw read's value, or a typed read's `ReadRecord`.
module RefreshRecord =

    /// The member the refresh's target is journaled under.
    [<Literal>]
    let RefreshedMember = "refreshed"

    /// The member the read's answer is journaled under.
    [<Literal>]
    let ValueMember = "value"

    /// The tier's refusal of a served record that is not a refreshing read's.
    [<Literal>]
    let Malformed = "the journal's recorded refresh is not a refreshing read"

    /// The record of a refreshing read's answer.
    let encode (target: string) (answer: Fuaran.Core.JVal) : Fuaran.Core.JVal =
        Fuaran.Core.JObj [ RefreshedMember, Fuaran.Core.JStr target; ValueMember, answer ]

    /// The target and the answer a record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<string * Fuaran.Core.JVal, string> =
        match recorded with
        | Fuaran.Core.JObj [ refreshed, Fuaran.Core.JStr target; value, answer ] when
            refreshed = RefreshedMember && value = ValueMember
            ->
            Ok(target, answer)
        | _ -> Error Malformed

/// One (codec, subject)'s memo within a run (fuaran#2461). Every read of the
/// pair so far answered ONE content: it is held as read, with its decode, and
/// nothing has been hashed. The first read whose content differs promotes the
/// slot to decodes keyed by a SHA-256 over each content, and the content
/// strings are released.
type private ReadSlot =
    | Unhashed of content: string * decoded: obj
    | ByContent of System.Collections.Generic.Dictionary<string, obj>

/// Which of `Reads`'s reads a batch member is, with what that read is handed.
[<RequireQualifiedAccess; NoEquality; NoComparison>]
type internal ReadForm<'T> =
    | Content of codec: ReadCodec<'T> * read: (unit -> Result<string, string>)
    | Text of codec: ReadCodec<'T> * locator: string * resolve: (string -> Result<string, string>)
    | Bytes of
        codecName: string *
        decode: (byte[] -> Result<'T, string>) *
        locator: string *
        resolve: (string -> Result<byte[], string>)
    | OnePass of read: (unit -> Result<'T * ReadRef, string>) * resolve: (ReadRef -> Result<'T * ReadRef, string>)

/// **One read of a `Reads.ReadMany` batch** (Phase 3072, D100), named for the
/// `Reads` member it is read as, and handed what that member is handed: a
/// member of a batch is journaled, served and decoded exactly as the same read
/// on its own — inline content, or a claim-check `DigestRef` (Phase 3071, D98).
[<Sealed>]
type ReadRequest<'T> private (subject: string, form: ReadForm<'T>) =

    member internal _.Subject: string = subject
    member internal _.Form: ReadForm<'T> = form

    /// `Reads.Read(codec, subject, read)` as a batch member.
    static member Read(codec: ReadCodec<'T>, subject: string, read: unit -> Result<string, string>) : ReadRequest<'T> =
        ReadRequest(subject, ReadForm.Content(codec, read))

    /// `Reads.ReadByDigest(codec, subject, locator, resolve)` as a batch member.
    static member ByDigest
        (codec: ReadCodec<'T>, subject: string, locator: string, resolve: string -> Result<string, string>)
        : ReadRequest<'T> =
        ReadRequest(subject, ReadForm.Text(codec, locator, resolve))

    /// `Reads.ReadBytesByDigest(codecName, decode, subject, locator, resolve)`
    /// as a batch member.
    static member BytesByDigest
        (
            codecName: string,
            decode: byte[] -> Result<'T, string>,
            subject: string,
            locator: string,
            resolve: string -> Result<byte[], string>
        ) : ReadRequest<'T> =
        ReadRequest(subject, ReadForm.Bytes(codecName, decode, locator, resolve))

    /// The one-pass `Reads.ReadByDigest(subject, read, resolve)` as a batch
    /// member.
    static member ByDigest
        (subject: string, read: unit -> Result<'T * ReadRef, string>, resolve: ReadRef -> Result<'T * ReadRef, string>)
        : ReadRequest<'T> =
        ReadRequest(subject, ReadForm.OnePass(read, resolve))

/// A read split at its journal: the live read the journal is handed, and how
/// the journaled answer is served.
type private Staged<'T> =
    { Subject: string
      Perform: unit -> Result<Fuaran.Core.JVal, string>
      Serve: Result<Fuaran.Core.JVal, string> -> Result<Read<'T>, string> }

/// **The typed, codec-named reads of ONE run** (Phase 2175, D41), over the
/// run's `EntryReader` — so every read is journaled at its ordinal and served
/// on replay exactly as 2165's entry read is (D39), and a resumed run decodes
/// what the dead run READ, never the live world.
///
/// A host builds one per run, inside the `witnessOf` it hands
/// `Durable.runReading` (or over `EntryReader.live` outside a durable run),
/// and its state witness's `Apply` reads through it:
///
///   * `Read(codec, subject, read)` performs the raw read — the store's
///     CONTENT, or the host's reason it could not read — journals that as the
///     read's answer (`ReadRecord`), and decodes the content through the named
///     codec. It answers `Read.Available` with the codec's value, or
///     `Read.Unavailable` naming the subject and the cause: the host's reason,
///     or the codec's own refusal. An `Error` is the TIER's, never the
///     store's — the entry read diverged on a resume, or the journal served a
///     record that is not a typed read — and the plan halts on it.
///   * `Refreshing(codec, subject, refresh, read)` is `Read` through a REFRESH
///     (Phase 2579, D86), over the run's `RefreshingReader` — so built with
///     `Reads.Over(reader, refreshing)`; reads built over the entry reader
///     alone refuse it (`RefreshingReader.Unbound`). The read is journaled
///     once, under `ReadRefreshed`, with the refresh's target beside its
///     `ReadRecord`; a refresh that fails is the read's failure, answered as
///     `Read.Unavailable` with the refresh's reason, exactly as a read that
///     could not read is.
///   * `ReadMany(maxDegree, requests)` is several independent reads at once
///     (Phase 3072, D100), over the run's `EntryBatchReader` — so built with
///     `Reads.Over(reader, batch)`: each request is the member it names, the
///     live reads run ahead up to the degree at once, and the journal is the
///     one those reads, one after another, would leave.
///   * `Degraded` enumerates the run's unavailable reads, in read order, and
///     `Refusal ()` is the refusal a plan returns for them. The plan's step
///     that precedes its first performed op — any `Apply` of the plan phase,
///     since every op is performed after the plan completes (D8) — can
///     therefore refuse "this run could not read X" without host machinery.
///   * The DECODE is memoised for the run by CONTENT — never by metadata about
///     the store, which a same-length rewrite inside one tick of a coarse clock
///     leaves unchanged — and a content hash is computed only when a read
///     could be served by an earlier decode whose content differs from its
///     own (fuaran#2461, amending D41's cost). The memo is slotted by codec
///     name and subject. A slot's first read decodes and holds the content it
///     read, unhashed, so a single read hashes nothing. A later read of the
///     slot is served the held decode when its content is ordinally EQUAL to
///     the held content, which hashes nothing either. The first read whose
///     content differs hashes both contents once, keys the slot's decodes by
///     those hashes and releases the held content; from then on each read of
///     the slot hashes its own content and is served a decode only under an
///     equal hash. `Decodes` counts what the codecs actually ran.
///
/// **Why a served decode is always the decode of this read's content.** The
/// memo serves `d` to a read of content `c` only when `d` was produced by the
/// same-named codec from a content `c'` that is ordinally equal to `c`, or
/// whose SHA-256 equals `c`'s — the collision resistance D41 already relied
/// on. A codec is a pure function of its content (`ReadCodec`), so serving
/// `d` is indistinguishable from decoding `c`. Nothing about the store but its
/// content reaches the comparison, so a same-length rewrite inside one clock
/// tick decodes fresh. And the raw read itself is never memoised: each read
/// is its own journaled answer, so the memo can only ever serve a decode of
/// the bytes this read answered — on a resume, the journaled bytes (D39).
///
/// Mutable for the reason the run's cursor is: the plan fold it is threaded
/// through does not know it exists. It is deterministic under replay — the
/// same served answers, in the same order, rebuild the same ledger and memo.
[<Sealed>]
type Reads private (reader: EntryReader, refreshing: RefreshingReader option, batch: EntryBatchReader option) =
    let slots =
        System.Collections.Generic.Dictionary<struct (string * string), ReadSlot>()

    let degraded = ResizeArray<ReadUnavailable>()
    let mutable decodes = 0
    let mutable contentHashes = 0

    let unavailable (subject: string) (cause: ReadCause) =
        let why = { Subject = subject; Cause = cause }

        if not (degraded.Contains why) then
            degraded.Add why

        why

    let hash (content: string) =
        contentHashes <- contentHashes + 1
        Fuaran.Core.Hash.sha256Hex content

    let digestKey (digest: string) : string =
        let prefix = ContentDigest.Algorithm + ":"

        if digest.StartsWith(prefix, System.StringComparison.Ordinal) then
            digest.Substring prefix.Length
        else
            digest

    /// Decode and memoise under `(codecName, subject)` keyed strictly by
    /// content digest — never holding a large raw payload in `Unhashed`.
    let decodeByDigest
        (slot: struct (string * string))
        (digest: string)
        (decodeFn: unit -> Result<'T, string>)
        : Result<'T, string> =
        let key = digestKey digest

        let runIn (keyed: System.Collections.Generic.Dictionary<string, obj>) =
            match keyed.TryGetValue key with
            | true, (:? Result<'T, string> as known) -> known
            | _ ->
                decodes <- decodes + 1
                let fresh = decodeFn ()
                keyed[key] <- box fresh
                fresh

        match slots.TryGetValue slot with
        | true, ByContent keyed -> runIn keyed
        | true, Unhashed(held, decoded) ->
            let keyed = System.Collections.Generic.Dictionary<string, obj>()
            keyed[hash held] <- decoded
            slots[slot] <- ByContent keyed
            runIn keyed
        | false, _ ->
            let keyed = System.Collections.Generic.Dictionary<string, obj>()
            slots[slot] <- ByContent keyed
            runIn keyed

    /// Shared claim-check read over raw payloads (text or `byte[]`): computes
    /// `ReadRef` via `refOf`, journals only `DigestRef`, verifies SHA-256 and
    /// byte length on resume, and memoises decodes by digest without pinning
    /// large payloads in memory. A locator that names nothing is refused
    /// before anything is read or journaled.
    let payloadStage
        (codecName: string)
        (refOf: string -> 'Raw -> ReadRef)
        (decodeRaw: 'Raw -> Result<'T, string>)
        (decodeInline: string -> Result<'T, string>)
        (subject: string)
        (locator: string)
        (resolve: string -> Result<'Raw, string>)
        : Result<Staged<'T>, string> =
        if System.String.IsNullOrEmpty locator then
            Error "read-ref locator must be non-empty"
        else
            let mutable liveRead: Result<'Raw * ReadRef, string> option = None

            let perform () =
                match resolve locator with
                | Error reason ->
                    liveRead <- Some(Error reason)
                    Ok(ReadRecord.encode (Error reason))
                | Ok raw ->
                    let readRef = refOf locator raw
                    liveRead <- Some(Ok(raw, readRef))
                    ReadRecord.encodeDigestRef readRef

            let serve (answer: Result<Fuaran.Core.JVal, string>) =
                answer
                |> Result.bind ReadRecord.decodeRecord
                |> Result.map (fun recorded ->
                    let decodeVerified (digest: string) (raw: 'Raw) =
                        match decodeByDigest (struct (codecName, subject)) digest (fun () -> decodeRaw raw) with
                        | Ok value -> Read.Available value
                        | Error reason ->
                            Read.Unavailable(unavailable subject (ReadCause.Undecodable(codecName, reason)))

                    match recorded, liveRead with
                    | RecordedRead.Unavailable reason, _ ->
                        Read.Unavailable(unavailable subject (ReadCause.NotRead reason))
                    | RecordedRead.Content content, _ ->
                        match decodeInline content with
                        | Ok value -> Read.Available value
                        | Error reason ->
                            Read.Unavailable(unavailable subject (ReadCause.Undecodable(codecName, reason)))
                    | RecordedRead.DigestRef readRef, Some(Ok(raw, liveRef)) when liveRef = readRef ->
                        decodeVerified readRef.Digest raw
                    | RecordedRead.DigestRef readRef, _ ->
                        match resolve readRef.Locator with
                        | Error reason ->
                            Read.Unavailable(
                                unavailable subject (ReadCause.NotRead(ReadRef.unavailableReason readRef reason))
                            )
                        | Ok resolvedRaw ->
                            let actual = refOf readRef.Locator resolvedRaw

                            if actual.Digest = readRef.Digest && actual.ByteLength = readRef.ByteLength then
                                decodeVerified readRef.Digest resolvedRaw
                            else
                                Read.Unavailable(
                                    unavailable
                                        subject
                                        (ReadCause.NotRead(
                                            ReadRef.movedSinceReadReason readRef actual.Digest actual.ByteLength
                                        ))
                                ))

            Ok
                { Subject = subject
                  Perform = perform
                  Serve = serve }

    /// The decode of `content` the slot's memo holds, or a fresh one recorded
    /// under the slot's content key.
    let decodeIn (slot: struct (string * string)) (codec: ReadCodec<'T>) (content: string) : Result<'T, string> =
        let decode () =
            decodes <- decodes + 1
            codec.Decode content

        let byContent (keyed: System.Collections.Generic.Dictionary<string, obj>) =
            let key = hash content

            match keyed.TryGetValue key with
            | true, (:? Result<'T, string> as known) -> known
            | _ ->
                let fresh = decode ()
                keyed[key] <- box fresh
                fresh

        match slots.TryGetValue slot with
        | true, Unhashed(held, (:? Result<'T, string> as known)) when
            System.String.Equals(held, content, System.StringComparison.Ordinal)
            ->
            known
        | true, Unhashed(held, decoded) when not (System.String.Equals(held, content, System.StringComparison.Ordinal)) ->
            let keyed = System.Collections.Generic.Dictionary<string, obj>()
            keyed[hash held] <- decoded
            slots[slot] <- ByContent keyed
            byContent keyed
        | true, ByContent keyed -> byContent keyed
        | _ ->
            // The slot's first read — or a held decode another codec type
            // wrote under the same name, which is decoded again rather than
            // served.
            let fresh = decode ()
            slots[slot] <- Unhashed(content, box fresh)
            fresh

    /// A raw read split at its journal: the live read answers its
    /// `ReadRecord`, and the journaled record is decoded through `codec`.
    let contentStage (codec: ReadCodec<'T>) (subject: string) (read: unit -> Result<string, string>) : Staged<'T> =
        { Subject = subject
          Perform = fun () -> Ok(ReadRecord.encode (read ()))
          Serve =
            fun answer ->
                answer
                |> Result.bind ReadRecord.decode
                |> Result.map (fun raw ->
                    match raw with
                    | Error reason -> Read.Unavailable(unavailable subject (ReadCause.NotRead reason))
                    | Ok content ->
                        match decodeIn (struct (codec.Name, subject)) codec content with
                        | Ok value -> Read.Available value
                        | Error reason ->
                            Read.Unavailable(unavailable subject (ReadCause.Undecodable(codec.Name, reason)))) }

    /// A large text payload's claim-check read, staged (Phase 3071, D98).
    let textStage
        (codec: ReadCodec<'T>)
        (subject: string)
        (locator: string)
        (resolve: string -> Result<string, string>)
        : Result<Staged<'T>, string> =
        payloadStage
            codec.Name
            ReadRef.ofText
            codec.Decode
            (decodeIn (struct (codec.Name, subject)) codec)
            subject
            locator
            resolve

    /// A large raw-byte payload's claim-check read, staged (Phase 3071, D98).
    let bytesStage
        (codecName: string)
        (decode: byte[] -> Result<'T, string>)
        (subject: string)
        (locator: string)
        (resolve: string -> Result<byte[], string>)
        : Result<Staged<'T>, string> =
        let decodeInline (content: string) =
            let bytes = System.Text.UTF8Encoding(false).GetBytes content
            let digest = (ContentDigest.ofBytes bytes).Text
            decodeByDigest (struct (codecName, subject)) digest (fun () -> decode bytes)

        payloadStage codecName ReadRef.ofBytes decode decodeInline subject locator resolve

    /// The one-pass claim-check read, staged (Phase 3071, D98).
    let onePassStage
        (subject: string)
        (read: unit -> Result<'T * ReadRef, string>)
        (resolve: ReadRef -> Result<'T * ReadRef, string>)
        : Staged<'T> =
        let mutable liveRead: Result<'T * ReadRef, string> option = None

        let perform () =
            match read () with
            | Error reason ->
                liveRead <- Some(Error reason)
                Ok(ReadRecord.encode (Error reason))
            | Ok(value, readRef) ->
                match ReadRecord.encodeDigestRef readRef with
                | Error err -> Error err
                | Ok encoded ->
                    liveRead <- Some(Ok(value, readRef))
                    Ok encoded

        let serve (answer: Result<Fuaran.Core.JVal, string>) =
            answer
            |> Result.bind ReadRecord.decodeRecord
            |> Result.bind (fun recorded ->
                match recorded, liveRead with
                | RecordedRead.Unavailable reason, _ ->
                    Ok(Read.Unavailable(unavailable subject (ReadCause.NotRead reason)))
                | RecordedRead.Content _, _ -> Error ReadRecord.Malformed
                | RecordedRead.DigestRef readRef, Some(Ok(value, liveRef)) when liveRef = readRef ->
                    Ok(Read.Available value)
                | RecordedRead.DigestRef readRef, _ ->
                    match resolve readRef with
                    | Error reason ->
                        Ok(
                            Read.Unavailable(
                                unavailable subject (ReadCause.NotRead(ReadRef.unavailableReason readRef reason))
                            )
                        )
                    | Ok(value, actualRef) ->
                        match ReadRef.validate actualRef with
                        | Error reason ->
                            Ok(
                                Read.Unavailable(
                                    unavailable subject (ReadCause.NotRead(ReadRef.unavailableReason readRef reason))
                                )
                            )
                        | Ok validActual when
                            validActual.Digest = readRef.Digest
                            && validActual.ByteLength = readRef.ByteLength
                            ->
                            Ok(Read.Available value)
                        | Ok validActual ->
                            Ok(
                                Read.Unavailable(
                                    unavailable
                                        subject
                                        (ReadCause.NotRead(
                                            ReadRef.movedSinceReadReason
                                                readRef
                                                validActual.Digest
                                                validActual.ByteLength
                                        ))
                                )
                            ))

        { Subject = subject
          Perform = perform
          Serve = serve }

    /// A batch member, staged as the `Reads` member it names stages it.
    let stage (request: ReadRequest<'T>) : Result<Staged<'T>, string> =
        match request.Form with
        | ReadForm.Content(codec, read) -> Ok(contentStage codec request.Subject read)
        | ReadForm.Text(codec, locator, resolve) -> textStage codec request.Subject locator resolve
        | ReadForm.Bytes(codecName, decode, locator, resolve) ->
            bytesStage codecName decode request.Subject locator resolve
        | ReadForm.OnePass(read, resolve) -> Ok(onePassStage request.Subject read resolve)

    /// A staged read on its own: journaled through the run's entry reader,
    /// then served.
    let readStaged (staged: Result<Staged<'T>, string>) : Result<Read<'T>, string> =
        staged
        |> Result.bind (fun staged -> staged.Serve(reader staged.Subject staged.Perform))

    /// The run's batch read, or the reads one after another where the run
    /// handed none.
    let readMany: EntryBatchReader =
        batch |> Option.defaultWith (fun () -> EntryBatchReader.sequential reader)

    /// The run's typed reads over `reader` alone: `Refreshing` is refused.
    new(reader: EntryReader) = Reads(reader, None, None)

    /// The run's typed reads over `reader`.
    static member Over(reader: EntryReader) : Reads = Reads(reader, None, None)

    /// The run's typed reads over `reader` and its refreshing reader (Phase
    /// 2579, D86) — `plan.Read` and `plan.Refresh` under `Durable.runPlanning`,
    /// or `EntryReader.live` and `RefreshingReader.live` outside a durable run.
    static member Over(reader: EntryReader, refreshing: RefreshingReader) : Reads = Reads(reader, Some refreshing, None)

    /// The run's typed reads over `reader` and its batch reader (Phase 3072,
    /// D100) — `plan.Read` and `plan.ReadMany` under `Durable.runPlanning`, or
    /// `EntryReader.live` and `EntryBatchReader.live` outside a durable run.
    static member Over(reader: EntryReader, batch: EntryBatchReader) : Reads = Reads(reader, None, Some batch)

    /// The run's typed reads over `reader`, its refreshing reader and its
    /// batch reader — `plan.Read`, `plan.Refresh` and `plan.ReadMany`.
    static member Over(reader: EntryReader, refreshing: RefreshingReader, batch: EntryBatchReader) : Reads =
        Reads(reader, Some refreshing, Some batch)

    /// Read `subject` through `read` — the store's content, or the host's
    /// reason it could not be read — and decode it through `codec`.
    member _.Read
        (codec: ReadCodec<'T>, subject: string, read: unit -> Result<string, string>)
        : Result<Read<'T>, string> =
        readStaged (Ok(contentStage codec subject read))

    /// Read a large text payload by claim-check digest reference (Phase 3071,
    /// D98): on a live run, resolves `locator`, computes its `ReadRef`
    /// (`Digest`, `ByteLength`, `Locator`), journals only the compact
    /// `DigestRef` record (never JSON-escaping the raw payload into the
    /// journal), and decodes through `codec` (memoised by digest without
    /// pinning the raw content). On a resumed run, invokes `resolve` for the
    /// journaled `Locator`, recomputes SHA-256 and UTF-8 byte length, and
    /// refuses deterministically with `Read.Unavailable` if missing or drifted
    /// (never silently serving mutated live content). Existing inline
    /// `content` and `unavailable` journal records replay unchanged.
    member _.ReadByDigest
        (codec: ReadCodec<'T>, subject: string, locator: string, resolve: string -> Result<string, string>)
        : Result<Read<'T>, string> =
        readStaged (textStage codec subject locator resolve)

    /// Read a large raw-byte payload by claim-check digest reference (Phase
    /// 3071, D98): avoids UTF-16 string materialization and JSON escaping on
    /// live runs, journaling only `DigestRef`. On resumed runs, invokes
    /// `resolve` for the journaled `Locator`, verifies the exact SHA-256 and
    /// byte length against `Digest` / `ByteLength`, and refuses
    /// deterministically with `Read.Unavailable` if missing or drifted.
    /// Existing inline `content` (decoded as UTF-8 bytes) and `unavailable`
    /// records replay unchanged.
    member _.ReadBytesByDigest
        (
            codecName: string,
            decode: byte[] -> Result<'T, string>,
            subject: string,
            locator: string,
            resolve: string -> Result<byte[], string>
        ) : Result<Read<'T>, string> =
        readStaged (bytesStage codecName decode subject locator resolve)

    /// One-pass claim-check read for streaming or multi-file stores (Phase
    /// 3071, D98): on a live run, `read ()` computes `(value, readRef)` in a
    /// single pass without materializing or JSON-escaping the raw payload into
    /// the journal; `readRef` is validated (`ReadRef.validate`) and journaled
    /// compactly as `DigestRef`. On a resumed run, `resolve readRef` re-reads
    /// from `readRef.Locator` and returns `(value, actualRef)`; `Reads`
    /// verifies `actualRef` is valid and its `Digest` and `ByteLength` match
    /// `readRef`, refusing deterministically with `Read.Unavailable` if missing
    /// or drifted (never silently serving mutated live content).
    ///
    /// Host contract: `read` and `resolve` must compute `ReadRef.Digest` and
    /// `ReadRef.ByteLength` deterministically over the exact bytes parsed into
    /// `'T` (for single-payload text/byte reads where `Reads` itself computes
    /// SHA-256, prefer the `ReadCodec<'T>` overload or `ReadBytesByDigest`).
    member _.ReadByDigest
        (subject: string, read: unit -> Result<'T * ReadRef, string>, resolve: ReadRef -> Result<'T * ReadRef, string>)
        : Result<Read<'T>, string> =
        readStaged (Ok(onePassStage subject read resolve))

    /// **Several independent reads at once** (Phase 3072, D100): each request
    /// is the `Reads` member it names, and the batch answers what those
    /// members, called one after another in declared order, would answer —
    /// the same reads journaled at the same ordinals, the same decodes, the
    /// same `Degraded` — through the run's batch reader (`EntryBatchReader`),
    /// so every live read the run would perform runs first, up to `maxDegree`
    /// at once, and a read the journal holds is served and never read. A
    /// read that could not read is its own `Read.Unavailable` and no other's.
    ///
    /// It stops where the reads one after another would stop: at the first
    /// `Error` — a request refused before it reads (a claim-check request with
    /// no locator), or the tier's refusal of a read (a divergence on a resume)
    /// — and the reads after it are not journaled. One difference, which only
    /// a journal that already holds a record no typed read wrote can show:
    /// the journal is written before anything is decoded, so a record the
    /// batch refuses as `ReadRecord.Malformed` is refused after the later
    /// reads are journaled, where the reads one after another would not have
    /// read them. A `Reads` built without the run's batch reader reads the
    /// batch one read after another, on the calling thread.
    member _.ReadMany(maxDegree: int, requests: ReadRequest<'T> list) : Result<Read<'T> list, string> =
        let staged = List.map stage requests

        let ready =
            staged
            |> List.takeWhile Result.isOk
            |> List.choose (function
                | Ok staged -> Some staged
                | Error _ -> None)

        let refused =
            staged
            |> List.tryPick (function
                | Error reason -> Some reason
                | Ok _ -> None)

        let rec serve
            (served: Read<'T> list)
            (pending: Staged<'T> list)
            (answers: Result<Fuaran.Core.JVal, string> list)
            =
            match pending, answers with
            | next :: pending, answer :: answers ->
                match next.Serve answer with
                | Ok read -> serve (read :: served) pending answers
                | Error reason -> Error reason
            | _ ->
                match refused with
                | Some reason -> Error reason
                | None -> Ok(List.rev served)

        serve [] ready (readMany maxDegree [ for staged in ready -> staged.Subject, staged.Perform ])

    /// `Read` after `refresh` (Phase 2579, D86): journaled once, under
    /// `ReadRefreshed`, and served on a resume without refreshing. A refresh
    /// that fails is the read's failure — `Read.Unavailable` with the
    /// refresh's reason, journaled as the read's answer — and the read is not
    /// attempted.
    member _.Refreshing
        (codec: ReadCodec<'T>, subject: string, refresh: Refresh, read: unit -> Result<string, string>)
        : Result<Read<'T>, string> =
        match refreshing with
        | None -> Error RefreshingReader.Unbound
        | Some refreshing ->
            // The refreshing reader performs the refresh, then the read; a
            // typed read answers a failure as its unavailability rather than
            // a halt, so the refresh's failure is carried into the read.
            let failed = ref None

            let carried =
                { refresh with
                    Perform =
                        fun () ->
                            failed.Value <-
                                match refresh.Perform() with
                                | Ok() -> None
                                | Error reason -> Some reason

                            Ok() }

            let staged =
                contentStage codec subject (fun () ->
                    match failed.Value with
                    | Some reason -> Error reason
                    | None -> read ())

            staged.Serve(refreshing subject carried staged.Perform)

    /// The run's unavailable reads so far, distinct, in the order first read.
    member _.Degraded: ReadUnavailable list = List.ofSeq degraded

    /// The refusal a plan returns for the run's unavailable reads
    /// (`unavailable:read-unavailable: <subject> (<cause>); …`), or `None` when every
    /// read so far answered.
    member _.Refusal() : string option =
        ReadUnavailable.refusal (List.ofSeq degraded)

    /// How many decodes the codecs actually ran this run — the memo's evidence.
    member _.Decodes: int = decodes

    /// How many content hashes the memo computed this run (fuaran#2461): none
    /// until a slot's content moves. Internal — the evidence the tests read.
    member internal _.ContentHashes: int = contentHashes

// ============================================================================
//  A DERIVED VIEW is computed once per input value and journaled AS DERIVED
//  (Phase 2220, D47).
//
//  A read is the world's answer; a derived view is not a read. It is a PURE
//  projection over a value the run already holds — an index over a tree the
//  plan read, a component map over a relation — which several later steps of
//  the same program consult. Without it each step re-derives the projection,
//  or the host caches it outside the program, where neither the journal nor a
//  replay can see it.
//
//  `Derivations` is the run's ledger of them, beside `Reads`: a view is keyed
//  by its NAME and the CONTENT key of its input, computed at most once per run,
//  and each computation is journaled at its ordinal under `Derive` — the view
//  and the input's key, never the value, because the value is a pure function
//  of an input the journal already holds (the read that produced it), so a
//  resume recomputes it from the SERVED input exactly as `Reads` re-decodes the
//  served content (D41). A derived view over an unavailable read is
//  unavailable for the same reason, naming the same read, and is never
//  computed.
// ============================================================================

/// One derivation a run made: the view's NAME and the CONTENT key of the input
/// it was derived from — both log-safe, neither the value.
type Derivation = { View: string; Input: string }

module Derivation =

    /// The member a recorded derivation's view is journaled under.
    [<Literal>]
    let ViewMember = "view"

    /// The member a recorded derivation's input key is journaled under.
    [<Literal>]
    let InputMember = "input"

    /// The tier's refusal of a served record that is not a derivation.
    [<Literal>]
    let Malformed = "the journal's recorded derivation is not a derivation"

    /// The derivation's journal SUBJECT: `<view>@<input key>`, so a resume that
    /// would derive another view, or the same view over another input, at a
    /// derivation's ordinal is the divergence the durable tier refuses.
    let subject (derivation: Derivation) : string =
        derivation.View + "@" + derivation.Input

    /// The record of a derivation.
    let encode (derivation: Derivation) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ ViewMember, Fuaran.Core.JStr derivation.View
              InputMember, Fuaran.Core.JStr derivation.Input ]

    /// The derivation a record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<Derivation, string> =
        match recorded with
        | Fuaran.Core.JObj [ v, Fuaran.Core.JStr view; i, Fuaran.Core.JStr input ] when
            v = ViewMember && i = InputMember
            ->
            Ok { View = view; Input = input }
        | _ -> Error Malformed

/// How a run RECORDS a derivation (Phase 2220, D47): handed the derivation, it
/// answers the derivation the run's trace carries. Outside a durable run that
/// is the derivation itself (`DerivationRecorder.live`); `Durable.runDeriving`
/// hands the witness one that journals it at its ordinal under `Derive` and
/// serves the record on resume — the shape `EntryReader` and
/// `FindingRecorder` have, for the same reason.
type DerivationRecorder = Derivation -> Result<Derivation, string>

module DerivationRecorder =

    /// The recorder outside a durable run: the derivation, as made.
    let live: DerivationRecorder = Ok

    /// The capability a derivation is journaled under — never `ReadEntry`: a
    /// derivation reads nothing, and the journal says so.
    [<Literal>]
    let Capability = "Derive"

/// The step that GIVES BACK what a compensated act took (Phase 2852, D87),
/// addressed as the journal files it: its capability and its subject — a host
/// A pure view of an input value (Phase 2220, D47): its NAME, the CONTENT key
/// of an input — equal inputs must have equal keys, and two inputs that differ
/// must not share one, so a key is a content address, never a reference or a
/// metadata stamp — and the derivation itself, a pure function of the input.
type DerivedView<'T, 'V> =
    { Name: string
      Key: 'T -> string
      Derive: 'T -> 'V }

module DerivedView =

    /// A view keyed by a SHA-256 over the input's canonical form — the content
    /// address `Durable.opSubject` and a finding's subject use. `canonical`
    /// must render equal inputs to equal text.
    let ofContent (name: string) (canonical: 'T -> string) (derive: 'T -> 'V) : DerivedView<'T, 'V> =
        { Name = name
          Key = fun input -> ProgramWire.ContentAddressPrefix + Fuaran.Core.Hash.sha256Hex (canonical input)
          Derive = derive }

/// **The derived views of ONE run** (Phase 2220, D47), over the run's
/// `DerivationRecorder` — built per run beside the run's `Reads`, inside the
/// `witnessOf` a host hands `Durable.runDeriving` (or over
/// `DerivationRecorder.live` outside a durable run):
///
///   * `Of(view, input)` answers the view of `input`, computing it only the
///     first time the run asks for that view over an input with that content
///     key; that first computation is recorded through the recorder (journaled
///     under `Derive`) before it runs. An `Error` is the TIER's — the
///     derivation diverged on a resume, or one view name was asked at two
///     value types — and the plan halts on it.
///   * `OfRead(view, read)` is the same over a TYPED read (D41): an
///     unavailable read derives nothing and answers `Read.Unavailable` with the
///     read's own reason, so the commit step's refusal still names the read
///     that could not answer.
///   * The input's key is computed once per input VALUE the run hands it: the
///     run remembers, by reference, the key of an input object it has keyed,
///     so a step that consults the view of a tree it already keyed computes no
///     second content address. The reference is a cache of the key, never the
///     key itself — the journal and the memo only ever see the content key.
///   * `Derived` lists the run's derivations in the order first made, and
///     `Computations` counts what the views actually computed.
///
/// Mutable for the reason `Reads` is; deterministic under replay for the same
/// reason: the same served inputs, consulted in the same order, rebuild the
/// same ledger.
[<Sealed>]
type Derivations(recorder: DerivationRecorder) =
    let memo = System.Collections.Generic.Dictionary<string, obj>()

    let keys =
        System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<obj, string>>()

    let derived = ResizeArray<Derivation>()
    let mutable computations = 0

    let keyOf (view: DerivedView<'T, 'V>) (input: 'T) : string =
        let boxed = box input

        if isNull boxed || typeof<'T>.IsValueType then
            view.Key input
        else
            let known =
                match keys.TryGetValue view.Name with
                | true, known -> known
                | _ ->
                    let fresh =
                        System.Collections.Generic.Dictionary<obj, string>(HashIdentity.Reference)

                    keys[view.Name] <- fresh
                    fresh

            match known.TryGetValue boxed with
            | true, key -> key
            | _ ->
                let key = view.Key input
                known[boxed] <- key
                key

    /// The run's derived views over `recorder`.
    static member Over(recorder: DerivationRecorder) : Derivations = Derivations recorder

    /// The view of `input`, computed at most once per run per input content.
    member _.Of(view: DerivedView<'T, 'V>, input: 'T) : Result<'V, string> =
        let derivation =
            { View = view.Name
              Input = keyOf view input }

        let slot = Derivation.subject derivation

        match memo.TryGetValue slot with
        | true, (:? 'V as known) -> Ok known
        | true, _ -> Error("derived view " + view.Name + " was asked at two value types")
        | _ ->
            recorder derivation
            |> Result.bind (fun recorded ->
                if recorded <> derivation then
                    Error(Derivation.Malformed + ": " + Derivation.subject recorded)
                else
                    computations <- computations + 1
                    let value = view.Derive input
                    memo[slot] <- box value
                    derived.Add derivation
                    Ok value)

    /// The view of a TYPED read: unavailable, naming the read, when the read
    /// was; otherwise `Of` over the value read.
    member this.OfRead(view: DerivedView<'T, 'V>, read: Read<'T>) : Result<Read<'V>, string> =
        match read with
        | Read.Unavailable why -> Ok(Read.Unavailable why)
        | Read.Available value -> this.Of(view, value) |> Result.map Read.Available

    /// The run's derivations so far, in the order first made.
    member _.Derived: Derivation list = List.ofSeq derived

    /// How many derivations the views actually computed this run — the memo's
    /// evidence.
    member _.Computations: int = computations

/// A step re-invoked despite the journal being unable to say whether it already
/// ran.
///
/// The host may be configured to accept that — and where it is, it MUST record
/// that it did. This record is that obligation as a value, so the recording is
/// something a caller RECEIVES rather than something it is trusted to remember:
/// an override that produced no record would be indistinguishable afterwards
/// from a step that had been safe all along. The same shape, for the same
/// reason, as the resume-replay override record beside it.
type DurableOverrideRecord =
    { Step: int
      Capability: string
      Idempotency: IdempotencyFacet }


/// A STANDING CONDITION on a journaled plan-phase answer (Phase 2793, D70): a
/// named check, answered by the host from the present world, of whether the
/// answer the journal holds still stands. Asked on a resume that would serve
/// that answer, never on a first run and never on a completed one; a host
/// that cannot tell answers `false`, and the answer is re-made.
type StandingCondition =
    {
        /// The check's name — journaled with what it answered, so a reader of
        /// the journal sees which check re-made the plan.
        Name: string
        /// Handed the answer the journal holds; `true` where it still stands.
        Stands: Fuaran.Core.JVal -> bool
    }

/// What one invocation DID to the world, counted off its journal alone
/// (Phase 2579, D86): reads, the refreshes among them, and effects, apart —
/// so a run that read six times and refreshed once reads "6 reads, 1 refresh,
/// 0 effects", never "7 reads" or "1 effect". Each count is of PERFORMANCES,
/// the `Attempted` records a step leaves each time it is performed: a step a
/// resume is served counts nothing again, and one performed again (retried,
/// re-made, re-invoked) counts each time, because each time it reached the
/// world. Program's own records — a finding, a derivation, a limit decision,
/// a compensation's declaration (D87), the invocation marker — are none of
/// the three.
type RunTally =
    {
        /// Plan-phase reads of the world: entry reads, refreshing reads, a
        /// stored collection's extent, the host clock.
        Reads: int
        /// The reads among `Reads` that refreshed what they read first.
        Refreshes: int
        /// Steps that act outside the run: host calls, performed op stages,
        /// staged queries (the host could not declare them a pure read),
        /// plan-phase acts and performed compensations (D87).
        Effects: int
    }


/// Indexed O(E) durable replay engine (Phase 3042, D96).
///
/// Builds a single O(E) `Journal.JournalIndex` over `Journal.current recorded`
/// at invocation entry and precomputes the highest pinning step ordinal so
/// every step's divergence check, journal lookup, standing-condition pinning
/// check and fell-check voiding run in O(1) per step (O(E) total across a run).
module internal DurableReplay =

    [<Literal>]
    let ClockCapability = "ReadClock"

    [<Literal>]
    let LimitCapability = "Limit"

    [<Literal>]
    let DeclareCompensationCapability = "Compensates"

    /// A capability whose recorded step changes nothing outside the run and
    /// therefore never pins an earlier standing condition (D70, D86, D87).
    let private changesNothingOutside (capability: string) : bool =
        capability = EntryReader.Capability
        || capability = RefreshingReader.Capability
        || capability = ExtentReader.Capability
        || capability = FindingRecorder.Capability
        || capability = DerivationRecorder.Capability
        || capability = ClockCapability
        || capability = LimitCapability
        || capability = DeclareCompensationCapability

    /// The standing condition declared on a step, by its capability and subject
    /// (Phase 2793, D70) — only a read's or an act's can carry one. A
    /// refreshing read stands on its read's condition (Phase 2579, D86), asked
    /// of the answer its record carries beside the refresh.
    let standingOf
        (standing: Map<string * string, StandingCondition>)
        (capability: string)
        (subject: string option)
        : StandingCondition option =
        subject
        |> Option.bind (fun subject ->
            if capability = RefreshingReader.Capability then
                Map.tryFind (EntryReader.Capability, subject) standing
                |> Option.map (fun condition ->
                    { condition with
                        Stands =
                            fun recorded ->
                                match RefreshRecord.decode recorded with
                                | Ok(_, answer) -> condition.Stands answer
                                | Error _ -> false })
            else
                Map.tryFind (capability, subject) standing)

    let private computeMaxPinningStep
        (standing: Map<string * string, StandingCondition>)
        (index: Journal.JournalIndex)
        : int =
        let mutable maxPin = System.Int32.MinValue

        for kv in index.Steps do
            let step = kv.Key

            if not (index.IsVoided step) && step > maxPin then
                let record = kv.Value

                let pins =
                    match record.State with
                    | JournaledStep.Unrun
                    | JournaledStep.Refusal(_, None)
                    | JournaledStep.Retryable(_, None) -> false
                    | _ ->
                        not (changesNothingOutside record.Capability)
                        && (standingOf standing record.Capability record.Subject).IsNone

                if pins then
                    maxPin <- step

        maxPin

    /// Where the replay wrapper takes a step, decided off the journal index
    /// alone (Phase 3072, D100): the wrapper acts on it, and a batch read asks
    /// it ahead of the steps it is about to reach.
    [<RequireQualifiedAccess>]
    type private StepRoute =
        | Diverged
        | Served of value: Fuaran.Core.JVal
        | Replayed of reason: string * partial: Fuaran.Core.JVal option
        | Attempt of beforeInvoking: (unit -> unit)
        | Undecided

    /// Where an awaited answer belongs (Phase 3089, D101): the step, the part
    /// of it that awaited — `0` its standing check, `1` its performance — and
    /// the how-many-th await of that part, so a refresh's two awaits, or a
    /// check and then a re-performance, are kept apart.
    type AwaitKey = (struct (int * int * int))

    /// Work the async runner must await before a pass of the run can go on
    /// (Phase 3089, D101), raised where the pass reaches an awaited seam whose
    /// answer it does not hold. Only the async runner catches it: it appends
    /// what the pass recorded, awaits the work — up to `Degree` items at once —
    /// and replays the pass with the answers held.
    [<Sealed>]
    type DurableSuspension(work: (AwaitKey * Async<obj>) list, degree: int) =
        inherit
            System.Exception(
                "durable-suspended: an awaited seam was reached inside a pass of the async durable runner, which performs it and replays the pass"
            )

        member _.Work = work
        member _.Degree = degree

    /// Per-invocation replay session holding the O(E) journal index, cursor and
    /// outcome collectors.
    ///
    /// `stepwise` is the async runner's session (Phase 3089, D101): one session
    /// across every pass of a run, which remembers each step it DECIDED and
    /// answers it again, unchanged and recording nothing, when a later pass
    /// reaches it; a step whose performer suspended is finished, not
    /// re-attempted, when the pass that holds its answer reaches it. The
    /// synchronous runner's session is not stepwise and remembers nothing.
    [<Sealed>]
    type ReplaySession
        (
            journal: EffectJournal,
            invocation: string,
            reinvokeIndeterminate: bool,
            retryableClassifier: StepRefusal -> bool,
            standing: Map<string * string, StandingCondition>,
            stepwise: bool
        ) =
        let recorded = journal.Read invocation
        let index = Journal.JournalIndex recorded
        let complete = index.IsComplete
        let compensating = Journal.compensating recorded

        let mutable maxPinningStep =
            if Map.isEmpty standing || complete || compensating then
                System.Int32.MinValue
            else
                computeMaxPinningStep standing index

        let mutable cursor = 0
        let mutable exiting = false

        let mutable declaring =
            recorded
            |> List.exists (fun entry -> entry.Capability = DeclareCompensationCapability)

        let replayed = ResizeArray<int>()
        let invoked = ResizeArray<int>()
        let indeterminate = ResizeArray<int>()
        let overrides = ResizeArray<DurableOverrideRecord>()
        let retried = ResizeArray<int>()
        let retryable = ResizeArray<int>()
        let remade = ResizeArray<int>()
        let compensated = ResizeArray<int>()
        let uncompensated = ResizeArray<string>()
        let exitSteps = ResizeArray<int>()

        // The records a batch read writes (Phase 3072, D100) are held here and
        // appended together when the batch ends; outside a batch there is none.
        let mutable held: ResizeArray<JournalEntry> option = None

        let write (entry: JournalEntry) =
            match held with
            | Some batch -> batch.Add entry
            | None -> journal.Append entry

        let append (step: int) (capability: string) (subject: string option) (phase: JournalPhase) =
            write
                { Invocation = invocation
                  Step = step
                  Capability = capability
                  Subject = subject
                  Phase = phase }

        // The stepwise session's memory across passes (Phase 3089, D101): what
        // each step decided, the steps whose `Attempted` record this run wrote
        // and whose performer suspended, and the answers the async runner
        // awaited, by where they belong.
        let decided =
            System.Collections.Generic.Dictionary<
                int,
                struct (string * string option * Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option>)
             >()

        let pending = System.Collections.Generic.HashSet<int>()

        let answers =
            System.Collections.Generic.Dictionary<
                AwaitKey,
                Choice<obj, System.Runtime.ExceptionServices.ExceptionDispatchInfo>
             >()

        let mutable within: struct (int * int) voption = ValueNone
        let mutable awaited = 0
        let mutable suspended = false

        // Run `body` as part `part` of `step`, where an await inside it is
        // keyed; the synchronous session keys nothing.
        let inside (step: int) (part: int) (body: unit -> 'T) : 'T =
            if stepwise then
                let outer, count = within, awaited
                within <- ValueSome(struct (step, part))
                awaited <- 0

                try
                    body ()
                finally
                    within <- outer
                    awaited <- count
            else
                body ()

        // A step's performance once its `Attempted` record is written: the
        // performer, then the record of what it answered. A performer that
        // suspends leaves the step PENDING, to be finished here by the pass
        // that holds its answer, never attempted again.
        let perform
            (step: int)
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option> =
            let result =
                try
                    inside step 1 (fun () -> performer args)
                with :? DurableSuspension ->
                    pending.Add step |> ignore
                    reraise ()

            pending.Remove step |> ignore
            invoked.Add step

            let retrySafe (reason: string) (partial: Fuaran.Core.JVal option) =
                (partial.IsNone || declared = IdempotencyFacet.Idempotent)
                && retryableClassifier
                    { Capability = capability
                      Subject = subject
                      Reason = reason }

            append
                step
                capability
                subject
                (match result with
                 | Ok value -> JournalPhase.Completed value
                 | Error(reason, partial) when retrySafe reason partial ->
                     retryable.Add step
                     JournalPhase.RefusedRetryable(reason, partial)
                 | Error(reason, partial) -> JournalPhase.Refused(reason, partial))

            result

        let invoke
            (step: int)
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option> =
            append step capability subject JournalPhase.Attempted
            perform step capability subject declared performer args

        let pinned (step: int) : bool = maxPinningStep > step

        // Where the wrapper takes `step`, decided off the prebuilt index alone:
        // no record written, no performer reached, nothing counted until an
        // `Attempt`'s bookkeeping is run.
        let route (step: int) (capability: string) (subject: string option) (declared: IdempotencyFacet) : StepRoute =
            let diverged =
                match index.CapabilityOf step, index.SubjectOf step with
                | Some prev, Some prevSubj -> prev <> capability || prevSubj <> subject
                | _ -> false

            if diverged then
                StepRoute.Diverged
            else
                match index.StepOf step with
                | JournaledStep.Value value -> StepRoute.Served value
                | JournaledStep.Refusal(reason, partial) -> StepRoute.Replayed(reason, partial)
                | JournaledStep.Retryable(reason, partial) when complete -> StepRoute.Replayed(reason, partial)
                | JournaledStep.Retryable _ -> StepRoute.Attempt(fun () -> retried.Add step)
                | JournaledStep.Unrun when complete && not (compensating && not exiting) -> StepRoute.Diverged
                | JournaledStep.Unrun -> StepRoute.Attempt ignore
                | JournaledStep.Indeterminate _ when not complete && declared = IdempotencyFacet.Idempotent ->
                    StepRoute.Attempt ignore
                | JournaledStep.Indeterminate _ when not complete && reinvokeIndeterminate ->
                    StepRoute.Attempt(fun () ->
                        overrides.Add
                            { Step = step
                              Capability = capability
                              Idempotency = declared })
                | JournaledStep.Indeterminate _ -> StepRoute.Undecided

        // Where the wrapper takes `step`, and what it answers: the decision
        // every step of a pass is put to once.
        let decide
            (step: int)
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (refusal: unit -> string option)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option> =
            let attempt (beforeInvoking: unit -> unit) =
                match refusal () with
                | Some reason -> Error(reason, None)
                | None when compensating && not exiting -> Error(DurableCode.RunCompensated, None)
                | None ->
                    beforeInvoking ()
                    invoke step capability subject declared performer args

            let divergence () =
                let previous = index.CapabilityOf step

                let recordedSubject () =
                    index.SubjectOf step |> Option.flatten |> Option.defaultValue ""

                let readsAtEntry (cap: string) =
                    cap = EntryReader.Capability || cap = RefreshingReader.Capability

                let code =
                    if capability = PlanActor.Capability then
                        DurableCode.planActDiverged (subject |> Option.defaultValue "")
                    elif previous = Some PlanActor.Capability then
                        DurableCode.planActDiverged (recordedSubject ())
                    elif readsAtEntry capability then
                        DurableCode.entryReadDiverged (subject |> Option.defaultValue "")
                    elif previous |> Option.exists readsAtEntry then
                        DurableCode.entryReadDiverged (recordedSubject ())
                    else
                        DurableCode.ReplayDivergence

                Error(code, None)

            match route step capability subject declared with
            | StepRoute.Diverged -> divergence ()
            | StepRoute.Served value ->
                let stands =
                    match standingOf standing capability subject with
                    | Some condition when not complete && not compensating && not (pinned step) ->
                        let stands = inside step 0 (fun () -> condition.Stands value)

                        write
                            { Invocation = invocation
                              Step = step
                              Capability = capability
                              Subject = subject
                              Phase = JournalPhase.Checked(condition.Name, stands) }

                        if not stands then
                            index.RecordFellCheck(step, capability, subject)

                            if maxPinningStep >= index.VoidCutoff then
                                maxPinningStep <- computeMaxPinningStep standing index

                        stands
                    | _ -> true

                if stands then
                    replayed.Add step
                    Ok value
                else
                    attempt (fun () -> remade.Add step)
            | StepRoute.Replayed(reason, partial) ->
                replayed.Add step
                Error(reason, partial)
            | StepRoute.Attempt beforeInvoking -> attempt beforeInvoking
            | StepRoute.Undecided ->
                indeterminate.Add step
                Error(DurableCode.IndeterminateStep, None)

        member _.Cursor
            with get () = cursor
            and set value = cursor <- value

        member _.Complete = complete
        member _.Compensating = compensating

        member _.Declaring
            with get () = declaring
            and set value = declaring <- value

        member _.Exiting
            with get () = exiting
            and set value = exiting <- value

        member _.Replayed = replayed
        member _.Invoked = invoked
        member _.Indeterminate = indeterminate
        member _.Overrides = overrides
        member _.Retried = retried
        member _.Retryable = retryable
        member _.Remade = remade
        member _.Compensated = compensated
        member _.Uncompensated = uncompensated
        member _.ExitSteps = exitSteps

        member _.Append(step: int, capability: string, subject: string option, phase: JournalPhase) =
            append step capability subject phase

        /// ONE wrapper for every performer the perform phase reaches — O(1) per
        /// step against the prebuilt `Journal.JournalIndex`. A stepwise session
        /// (Phase 3089, D101) answers a step a pass already DECIDED as it was
        /// decided, recording nothing, and finishes a PENDING step's performance
        /// without attempting it again; a later pass reaching a decided step
        /// under another capability or subject is a divergence.
        member _.WrapAtWith
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (refusal: unit -> string option)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string * Fuaran.Core.JVal option> =
            let step = cursor
            cursor <- step + 1

            if not stepwise then
                decide step capability subject declared refusal performer args
            else
                match decided.TryGetValue step with
                | true, struct (held, heldSubject, answer) ->
                    if held = capability && heldSubject = subject then
                        answer
                    else
                        Error(DurableCode.ReplayDivergence, None)
                | false, _ ->
                    let answer =
                        if pending.Contains step then
                            perform step capability subject declared performer args
                        else
                            decide step capability subject declared refusal performer args

                    decided[step] <- struct (capability, subject, answer)
                    answer

        /// Which of the next steps, one per name in `subjects` in the order the
        /// run will reach them, the wrapper would PERFORM under `capability`
        /// rather than serve, refuse or hold (Phase 3072, D100) — answered off
        /// the index alone: nothing written, nothing counted, the cursor
        /// unmoved. A served step whose standing condition falls when it is
        /// asked, and any step after it, is performed although this answered
        /// false; the wrapper decides each step when it is reached either way.
        member _.PerformsAhead (capability: string) (declared: IdempotencyFacet) (subjects: string list) : bool list =
            subjects
            |> List.mapi (fun offset subject ->
                match route (cursor + offset) capability (Some subject) declared with
                | StepRoute.Attempt _ -> not (compensating && not exiting)
                | _ -> false)

        /// Run `body` with every record the session writes held, and append them
        /// together, in the order written, through `EffectJournal.AppendBatch`
        /// (Phase 3070, D97) when `body` ends, however it ends (Phase 3072,
        /// D100). Only reads run under it: a read repeats freely, so a process
        /// that dies before the append leaves the steps unrun and a resume reads
        /// them again, exactly as it reads again a read whose `Attempted` record
        /// it finds alone.
        member _.Batched(body: unit -> 'T) : 'T =
            match held with
            | Some _ -> body ()
            | None ->
                let batch = ResizeArray<JournalEntry>()
                held <- Some batch

                try
                    body ()
                finally
                    held <- None

                    if batch.Count > 0 then
                        journal.AppendBatch(List.ofSeq batch)

        /// The answer an awaited seam gave, reached inside a step (Phase 3089,
        /// D101): where the async runner holds it, it is answered — a value, or
        /// the exception the work threw, thrown here as the synchronous seam
        /// would have thrown it — and where it does not, the pass SUSPENDS with
        /// the work. Reached outside a step there is no ordinal to key it by:
        /// the seam was handed to something the run does not journal.
        member _.Await(work: unit -> Async<'T>) : 'T =
            match within with
            | ValueNone ->
                invalidOp
                    "an awaited seam was reached outside a journaled step: hand it to the run's registry, op performance, recorders, standing conditions or compensators"
            | ValueSome(struct (step, part)) ->
                let key: AwaitKey = struct (step, part, awaited)
                awaited <- awaited + 1

                match answers.TryGetValue key with
                | true, Choice1Of2 answer -> unbox<'T> answer
                | true, Choice2Of2 thrown ->
                    thrown.Throw()
                    Unchecked.defaultof<'T>
                | false, _ ->
                    suspended <- true

                    raise (
                        DurableSuspension(
                            [ key,
                              async {
                                  let! answer = work ()
                                  return box answer
                              } ],
                            1
                        )
                    )

        /// The batch fetch of this session (Phase 3089, D101): `fetch` where it
        /// is not stepwise. Stepwise, each read the batch would perform and no
        /// pass has decided is run here once at the step it will take, so a
        /// read that awaits names its work, and the work of every such read
        /// is awaited together, up to the batch's degree at once, in ONE
        /// suspension; the pass that holds the answers runs the reads again and
        /// each answers here, ahead of its turn, as under `fetch`.
        member _.Fetch: int -> (unit -> Result<Fuaran.Core.JVal, string>) array -> bool array -> Fetched option array =
            if not stepwise then
                EntryBatchReader.fetch
            else
                fun maxDegree reads live ->
                    let fetched: Fetched option array = Array.zeroCreate reads.Length
                    let work = ResizeArray<AwaitKey * Async<obj>>()

                    for i in 0 .. reads.Length - 1 do
                        let step = cursor + i

                        if live[i] && not (decided.ContainsKey step) then
                            try
                                fetched[i] <- Some(Fetched.Answered(inside step 1 reads[i]))
                            with
                            | :? DurableSuspension as suspension -> work.AddRange suspension.Work
                            | error ->
                                fetched[i] <-
                                    Some(
                                        Fetched.Threw(
                                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture error
                                        )
                                    )

                    if work.Count > 0 then
                        suspended <- true
                        raise (DurableSuspension(List.ofSeq work, maxDegree))

                    fetched

        /// Begin a pass of a stepwise run: the cursor at the first step, and
        /// the exit's own bookkeeping, which every exit recomputes, emptied.
        member _.BeginPass() =
            cursor <- 0
            exiting <- false
            compensated.Clear()
            uncompensated.Clear()
            exitSteps.Clear()

        /// Whether the pass raised a suspension the async runner has not taken:
        /// after a pass ended any other way, one the plan caught and dropped.
        member _.Suspended = suspended

        /// Take the pass's suspension, holding what its work answered.
        member _.Resume
            (answered: (AwaitKey * Choice<obj, System.Runtime.ExceptionServices.ExceptionDispatchInfo>) list)
            =
            suspended <- false

            for key, answer in answered do
                answers[key] <- answer

        member this.WrapAt
            (capability: string)
            (subject: string option)
            (declared: IdempotencyFacet)
            (refusal: unit -> string option)
            (performer: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string>)
            (args: Fuaran.Core.JVal)
            : Result<Fuaran.Core.JVal, string> =
            this.WrapAtWith
                capability
                subject
                declared
                refusal
                (fun args -> performer args |> Result.mapError (fun reason -> reason, None))
                args
            |> Result.mapError fst

    /// The completed records one capability left in an invocation's journal,
    /// in ordinal order, each through `decode` — O(E) via `Journal.JournalIndex`.
    let completedRecords
        (capability: string)
        (decode: Fuaran.Core.JVal -> Result<'T, string>)
        (journal: EffectJournal)
        (invocation: string)
        : Result<'T list, string> =
        let index = Journal.JournalIndex(journal.Read invocation)

        index.SortedSteps()
        |> Array.fold
            (fun acc step ->
                acc
                |> Result.bind (fun made ->
                    let record = index.Steps[step]

                    if record.Capability = capability then
                        match record.State with
                        | JournaledStep.Value value -> decode value |> Result.map (fun r -> r :: made)
                        | _ -> Ok made
                    else
                        Ok made))
            (Ok [])
        |> Result.map List.rev
