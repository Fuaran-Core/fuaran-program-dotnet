/// Phase 3032 (D104) — the step price charges every node, an `Each` is priced
/// without being expanded, and a document whose LOWERED form passes a ceiling
/// is refused at the decoder before anything lowers it.
///
/// Three regressions, each seen red before the change:
///
///  (a) `Repeat(1024, Each(1024, Seq []))` priced at ONE step while its run
///      walks a million empty iterations: an empty composition cost nothing.
///  (b) a 2 KB document of four nested `Each`es: pricing it lowered every
///      element of every level (220^4 bodies) before any ceiling was compared,
///      and the decoder admitted it, so every walk that lowers an `Each`
///      downstream (the demanded projection, the replay classification, the
///      outline) met it unbounded.
///  (c) a negative operand: `satAdd` / `satMul` clamped only from above, so a
///      negative `Walk.Cost` priced a node BELOW nothing and paid for its
///      neighbours, and a product below `Int32.MinValue` wrapped.
module Fuaran.Program.Tests.ExpansionCapTests

open System
open System.Threading.Tasks
open Expecto
open Fuaran.Core
open Fuaran.Program.Bounded
open Fuaran.Program.Server
open Fuaran.Program.Tests.ToyDomain

/// Run `work` on its own thread under a wall-clock bound, and answer its
/// result with the bytes that thread allocated. A run past the bound FAILS the
/// test rather than hanging it: the defect this suite pins is unbounded work,
/// so a test that waited for it would be the defect.
let private bounded (seconds: float) (what: string) (work: unit -> 'T) : 'T * int64 =
    let task =
        Task.Run(fun () ->
            let before = GC.GetAllocatedBytesForCurrentThread()
            let result = work ()
            result, GC.GetAllocatedBytesForCurrentThread() - before)

    if task.Wait(TimeSpan.FromSeconds seconds) then
        task.Result
    else
        failtestf "%s did not finish within %.0f s: the work is not bounded by the document's size" what seconds

/// The memory a pre-expansion answer may allocate: the declared tree is a few
/// hundred nodes, so anything near a megabyte is expansion.
let private allocationBound = 4L * 1024L * 1024L

let private oneElement = JInt 1

/// Four `Each`es, each over `width` literal elements, around a one-minute beep.
let private nested (width: int) : ToyAction =
    let collection = List.replicate width oneElement

    let rec go depth =
        if depth = 0 then
            Beep 1
        else
            ForEach(collection, sprintf "p%d" depth, go (depth - 1))

    go 4

/// The bomb as a wire document: the toy's own spelling, canonical bytes.
let private bombWidth = 220

let private bombJson: string =
    ToyWire.encodeAction (nested bombWidth) |> ProgramWire.render

let private cascade (action: ToyAction) : int = Budget.actionCascadeCost witness action

/// The toy witness with its action codec wired, so the handler decoder reads
/// the toy's documents.
let private decoding: FullWitness<ToyNode, ToyAction, ToyExpr, ToyStore, ToyOp, ToyEffect> =
    { witness with
        Dispatch =
            { witness.Dispatch with
                Action =
                    { witness.Dispatch.Action with
                        Decode = ToyWire.decodeAction } } }

let private handlerWith (action: string) : string =
    """{"$type":"Handler","name":"bomb","stages":[{"$type":"Compute","action":"""
    + action
    + "}]}"

let private emptyCompositions =
    testList
        "every node costs at least one step (a)"
        [ test "an empty sequence is priced one step, not nothing" {
              Expect.equal (cascade (Seq [])) 1 "an empty sequence still takes its step"
          }

          test "an iteration over nothing is priced as its lowered form, an empty sequence" {
              Expect.equal (cascade (ForEach([], "x", Beep 1))) 1 "Each [] lowers to Seq [], one step"
          }

          test "Repeat(1024, Each(1024, Seq [])) charges every iteration" {
              let action =
                  Times(Bound.Literal 1024, ForEach(List.replicate 1024 oneElement, "x", Seq []))

              let price, _ = bounded 10.0 "pricing the empty-body loop" (fun () -> cascade action)
              // 1 for the repeat's bound + 1024 × (1024 elements × 1 step each).
              Expect.equal price (1 + 1024 * 1024) "a million empty iterations are a million steps"

              Expect.isGreaterThan
                  price
                  InteractionBudget.defaults.MaxActions
                  "the default budget refuses the loop it used to price at one step"
          }

          test "a sequence of empty sequences charges each member" {
              Expect.equal (cascade (Seq [ Seq []; Seq [] ])) 2 "two empty members, two steps"
          } ]

let private expansionBomb =
    testList
        "a nested Each is priced and refused without being expanded (b)"
        [ test "the bomb is a 2 KB document" {
              Expect.isLessThanOrEqual bombJson.Length 2048 "the payload the shard names fits in 2 KB"
          }

          test "the step price is answered in O(document) time and memory, saturated" {
              let price, allocated =
                  bounded 5.0 "pricing the 2 KB bomb" (fun () -> cascade (nested bombWidth))

              Expect.equal price Int32.MaxValue "220^4 steps saturates the price"
              Expect.isLessThan allocated allocationBound "pricing allocated no lowered element"
          }

          test "the lowered size is answered without lowering, and is past the ceiling" {
              let size, allocated =
                  bounded 5.0 "measuring the bomb's lowered size" (fun () ->
                      Budget.loweredSize witness.Dispatch.Action (nested bombWidth))

              Expect.isGreaterThan size Budget.maxLoweredActions "the bomb lowers past the ceiling"
              Expect.isLessThan allocated allocationBound "measuring allocated no lowered element"
          }

          test "the lowered size of a small iteration is exactly its lowered node count" {
              // Each over 3 lowers to a sequence (1) of three Seq [ beep; hush ] (3 each).
              let action = ForEach([ JInt 1; JInt 2; JInt 3 ], "x", Seq [ Beep 1; Hush ])
              Expect.equal (Budget.loweredSize witness.Dispatch.Action action) 10 "1 + 3 × 3"
          }

          test "the quantity walks answer the bomb without lowering it, at the saturated worst case" {
              let (worst, declared), allocated =
                  bounded 5.0 "pricing the bomb's quantities" (fun () ->
                      let action = nested bombWidth

                      Budget.quantityCost witness beepMinutes minute action, Budget.declaredQuantities witness action)

              Expect.equal worst Int32.MaxValue "past the lowering ceiling the worst case is the bound"
              Expect.equal declared [ beepMinutes, minute ] "the pairs are read off the declared form"
              Expect.isLessThan allocated allocationBound "no lowered element was built"
          }

          test "siblings each under the ceiling are measured together, never lowered past it" {
              // Two iterations of 1 024 elements over a 40-beep body: each lowers
              // to 41 985 nodes, under the ceiling; together they pass it.
              let half =
                  ForEach(List.replicate 1024 oneElement, "x", Seq(List.replicate 39 (Beep 1)))

              let action = Seq [ half; half ]

              Expect.isLessThan
                  (Budget.loweredSize witness.Dispatch.Action half)
                  Budget.maxLoweredActions
                  "each half fits"

              Expect.isGreaterThan
                  (Budget.loweredSize witness.Dispatch.Action action)
                  Budget.maxLoweredActions
                  "the pair does not"

              let worst, allocated =
                  bounded 5.0 "pricing the pair" (fun () -> Budget.quantityCost witness beepMinutes minute action)

              Expect.equal worst Int32.MaxValue "past the ceiling, priced at the bound"
              Expect.isLessThan allocated allocationBound "neither half was lowered"
              Expect.equal (Budget.quantityCost witness beepMinutes minute half) (1024 * 39) "one half is exact"
          }

          test "the shape check refuses the bomb as limit-exceeded, naming loweredActions" {
              let action =
                  match ProgramWire.parseDocument bombJson |> Result.bind ToyWire.decodeAction with
                  | Ok action -> action
                  | Error refusal -> failtestf "the bomb did not decode as an action: %A" refusal

              let verdict, allocated =
                  bounded 5.0 "the shape check" (fun () ->
                      ProgramWire.checkActionShape witness.Dispatch.Action "action" 0 action)

              match verdict with
              | Ok _ -> failtest "the shape check admitted a document lowering to 220^4 bodies"
              | Error refusal ->
                  Expect.equal refusal.Class RefusalClass.LimitExceeded "refused for the class"

                  Expect.equal
                      refusal.Detail
                      ("limit loweredActions of "
                       + string Budget.maxLoweredActions
                       + " exceeded at action")
                      "the limit, its value and where, never the document"

              Expect.isLessThan allocated allocationBound "refused before anything lowered"
          }

          test "the handler decoder refuses the bomb at its stage, in milliseconds" {
              let verdict, _ =
                  bounded 5.0 "decoding the bomb handler" (fun () ->
                      HandlerWire.decodeHandler decoding (handlerWith bombJson))

              match verdict with
              | Ok _ -> failtest "the handler decoder admitted the bomb"
              | Error refusal ->
                  Expect.equal refusal.Class RefusalClass.LimitExceeded "refused for the class"

                  Expect.equal
                      refusal.Detail
                      ("limit loweredActions of "
                       + string Budget.maxLoweredActions
                       + " exceeded at stages[0].action")
                      "addressed at the stage"
          }

          test "an iteration under the ceiling still decodes" {
              let fine =
                  ToyWire.encodeAction (ForEach([ JInt 1; JInt 2 ], "x", Beep 1))
                  |> ProgramWire.render

              Expect.isOk (HandlerWire.decodeHandler decoding (handlerWith fine)) "a small Each is admitted"
          } ]

let private negativeCosts =
    testList
        "a negative operand never prices below nothing, and never wraps (c)"
        [ test "satAdd reads a negative operand as nothing" {
              Expect.equal (Budget.satAdd 5 -3) 5 "a cost is a count: -3 is priced as 0"
              Expect.equal (Budget.satAdd Int32.MinValue -1) 0 "no wrap to Int32.MaxValue below the range"
              Expect.equal (Budget.satAdd Int32.MaxValue 1) Int32.MaxValue "still saturates above"
          }

          test "satMul reads a negative operand as nothing" {
              Expect.equal (Budget.satMul -65537 65536) 0 "no truncation of a product below Int32.MinValue"
              Expect.equal (Budget.satMul -1 -1) 0 "two negatives are two nothings, not a positive"
              Expect.equal (Budget.satMul 65536 65536) Int32.MaxValue "still saturates above"
          }

          test "a node whose walk cost is negative still costs its one step" {
              let negative =
                  { witness with
                      Walk = { witness.Walk with Cost = fun _ -> -5 } }

              let tree: ToyNode =
                  { Id = "root"
                    Label = Const(JStr "root")
                    Handlers = []
                    Children =
                      [ for i in 1..3 ->
                            { Id = sprintf "kid%d" i
                              Label = Const(JStr "kid")
                              Handlers = []
                              Children = [] } ] }

              Expect.equal (Budget.treeCost negative 1_000 tree) 4 "four nodes, one each; nothing paid back"
          }

          test "a negative repeat bound still prices its one step, never below it" {
              Expect.equal (cascade (Times(Bound.Literal -4, Seq [ Beep 1; Beep 2 ]))) 1 "the bound's step"
          } ]

[<Tests>]
let tests =
    testList "Expansion cap and every-node pricing (Phase 3032)" [ emptyCompositions; expansionBomb; negativeCosts ]
