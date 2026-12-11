namespace Fuaran.Program.Server

// ============================================================================
//  The journal STORE — where a run's journal lives (Phase 2589, D61).
//
//  `EffectJournal` above is the port the interpreter writes through, and until
//  this section every journal Program offered died with its process: `none`
//  remembers nothing and `inMemory` remembers until exit. The durable tier's
//  promise — a run killed after an effect resumes and does not perform it
//  again — needs the record to outlive the process, so a host that wanted the
//  promise had to write a store of its own beside Program. The store is the
//  tier's to offer: the property is the same for every program, and the one
//  host-specific part is WHERE the record lives, which is the store's argument.
//
//  ── The port, by run ────────────────────────────────────────────────────────
//  A store is a journal keyed by RUN — the invocation id the interpreter already
//  files every entry under — plus the one act a journal never performs, closing
//  a run. Opening a run's journal is reading it by id (nothing recorded reads as
//  the empty list, so a fresh run and a resumed one take one path); appending
//  and reading are the journal's own two functions, so the interpreter takes
//  the store's journal through `DurableServices.withStore` and nothing it does
//  changes.
//
//  ── Closing is the host's act, and only a completed run closes ──────────────
//  A run's journal is retired once its run has COMPLETED — the interpreter's
//  invocation marker (`Journal.InvocationStep`) is recorded — and never before:
//  until then it is exactly what a resume reads. The interpreter does not close
//  a run itself. A completed invocation is REPLAYED rather than short-circuited,
//  so a host that dies between the run returning and its outcome being
//  delivered re-runs it against the record and performs nothing; and the
//  trace readers (`Durable.findings`, `Durable.derivations`) read the journal
//  after the run. Retiring is therefore the host's act, taken once the outcome
//  is in hand, and a close of a run with no completion is REFUSED rather than
//  performed. Closing a run that holds no record is not a refusal: it has
//  nothing to retire, so a second close is answered as the first was.
//
//  ── The file store ──────────────────────────────────────────────────────────
//  One append-only file per run, under a directory the host names; one entry
//  per line, in `Journal.render`'s canonical form. The file is named by the
//  SHA-256 of the run id, so any id names a file every file system accepts, and
//  each line still carries its invocation, so a read takes only its own run's
//  entries. An append reaches the disk before it returns — the `Attempted`
//  record the interpreter writes ahead of an effect is worth nothing if a kill
//  can leave it in a buffer.
//
//  A kill can still land INSIDE an append, leaving a final line with no newline.
//  That line was never acknowledged — the append that wrote it did not return —
//  so a read ignores it and the next append cuts it off before writing. Any
//  OTHER line that does not decode is a damaged store, and a read RAISES rather
//  than skipping it: a journal read past a lost record would re-run the effect
//  the record was there to stop.
//
//  ── One live process holds a run (Phase 2797, D72) ──────────────────────────
//  A run's records are written by one live process at a time, and the file
//  store enforces it rather than assuming it. The first read or append of a run
//  in a process takes an EXCLUSIVE HOLD on the run: a lock file beside its
//  journal (the same name, `.lock`), opened with no sharing and kept until the
//  hold is given up. Every file store in the process over that directory shares
//  the hold, and serialises its reads and appends of the run on it. A read
//  takes the hold as an append does, because a read is how a resume begins: a
//  process that read a run another process then wrote to would append on a
//  record it never saw.
//
//  A second live process asking for a held run, by a read, an append or a
//  close, is REFUSED before it reads or writes anything: `Read` and `Append`
//  raise `JournalStoreRefusedException` naming the run and the refusal
//  (`JournalStore.RunHeld`), and `Close` answers `Error JournalStore.RunHeld`.
//  A host that only reads sees exactly that while another process holds the
//  run, and holds the run itself once it has read it, until it gives it up or
//  ends. A run that stops resumably stays held by the live process that ran
//  it, which may resume it.
//
//  ── Giving a hold up (Phase 2853, D88) ──────────────────────────────────────
//  The hold is given up in three ways. A `Close` that retires the run (or finds
//  nothing to retire). A `Release`, the process saying it will not go on with
//  an INCOMPLETE run here and now: it records the release in the run's journal
//  (`Journal.ReleaseStep`, under `Journal.ReleaseCapability`) and gives the
//  hold up, and the run stays incomplete and resumable by the next process
//  that reads it, this one included. And the process's end, a kill included:
//  the operating system releases the lock with the process, so a dead holder
//  blocks nobody. A release of a completed run, or of one with no record,
//  records nothing; a release of a run this process does not hold touches
//  nothing and answers `Ok`. A close this process's hold was not taken for (a
//  released run, say) takes the hold only to answer: refused because the run
//  is incomplete, it gives the hold back.
//
//  A released run is the next READ's. Until this process reads it again, an
//  append to it in this process is refused (`JournalStore.RunReleased`), so a
//  live process cannot write on a record it read before it let the run go
//  while another process may have resumed it since; a read takes the hold
//  afresh and re-enters the run. The record a resume reads holds the release
//  and is read past it: the release is no step, no result and no
//  compensation, so a released run resumes exactly as an unreleased one, and
//  a compensation it declared stays owed, or performed, as it stood.
//
//  ── The lock files leave with the hold ──────────────────────────────────────
//  A lock file exists while a live process holds its run, and the store
//  removes it when it gives the hold up, so a host that has closed or released
//  every run it holds finds only journals under the directory. On Windows it
//  is opened DELETE-ON-CLOSE: the system removes the file the handle opened
//  when the handle closes, a kill included, and never another file of the same
//  name. On Linux the store removes the file its descriptor names at that
//  moment (read from `/proc/self/fd`), and a hold it takes checks the same
//  table that the file it locked is still named: one a giving-up holder
//  removed between this process's open and its lock is opened again, so two
//  processes never hold two files under one name (the reason D72 kept the
//  files). A process killed on Linux leaves its lock file, which the next
//  holder of that run takes and removes. Elsewhere (macOS) the store cannot
//  see whether a file it locked is still named, so there it never removes one,
//  as D72 did. Program offers no listing of a run's files; `fileOf` names the
//  journal, and the lock file's name is the store's own.
//
//  ── A host disposing its directory under a live hold ────────────────────────
//  The store's guarantee is the release: a host that closes or releases every
//  run it holds can then move or remove the directory on every platform, and
//  nothing of the store's is open in it. Disposing UNDER a live hold is the
//  host's act and its outcome is the platform's: on Windows a move of the
//  directory is refused by the system (an `IOException` out of the host's own
//  move, the hold and the run untouched), while removing it is admitted, the
//  lock file being deletable; on Linux both are admitted, and the hold stays on
//  the lock file wherever the move put it. Either way a later `Release` or
//  `Close` of the run is answered, not raised: it gives the hold up and removes
//  the lock file wherever it now is, and records nothing where no journal is
//  left at the directory's path.
//
//  The mechanism is the runtime's exclusive open. On Windows it is the share
//  mode: an open asking for no sharing is refused by the system to every other
//  open of the file, whatever opened it. On Linux and macOS the runtime takes
//  `flock(LOCK_EX | LOCK_NB)` on the open: it binds every process that opens
//  the file through a file store (or through `flock`), which is every writer
//  this store admits; a process that writes the store's files by other means
//  is outside any store's contract on any platform. Windows is measured by this
//  repository's process test on Windows, and Linux by the same test on the
//  repository's Linux CI; macOS runs the Linux mechanism and is NOT measured.
//
//  A file system that cannot give an exclusive hold — one whose locks the
//  runtime cannot take, or a runtime with file locking switched off
//  (`DOTNET_SYSTEM_IO_DISABLEFILELOCKING`), or on Linux a process that cannot
//  read its own descriptor table — makes the store REFUSE TO OPEN the run
//  (`JournalStore.HoldUnavailable`), rather than write on a hold that is not
//  there. The hold proves itself: once taken, a second exclusive open of
//  the same lock file from this process must be refused exactly as another
//  process's would be, and where it is admitted the store gives the hold back
//  and refuses.
//
//  The in-memory store answers the same contract by construction: its records
//  live in one process's memory, so no second process can reach a run, and it
//  never raises the refusal.
// ============================================================================

/// A file store's refusal of a run (Phase 2797, D72): `Refusal` is
/// `JournalStore.RunHeld` — another live process holds the run —,
/// `JournalStore.HoldUnavailable` — the file system or the runtime cannot give
/// an exclusive hold — or `JournalStore.RunReleased` — this process released
/// the run and appends before reading it again (Phase 2853, D88) —, and `Run`
/// the run it refused. Raised by a read or an append before anything is read
/// or written; an `IOException`, since it is an answer about storage.
type JournalStoreRefusedException(refusal: string, run: string, detail: string) =
    inherit System.IO.IOException(refusal + ": run '" + run + "' " + detail)

    /// The refusal's class: `JournalStore.RunHeld`,
    /// `JournalStore.HoldUnavailable` or `JournalStore.RunReleased`.
    member _.Refusal = refusal

    /// The run the store refused.
    member _.Run = run

/// A journal's storage, by run: the journal the durable interpreter appends to
/// and reads, the act that retires a completed run's record, and the act that
/// lets an incomplete one go.
type JournalStore =
    {
        /// The journal a run under this store writes and a resume reads, keyed
        /// by the run id every entry carries. Its `SurvivesRestart` is the
        /// store's own claim.
        Journal: EffectJournal
        /// Retire the record of a COMPLETED run. Refused, naming
        /// `JournalStore.RunIncomplete`, while the run's journal holds no
        /// completion; answered `Ok` for a run with no record.
        Close: string -> Result<unit, string>
        /// Give up this process's hold on a run it will not go on with here
        /// and now (Phase 2853, D88). An incomplete run records the release
        /// (`Journal.ReleaseStep`) and stays resumable by the next process that
        /// reads it, this one included; a completed run, or one with no record,
        /// records nothing. Answered `Ok`, and `Ok` with nothing touched for a
        /// run this process does not hold.
        Release: string -> Result<unit, string>
    }

module JournalStore =

    /// The refusal a close of a run that has not completed raises.
    [<Literal>]
    let RunIncomplete = "journal-store-run-incomplete"

    /// The refusal a file store gives a run another live process holds
    /// (Phase 2797, D72): raised by a read or an append
    /// (`JournalStoreRefusedException`), answered by a close.
    [<Literal>]
    let RunHeld = "journal-store-run-held"

    /// The refusal a file store gives a run it cannot hold exclusively, on a
    /// file system or a runtime that gives no exclusive hold (Phase 2797, D72).
    [<Literal>]
    let HoldUnavailable = "journal-store-hold-unavailable"

    /// The refusal a file store gives an append to a run this process
    /// RELEASED and has not read since (Phase 2853, D88), raised as a
    /// `JournalStoreRefusedException`: the record the append would extend was
    /// read before the release, and another process may have resumed the run
    /// since. A read re-enters the run.
    [<Literal>]
    let RunReleased = "journal-store-run-released"

    /// The decision every store's close takes, over the run's entries: `Ok`
    /// when there is nothing to retire or the run completed, the refusal
    /// otherwise. `retire` is the store's own removal.
    let private closing (entries: JournalEntry list) (retire: unit -> unit) : Result<unit, string> =
        if List.isEmpty entries || Journal.isComplete entries then
            retire ()
            Ok()
        else
            Error RunIncomplete

    /// The decision every store's release takes, over the run's entries
    /// (Phase 2853, D88): an incomplete run with a record records its release
    /// through `append`; a completed run, or one with none, records nothing.
    let private releasing (run: string) (entries: JournalEntry list) (append: JournalEntry -> unit) : unit =
        if not (List.isEmpty entries || Journal.isComplete entries) then
            append
                { Invocation = run
                  Step = Journal.ReleaseStep
                  Capability = Journal.ReleaseCapability
                  Subject = None
                  Phase = JournalPhase.Completed(Fuaran.Core.JStr "released") }

    /// The in-memory store: `Journal.inMemory`'s storage with a close. It does
    /// not survive a restart and does not claim to — it is the store a
    /// single-process fixture or a host with no durable storage binds. One
    /// process writes its runs by construction (Phase 2797, D72): no other
    /// process can reach them, so it never refuses a run as held, and a
    /// release has no hold to give up — it records the release as the file
    /// store does, and nothing else.
    let inMemory () : JournalStore =
        let entries = ResizeArray<JournalEntry>()
        let journal = Journal.over entries

        { Journal = journal
          Close =
            fun run -> closing (journal.Read run) (fun () -> entries.RemoveAll(fun e -> e.Invocation = run) |> ignore)
          Release =
            fun run ->
                releasing run (journal.Read run) journal.Append
                Ok() }

    /// A run's files under `directory`, by the SHA-256 of its id and an extension.
    let private named (extension: string) (directory: string) (run: string) : string =
        let digest =
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes run)

        System.IO.Path.Combine(directory, System.Convert.ToHexString(digest).ToLowerInvariant() + extension)

    /// The file a run's journal lives in under `directory`.
    let fileOf (directory: string) (run: string) : string = named ".journal" directory run

    /// The lock file whose exclusive open is the hold on a run (Phase 2797,
    /// D72), as a full path: the key the process's holds are kept under.
    let private lockOf (directory: string) (run: string) : string =
        System.IO.Path.GetFullPath(named ".lock" directory run)

    /// Paths compared as the file system compares them: ordinally on Linux,
    /// ignoring case elsewhere.
    let private paths: System.StringComparer =
        if System.OperatingSystem.IsLinux() then
            System.StringComparer.Ordinal
        else
            System.StringComparer.OrdinalIgnoreCase

    /// Upper bound on runs simultaneously held open by this process (Phase
    /// 3039, D95). Exceeding it fails closed with `HoldUnavailable` rather than
    /// leaking file handles or silently dropping an active hold.
    [<Literal>]
    let MaxHeldRuns = 4096

    /// Upper bound on released-run tombstones retained by this process (Phase
    /// 3039, D95). When full, retired runs whose journal file no longer exists
    /// are pruned first and the oldest tombstone is evicted thereafter.
    [<Literal>]
    let MaxReleasedRuns = 4096

    /// The runs THIS PROCESS holds (Phase 2797, D72), by the full path of the
    /// lock file: the open handle that is the hold, shared by every file store
    /// in the process. Locked for its own reads and writes, and `released`'s.
    let private held =
        System.Collections.Generic.Dictionary<string, System.IO.FileStream>(paths)

    /// The runs this process RELEASED and has not read since (Phase 2853,
    /// D88), by the same key: an append to one is refused until a read
    /// re-enters it. Bounded by `MaxReleasedRuns` via `releasedOrder`.
    let private released = System.Collections.Generic.HashSet<string>(paths)

    /// Insertion order for `released` so eviction stays bounded in O(1)
    /// amortised time. Guarded by `lock held`.
    let private releasedOrder = System.Collections.Generic.Queue<string>()

    let private journalForLock (lockPath: string) : string =
        if lockPath.EndsWith(".lock", System.StringComparison.OrdinalIgnoreCase) then
            lockPath.Substring(0, lockPath.Length - 5) + ".journal"
        else
            lockPath + ".journal"

    /// Record `path` in `released` while keeping both `released` and
    /// `releasedOrder` within `maxReleased`. Must be called under `lock held`.
    let private rememberReleased (maxReleased: int) (path: string) : unit =
        let cap = max 1 maxReleased

        if released.Add path then
            releasedOrder.Enqueue path

        if released.Count > cap then
            // First pass: prune tombstones for runs whose journal has already been retired.
            let stale =
                released
                |> Seq.filter (fun p -> not (paths.Equals(p, path)) && not (System.IO.File.Exists(journalForLock p)))
                |> List.ofSeq

            for p in stale do
                released.Remove p |> ignore

        while released.Count > cap && releasedOrder.Count > 0 do
            let oldest = releasedOrder.Dequeue()

            if not (paths.Equals(oldest, path)) then
                released.Remove oldest |> ignore

        // Compact dead queue entries so `releasedOrder` stays bounded too.
        if releasedOrder.Count > cap * 2 then
            let live = releasedOrder |> Seq.filter released.Contains |> List.ofSeq
            releasedOrder.Clear()

            for p in live do
                releasedOrder.Enqueue p

    /// Internal diagnostics for bounded cache verification in tests.
    let internal cacheCounts () : int * int =
        lock held (fun () -> held.Count, released.Count)

    /// How the store reaches a run (Phase 2853, D88): a read re-enters a
    /// released run, an append is refused on one, and the store's own close
    /// and release do neither.
    type private Reach =
        | Reading
        | Appending
        | Settling

    /// Whether an open was refused because another open holds the file: the
    /// share-mode refusal on Windows, `flock`'s `EWOULDBLOCK` elsewhere, which
    /// the runtime raises as an `IOException` carrying the errno (11 on Linux,
    /// 35 on macOS).
    let private refusedAsHeld (e: System.IO.IOException) : bool =
        if System.OperatingSystem.IsWindows() then
            // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION.
            let code = e.HResult &&& 0xFFFF
            code = 32 || code = 33
        elif System.OperatingSystem.IsLinux() then
            e.HResult = 11
        else
            e.HResult = 35

    /// The exclusive open that is a hold. On Windows the file may still be
    /// deleted under it, so a host can remove a store's directory, and the
    /// system removes the file the handle opened when the handle closes (Phase
    /// 2853, D88). Elsewhere the runtime takes `flock(LOCK_EX)` for a `None`
    /// share.
    let private exclusive (path: string) : System.IO.FileStream =
        if System.OperatingSystem.IsWindows() then
            new System.IO.FileStream(
                path,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.Delete,
                1,
                System.IO.FileOptions.DeleteOnClose
            )
        else
            new System.IO.FileStream(
                path,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite,
                System.IO.FileShare.None
            )

    /// Where the file a hold's descriptor opened is named now, on Linux, read
    /// from the process's own descriptor table (Phase 2853, D88): `Ok(Some
    /// path)`, `Ok None` once it has been removed, `Error` naming the entry
    /// where the table cannot be read.
    let private namedNow (stream: System.IO.FileStream) : Result<string option, string> =
        let entry = "/proc/self/fd/" + string (stream.SafeFileHandle.DangerousGetHandle())

        match
            (try
                System.IO.FileInfo(entry).LinkTarget
             with _ ->
                 null)
        with
        | null -> Error entry
        | target when target.EndsWith(" (deleted)", System.StringComparison.Ordinal) -> Ok None
        | target -> Ok(Some target)

    /// Remove the lock file a hold opened, wherever it is named now (Phase
    /// 2853, D88). On Windows the handle's close removes it; on Linux the store
    /// removes the file its descriptor names; elsewhere it stays (see the
    /// header). A removal that fails leaves the file for the next holder of
    /// the run to take: the hold is given up either way.
    let private removeLock (stream: System.IO.FileStream) : unit =
        if System.OperatingSystem.IsLinux() then
            match namedNow stream with
            | Ok(Some target) ->
                try
                    System.IO.File.Delete target
                with
                | :? System.IO.IOException
                | :? System.UnauthorizedAccessException -> ()
            | _ -> ()

    /// How many times a hold re-opens a lock file the last holder was removing
    /// as this process opened it (Phase 2853, D88).
    [<Literal>]
    let private Reopens = 50

    /// The exclusive open of `run`'s lock file, refused as held where another
    /// open holds it. A lock file the last holder was removing as this process
    /// opened it is opened again, a bounded number of times: on Windows the
    /// open of a file being deleted on close is refused as access denied; on
    /// Linux the open can find, and lock, a file already removed, which the
    /// descriptor table shows.
    let private opened (run: string) (path: string) : System.IO.FileStream =
        let heldElsewhere () =
            JournalStoreRefusedException(RunHeld, run, "is held by another live process")

        let rec attempt (left: int) =
            let stream =
                try
                    Some(exclusive path)
                with
                | :? System.IO.IOException as e when refusedAsHeld e -> raise (heldElsewhere ())
                | :? System.UnauthorizedAccessException when System.OperatingSystem.IsWindows() && left > 0 -> None

            match stream with
            | None ->
                System.Threading.Thread.Sleep 1
                attempt (left - 1)
            | Some stream when System.OperatingSystem.IsLinux() ->
                match namedNow stream with
                | Ok(Some _) -> stream
                | Ok None ->
                    stream.Dispose()

                    if left > 0 then
                        attempt (left - 1)
                    else
                        raise (heldElsewhere ())
                | Error entry ->
                    stream.Dispose()

                    raise (
                        JournalStoreRefusedException(
                            HoldUnavailable,
                            run,
                            "cannot be held: the process cannot read its descriptor table at " + entry
                        )
                    )
            | Some stream -> stream

        attempt Reopens

    /// The process's hold on `run` under `directory`, taken here if the
    /// process does not yet hold it; refused, raising, if another live process
    /// does, if no exclusive hold can be had, if the process hold table is at
    /// `maxHeld`, or if `reach` is an append to a run this process released and
    /// has not read since. The handle is the gate a file store serialises the
    /// run's reads and appends on.
    let private holdWith (maxHeld: int) (directory: string) (run: string) (reach: Reach) : System.IO.FileStream =
        let path = lockOf directory run

        lock held (fun () ->
            if reach = Appending && released.Contains path then
                raise (
                    JournalStoreRefusedException(
                        RunReleased,
                        run,
                        "was released by this process, which reads it again before it appends to it"
                    )
                )

            let stream =
                match held.TryGetValue path with
                | true, stream -> stream
                | _ ->
                    if held.Count >= max 1 maxHeld then
                        raise (
                            JournalStoreRefusedException(
                                HoldUnavailable,
                                run,
                                sprintf
                                    "cannot be held: process hold table is full (%d held); close or release runs first"
                                    held.Count
                            )
                        )

                    System.IO.Directory.CreateDirectory directory |> ignore

                    let stream = opened run path

                    // The hold proves itself: a second exclusive open from this
                    // process must be refused as another process's would be.
                    let proven =
                        try
                            try
                                (exclusive path).Dispose()
                                false
                            with :? System.IO.IOException as e when refusedAsHeld e ->
                                true
                        with _ ->
                            stream.Dispose()
                            reraise ()

                    if not proven then
                        stream.Dispose()

                        raise (
                            JournalStoreRefusedException(
                                HoldUnavailable,
                                run,
                                "cannot be held exclusively: the file system or the runtime gives no exclusive lock at "
                                + path
                            )
                        )

                    held.[path] <- stream
                    stream

            if reach = Reading then
                released.Remove path |> ignore

            stream)

    /// Whether `gate` is still the process's hold on the run at `path`: a
    /// hold given up while a caller waited on it is not written under.
    let private live (path: string) (gate: System.IO.FileStream) : bool =
        lock held (fun () ->
            match held.TryGetValue path with
            | true, stream -> obj.ReferenceEquals(stream, gate)
            | _ -> false)

    /// `f` under the process's hold on `run`, serialised with every other read,
    /// append, close and release of the run in this process. A hold given up
    /// while `f` waited is taken afresh rather than written under.
    let private holdingWith (maxHeld: int) (directory: string) (run: string) (reach: Reach) (f: unit -> 'T) : 'T =
        let path = lockOf directory run

        let rec attempt () =
            let gate = holdWith maxHeld directory run reach

            match lock gate (fun () -> if live path gate then Some(f ()) else None) with
            | Some value -> value
            | None -> attempt ()

        attempt ()

    /// `f` under the process's hold on `run` where the process holds it, and
    /// `None`, with nothing taken, where it does not (Phase 2853, D88).
    let private ifHolding (directory: string) (run: string) (f: unit -> 'T) : 'T option =
        let path = lockOf directory run

        match
            lock held (fun () ->
                match held.TryGetValue path with
                | true, stream -> Some stream
                | _ -> None)
        with
        | None -> None
        | Some gate -> lock gate (fun () -> if live path gate then Some(f ()) else None)

    /// Give up the process's hold on `run`, removing its lock file (see the
    /// header).
    let private giveUp (directory: string) (run: string) : unit =
        let path = lockOf directory run

        lock held (fun () ->
            match held.TryGetValue path with
            | true, stream ->
                held.Remove path |> ignore
                removeLock stream
                stream.Dispose()
            | _ -> ())

    /// SHA-256 hex digest of UTF-8 `text` (Phase 3039, D95).
    let private sha256Hex (text: string) : string =
        let hash =
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes text)

        System.Convert.ToHexString(hash).ToLowerInvariant()

    /// Chain root bound to `run`'s invocation id so one run's file cannot be
    /// replayed under another run's name.
    let private genesisHash (run: string) : string = sha256Hex ("fuaran-journal-v1\n" + run)

    /// Hash-chain link over the previous digest and the canonical JSON line.
    let private chainHash (prevHash: string) (payload: string) : string = sha256Hex (prevHash + "\n" + payload)

    let private isHex64 (text: string) : bool =
        text.Length = 64
        && text |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))

    /// Split `<64-hex>\t<json>` or fail closed with `InvalidDataException`.
    let private splitIntegrityLine (path: string) (lineNo: int) (line: string) : string * string =
        if line.Length < 66 || line[64] <> '\t' then
            raise (
                System.IO.InvalidDataException(
                    sprintf "the journal store at %s is missing an integrity digest at line %d" path lineNo
                )
            )

        let digest = line.Substring(0, 64)

        if not (isHex64 digest) then
            raise (
                System.IO.InvalidDataException(
                    sprintf "the journal store at %s has a malformed integrity digest at line %d" path lineNo
                )
            )

        digest, line.Substring(65)

    /// Offset of the last `'\n'` byte strictly before `endExclusive`, or `-1L`
    /// if none exists. Scans backward in bounded chunks so large journals are
    /// never loaded whole just to trim a torn tail or read the tip hash.
    let private lastNewlineBefore (stream: System.IO.FileStream) (endExclusive: int64) : int64 =
        let newline = byte '\n'
        let chunk = Array.zeroCreate<byte> 4096
        let mutable remaining = endExclusive
        let mutable found = -1L

        while found < 0L && remaining > 0L do
            let size = int (min (int64 chunk.Length) remaining)
            let start = remaining - int64 size
            stream.Seek(start, System.IO.SeekOrigin.Begin) |> ignore
            stream.ReadExactly(chunk, 0, size)
            let idx = System.Array.LastIndexOf(chunk, newline, size - 1, size)

            if idx >= 0 then
                found <- start + int64 idx
            else
                remaining <- start

        found

    /// Internal write-path observer for deterministic open/write/flush counting
    /// in tests (Phase 3070, D97).
    type internal FileAppendObserver =
        { OnOpen: unit -> unit
          OnWrite: int -> unit
          OnFlush: unit -> unit }

    let private noObserver: FileAppendObserver =
        { OnOpen = ignore
          OnWrite = ignore
          OnFlush = ignore }

    /// File store with explicit cache bounds and write-path observer (internal
    /// so tests can pin cache bounds and single-open/single-fsync batching
    /// without opening thousands of OS handles or relying on wall-clock timing).
    let internal fileWithObserver
        (maxHeld: int)
        (maxReleased: int)
        (observer: FileAppendObserver)
        (directory: string)
        : JournalStore =
        let newline = byte '\n'

        // Append a non-empty batch for one run under a hold the caller took:
        // one FileStream open, torn-tail truncation before the first line,
        // pooled UTF-8 buffer serialization with continuous SHA-256 chaining,
        // one write (unless a pathological batch exceeds Int32.MaxValue bytes),
        // and one `Flush(true)`.
        let appendBatchHeld (run: string) (entries: JournalEntry list) =
            if not (List.isEmpty entries) then
                let path = fileOf directory run

                use stream =
                    new System.IO.FileStream(
                        path,
                        System.IO.FileMode.OpenOrCreate,
                        System.IO.FileAccess.ReadWrite,
                        System.IO.FileShare.Read,
                        4096,
                        System.IO.FileOptions.WriteThrough
                    )

                observer.OnOpen()

                // A final line with no newline is an append a kill interrupted:
                // never acknowledged, so it is cut off before this batch lands.
                if stream.Length > 0L then
                    stream.Seek(-1L, System.IO.SeekOrigin.End) |> ignore

                    if stream.ReadByte() <> int newline then
                        let lastNl = lastNewlineBefore stream stream.Length
                        stream.SetLength(lastNl + 1L)

                let mutable prevHash =
                    if stream.Length = 0L then
                        genesisHash run
                    else
                        let prevNl = lastNewlineBefore stream (stream.Length - 1L)
                        let lineStart = prevNl + 1L
                        let lineLen = stream.Length - 1L - lineStart

                        if lineLen < 66L || lineLen > int64 System.Int32.MaxValue then
                            raise (
                                System.IO.InvalidDataException(
                                    sprintf "the journal store at %s has a damaged tail record" path
                                )
                            )

                        let bytes = Array.zeroCreate<byte> (int lineLen)
                        stream.Seek(lineStart, System.IO.SeekOrigin.Begin) |> ignore
                        stream.ReadExactly(bytes, 0, bytes.Length)
                        let lastLine = System.Text.Encoding.UTF8.GetString bytes
                        splitIntegrityLine path 0 lastLine |> fst

                let pool = System.Buffers.ArrayPool<byte>.Shared
                let utf8 = System.Text.Encoding.UTF8
                let mutable buf = pool.Rent 4096
                let mutable pos = 0

                let ensureCapacity (needed: int) =
                    let required = pos + needed

                    if required > buf.Length then
                        let mutable nextSize = buf.Length

                        while nextSize < required do
                            nextSize <-
                                if nextSize <= System.Int32.MaxValue / 2 then
                                    nextSize * 2
                                else
                                    required

                        let bigger = pool.Rent nextSize
                        System.Buffer.BlockCopy(buf, 0, bigger, 0, pos)
                        pool.Return buf
                        buf <- bigger

                try
                    stream.Seek(0L, System.IO.SeekOrigin.End) |> ignore

                    for entry in entries do
                        let payload = Journal.render entry
                        let digest = chainHash prevHash payload
                        let payloadBytes = utf8.GetByteCount payload
                        let lineBytes = 64 + 1 + payloadBytes + 1

                        if pos > 0 && int64 pos + int64 lineBytes > int64 System.Int32.MaxValue then
                            stream.Write(buf, 0, pos)
                            observer.OnWrite pos
                            pos <- 0

                        ensureCapacity lineBytes
                        let digestLen = utf8.GetBytes(digest, 0, digest.Length, buf, pos)
                        pos <- pos + digestLen
                        buf[pos] <- byte '\t'
                        pos <- pos + 1
                        let writtenPayload = utf8.GetBytes(payload, 0, payload.Length, buf, pos)
                        pos <- pos + writtenPayload
                        buf[pos] <- newline
                        pos <- pos + 1
                        prevHash <- digest

                    if pos > 0 then
                        stream.Write(buf, 0, pos)
                        observer.OnWrite pos

                    stream.Flush true
                    observer.OnFlush()
                finally
                    pool.Return buf

        // The run's journal, appended to and read under a hold the caller took.
        let appendHeld (entry: JournalEntry) =
            appendBatchHeld entry.Invocation [ entry ]

        let appendBatch (entries: JournalEntry list) =
            match entries with
            | [] -> ()
            | first :: rest ->
                let run = first.Invocation

                if rest |> List.forall (fun e -> e.Invocation = run) then
                    holdingWith maxHeld directory run Appending (fun () -> appendBatchHeld run entries)
                else
                    let rec flushSpans (currentRun: string) (accRev: JournalEntry list) (remaining: JournalEntry list) =
                        match remaining with
                        | [] ->
                            let span = List.rev accRev

                            holdingWith maxHeld directory currentRun Appending (fun () ->
                                appendBatchHeld currentRun span)
                        | next :: tail when next.Invocation = currentRun -> flushSpans currentRun (next :: accRev) tail
                        | next :: tail ->
                            let span = List.rev accRev

                            holdingWith maxHeld directory currentRun Appending (fun () ->
                                appendBatchHeld currentRun span)

                            flushSpans next.Invocation [ next ] tail

                    flushSpans run [ first ] rest

        let readHeld (run: string) : JournalEntry list =
            let path = fileOf directory run

            if not (System.IO.File.Exists path) then
                []
            else
                let lines = System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8).Split '\n'
                let mutable prev = genesisHash run
                let entries = ResizeArray<JournalEntry>(max 0 (lines.Length - 1))

                // The last element is what follows the final newline: empty
                // for a whole file, an interrupted append's tail otherwise.
                for i in 0 .. lines.Length - 2 do
                    let lineNo = i + 1
                    let recordedHash, payload = splitIntegrityLine path lineNo lines[i]
                    let expectedHash = chainHash prev payload

                    if not (System.String.Equals(recordedHash, expectedHash, System.StringComparison.Ordinal)) then
                        raise (
                            System.IO.InvalidDataException(
                                sprintf "the journal store at %s failed integrity verification at line %d" path lineNo
                            )
                        )

                    let entry =
                        Fuaran.Core.Json.parse payload
                        |> Result.bind (fun value ->
                            Journal.decode value |> Result.mapError (fun r -> r.Class + ": " + r.Detail))
                        |> Result.defaultWith (fun e ->
                            raise (
                                System.IO.InvalidDataException(
                                    sprintf "the journal store at %s is damaged at line %d: %s" path lineNo e
                                )
                            ))

                    if entry.Invocation <> run then
                        raise (
                            System.IO.InvalidDataException(
                                sprintf
                                    "the journal store at %s contains an entry for another invocation at line %d"
                                    path
                                    lineNo
                            )
                        )

                    prev <- recordedHash
                    entries.Add entry

                List.ofSeq entries

        { Journal =
            Journal.declaringDurable (
                Journal.withAppendBatch
                    appendBatch
                    { Append =
                        fun entry ->
                            holdingWith maxHeld directory entry.Invocation Appending (fun () -> appendHeld entry)
                      Read = fun run -> holdingWith maxHeld directory run Reading (fun () -> readHeld run)
                      SurvivesRestart = false }
            )
          Close =
            fun run ->
                let path = lockOf directory run
                let wasHeld = lock held (fun () -> held.ContainsKey path)

                let forget () =
                    lock held (fun () -> released.Remove path |> ignore)

                // A run this process does not hold, under a directory that is
                // gone, has no record to retire and no hold to give up: it is
                // closed as a run with no record is, without taking a hold,
                // which would make the directory again.
                if not wasHeld && not (System.IO.Directory.Exists directory) then
                    closing [] forget
                else
                    try
                        holdingWith maxHeld directory run Settling (fun () ->
                            let answer =
                                closing (readHeld run) (fun () ->
                                    let journal = fileOf directory run

                                    if System.IO.File.Exists journal then
                                        System.IO.File.Delete journal

                                    forget ())

                            // Retired, or nothing to retire: the hold is given up.
                            // Refused, a hold taken only to answer is given back.
                            if Result.isOk answer || not wasHeld then
                                giveUp directory run

                            answer)
                    with :? JournalStoreRefusedException as e ->
                        Error e.Refusal
          Release =
            fun run ->
                ifHolding directory run (fun () ->
                    try
                        releasing run (readHeld run) appendHeld
                    finally
                        giveUp directory run
                        lock held (fun () -> rememberReleased maxReleased (lockOf directory run)))
                |> ignore

                Ok() }

    /// File store with explicit cache bounds (internal so tests can pin the
    /// bounds without opening thousands of OS handles).
    let internal fileWithBounds (maxHeld: int) (maxReleased: int) (directory: string) : JournalStore =
        fileWithObserver maxHeld maxReleased noObserver directory

    /// The file store: one append-only, hash-chained file per run under
    /// `directory`, created on the first append, and one live process holding a
    /// run at a time (Phase 2797, D72), until it closes, releases or ends
    /// (Phase 2853, D88; bounded and integrity-verified since Phase 3039, D95;
    /// single-fsync `AppendBatch` since Phase 3070, D97).
    /// It survives a restart, and claims to.
    let file (directory: string) : JournalStore =
        fileWithBounds MaxHeldRuns MaxReleasedRuns directory
