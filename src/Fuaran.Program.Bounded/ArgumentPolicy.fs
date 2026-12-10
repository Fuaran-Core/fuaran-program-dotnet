namespace Fuaran.Program.Bounded

open Fuaran.Core

/// One clause of a capability's declared argument policy — the vocabulary a
/// host writes a bound in, and the one this document carries it in.
///
/// **A closed set of eleven, and the closure is the point**: this is what a
/// policy gate can decide about an effect's ARGUMENTS without interpreting a
/// payload, so a further kind is a deliberate widening of what the gate reasons
/// over rather than a new option on a record. The fourth, `DenyList`, was such a
/// widening (Phase 1975): "everything except these" has no allow-list spelling
/// that survives a run which creates the names it later addresses. The fifth,
/// `AtMost`, was another (Phase 1982): "at most N" has an allow-list spelling
/// only as the N+1 literals it permits. The last three — `PerWindow`,
/// `QuantityPerWindow` and `Dwell` (Phase 2260) — are the first clauses decided
/// from a STATE rather than from the effect alone: a limit over time, kept in
/// counters the store holds under the host-reserved prefix and judged against a
/// clock reading the host supplies once per invocation. `AtLeast` and
/// `Required` (Phase 2262, D55) close the two holes a device's interface met
/// first: a number had a ceiling and no floor, and an argument the effect never
/// named passed every clause vacuously, so "no duration given" read as "no
/// limit". `AllowPrefix` (Phase 2830, D80) is the eleventh: "anything under
/// `archive/`" has an allow-list spelling only over a universe read before the
/// run, the same staleness `DenyList` answered from the other side. Every number
/// here is a 32-bit integer, as every other number in this document is; a window
/// and a dwell are in the HOST CLOCK's unit, whatever unit the host reads it in.
///
/// **A clause is PRESENT or it is not; there is no "unconstrained" clause.** An
/// argument nobody allow-listed, a payload nobody bounded and a capability
/// nobody labelled are all expressed by silence, which is why this is a list of
/// what was declared rather than a record of nullable bounds. A host that never
/// declared a bound has not declared an empty one, and the two must not be one
/// shape with a blank in it.
[<RequireQualifiedAccess>]
type ServerConstraintClause =
    /// The values permitted for ONE named argument. The argument is named rather
    /// than positional because an effect's arguments are a declarative object,
    /// not a tuple — and because "which value did the host constrain" is what a
    /// deployer reading this is asking. An EMPTY permitted list is a real
    /// declaration ("this argument may carry nothing"), never an absent one.
    | AllowList of argument: string * permitted: string list
    /// A ceiling on the payload's canonical encoded size, in bytes.
    | Ceiling of bytes: int
    /// A disclosure label. CARRIED, never checked — it is a word for a deployer
    /// and an auditor, and inventing a meaning for it here would make it a
    /// policy nobody wrote.
    | Label of label: string
    /// The values REFUSED for one named argument (Phase 1975) — the complement
    /// of `AllowList`, and the shape of a domain's locked set: every value is
    /// admitted except the ones named. It exists because an allow-list can only
    /// say "everything except these" over a universe read BEFORE the run, and
    /// that universe is stale the moment a handler creates a name and then
    /// addresses it. Beside an allow-list on the same argument it composes as a
    /// lock over a writable set: a value either list excludes is refused, so a
    /// name on both is refused. An EMPTY refused list is a real declaration that
    /// refuses nothing, never an absent one.
    | DenyList of argument: string * refused: string list
    /// A ceiling on one named argument's INTEGER value (Phase 1982, the second
    /// witness's R2): every value under the argument must be an integer no
    /// greater than `limit`. A value that is not an integer is refused rather
    /// than ignored, because a bound a host declared on a number is not met by
    /// a value the gate cannot read as one. Vacuously true where the effect
    /// names nothing under the argument, on the allow-list's reading. A
    /// repeat's `count` is the case that motivated it: "at most 90 polls" used
    /// to be an allow-list of the 91 literals `0`..`90`.
    | AtMost of argument: string * limit: int
    /// At most `count` ADMISSIONS of the capability per `window` of the host
    /// clock (Phase 2260). Fixed windows anchored at the first admission: the
    /// `count`+1th inside a window is refused, the first past it opens a fresh
    /// one. A count of zero admits nothing.
    | PerWindow of count: int * window: int
    /// At most `quantity` of one named argument's INTEGER value, summed over
    /// the admissions of a `window` (Phase 2260): a cumulative cap, on the
    /// `AtMost` reading of a value — canonical decimal, and here non-negative,
    /// because a negative contribution would buy back a spent cap. An effect
    /// naming nothing under the argument contributes nothing.
    | QuantityPerWindow of argument: string * quantity: int * window: int
    /// At least `window` of the host clock between two admissions of the
    /// capability (Phase 2260): a minimum dwell. A decision inside it is
    /// refused; one at or past it is admitted on the other clauses' terms.
    | Dwell of window: int
    /// A floor on one named argument's INTEGER value (Phase 2262, D55): every
    /// value under the argument must be an integer no LESS than `limit`. On
    /// `AtMost`'s reading exactly — canonical decimal only, a value that does
    /// not read as an integer refused rather than ignored, and vacuously true
    /// where the effect names nothing under the argument. `AtLeast` and
    /// `AtMost` on one argument are Core's `intRange`, both ends inclusive.
    | AtLeast of argument: string * limit: int
    /// The named argument must be PRESENT (Phase 2262, D55): the effect names
    /// at least one value under it. The one clause that is not vacuous over an
    /// absent argument — opt-in, so every other clause keeps the allow-list's
    /// reading, and a host that wants "no duration given" refused rather than
    /// read as "no limit" says so here. It decides presence and nothing else:
    /// what the value may be is the other clauses' business.
    | Required of argument: string
    /// The values permitted for one named argument are those UNDER a declared
    /// prefix (Phase 2830, D80): a path bound, "anything under `archive/`".
    /// Every value under the argument must be under at least one prefix, on
    /// `ArgumentPolicy.underPrefix`'s reading — ordinal on the value exactly as
    /// the effect carries it, the prefix ending at a `/` so `archive` does not
    /// admit `archive-old/x`, and a value with a `..` segment refused rather
    /// than normalised. Vacuously true where the effect names nothing under the
    /// argument, on the allow-list's reading, and refused under the allow-list's
    /// token. An EMPTY list is a real declaration that admits no value.
    | AllowPrefix of argument: string * prefixes: string list

/// Why an effect's ARGUMENTS did not satisfy the policy declared for its
/// capability — the refusal the argument-policy check produces once the gate
/// has admitted the capability itself and gone on to look at what the effect
/// carries. Beside the clauses since Phase 2440 (D59), with the check that
/// produces it, so every placement and every leaf-gating witness refuses in
/// one vocabulary.
///
/// Every arm names the DECLARATION and never the value. That is the same rule
/// the denial DU keeps and it bites harder here, because an argument check is
/// the one place in this subsystem that reads a wire-supplied string: an
/// off-list refusal names the ARGUMENT the host constrained, never the value
/// found there, and an over-ceiling refusal names the host's LIMIT, never the
/// size measured. A measured size is not the payload, but it is a fact about it,
/// and this is not the seam to start conceding those at. The windowed arms
/// (Phase 2260) keep it: a refusal names the declared count, quantity, window
/// or dwell, never the clock reading or the counter it was judged against.
[<RequireQualifiedAccess>]
type ServerConstraintDefect =
    /// The effect carries a value for `argument` that the declared allow-list
    /// for that argument does not permit, or that a declared deny-list for it
    /// refuses (Phase 1975). One token for both, deliberately: the refusal names
    /// the argument the host constrained, and which list excluded the value is a
    /// fact about the value this type never carries.
    | OffList of argument: string
    /// The effect's declarative payload is larger than the declared ceiling.
    | OverCeiling of limit: int
    /// The capability's open window already holds the declared `count` of
    /// admissions (Phase 2260): this would be the `count`+1th.
    | OverWindow of count: int * window: int
    /// Admitting this effect's quantity under `argument` would take the
    /// window's sum past the declared `quantity` (Phase 2260).
    | OverQuantity of argument: string * quantity: int * window: int
    /// Less than the declared dwell has elapsed since the last admission
    /// (Phase 2260).
    | WithinDwell of window: int
    /// A windowed clause was declared and this placement cannot judge it
    /// (Phase 2260): `no-clock` where no host clock was supplied, `no-store`
    /// where there is no state channel to hold the counters, or
    /// `window-not-positive` where the declaration itself is unjudgeable. A
    /// bound nobody can judge admits nothing — the default-deny reading, and
    /// the reason the direct interpreter refuses a windowed clause outright.
    | Unjudgeable of reason: string
    /// A refusal the durable interpreter SERVED from its journal (Phase 2260):
    /// the token the recorded run refused with, carried whole so a resumed run
    /// reports exactly the refusal the dead run reported. Rendered as itself.
    | Recorded of token: string
    /// The effect names nothing under an argument the host declared `Required`
    /// (Phase 2262, D55). A token of its own rather than `OffList`'s, because
    /// "no value was given" and "the value given is not admitted" are different
    /// remedies for the program's author, and neither names a value.
    | Missing of argument: string

/// The three limits over TIME one capability declares (Phase 2260, D52) —
/// the windowed clauses of its argument policy, read together, because an
/// admission is counted only once EVERY clause has admitted it. `None` is a
/// clause nobody declared. A later clause of one kind REPLACES an earlier
/// one, on the terms `constrain` and a throttle already keep.
type WindowedLimit =
    {
        /// At most `count` admissions per `window`.
        Count: (int * int) option
        /// At most `quantity` of the named argument's value, summed per `window`.
        Quantity: (string * int * int) option
        /// At least `dwell` between admissions.
        Dwell: int option
    }

/// How a placement DECIDES a windowed limit (Phase 2260): asked once per
/// effect of a capability that declares one, after the stateless clauses
/// admitted it, with the capability, the limit as declared and the quantity
/// the effect carries under the declared argument (zero where it names
/// nothing). `WindowedLimiter.unjudgeable` is the default: a placement with no
/// clock refuses every windowed clause. The server's durable interpreter
/// supplies one that reads the clock once, reads the counters off the entry
/// store and journals every decision.
type WindowedLimiter = string -> WindowedLimit -> int64 -> Result<unit, ServerConstraintDefect>

module WindowedLimit =

    /// Nothing declared.
    let none: WindowedLimit =
        { Count = None
          Quantity = None
          Dwell = None }

    /// Fold a capability's clauses into its windowed limit, or `None` where no
    /// clause is windowed. A window or a dwell that is not positive is refused
    /// here, as `limit-unjudgeable:window-not-positive`: it is a declaration
    /// the gate could only read as "every instant is past the window", which
    /// would make the mildest-looking misdeclaration the most permissive.
    let ofClauses (clauses: ServerConstraintClause list) : Result<WindowedLimit option, ServerConstraintDefect> =
        let positive (window: int) (next: unit -> Result<WindowedLimit, ServerConstraintDefect>) =
            if window > 0 then
                next ()
            else
                Error(ServerConstraintDefect.Unjudgeable "window-not-positive")

        clauses
        |> List.fold
            (fun (state: Result<WindowedLimit option, ServerConstraintDefect>) clause ->
                state
                |> Result.bind (fun declared ->
                    let limit = declared |> Option.defaultValue none

                    match clause with
                    | ServerConstraintClause.PerWindow(count, window) ->
                        positive window (fun () ->
                            Ok
                                { limit with
                                    Count = Some(count, window) })
                        |> Result.map Some
                    | ServerConstraintClause.QuantityPerWindow(argument, quantity, window) ->
                        positive window (fun () ->
                            Ok
                                { limit with
                                    Quantity = Some(argument, quantity, window) })
                        |> Result.map Some
                    | ServerConstraintClause.Dwell window ->
                        positive window (fun () -> Ok { limit with Dwell = Some window })
                        |> Result.map Some
                    | ServerConstraintClause.AllowList _
                    | ServerConstraintClause.Ceiling _
                    | ServerConstraintClause.Label _
                    | ServerConstraintClause.DenyList _
                    | ServerConstraintClause.AtMost _
                    | ServerConstraintClause.AtLeast _
                    | ServerConstraintClause.Required _
                    | ServerConstraintClause.AllowPrefix _ -> Ok declared))
            (Ok None)

module WindowedLimiter =

    /// A placement that cannot judge a windowed clause refuses it. The
    /// DEFAULT: a host that supplied no clock has declared a bound nobody can
    /// read, and admitting it would be the one failure a limit must not have.
    let unjudgeable: WindowedLimiter =
        fun _ _ _ -> Error(ServerConstraintDefect.Unjudgeable "no-clock")

/// The argument-policy CHECK (Phase 2440, D59): a declared clause list against
/// what one effect carries, decided to admit or the named defect. It lives
/// beside the clauses because it is a pure function of them and of the
/// arguments, so the server placement and any leaf-gating witness — a
/// constrained host, a browser host, a second-language port — call ONE check
/// rather than each re-implementing it. The server's
/// `ServerArgumentPolicy.check` reads an effect into this module's inputs (its
/// arguments, its payload size) and calls `check` with the registry's limiter.
///
/// What it is GIVEN rather than what it reads: the effect's `(argument, value)`
/// pairs, in the effect's order, and its declarative payload's size in bytes of
/// its canonical encoding. Reading those off an effect is the placement's
/// business, because only the placement knows its effect vocabulary;
/// `ofObject` is the one reading every placement shares, a host call's flat
/// argument object.
module ArgumentPolicy =

    /// An argument's value read as an integer, in its CANONICAL decimal
    /// spelling only (Phase 1982): an optional minus sign and digits, no sign
    /// on zero, no leading zero, no whitespace, at most eighteen digits. A
    /// second spelling of one number would let a value pass the bound under
    /// one reading and reach the performer under another, so anything else is
    /// not an integer here. Written out rather than parsed by the platform so
    /// it reads the same under Fable.
    let integerOf (value: string) : int64 option =
        let negative = value.StartsWith "-"
        let digits = if negative then value.Substring 1 else value

        if
            digits.Length = 0
            || digits.Length > 18
            || not (digits |> Seq.forall (fun c -> c >= '0' && c <= '9'))
            || (digits.Length > 1 && digits.[0] = '0')
            || (negative && digits = "0")
        then
            None
        else
            let magnitude =
                digits |> Seq.fold (fun acc c -> acc * 10L + int64 (int c - int '0')) 0L

            Some(if negative then -magnitude else magnitude)

    /// A host call's arguments, as `(argument, value)` pairs: the object's
    /// top-level string AND integer members, the integer as its decimal text
    /// (Phase 1982) — an `AtMost` declared on a numeric argument must see the
    /// number, and a clause that could not see it would pass vacuously over
    /// exactly the value it bounds. A boolean, a float or a nested value is not
    /// read as an argument, and a value that is not an object names nothing.
    let ofObject (arguments: JVal) : (string * string) list =
        match arguments with
        | JObj members ->
            members
            |> List.choose (fun (key, value) ->
                match value with
                | JStr text -> Some(key, text)
                | JInt number -> Some(key, string number)
                | _ -> None)
        | _ -> []

    /// The value clauses' one reading (Phase 2830 gathered it from the four
    /// clauses that spelled it apart): VACUOUSLY TRUE when the effect carries no
    /// value under `argument`, and every value it does carry there must satisfy
    /// `admits`. A clause bounds what the effect REACHES under that name, and an
    /// effect naming nothing there reaches nothing there; a host that wants the
    /// argument mandatory declares `Required`. The refusal is the allow-list's
    /// token, naming the argument and never the value.
    let private everyValue
        (arguments: (string * string) list)
        (argument: string)
        (admits: string -> bool)
        : Result<unit, ServerConstraintDefect> =
        if arguments |> List.forall (fun (name, value) -> name <> argument || admits value) then
            Ok()
        else
            Error(ServerConstraintDefect.OffList argument)

    /// The integer bounds' one reading (Phase 1982; Phase 2262 gave it its
    /// second clause): the allow-list's reading over a number — vacuously true
    /// when the effect names nothing under the argument, and every value it
    /// does name must read as an integer `admits` accepts. A value that does
    /// not read as one is refused under the allow-list's token, which names
    /// the argument and never the value.
    let private everyInteger
        (arguments: (string * string) list)
        (argument: string)
        (admits: int64 -> bool)
        : Result<unit, ServerConstraintDefect> =
        everyValue arguments argument (fun value ->
            match integerOf value with
            | Some n -> admits n
            | None -> false)

    /// Whether `value` is UNDER `prefix` (Phase 2830, D80) — `AllowPrefix`'s
    /// reading, written out once so every placement and every port matches one
    /// rule. Three parts, each a protection:
    ///
    /// - **Ordinal, on the value exactly as the effect carries it.** No case
    ///   folding, no Unicode normalisation, no percent-decoding and no
    ///   separator conversion: a second spelling of one path would let it pass
    ///   the bound under one reading and reach the performer under another, the
    ///   argument `integerOf` makes for a number.
    /// - **The prefix ends at a separator.** `archive` and `archive/` both admit
    ///   `archive/x`; neither admits `archive-old/x`. A prefix not ending in `/`
    ///   also admits the value equal to it, the directory itself. An EMPTY
    ///   prefix admits nothing: a bound with no extent is not "everything".
    /// - **A `..` segment is refused, never normalised.** Any value with a
    ///   segment equal to `..`, split on `/` or on `\` (a performer on a host
    ///   that reads `\` as a separator would otherwise be handed an escape), is
    ///   under no prefix. Resolving it would make the gate a path resolver whose
    ///   answer the performer's own resolution need not share.
    let underPrefix (prefix: string) (value: string) : bool =
        let traverses =
            value.Split([| '/'; '\\' |]) |> Array.exists (fun segment -> segment = "..")

        not traverses
        && prefix.Length > 0
        && value.Length >= prefix.Length
        && value.Substring(0, prefix.Length) = prefix
        && (prefix.[prefix.Length - 1] = '/'
            || value.Length = prefix.Length
            || value.[prefix.Length] = '/')

    /// Check one effect's arguments against one declared clause.
    ///
    /// `Label` decides NOTHING and admits everything, deliberately: it is a word
    /// for a deployer and an auditor, and a check that invented a meaning for it
    /// would be enforcing a policy nobody wrote. The windowed clauses decide
    /// nothing here either: `check` decides them together, after every
    /// stateless clause, through the limiter it is given.
    let private checkClause
        (arguments: (string * string) list)
        (payloadBytes: int)
        (clause: ServerConstraintClause)
        : Result<unit, ServerConstraintDefect> =
        match clause with
        | ServerConstraintClause.AllowList(argument, permitted) ->
            // Vacuously true over an absent argument, on `everyValue`'s reading.
            everyValue arguments argument (fun value -> List.contains value permitted)
        | ServerConstraintClause.Ceiling limit ->
            if payloadBytes <= limit then
                Ok()
            else
                Error(ServerConstraintDefect.OverCeiling limit)
        | ServerConstraintClause.Label _ -> Ok()
        | ServerConstraintClause.DenyList(argument, refused) ->
            // Phase 1975 — the complement of the allow-list, on the SAME reading:
            // vacuously true when the effect carries no value under this
            // argument, because a deny-list bounds what the effect reaches
            // there and an effect naming nothing there reaches nothing there.
            // What it does NOT need is a universe: a name the handler created
            // during this run is admitted unless the list names it, which is
            // the case an allow-list over the names that existed before the run
            // refuses.
            everyValue arguments argument (fun value -> not (List.contains value refused))
        | ServerConstraintClause.AtMost(argument, limit) -> everyInteger arguments argument (fun n -> n <= int64 limit)
        | ServerConstraintClause.AtLeast(argument, limit) ->
            // Phase 2262 — `AtMost`'s reading with the other end bounded.
            everyInteger arguments argument (fun n -> n >= int64 limit)
        | ServerConstraintClause.Required argument ->
            // Phase 2262 — the one clause NOT vacuous over an absent argument,
            // and it decides presence alone: a present value is the other
            // clauses' to judge, so `Required` beside a floor refuses an
            // absent value here and a low one there, each under its own token.
            if arguments |> List.exists (fun (name, _) -> name = argument) then
                Ok()
            else
                Error(ServerConstraintDefect.Missing argument)
        | ServerConstraintClause.AllowPrefix(argument, prefixes) ->
            // Phase 2830 — the allow-list's reading over a path: every value
            // under the argument must be under one declared prefix.
            everyValue arguments argument (fun value ->
                prefixes |> List.exists (fun prefix -> underPrefix prefix value))
        | ServerConstraintClause.PerWindow _
        | ServerConstraintClause.QuantityPerWindow _
        | ServerConstraintClause.Dwell _ -> Ok()

    /// The quantity an effect carries under `argument`, summed (Phase 2260):
    /// every value under the argument must read as a NON-NEGATIVE canonical
    /// integer, on `AtMost`'s reading and one bound tighter — a negative
    /// contribution would buy back a spent cap. An effect naming nothing under
    /// the argument carries zero. A value that does not read is refused under
    /// the argument's name, never the value.
    let quantityOf (arguments: (string * string) list) (argument: string) : Result<int64, ServerConstraintDefect> =
        arguments
        |> List.filter (fun (name, _) -> name = argument)
        |> List.fold
            (fun (sum: Result<int64, ServerConstraintDefect>) (_, value) ->
                sum
                |> Result.bind (fun total ->
                    match integerOf value with
                    | Some n when n >= 0L -> Ok(total + n)
                    | _ -> Error(ServerConstraintDefect.OffList argument)))
            (Ok 0L)

    /// Check what one effect of `capability` carries against the clauses
    /// declared for it, in the order they are declared, reporting the FIRST
    /// that refuses — then, where the clauses declare a limit over time (Phase
    /// 2260), the windowed clauses together, through `limiter`. Last
    /// deliberately: a limiter COUNTS an admission, and an effect a stateless
    /// clause refuses was never admitted. A placement with no clock passes
    /// `WindowedLimiter.unjudgeable`, which refuses every windowed clause; an
    /// effect whose clauses declare nothing windowed never reaches the limiter.
    ///
    /// A deny-list and an allow-list on ONE argument compose as a domain gate
    /// composes a lock over a writable set — the lock wins, so a value on both
    /// is refused — and that holds whatever order a host declared them in: each
    /// clause must admit every value, so a value either one excludes is refused,
    /// and both refuse with the same `OffList argument`. Declaration order
    /// decides only WHICH defect a value failing clauses of DIFFERENT kinds is
    /// reported under — a `Ceiling` declared before a `DenyList` is reported
    /// first, and after it, second.
    ///
    /// An empty clause list admits: the fold is vacuous, and "unconstrained"
    /// needs no arm of its own anywhere in this module.
    let check
        (limiter: WindowedLimiter)
        (capability: string)
        (clauses: ServerConstraintClause list)
        (arguments: (string * string) list)
        (payloadBytes: int)
        : Result<unit, ServerConstraintDefect> =
        clauses
        |> List.fold
            (fun state clause -> state |> Result.bind (fun () -> checkClause arguments payloadBytes clause))
            (Ok())
        |> Result.bind (fun () -> WindowedLimit.ofClauses clauses)
        |> Result.bind (fun windowed ->
            match windowed with
            | None -> Ok()
            | Some limit ->
                (match limit.Quantity with
                 | Some(argument, _, _) -> quantityOf arguments argument
                 | None -> Ok 0L)
                |> Result.bind (fun quantity -> limiter capability limit quantity))

    /// The refusal as the outcome document carries it: a closed token naming the
    /// CLAUSE that refused and the host's own declaration, never the value or the
    /// size that met it. Log-safe on exactly the terms a denial is.
    let describe (defect: ServerConstraintDefect) : string =
        match defect with
        | ServerConstraintDefect.OffList argument -> "argument-not-allowed:" + argument
        | ServerConstraintDefect.OverCeiling limit -> "payload-over-ceiling:" + string limit
        | ServerConstraintDefect.OverWindow(count, window) ->
            "admissions-over-window:" + string count + "/" + string window
        | ServerConstraintDefect.OverQuantity(argument, quantity, window) ->
            "quantity-over-window:" + argument + ":" + string quantity + "/" + string window
        | ServerConstraintDefect.WithinDwell window -> "within-dwell:" + string window
        | ServerConstraintDefect.Unjudgeable reason -> "limit-unjudgeable:" + reason
        | ServerConstraintDefect.Recorded token -> token
        | ServerConstraintDefect.Missing argument -> "argument-required:" + argument
