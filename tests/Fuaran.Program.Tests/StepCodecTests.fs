/// Phase 2832 — a closed step vocabulary gets its codec from ONE declaration
/// (`ProgramWire.steps`, over Core's `Codec` combinators; DECISIONS.md D82):
/// each case is its `$type` tag and its named, typed members, and the writer
/// and the strict reader both come from that declaration. Pinned here: a
/// seven-case vocabulary round-trips; a document whose members are in any
/// order decodes; an undeclared member and an unknown case are refused with
/// the classes the program wire names; and the verb witness, re-expressed on
/// the declaration, writes byte for byte what its hand-written codec wrote.
module Fuaran.Program.Tests.StepCodecTests

open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded

// ─── a seven-case vocabulary: string, integer, closed name set, nested list ──

[<RequireQualifiedAccess>]
type Gate =
    | Loaded
    | NotDraft
    | Requested

[<RequireQualifiedAccess>]
type Step =
    | Load of path: string
    | Require of Gate
    | Test of Gate
    | When of Gate * whenTrue: Step list * whenFalse: Step list
    | WriteLoaded of path: string
    | Append of path: string * line: string
    | Repeat of count: int * body: Step list

let private declared: Result<Codec<Step>, CodecDeclarationFault list> =
    let gate =
        match
            Codec.enum
                [ "loaded", Gate.Loaded
                  "not-draft", Gate.NotDraft
                  "requested", Gate.Requested ]
        with
        | Ok codec -> codec
        | Error faults -> failwithf "%A" faults

    ProgramWire.steps "Step" (fun step ->
        let steps = Codec.list step

        [ Codec.case
              "Load"
              (function
              | Step.Load path -> Some path
              | _ -> None)
              Step.Load
              (Codec.record id |> Codec.field "path" id Codec.string)
          Codec.case
              "Require"
              (function
              | Step.Require g -> Some g
              | _ -> None)
              Step.Require
              (Codec.record id |> Codec.field "gate" id gate)
          Codec.case
              "Test"
              (function
              | Step.Test g -> Some g
              | _ -> None)
              Step.Test
              (Codec.record id |> Codec.field "gate" id gate)
          Codec.case
              "When"
              (function
              | Step.When(g, t, f) -> Some(g, t, f)
              | _ -> None)
              Step.When
              (Codec.record (fun g t f -> g, t, f)
               |> Codec.field "gate" (fun (g, _, _) -> g) gate
               |> Codec.field "then" (fun (_, t, _) -> t) steps
               |> Codec.field "else" (fun (_, _, f) -> f) steps)
          Codec.case
              "WriteLoaded"
              (function
              | Step.WriteLoaded path -> Some path
              | _ -> None)
              Step.WriteLoaded
              (Codec.record id |> Codec.field "path" id Codec.string)
          Codec.case
              "Append"
              (function
              | Step.Append(path, line) -> Some(path, line)
              | _ -> None)
              Step.Append
              (Codec.record (fun path line -> path, line)
               |> Codec.field "path" fst Codec.string
               |> Codec.field "line" snd Codec.string)
          Codec.case
              "Repeat"
              (function
              | Step.Repeat(count, body) -> Some(count, body)
              | _ -> None)
              Step.Repeat
              (Codec.record (fun count body -> count, body)
               |> Codec.field "count" fst Codec.int
               |> Codec.field "body" snd steps) ])

let private codec: Codec<Step> =
    match declared with
    | Ok c -> c
    | Error faults -> failwithf "%A" faults

let private every: Step list =
    [ Step.Load "reports/q4.md"
      Step.Require Gate.Loaded
      Step.Test Gate.Requested
      Step.When(
          Gate.NotDraft,
          [ Step.WriteLoaded "archive/q4.md"; Step.Append("archive/index.md", "q4 é") ],
          [ Step.Repeat(2, [ Step.Test Gate.Loaded ]) ]
      )
      Step.WriteLoaded "archive/q4.md"
      Step.Append("log.txt", "line \"quoted\"\n")
      Step.Repeat(3, [ Step.When(Gate.Loaded, [], [ Step.Load "x" ]) ]) ]

let private refusedAs (expected: string) (result: Result<'T, WireRefusal>) (what: string) =
    match result with
    | Error refusal -> Expect.equal refusal.Class expected what
    | Ok _ -> failtestf "%s: decoded, expected a %s refusal" what expected

// ─── the verb witness's goldens, written by its hand codec before Phase 2832 ─

open Fuaran.Program.Tests.VerbDomain

/// One op per case of the verb's vocabulary, every nesting shape, with the
/// exact text the hand-written encoder produced for it before the codec was
/// re-expressed on the declaration.
let private verbGoldens: (FileOp * string) list =
    [ Read "a.txt", """{"$type":"Read","path":"a.txt"}"""
      Write("dir/b.md", "line \"quoted\"\nnext é"),
      "{\"$type\":\"Write\",\"content\":\"line \\\"quoted\\\"\\u000anext é\",\"path\":\"dir/b.md\"}"
      Delete "c", """{"$type":"Delete","path":"c"}"""
      Publish "site", """{"$type":"Publish","target":"site"}"""
      Retract "site", """{"$type":"Retract","target":"site"}"""
      Check(Exists "a.txt"), """{"$type":"Exists","path":"a.txt"}"""
      Check(Missing "z"), """{"$type":"Missing","path":"z"}"""
      Check(Refused { Code = "no"; Detail = "denied" }),
      """{"$type":"Refused","refusal":"{\"code\":\"no\",\"detail\":\"denied\"}"}"""
      Check(
          Raises
              { Class = OpRefusalClass.Refused
                Code = Some "gone"
                Detail = "the file is gone" }
      ),
      """{"$type":"Raises","refusal":"refused:gone: the file is gone"}"""
      Branch(Exists "a", [ Write("a", "x") ], [ Delete "b" ], Some(Missing "c")),
      """{"$type":"Branch","entry":"{\"$type\":\"Exists\",\"path\":\"a\"}","exit":"{\"$type\":\"Missing\",\"path\":\"c\"}","whenFalse":["{\"$type\":\"Delete\",\"path\":\"b\"}"],"whenTrue":["{\"$type\":\"Write\",\"content\":\"x\",\"path\":\"a\"}"]}"""
      Branch(Missing "a", [], [ Read "r" ], None),
      """{"$type":"Branch","entry":"{\"$type\":\"Missing\",\"path\":\"a\"}","exit":false,"whenFalse":["{\"$type\":\"Read\",\"path\":\"r\"}"],"whenTrue":[]}"""
      Times(3, [ Publish "t"; Check(Exists "q") ]),
      """{"$type":"Times","body":["{\"$type\":\"Publish\",\"target\":\"t\"}","{\"$type\":\"Exists\",\"path\":\"q\"}"],"count":3}"""
      ForEach([ JStr "x"; JInt 2; JObj [ "k", JBool true ] ], "p", [ Write("{p}.txt", "{p}") ]),
      """{"$type":"ForEach","body":["{\"$type\":\"Write\",\"content\":\"{p}\",\"path\":\"{p}.txt\"}"],"collection":["x",2,{"k":true}],"placeholder":"p"}"""
      Branch(Exists "o", [ Times(2, [ ForEach([ JStr "a" ], "e", [ Read "{e}" ]) ]) ], [], None),
      """{"$type":"Branch","entry":"{\"$type\":\"Exists\",\"path\":\"o\"}","exit":false,"whenFalse":[],"whenTrue":["{\"$type\":\"Times\",\"body\":[\"{\\\"$type\\\":\\\"ForEach\\\",\\\"body\\\":[\\\"{\\\\\\\"$type\\\\\\\":\\\\\\\"Read\\\\\\\",\\\\\\\"path\\\\\\\":\\\\\\\"{e}\\\\\\\"}\\\"],\\\"collection\\\":[\\\"a\\\"],\\\"placeholder\\\":\\\"e\\\"}\"],\"count\":2}"]}""" ]

[<Tests>]
let tests =
    testList
        "step vocabulary codec (Phase 2832)"
        [ test "a seven-case vocabulary round-trips, as a value and as the stream's text" {
              for step in every do
                  let written = ProgramWire.encodeWith codec step
                  Expect.isOk written "every case is written"

                  written
                  |> Result.bind (ProgramWire.decodeWith codec)
                  |> fun back -> Expect.equal back (Ok step) "the value reads back"

                  let text = ProgramWire.encodeText codec step
                  Expect.equal (ProgramWire.decodeText codec text) (Ok step) text
                  Expect.isTrue (text.StartsWith "{\"$type\":") "the discriminator is the program wire's"
          }

          test "the text is canonical: members sorted whatever the declaration order" {
              Expect.equal
                  (ProgramWire.encodeText codec (Step.When(Gate.Loaded, [ Step.Load "a" ], [])))
                  """{"$type":"When","else":[],"gate":"loaded","then":[{"$type":"Load","path":"a"}]}"""
                  "else, gate, then: ordinal order, never the declared then/else"
          }

          test "a document whose members are in any order decodes, at every depth" {
              let shuffled =
                  JObj
                      [ "then",
                        JArr
                            [ JObj [ "line", JStr "l"; "$type", JStr "Append"; "path", JStr "p" ]
                              JObj [ "body", JArr []; "count", JInt 1; "$type", JStr "Repeat" ] ]
                        "gate", JStr "not-draft"
                        "else", JArr []
                        "$type", JStr "When" ]

              Expect.equal
                  (ProgramWire.decodeWith codec shuffled)
                  (Ok(Step.When(Gate.NotDraft, [ Step.Append("p", "l"); Step.Repeat(1, []) ], [])))
                  "lookup is by name"

              Expect.equal
                  (ProgramWire.decodeText codec """{"path":"a","line":"b","$type":"Append"}""")
                  (Ok(Step.Append("a", "b")))
                  "the stream's reader too"
          }

          test "an undeclared member is refused as undeclared-member, nested or not" {
              refusedAs
                  RefusalClass.UndeclaredMember
                  (ProgramWire.decodeWith
                      codec
                      (JObj [ "$type", JStr "Load"; "path", JStr "a"; "capability", JStr "x" ]))
                  "at the root"

              refusedAs
                  RefusalClass.UndeclaredMember
                  (ProgramWire.decodeWith
                      codec
                      (JObj
                          [ "$type", JStr "Repeat"
                            "count", JInt 1
                            "body", JArr [ JObj [ "$type", JStr "Test"; "gate", JStr "loaded"; "x", JInt 0 ] ] ]))
                  "inside a nested step list"
          }

          test "an unknown case is refused as malformed-referenced-value, an absent tag as missing-member" {
              refusedAs
                  RefusalClass.MalformedReferencedValue
                  (ProgramWire.decodeWith codec (JObj [ "$type", JStr "Format"; "path", JStr "a" ]))
                  "a case outside the closed vocabulary"

              refusedAs
                  RefusalClass.MalformedReferencedValue
                  (ProgramWire.decodeWith codec (JObj [ "$type", JStr "Test"; "gate", JStr "draft" ]))
                  "a name outside a closed name set"

              refusedAs
                  RefusalClass.MissingMember
                  (ProgramWire.decodeWith codec (JObj [ "path", JStr "a" ]))
                  "no discriminator"

              refusedAs
                  RefusalClass.MissingMember
                  (ProgramWire.decodeWith codec (JObj [ "$type", JStr "Append"; "path", JStr "a" ]))
                  "a required member absent"

              refusedAs
                  RefusalClass.MissingMember
                  (ProgramWire.decodeWith codec (JObj [ "$type", JStr "Repeat"; "count", JStr "2"; "body", JArr [] ]))
                  "a member of the wrong kind"
          }

          test "the refusal crosses the stream's string channel with its class, and names no value found" {
              match ProgramWire.decodeText codec """{"$type":"Secret-Tag","path":"a"}""" with
              | Error reason ->
                  Expect.stringStarts reason (RefusalClass.MalformedReferencedValue + ": ") "the class leads"
                  Expect.isFalse (reason.Contains "Secret-Tag") "the tag found is not echoed"
              | Ok _ -> failtest "an unknown case decoded"
          }

          test "a declaration naming a tag twice is refused when built, not when used" {
              let twice =
                  ProgramWire.steps "Twice" (fun (_: Codec<string>) ->
                      [ Codec.case "A" Some id (Codec.record id |> Codec.field "a" id Codec.string)
                        Codec.case "A" Some id (Codec.record id |> Codec.field "b" id Codec.string) ])

              match twice with
              | Error faults -> Expect.contains faults (CodecDeclarationFault.RepeatedTag "A") "the repeated tag"
              | Ok _ -> failtest "a repeated tag was admitted"

              Expect.isOk declared "the seven-case declaration is admitted"
          }

          test "the verb witness on the declaration writes its goldens byte for byte, and reads them back" {
              for op, golden in verbGoldens do
                  Expect.equal (encodeOp op) golden "the hand codec's bytes"
                  Expect.equal (decodeOp golden) (Ok op) "read back"
          }

          test "the verb witness now refuses what its hand reader let through" {
              Expect.isError
                  (decodeOp """{"$type":"Read","path":"a","into":"b"}""")
                  "an undeclared member, which the hand reader ignored"

              Expect.isError (decodeOp """{"$type":"Format","path":"a"}""") "an unknown case"

              Expect.equal
                  (decodeOp
                      """{"whenTrue":[],"path":"x","$type":"Branch","exit":false,"whenFalse":[],"entry":"{\"path\":\"a\",\"$type\":\"Exists\"}"}"""
                   |> Result.isError)
                  true
                  "a branch carrying a member no branch declares"

              Expect.equal
                  (decodeOp
                      """{"whenTrue":[],"$type":"Branch","exit":false,"whenFalse":[],"entry":"{\"path\":\"a\",\"$type\":\"Exists\"}"}""")
                  (Ok(Branch(Exists "a", [], [], None)))
                  "shuffled members, nested text included"
          } ]
