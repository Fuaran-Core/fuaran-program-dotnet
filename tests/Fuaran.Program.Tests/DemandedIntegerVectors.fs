/// The demanded document's NEGATIVE-INTEGER vectors (DECISIONS.md D76).
///
/// A document is the same bytes on every host, and a host is a culture as much
/// as it is a runtime. Each vector here is a projection with its bytes written
/// out by hand beside it, a negative integer standing in a member that carries
/// one, because a negative integer is the one value whose platform spelling is
/// not one spelling: .NET's culture-sensitive number-to-string writes its sign
/// as the current culture does (U+2212 under `sv-SE`, U+061C before the sign
/// under `ar-SA`), and JavaScript's writes `-` whatever the locale.
///
/// SHARED, and Fable-clean so that it can be: the .NET suite holds the vectors
/// under each culture (`DemandedCultureTests`), and the Fable parity leg holds
/// the same vectors under node (`Fuaran.Program.Parity.Fable/Main.fs`). The
/// bytes are literals rather than an encoding taken on one host, so neither
/// host is the other's oracle.
module Fuaran.Program.Tests.DemandedIntegerVectors

open Fuaran.Core
open Fuaran.Program.Bounded

/// One vector: a projection, the bytes `Demanded.encode` writes for it, and
/// whether `Demanded.decode` reads those bytes back to it.
type Vector =
    {
        Name: string
        Projection: DemandedProjection
        Bytes: string
        /// `false` for a projection the document's own canonical form excludes:
        /// the encoder writes what it is given, and the reader refuses the
        /// bytes as `NotCanonical` — as a document it read, never as `NotJson`.
        ReadsBack: bool
    }

let private noServer: ServerDemand =
    { Effects = []
      Capabilities = []
      Functions = []
      Channels = []
      Reach = []
      Replay = []
      Undo = []
      Constraints = [] }

/// The declaration that found the defect: a floor of forty below, on a host
/// function's integer argument.
let floor: Vector =
    { Name = "a negative AtLeast limit"
      Projection =
        { Demanded.empty with
            Server =
                Some
                    { noServer with
                        Effects = [ "HostCall" ]
                        Functions =
                            [ { Function = "chill"
                                Capability = "host:chill" } ]
                        Constraints =
                            [ { Capability = "host:chill"
                                Clauses = [ ServerConstraintClause.AtLeast("celsius", -40) ] } ] } }
      Bytes =
        "{\"kind\":\"demanded\",\"version\":15,\"effects\":[],\"hostCalls\":[],\"stateNamespaces\":[],"
        + "\"opaqueHandlers\":[],\"iterations\":[],\"opaqueLeaves\":[],\"values\":[],\"quantities\":[],"
        + "\"closure\":{\"inside\":0,\"exits\":0,\"shareBasisPoints\":10000},"
        + "\"server\":{\"effects\":[\"HostCall\"],\"capabilities\":[],"
        + "\"functions\":[{\"function\":\"chill\",\"capability\":\"host:chill\"}],"
        + "\"channels\":[],\"reach\":[],\"replay\":[],\"undo\":[],"
        + "\"constraints\":[{\"capability\":\"host:chill\",\"clauses\":["
        + "{\"clause\":\"atLeast\",\"argument\":\"celsius\",\"limit\":-40}]}],"
        + "\"closure\":{\"inside\":0,\"exits\":1,\"shareBasisPoints\":0}}}"
      ReadsBack = true }

/// A negative integer in EVERY member the reader takes one in: an iteration's
/// ceiling, a replay and an undo reason's stage, and each integer of each
/// policy clause. Several are declarations no gate would admit under (a window
/// that is not positive is refused where it is judged); the document carries
/// what was declared, and what it carries is what is held here.
let everyMember: Vector =
    { Name = "a negative integer in every member that reads one back"
      Projection =
        { Demanded.empty with
            Iterations = [ { Collection = "rows"; Ceiling = -7 } ]
            Server =
                Some
                    { noServer with
                        Capabilities = [ "ApplyOps" ]
                        Replay =
                            [ { Handler = "settle"
                                Safety = "unknown"
                                Reasons =
                                  [ { Stage = -1
                                      Defect = "opaque-host-call" } ] } ]
                        Undo =
                            [ { Handler = "settle"
                                Undo = "unknown"
                                Reasons =
                                  [ { Stage = -2
                                      Defect = "opaque-host-call" } ] } ]
                        Constraints =
                            [ { Capability = "ApplyOps"
                                Clauses =
                                  [ ServerConstraintClause.Ceiling -64
                                    ServerConstraintClause.AtMost("count", -3)
                                    ServerConstraintClause.PerWindow(-4, -60)
                                    ServerConstraintClause.QuantityPerWindow("count", -5, -61)
                                    ServerConstraintClause.Dwell -62
                                    ServerConstraintClause.AtLeast("count", -40) ] } ] } }
      Bytes =
        "{\"kind\":\"demanded\",\"version\":15,\"effects\":[],\"hostCalls\":[],\"stateNamespaces\":[],"
        + "\"opaqueHandlers\":[],\"iterations\":[{\"collection\":\"rows\",\"ceiling\":-7}],"
        + "\"opaqueLeaves\":[],\"values\":[],\"quantities\":[],"
        + "\"closure\":{\"inside\":0,\"exits\":0,\"shareBasisPoints\":10000},"
        + "\"server\":{\"effects\":[],\"capabilities\":[\"ApplyOps\"],\"functions\":[],\"channels\":[],\"reach\":[],"
        + "\"replay\":[{\"handler\":\"settle\",\"safety\":\"unknown\","
        + "\"reasons\":[{\"stage\":-1,\"defect\":\"opaque-host-call\"}]}],"
        + "\"undo\":[{\"handler\":\"settle\",\"undo\":\"unknown\","
        + "\"reasons\":[{\"stage\":-2,\"defect\":\"opaque-host-call\"}]}],"
        + "\"constraints\":[{\"capability\":\"ApplyOps\",\"clauses\":["
        + "{\"clause\":\"ceiling\",\"bytes\":-64},"
        + "{\"clause\":\"atMost\",\"argument\":\"count\",\"limit\":-3},"
        + "{\"clause\":\"perWindow\",\"count\":-4,\"window\":-60},"
        + "{\"clause\":\"quantityPerWindow\",\"argument\":\"count\",\"quantity\":-5,\"window\":-61},"
        + "{\"clause\":\"dwell\",\"window\":-62},"
        + "{\"clause\":\"atLeast\",\"argument\":\"count\",\"limit\":-40}]}],"
        + "\"closure\":{\"inside\":1,\"exits\":0,\"shareBasisPoints\":10000}}}"
      ReadsBack = true }

/// A negative worst case. The canonical document has none (a quantity's worst
/// case is merged from zero upward), so the reader refuses these bytes; the
/// encoder still writes the integer it is given, and writes it as one.
let worstCase: Vector =
    { Name = "a negative worst case"
      Projection =
        { Demanded.empty with
            Quantities =
                [ { Name = "heater"
                    Unit =
                      match Unit.parse "h" with
                      | Ok hour -> hour
                      | Error refusal -> failwith ("the unit algebra does not read 'h': " + string refusal)
                    WorstCase = -9 } ] }
      Bytes =
        "{\"kind\":\"demanded\",\"version\":15,\"effects\":[],\"hostCalls\":[],\"stateNamespaces\":[],"
        + "\"opaqueHandlers\":[],\"iterations\":[],\"opaqueLeaves\":[],\"values\":[],"
        + "\"quantities\":[{\"name\":\"heater\",\"unit\":\"h\",\"worstCase\":-9}],"
        + "\"closure\":{\"inside\":0,\"exits\":0,\"shareBasisPoints\":10000},\"server\":null}"
      ReadsBack = false }

let vectors: Vector list = [ floor; everyMember; worstCase ]

/// What THIS host makes of one vector, as the reasons it does not hold — empty
/// where it does. It is the host's own encoder and the host's own reader, on
/// the bytes that encoder just wrote: the document a host cannot read back is
/// the one it wrote, so that is the one read.
let failuresOf (vector: Vector) : string list =
    let written = Demanded.encode vector.Projection

    [ if written <> vector.Bytes then
          yield
              vector.Name
              + ": the encoder wrote "
              + written
              + " where the vector records "
              + vector.Bytes

      match Demanded.decode written, vector.ReadsBack with
      | Ok read, true when read = vector.Projection -> ()
      | Ok _, true -> yield vector.Name + ": the bytes read back to a different projection"
      | Ok _, false -> yield vector.Name + ": the reader read a document its canonical form excludes"
      | Error failure, false when failure.Defect = DemandedDefect.NotCanonical -> ()
      | Error failure, _ ->
          yield
              vector.Name
              + ": the reader refused the bytes this host wrote, at '"
              + failure.Field
              + "': "
              + failure.Detail ]

/// Every vector, on this host.
let failures () : string list = vectors |> List.collect failuresOf
