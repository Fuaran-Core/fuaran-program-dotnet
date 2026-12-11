/// The file journal store across PROCESSES (Phase 2797, D72): one live process
/// holds a run, and the store enforces it.
///
/// Every other journal test runs inside one process, which is the one place
/// this property cannot be seen: a hold is the process's, so a second store in
/// the same process shares it. These tests start CHILD PROCESSES — this test
/// runner itself, filtered by Expecto's own `--filter-test-case` to the one
/// case below that acts only when the parent's environment variables tell it
/// to — and read what each one did:
///
///   * a second live process asking for a held run is refused with
///     `JournalStore.RunHeld`, naming the run, and writes nothing;
///   * a process that dies holding a run does not block the next, which takes
///     the run and resumes from what the dead one recorded;
///   * two processes holding different runs under one directory do not block
///     each other;
///   * a runtime with file locking switched off is refused with
///     `JournalStore.HoldUnavailable` rather than trusted — on Linux and macOS,
///     where the switch exists; on Windows a share mode is the system's and the
///     switch changes nothing, so there the run is held.
///
/// And since Phase 2853 (D88), what giving a hold up leaves behind:
///
///   * a live process that releases an incomplete run lets the next process
///     resume it while it still lives;
///   * a retired run, and a released one, leave no lock file in the directory a
///     host reads; a killed holder's lock file is the platform's, and the next
///     holder leaves none;
///   * a host disposing the store's directory meets a defined outcome on each
///     platform: after releasing, a move succeeds everywhere; under a live
///     hold, a move is refused on Windows and admitted on Linux, a removal is
///     admitted on both, and a later release is answered, never raised.
///
/// Every child is ended on every path, failures included.
module Fuaran.Program.Tests.JournalStoreProcessTests

open System
open System.Diagnostics
open System.IO
open Expecto
open Fuaran.Program.Server

/// The child's case name: matched by `--filter-test-case`, and by nothing the
/// parent's own cases are called.
[<Literal>]
let private ChildCase = "journal-store-child-process"

/// What the child does: `hold` or `try`. Unset in every ordinary run, where
/// the child case is not registered at all.
[<Literal>]
let private ModeVariable = "FUARAN_JOURNAL_CHILD_MODE"

[<Literal>]
let private DirectoryVariable = "FUARAN_JOURNAL_CHILD_DIRECTORY"

[<Literal>]
let private RunVariable = "FUARAN_JOURNAL_CHILD_RUN"

/// Where the child writes what happened, once, whole.
[<Literal>]
let private ReportVariable = "FUARAN_JOURNAL_CHILD_REPORT"

/// The capability the child's one record is filed under, so the parent can
/// tell the child's record from anything else in the file.
[<Literal>]
let private ChildCapability = "HostCall:child"

/// The longest a holding child lives if nobody ends it: a bound on an orphan,
/// never a timing the tests rely on.
let private orphanBound = TimeSpan.FromMinutes 3.0

let private report (text: string) =
    let path = Environment.GetEnvironmentVariable ReportVariable
    let partial = path + ".partial"
    File.WriteAllText(partial, text)
    File.Move(partial, path, true)

/// The child's act. `hold`: read the run (taking the hold), append one
/// `Attempted` record, report `held`, and stay alive until ended. `release`:
/// the same, then release the run, report `released` (or the refusal), and
/// stay alive. `try`: read and append once, and report `ok` or the refusal's
/// class.
let private childAct (mode: string) =
    let store = JournalStore.file (Environment.GetEnvironmentVariable DirectoryVariable)

    let run = Environment.GetEnvironmentVariable RunVariable

    let act () =
        let recorded = store.Journal.Read run

        store.Journal.Append
            { Invocation = run
              Step = List.length recorded
              Capability = ChildCapability
              Subject = None
              Phase = JournalPhase.Attempted }

    match mode with
    | "hold" ->
        act ()
        report "held"
        Threading.Thread.Sleep orphanBound
    | "release" ->
        act ()

        report (
            match store.Release run with
            | Ok() -> "released"
            | Error refusal -> refusal
        )

        Threading.Thread.Sleep orphanBound
    | _ ->
        try
            act ()
            report "ok"
        with :? JournalStoreRefusedException as e ->
            report e.Refusal

/// The child case, registered only in a child.
[<Tests>]
let childProcess =
    match Environment.GetEnvironmentVariable ModeVariable with
    | null
    | "" -> testList "journal store child (inactive outside a child)" []
    | mode -> testCase ChildCase (fun () -> childAct mode)

/// One started child, and where it reports.
type private Child = { Process: Process; Report: string }

/// Start this runner as a child in `mode` on `run` under `directory`, with
/// `extra` added to its environment.
let private start (mode: string) (directory: string) (run: string) (extra: (string * string) list) : Child =
    let host = Environment.ProcessPath

    let info = ProcessStartInfo host

    // Run as `dotnet <tests>.dll` or as the apphost: whichever this runner is.
    if Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase) then
        info.ArgumentList.Add(typeof<Child>.Assembly.Location)

    info.ArgumentList.Add "--filter-test-case"
    info.ArgumentList.Add ChildCase
    info.UseShellExecute <- false
    info.RedirectStandardOutput <- true
    info.RedirectStandardError <- true

    // The report's directory is the store's; created here, so a child that
    // fails before its store creates it still has somewhere to report.
    Directory.CreateDirectory directory |> ignore

    let reportPath =
        Path.Combine(directory, "child-" + Guid.NewGuid().ToString "N" + ".report")

    info.Environment.[ModeVariable] <- mode
    info.Environment.[DirectoryVariable] <- directory
    info.Environment.[RunVariable] <- run
    info.Environment.[ReportVariable] <- reportPath

    for name, value in extra do
        info.Environment.[name] <- value

    let child = Process.Start info
    // Drained, so a chatty child never blocks on a full pipe.
    child.OutputDataReceived.Add ignore
    child.ErrorDataReceived.Add ignore
    child.BeginOutputReadLine()
    child.BeginErrorReadLine()
    { Process = child; Report = reportPath }

/// The child's report, waiting for it while the child lives; `None` if it
/// ended, or the wait ran out, with nothing reported.
let private awaitReport (child: Child) : string option =
    let deadline = DateTime.UtcNow + TimeSpan.FromMinutes 2.0

    let rec poll () =
        if File.Exists child.Report then
            Some(File.ReadAllText child.Report)
        elif child.Process.HasExited || DateTime.UtcNow > deadline then
            if File.Exists child.Report then
                Some(File.ReadAllText child.Report)
            else
                None
        else
            Threading.Thread.Sleep 50
            poll ()

    poll ()

/// End a child and wait until it has gone: the operating system has then
/// released everything it held. Ending an ended child does nothing.
let private ending (child: Child) =
    if not child.Process.HasExited then
        child.Process.Kill true

    child.Process.WaitForExit()

/// `f` with every started child ended afterwards, on every path.
let private withChildren (f: (Child -> Child) -> 'T) : 'T =
    let started = Collections.Generic.List<Child>()

    try
        f (fun child ->
            started.Add child
            child)
    finally
        for child in started do
            ending child

/// A child holding `run`, once it has said so.
let private holding (track: Child -> Child) (directory: string) (run: string) : Child =
    let child = track (start "hold" directory run [])
    Expect.equal (awaitReport child) (Some "held") "the child took the run and recorded one step"
    child

/// The run's journal as the bytes on disk say, without taking a hold.
let private recordedLines (directory: string) (run: string) : string list =
    let path = JournalStore.fileOf directory run

    if File.Exists path then
        File.ReadAllLines path |> List.ofArray
    else
        []

/// The lock files under `directory`: what a host reading the store's tree
/// would meet.
let private locks (directory: string) : string list =
    if Directory.Exists directory then
        Directory.GetFiles(directory, "*.lock")
        |> Array.map Path.GetFileName
        |> List.ofArray
    else
        []

/// Whether this platform's store takes a lock file away with its hold (D88):
/// Windows and Linux. Elsewhere (macOS, not measured) it stays, as under D72.
let private removesLocks = OperatingSystem.IsWindows() || OperatingSystem.IsLinux()

let private expectNoLocks (directory: string) (message: string) =
    if removesLocks then
        Expect.isEmpty (locks directory) message

/// One record of `run`, at `step`, in `phase`.
let private record (run: string) (step: int) (capability: string) (phase: JournalPhase) : JournalEntry =
    { Invocation = run
      Step = step
      Capability = capability
      Subject = None
      Phase = phase }

/// Complete `run`: the invocation marker the durable interpreter writes.
let private complete (store: JournalStore) (run: string) =
    store.Journal.Append(
        record
            run
            Journal.InvocationStep
            Journal.InvocationCapability
            (JournalPhase.Completed(Fuaran.Core.JStr "committed"))
    )

let private refusal (f: unit -> 'T) : JournalStoreRefusedException option =
    try
        f () |> ignore
        None
    with :? JournalStoreRefusedException as e ->
        Some e

[<Tests>]
let tests =
    testList
        "the file journal store across processes (Phase 2797)"
        [ test "a second live process asking for a held run is refused, naming the run, and writes nothing" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let child = holding track directory "run"
                      let before = recordedLines directory "run"
                      Expect.equal (List.length before) 1 "the holder's one record"

                      let store = JournalStore.file directory

                      match refusal (fun () -> store.Journal.Read "run") with
                      | None -> failtest "a read of a run another live process holds was admitted"
                      | Some e ->
                          Expect.equal e.Refusal JournalStore.RunHeld "refused as held"
                          Expect.equal e.Run "run" "naming the run"
                          Expect.stringContains e.Message "'run'" "and the message names it too"

                      let appended =
                          refusal (fun () ->
                              store.Journal.Append
                                  { Invocation = "run"
                                    Step = 1
                                    Capability = "HostCall:parent"
                                    Subject = None
                                    Phase = JournalPhase.Attempted })

                      Expect.equal
                          (appended |> Option.map (fun e -> e.Refusal))
                          (Some JournalStore.RunHeld)
                          "an append is refused the same way"

                      Expect.equal (store.Close "run") (Error JournalStore.RunHeld) "and a close is answered so"
                      Expect.equal (recordedLines directory "run") before "the refused process wrote nothing"
                      Expect.isFalse child.Process.HasExited "while the holder still lived"))
          }

          test "a process that dies holding a run does not block the next, which resumes from what it recorded" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let child = holding track directory "run"
                      ending child

                      let store = JournalStore.file directory
                      let resumed = store.Journal.Read "run"

                      Expect.equal
                          (resumed |> List.map (fun e -> e.Capability, e.Step))
                          [ ChildCapability, 0 ]
                          "the next process takes the run and reads the dead one's record"

                      store.Journal.Append
                          { Invocation = "run"
                            Step = 0
                            Capability = ChildCapability
                            Subject = None
                            Phase = JournalPhase.Completed(Fuaran.Core.JStr "done") }

                      Expect.equal (List.length (store.Journal.Read "run")) 2 "and appends to it"))
          }

          test "two processes holding different runs under one directory do not block each other" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let first = holding track directory "first"
                      let second = holding track directory "second"
                      let store = JournalStore.file directory

                      Expect.equal (store.Journal.Read "third") [] "a third run is this process's to take"
                      Expect.isFalse first.Process.HasExited "both holders live"
                      Expect.isFalse second.Process.HasExited "both holders live"
                      Expect.equal (List.length (recordedLines directory "first")) 1 "each wrote its own run"
                      Expect.equal (List.length (recordedLines directory "second")) 1 "each wrote its own run"))
          }

          test "a runtime with file locking switched off is refused rather than trusted, where the switch exists" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let child =
                          track (start "try" directory "run" [ "DOTNET_SYSTEM_IO_DISABLEFILELOCKING", "1" ])

                      let expected =
                          if OperatingSystem.IsWindows() then
                              "ok"
                          else
                              JournalStore.HoldUnavailable

                      Expect.equal (awaitReport child) (Some expected) "the hold is real, or the run is refused"

                      if not (OperatingSystem.IsWindows()) then
                          Expect.equal (recordedLines directory "run") [] "and a refused run is never written"))
          } ]

[<Tests>]
let releases =
    testList
        "a live process gives up its hold, and the store leaves no lock files (Phase 2853)"
        [ test "a live process that releases an incomplete run lets the next process resume it while it lives" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let child = track (start "release" directory "run" [])

                      Expect.equal
                          (awaitReport child)
                          (Some "released")
                          "the child recorded a step and released the run"

                      expectNoLocks directory "the release took the child's lock file with it"

                      let store = JournalStore.file directory

                      Expect.equal
                          (store.Journal.Read "run" |> List.map (fun e -> e.Capability, e.Step))
                          [ ChildCapability, 0; Journal.ReleaseCapability, Journal.ReleaseStep ]
                          "the next process takes the run and reads the step and the release"

                      store.Journal.Append(
                          record "run" 0 ChildCapability (JournalPhase.Completed(Fuaran.Core.JStr "done"))
                      )

                      complete store "run"
                      Expect.equal (store.Close "run") (Ok()) "and completes and retires it"
                      Expect.isFalse child.Process.HasExited "while the process that released it still lives"
                      Expect.isEmpty (Directory.GetFiles(directory, "*.journal")) "the journal is retired"
                      expectNoLocks directory "and no lock file is left"))
          }

          test
              "a close refused on a released run gives back the hold it took to answer, so another process takes the run" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let store = JournalStore.file directory
                      store.Journal.Append(record "run" 0 "host:parent" JournalPhase.Attempted)
                      Expect.equal (store.Release "run") (Ok()) "released"
                      Expect.equal (store.Close "run") (Error JournalStore.RunIncomplete) "the close is refused"
                      expectNoLocks directory "and left no lock file behind"

                      let child = track (start "try" directory "run" [])
                      Expect.equal (awaitReport child) (Some "ok") "another live process takes and writes the run"

                      Expect.equal
                          (List.length (recordedLines directory "run"))
                          3
                          "the step, the release and the child's"))
          }

          test "a retired run, and a released one, leave no lock file in the directory a host reads" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  let store = JournalStore.file directory
                  store.Journal.Append(record "done" 0 "host:a" JournalPhase.Attempted)
                  store.Journal.Append(record "kept" 0 "host:a" JournalPhase.Attempted)
                  Expect.equal (store.Journal.Read "read-only") [] "a run read and never written"

                  if removesLocks then
                      Expect.equal (List.length (locks directory)) 3 "a lock file per run held"

                  complete store "done"
                  Expect.equal (store.Close "done") (Ok()) "the completed run is retired"
                  Expect.equal (store.Release "kept") (Ok()) "the incomplete one released"
                  Expect.equal (store.Close "read-only") (Ok()) "and the one with no record closed"

                  Expect.equal
                      (Directory.GetFiles directory |> Array.map Path.GetFileName |> List.ofArray)
                      [ Path.GetFileName(JournalStore.fileOf directory "kept") ]
                      "what is left is the released run's journal, and only that"

                  expectNoLocks directory "no lock file")
          }

          test "a killed holder's lock file is the platform's, and the next holder of the run leaves none" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let child = holding track directory "run"
                      ending child

                      if OperatingSystem.IsWindows() then
                          Expect.isEmpty (locks directory) "Windows removes it with the handle the kill closed"
                      elif OperatingSystem.IsLinux() then
                          Expect.equal (List.length (locks directory)) 1 "Linux leaves it for the next holder"

                      let store = JournalStore.file directory
                      Expect.equal (List.length (store.Journal.Read "run")) 1 "the next process resumes the run"
                      complete store "run"
                      Expect.equal (store.Close "run") (Ok()) "and retires it"
                      expectNoLocks directory "leaving no lock file"))
          }

          test "a host that releases every run it holds can move the directory, and the run resumes where it went" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let directory = Path.Combine(root, "journal")
                  let tombstone = Path.Combine(root, "tombstone")
                  let store = JournalStore.file directory
                  store.Journal.Append(record "run" 0 "host:a" JournalPhase.Attempted)
                  Expect.equal (store.Release "run") (Ok()) "released"

                  Directory.Move(directory, tombstone)

                  expectNoLocks tombstone "nothing of the store's went with it but the journal"

                  Expect.equal
                      ((JournalStore.file tombstone).Journal.Read "run" |> List.map (fun e -> e.Step))
                      [ 0; Journal.ReleaseStep ]
                      "the run, its release recorded, resumes from where the move put it")
          }

          test
              "a host that moves the directory under a live hold meets the platform's answer, and a later release is answered" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let directory = Path.Combine(root, "journal")
                  let tombstone = Path.Combine(root, "tombstone")
                  let store = JournalStore.file directory
                  store.Journal.Append(record "run" 0 "host:a" JournalPhase.Attempted)

                  let move () =
                      try
                          Directory.Move(directory, tombstone)
                          None
                      with :? IOException as e ->
                          Some e

                  if OperatingSystem.IsWindows() then
                      Expect.isSome (move ()) "Windows refuses the move: the lock file is open in the directory"

                      Expect.equal
                          (store.Journal.Read "run" |> List.length)
                          1
                          "the host's own move raised, and the hold and the run are untouched"

                      Expect.equal (store.Release "run") (Ok()) "the release is the store's answer"
                      Expect.isNone (move ()) "after which the move succeeds"
                  else
                      Expect.isNone (move ()) "Linux admits the move: the hold goes with the lock file"
                      Expect.equal (store.Release "run") (Ok()) "a later release is answered, not raised"
                      Expect.isFalse (Directory.Exists directory) "and recreates nothing where the directory was"

                  expectNoLocks tombstone "the lock file is removed where the move put it"

                  Expect.equal
                      ((JournalStore.file tombstone).Journal.Read "run" |> List.map (fun e -> e.Step))
                      (if OperatingSystem.IsWindows() then
                           [ 0; Journal.ReleaseStep ]
                       else
                           [ 0 ])
                      "the run resumes from the moved journal; the release recorded only where it found the journal")
          }

          test "a host that removes the directory under a live hold is admitted, and a later release is answered" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let directory = Path.Combine(root, "journal")
                  let store = JournalStore.file directory
                  store.Journal.Append(record "run" 0 "host:a" JournalPhase.Attempted)

                  Directory.Delete(directory, true)
                  Expect.isFalse (Directory.Exists directory) "the removal is admitted under the live hold"
                  Expect.equal (store.Release "run") (Ok()) "a later release is answered, not raised"
                  Expect.equal (store.Close "run") (Ok()) "and so is a close: no record is left to retire"
                  Expect.isFalse (Directory.Exists directory) "and neither recreates the directory")
          }

          test "a close of a run whose directory is gone, by a process that never held it, leaves nothing behind" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let directory = Path.Combine(root, "journal")
                  let store = JournalStore.file directory
                  Expect.equal (store.Close "run") (Ok()) "a run with no record is closed"
                  Expect.isFalse (Directory.Exists directory) "and no directory is made for it")
          } ]

[<Tests>]
let appendBatch =
    let sampleBatch (run: string) : JournalEntry list =
        [ record run 0 "read:config" JournalPhase.Attempted
          record run 0 "read:config" (JournalPhase.Completed(Fuaran.Core.JStr "café-naïve-日本語"))
          record run 1 "host:validate" JournalPhase.Attempted
          record run 1 "host:validate" (JournalPhase.RefusedRetryable("transient", None))
          record run 1 "host:validate" JournalPhase.Attempted
          record run 1 "host:validate" (JournalPhase.Completed(Fuaran.Core.JStr(String('x', 6000))))
          record run 2 "host:check" (JournalPhase.Checked("still-valid", true))
          record run 3 "host:commit" JournalPhase.Attempted
          record
              run
              3
              "host:commit"
              (JournalPhase.Reconciled("operator", Reconciliation.Committed(Fuaran.Core.JStr "settled")))
          record
              run
              Journal.InvocationStep
              Journal.InvocationCapability
              (JournalPhase.Completed(Fuaran.Core.JStr "committed")) ]

    let countedStore (directory: string) =
        let mutable opens = 0
        let mutable writes = 0
        let mutable flushes = 0
        let mutable totalBytes = 0L

        let observer: JournalStore.FileAppendObserver =
            { OnOpen = fun () -> opens <- opens + 1
              OnWrite =
                fun n ->
                    writes <- writes + 1
                    totalBytes <- totalBytes + int64 n
              OnFlush = fun () -> flushes <- flushes + 1 }

        let store =
            JournalStore.fileWithObserver JournalStore.MaxHeldRuns JournalStore.MaxReleasedRuns observer directory

        store, (fun () -> opens, writes, flushes, totalBytes)

    testList
        "JournalStore AppendBatch with single-fsync flush (Phase 3070)"
        [ test "AppendBatch produces byte-identical hash-chained files and round-trips identically to sequential Append" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let dirSeq = Path.Combine(root, "seq")
                  let dirBatch = Path.Combine(root, "batch")
                  let dirSplit = Path.Combine(root, "split")
                  let run = "batch-parity"
                  let entries = sampleBatch run

                  let storeSeq = JournalStore.file dirSeq
                  let storeBatch = JournalStore.file dirBatch
                  let storeSplit = JournalStore.file dirSplit

                  entries |> List.iter storeSeq.Journal.Append
                  storeBatch.Journal.AppendBatch entries

                  let firstHalf, secondHalf = List.splitAt 4 entries
                  storeSplit.Journal.AppendBatch firstHalf
                  storeSplit.Journal.AppendBatch secondHalf

                  let seqBytes = File.ReadAllBytes(JournalStore.fileOf dirSeq run)
                  let batchBytes = File.ReadAllBytes(JournalStore.fileOf dirBatch run)
                  let splitBytes = File.ReadAllBytes(JournalStore.fileOf dirSplit run)

                  Expect.equal batchBytes seqBytes "single AppendBatch bytes match sequential Append byte for byte"
                  Expect.equal splitBytes seqBytes "continued AppendBatch across calls matches sequential Append"
                  Expect.equal (storeBatch.Journal.Read run) entries "single AppendBatch round-trips cleanly"
                  Expect.equal (storeSplit.Journal.Read run) entries "split AppendBatch round-trips cleanly"

                  Expect.equal (storeSeq.Close run) (Ok()) "close seq"
                  Expect.equal (storeBatch.Close run) (Ok()) "close batch"
                  Expect.equal (storeSplit.Close run) (Ok()) "close split")
          }

          test "AppendBatch trims a torn tail before the first line of the batch and fails closed on a tampered tail" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let dirSeq = Path.Combine(root, "seq")
                  let dirTornAfter = Path.Combine(root, "torn-after")
                  let dirTornOnly = Path.Combine(root, "torn-only")
                  let dirTampered = Path.Combine(root, "tampered")
                  let run = "torn-recovery"

                  let e0 = record run 0 "host:step0" JournalPhase.Attempted
                  let e1 = record run 0 "host:step0" (JournalPhase.Completed(Fuaran.Core.JStr "ok0"))
                  let e2 = record run 1 "host:step1" JournalPhase.Attempted
                  let e3 = record run 1 "host:step1" (JournalPhase.Completed(Fuaran.Core.JStr "ok1"))

                  // Reference sequential file
                  let storeSeq = JournalStore.file dirSeq
                  [ e0; e1; e2; e3 ] |> List.iter storeSeq.Journal.Append
                  let expectedBytes = File.ReadAllBytes(JournalStore.fileOf dirSeq run)

                  // Case 1: valid e0 followed by an interrupted torn line (no trailing newline)
                  let storeTornAfter = JournalStore.file dirTornAfter
                  storeTornAfter.Journal.Append e0
                  File.AppendAllText(JournalStore.fileOf dirTornAfter run, "deadbeef\t{\"truncated\":true")
                  storeTornAfter.Journal.AppendBatch [ e1; e2; e3 ]

                  Expect.equal
                      (File.ReadAllBytes(JournalStore.fileOf dirTornAfter run))
                      expectedBytes
                      "torn tail after a valid line is truncated before the batch chains onto e0"

                  Expect.equal (storeTornAfter.Journal.Read run) [ e0; e1; e2; e3 ] "reads back cleanly after recovery"

                  // Case 2: file containing ONLY a torn first line (no newline anywhere)
                  Directory.CreateDirectory dirTornOnly |> ignore
                  File.WriteAllText(JournalStore.fileOf dirTornOnly run, "partial-first-line-without-newline")
                  let storeTornOnly = JournalStore.file dirTornOnly
                  storeTornOnly.Journal.AppendBatch [ e0; e1; e2; e3 ]

                  Expect.equal
                      (File.ReadAllBytes(JournalStore.fileOf dirTornOnly run))
                      expectedBytes
                      "torn first line is truncated to zero before chaining from genesis"

                  Expect.equal
                      (storeTornOnly.Journal.Read run)
                      [ e0; e1; e2; e3 ]
                      "reads back cleanly from recovered genesis"

                  // Case 3: complete unhashed/tampered line (with newline) fails closed
                  Directory.CreateDirectory dirTampered |> ignore
                  let tamperedPath = JournalStore.fileOf dirTampered run
                  let rawTampered = Journal.render e0 + "\n"
                  File.WriteAllText(tamperedPath, rawTampered)
                  let storeTampered = JournalStore.file dirTampered

                  Expect.throwsT<InvalidDataException>
                      (fun () -> storeTampered.Journal.AppendBatch [ e1; e2 ])
                      "AppendBatch onto a tampered/unhashed tail must fail closed"

                  Expect.equal (File.ReadAllText tamperedPath) rawTampered "tampered file is untouched after refusal"

                  Expect.equal (storeSeq.Release run) (Ok()) "release seq"
                  Expect.equal (storeTornAfter.Release run) (Ok()) "release torn-after"
                  Expect.equal (storeTornOnly.Release run) (Ok()) "release torn-only"

                  Expect.throwsT<InvalidDataException>
                      (fun () -> storeTampered.Release run |> ignore)
                      "releasing a tampered journal fails closed on read while giving up its hold in finally")
          }

          test "empty AppendBatch is a complete no-op with zero opens, zero flushes, and no directory creation" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let freshDir = Path.Combine(root, "never-created")
                  let store, counts = countedStore freshDir
                  store.Journal.AppendBatch []

                  Expect.isFalse (Directory.Exists freshDir) "empty batch never creates the store directory"
                  Expect.equal (counts ()) (0, 0, 0, 0L) "empty batch performs zero opens, writes or flushes"

                  // Empty batch on an existing run also performs zero I/O
                  let run = "existing"
                  store.Journal.Append(record run 0 "host:a" JournalPhase.Attempted)
                  let bytesBefore = File.ReadAllBytes(JournalStore.fileOf freshDir run)
                  let countsBefore = counts ()
                  store.Journal.AppendBatch []

                  Expect.equal (counts ()) countsBefore "empty batch on existing run performs zero I/O"
                  Expect.equal (File.ReadAllBytes(JournalStore.fileOf freshDir run)) bytesBefore "file bytes unchanged"
                  Expect.equal (store.Release run) (Ok()) "release run")
          }

          test "AppendBatch performs exactly one open, one write, and one Flush(true) per batch (with falsifier)" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let dirBatch = Path.Combine(root, "batch")
                  let dirSeq = Path.Combine(root, "seq")
                  let dirWrapped = Path.Combine(root, "wrapped")
                  let run = "fsync-count"

                  let entries =
                      [ for i in 0..99 -> record run i "read:item" (JournalPhase.Completed(Fuaran.Core.JInt i)) ]

                  let storeBatch, countsBatch = countedStore dirBatch
                  storeBatch.Journal.AppendBatch entries
                  let opensB, writesB, flushesB, bytesB = countsBatch ()
                  let onDiskBatch = File.ReadAllBytes(JournalStore.fileOf dirBatch run)

                  Expect.equal opensB 1 "100-entry AppendBatch opens FileStream exactly once"
                  Expect.equal writesB 1 "100-entry AppendBatch writes pooled buffer once"
                  Expect.equal flushesB 1 "100-entry AppendBatch calls Flush(true) exactly once"
                  Expect.equal bytesB (int64 onDiskBatch.Length) "recorded write bytes match on-disk file length"
                  Expect.equal (storeBatch.Journal.Read run) entries "all 100 entries read back cleanly"

                  // Contrast with sequential Append: 100 opens, 100 writes, 100 flushes
                  let storeSeq, countsSeq = countedStore dirSeq
                  entries |> List.iter storeSeq.Journal.Append
                  let opensS, writesS, flushesS, bytesS = countsSeq ()
                  let onDiskSeq = File.ReadAllBytes(JournalStore.fileOf dirSeq run)

                  Expect.equal opensS 100 "sequential Append opens 100 times"
                  Expect.equal writesS 100 "sequential Append writes 100 times"
                  Expect.equal flushesS 100 "sequential Append flushes 100 times"
                  Expect.equal bytesS bytesB "total bytes written match"
                  Expect.equal onDiskBatch onDiskSeq "100-entry batch file is byte-identical to sequential Append"

                  // Falsifier: wrapping `{ inner with Append = ... }` overrides Append and falls back to per-entry Append
                  let storeWrapped, countsWrapped = countedStore dirWrapped
                  let mutable intercepted = 0

                  let wrapped =
                      { storeWrapped.Journal with
                          Append =
                              fun e ->
                                  intercepted <- intercepted + 1
                                  storeWrapped.Journal.Append e }

                  let ten = List.take 10 entries
                  wrapped.AppendBatch ten
                  let opensW, writesW, flushesW, _ = countsWrapped ()

                  Expect.equal intercepted 10 "wrapper overriding Append intercepts every entry in AppendBatch"
                  Expect.equal opensW 10 "fallback over overridden Append performs 10 opens"
                  Expect.equal writesW 10 "fallback over overridden Append performs 10 writes"
                  Expect.equal flushesW 10 "fallback over overridden Append performs 10 flushes"

                  Expect.equal (storeBatch.Release run) (Ok()) "release batch"
                  Expect.equal (storeSeq.Release run) (Ok()) "release seq"
                  Expect.equal (storeWrapped.Release run) (Ok()) "release wrapped")
          }

          test "AppendBatch enforces cross-process RunHeld and intra-process RunReleased refusals without writing" {
              ToyDurableReplayTests.withDirectory (fun directory ->
                  withChildren (fun track ->
                      let child = holding track directory "held-run"
                      let before = recordedLines directory "held-run"
                      let store = JournalStore.file directory

                      let heldRefusal =
                          refusal (fun () ->
                              store.Journal.AppendBatch
                                  [ record "held-run" 1 "host:parent" JournalPhase.Attempted
                                    record "held-run" 1 "host:parent" (JournalPhase.Completed(Fuaran.Core.JStr "x")) ])

                      Expect.equal
                          (heldRefusal |> Option.map (fun e -> e.Refusal, e.Run))
                          (Some(JournalStore.RunHeld, "held-run"))
                          "AppendBatch on another process's held run is refused with RunHeld"

                      Expect.equal (recordedLines directory "held-run") before "refused batch wrote nothing"
                      Expect.isFalse child.Process.HasExited "holder still alive"

                      // Released run refusal
                      let own = "released-run"
                      store.Journal.Append(record own 0 "host:a" JournalPhase.Attempted)
                      Expect.equal (store.Release own) (Ok()) "released own run"
                      let afterRelease = recordedLines directory own

                      let releasedRefusal =
                          refusal (fun () ->
                              store.Journal.AppendBatch
                                  [ record own 1 "host:b" JournalPhase.Attempted
                                    record own 1 "host:b" (JournalPhase.Completed(Fuaran.Core.JStr "y")) ])

                      Expect.equal
                          (releasedRefusal |> Option.map (fun e -> e.Refusal, e.Run))
                          (Some(JournalStore.RunReleased, own))
                          "AppendBatch on a released run before re-reading is refused with RunReleased"

                      Expect.equal (recordedLines directory own) afterRelease "refused released batch wrote nothing"

                      // Re-entering via Read allows AppendBatch again
                      Expect.equal (store.Journal.Read own |> List.length) 2 "read re-enters run"
                      store.Journal.AppendBatch [ record own 1 "host:b" JournalPhase.Attempted ]
                      Expect.equal (store.Journal.Read own |> List.length) 3 "batch succeeds after re-read"
                      Expect.equal (store.Release own) (Ok()) "release own"))
          }

          test "multi-invocation AppendBatch batches contiguous spans and custom/in-memory journals stay source-clean" {
              ToyDurableReplayTests.withDirectory (fun root ->
                  let dirBatch = Path.Combine(root, "multi-batch")
                  let dirSeq = Path.Combine(root, "multi-seq")

                  let mixed =
                      [ record "run-a" 0 "host:a0" JournalPhase.Attempted
                        record "run-a" 0 "host:a0" (JournalPhase.Completed(Fuaran.Core.JStr "a0"))
                        record "run-b" 0 "host:b0" JournalPhase.Attempted
                        record "run-b" 0 "host:b0" (JournalPhase.Completed(Fuaran.Core.JStr "b0"))
                        record "run-a" 1 "host:a1" JournalPhase.Attempted ]

                  let storeBatch, countsBatch = countedStore dirBatch
                  let storeSeq = JournalStore.file dirSeq

                  storeBatch.Journal.AppendBatch mixed
                  mixed |> List.iter storeSeq.Journal.Append

                  let opens, writes, flushes, _ = countsBatch ()
                  Expect.equal opens 3 "three contiguous invocation spans -> 3 opens"
                  Expect.equal writes 3 "three contiguous invocation spans -> 3 writes"
                  Expect.equal flushes 3 "three contiguous invocation spans -> 3 flushes"

                  Expect.equal
                      (File.ReadAllBytes(JournalStore.fileOf dirBatch "run-a"))
                      (File.ReadAllBytes(JournalStore.fileOf dirSeq "run-a"))
                      "run-a bytes match sequential Append"

                  Expect.equal
                      (File.ReadAllBytes(JournalStore.fileOf dirBatch "run-b"))
                      (File.ReadAllBytes(JournalStore.fileOf dirSeq "run-b"))
                      "run-b bytes match sequential Append"

                  Expect.equal (storeBatch.Release "run-a") (Ok()) "release batch a"
                  Expect.equal (storeBatch.Release "run-b") (Ok()) "release batch b"
                  Expect.equal (storeSeq.Release "run-a") (Ok()) "release seq a"
                  Expect.equal (storeSeq.Release "run-b") (Ok()) "release seq b"

                  // Custom 3-field EffectJournal record literal stays source-clean and adapts AppendBatch over Append
                  let recorded = Collections.Generic.List<JournalEntry>()

                  let custom: EffectJournal =
                      { Append = recorded.Add
                        Read = fun inv -> recorded |> Seq.filter (fun e -> e.Invocation = inv) |> List.ofSeq
                        SurvivesRestart = false }

                  custom.AppendBatch mixed
                  Expect.equal (List.ofSeq recorded) mixed "custom 3-field EffectJournal falls back to Append in order"

                  // Journal.inMemory, Journal.none, Journal.withAppendBatch, Journal.declaringDurable
                  let mem = Journal.inMemory ()
                  mem.AppendBatch mixed
                  Expect.equal (mem.Read "run-a" |> List.length) 3 "inMemory AppendBatch records run-a"
                  Expect.equal (mem.Read "run-b" |> List.length) 2 "inMemory AppendBatch records run-b"

                  Journal.none.AppendBatch mixed
                  Expect.isEmpty (Journal.none.Read "run-a") "Journal.none AppendBatch is a no-op"

                  let mutable batchCalls = 0
                  let baseJournal = Journal.inMemory ()

                  let withNative =
                      baseJournal
                      |> Journal.withAppendBatch (fun es ->
                          batchCalls <- batchCalls + 1
                          es |> List.iter baseJournal.Append)

                  let durableNative = Journal.declaringDurable withNative
                  durableNative.AppendBatch(List.take 2 mixed)
                  Expect.equal batchCalls 1 "Journal.declaringDurable preserves attached AppendBatch writer"

                  baseJournal.AppendBatch(List.take 1 mixed)
                  Expect.equal batchCalls 1 "Journal.withAppendBatch does not mutate the original journal reference")
          } ]
