namespace Fuaran.Program.Server

/// call's `host:<fn>` and none, a plan act's `PlanAct` and its name, a
/// performed op stage's `ApplyOps` and its content address
/// (`Durable.opSubject`). A compensation is DISCHARGED where a step at this
/// address, recorded after the declaration, completed with an answer; a step
/// that was refused, or left undecided, gave nothing back.
type Discharge =
    { Capability: string
      Subject: string option }

module Discharge =

    /// The host call to `fn`.
    let hostCall (fn: string) : Discharge =
        { Capability = "host:" + fn
          Subject = None }

    /// The plan-phase act of this name.
    let act (name: string) : Discharge =
        { Capability = PlanActor.Capability
          Subject = Some name }

/// A COMPENSATION a plan declares (Phase 2852, D87) once an act that TOOK
/// something has answered — a claim on a queue, a hold, a reservation. The
/// run's exit performs it unless the run reached `Until` first.
type Compensation =
    {
        /// The compensator, by the name the host registered it under
        /// (`DurableServices.compensating`) — journaled as the declaration's
        /// subject, a host's own log-safe vocabulary.
        Name: string
        /// What the compensator is handed: what it gives back, in the host's
        /// own encoding — the taking act's ticket. Journaled with the
        /// declaration, so the run's exit can perform it from the journal
        /// alone, whatever the plan reached on that run.
        Argument: Fuaran.Core.JVal
        /// The later step that gives the thing back on the run's own path.
        Until: Discharge
    }

/// What the host registers to PERFORM a compensation (Phase 2852, D87): the
/// act that gives back, handed the declaration's argument, and what
/// repeating it does — read only where a process died inside it, so the
/// journal shows it attempted with no answer.
type Compensator =
    { Idempotency: IdempotencyFacet
      Perform: Fuaran.Core.JVal -> Result<Fuaran.Core.JVal, string> }

/// How a plan DECLARES a compensation (Phase 2852, D87): after the act that
/// took something has answered, handed what gives it back and the step that
/// discharges it. Outside a durable run there is no exit the interpreter
/// performs (`CompensationRecorder.live`); `Durable.runPlanning` hands the
/// witness one bound to the run, which journals the declaration at its
/// ordinal under `Compensates` and refuses a compensator the host has not
/// registered — so a plan never takes on what its run cannot give back.
type CompensationRecorder = Compensation -> Result<unit, string>

module CompensationRecorder =

    /// The recorder outside a durable run: the declaration is accepted and
    /// nothing is journaled or performed — no interpreter owns that run's
    /// exits, so a host that runs a plan live gives back on its own path.
    let live: CompensationRecorder = fun _ -> Ok()

    /// The capability a DECLARATION is journaled under, the compensator's
    /// name its subject: Program's own record, like a finding — it reaches
    /// nothing.
    [<Literal>]
    let Capability = "Compensates"

    /// The capability a PERFORMED compensation is journaled under, at an
    /// ordinal after every step the run recorded, the subject
    /// `<name>@<the declaration's ordinal>`: an act of the run's exit, outside
    /// the staging, as a plan act is outside it.
    [<Literal>]
    let PerformedCapability = Journal.CompensationCapability

    /// The tier's refusal of a declaration whose compensator the host has not
    /// registered, the name after the colon.
    [<Literal>]
    let Unregistered = "durable-compensation-unregistered"

/// How a declaration is journaled (Phase 2852, D87): the argument and the
/// discharge's address, as the declaration's completed value.
module CompensationRecord =

    /// The tier's refusal of a served record that is not a declaration's.
    [<Literal>]
    let Malformed = "the journal's recorded compensation is not a declaration"

    /// The record of a declaration.
    let encode (compensation: Compensation) : Fuaran.Core.JVal =
        Fuaran.Core.JObj
            [ "argument", compensation.Argument
              "until",
              Fuaran.Core.JObj(
                  [ "capability", Fuaran.Core.JStr compensation.Until.Capability ]
                  @ (compensation.Until.Subject
                     |> Option.map (fun subject -> "subject", Fuaran.Core.JStr subject)
                     |> Option.toList)
              ) ]

    /// The argument and the discharge a record holds, or `Malformed`.
    let decode (recorded: Fuaran.Core.JVal) : Result<Fuaran.Core.JVal * Discharge, string> =
        match recorded with
        | Fuaran.Core.JObj [ "argument", argument; "until", Fuaran.Core.JObj until ] ->
            match until with
            | [ "capability", Fuaran.Core.JStr capability ] ->
                Ok(
                    argument,
                    { Capability = capability
                      Subject = None }
                )
            | [ "capability", Fuaran.Core.JStr capability; "subject", Fuaran.Core.JStr subject ] ->
                Ok(
                    argument,
                    { Capability = capability
                      Subject = Some subject }
                )
            | _ -> Error Malformed
        | _ -> Error Malformed

/// **What a durable run hands a witness's plan** (Phase 2222, D63): the run's
/// entry reader (D39), its derivation recorder (D47), its plan actor, its
/// refreshing reader (D86) and its compensation recorder (D87) — each
/// journaled at its ordinal under its own capability and served on a resume.
/// One record rather than one curried argument per recorder, so a witness that
/// reads, derives AND acts is built by one `Durable.runPlanning`, and a further
/// plan-phase recorder is a field rather than another `run*` — which is how
/// `Refresh` (Phase 2579, D86), `Compensate` (Phase 2852, D87) and
/// `ReadMany` (Phase 3072, D100) joined: the run's entry reads in a batch,
/// read through `Reads.Over(plan.Read, plan.ReadMany)` when typed.
type PlanRecorders =
    { Read: EntryReader
      Derive: DerivationRecorder
      Act: PlanActor
      Refresh: RefreshingReader
      Compensate: CompensationRecorder
      ReadMany: EntryBatchReader }

module PlanRecorders =

    /// The recorders outside a durable run: the live read, the derivation as
    /// made, the act performed, the refresh and then the read, the
    /// compensation accepted and never performed — nothing journaled, nothing
    /// served.
    let live: PlanRecorders =
        { Read = EntryReader.live
          Derive = DerivationRecorder.live
          Act = PlanActor.live
          Refresh = RefreshingReader.live
          Compensate = CompensationRecorder.live
          ReadMany = EntryBatchReader.live }


/// Indexed O(E) durable exit-compensation runner (Phase 3042, D96).
module internal DurableCompensation =

    /// THE EXIT (Phase 2852, D87; amended by Phase 3039, D95; O(E) indexed in
    /// Phase 3042, D96): every declared compensation the run did not discharge
    /// is performed, last declared first, each through the replay session's
    /// wrapper at its recorded ordinal or one past every step the journal holds.
    /// Answers the number of compensations the exit owed.
    let compensateOwed
        (journal: EffectJournal)
        (invocation: string)
        (compensators: Map<string, Compensator>)
        (session: DurableReplay.ReplaySession)
        : int =
        let index = Journal.JournalIndex(journal.Read invocation)
        let sortedSteps = index.SortedSteps()

        // Single O(S) pass in ascending step order to index:
        // (1) highest completed step per (capability, subject) for O(1) discharge lookup
        // (2) earliest recorded Compensate step per subject for O(1) ordinal lookup
        let maxCompletedByCapSubj =
            System.Collections.Generic.Dictionary<struct (string * string option), int>()

        let firstCompensateBySubj =
            System.Collections.Generic.Dictionary<string option, int>()

        for step in sortedSteps do
            let record = index.Steps[step]

            match record.State with
            | JournaledStep.Value _ -> maxCompletedByCapSubj[struct (record.Capability, record.Subject)] <- step
            | _ -> ()

            if
                record.Capability = CompensationRecorder.PerformedCapability
                && not (firstCompensateBySubj.ContainsKey record.Subject)
            then
                firstCompensateBySubj[record.Subject] <- step

        let discharged (declared: int) (until: Discharge) =
            match maxCompletedByCapSubj.TryGetValue(struct (until.Capability, until.Subject)) with
            | true, maxStep -> maxStep > declared
            | false, _ -> false

        let owed =
            [ for step in sortedSteps do
                  let record = index.Steps[step]

                  match record.Capability, record.Subject, record.State with
                  | capability, Some name, JournaledStep.Value recorded when
                      capability = CompensationRecorder.Capability
                      ->
                      let decoded = CompensationRecord.decode recorded

                      let stillOwed =
                          match decoded with
                          | Ok(_, until) -> not (discharged step until)
                          | Error _ -> true

                      if stillOwed then
                          yield step, name, decoded
                  | _ -> () ]
            |> List.rev

        let maxRecordedStep =
            if sortedSteps.Length = 0 then
                session.Cursor - 1
            else
                max (session.Cursor - 1) sortedSteps[sortedSteps.Length - 1]

        let mutable fresh = maxRecordedStep + 1

        for declared, name, record in owed do
            match record, Map.tryFind name compensators with
            | Ok(argument, _), Some compensator ->
                let subject = Some(sprintf "%s@%d" name declared)

                let step =
                    match firstCompensateBySubj.TryGetValue subject with
                    | true, recordedAt -> recordedAt
                    | false, _ ->
                        let step = fresh
                        fresh <- step + 1
                        step

                session.Cursor <- step
                session.ExitSteps.Add step

                let answered =
                    session.WrapAt
                        CompensationRecorder.PerformedCapability
                        subject
                        compensator.Idempotency
                        (fun () -> None)
                        (fun _ -> compensator.Perform argument)
                        (Fuaran.Core.JObj [])

                match answered with
                | Ok _ -> session.Compensated.Add step
                | Error _ when session.Retryable.Contains step || session.Indeterminate.Contains step -> ()
                | Error _ -> session.Uncompensated.Add name
            | _ -> session.Uncompensated.Add name

        List.length owed
