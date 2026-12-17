/// Purpose: repros for the --realsig+/-O closure-hosting failure modes reported on
/// PR #20880 (review pullrequestreview-6113084876). Every case below is the reviewer's
/// exact shape; the tests require that the program compiles, runs to completion, and
/// produces verifiable IL. The reported failures are runtime crashes under --realsig+
/// --optimize+:
///
///  1. Object-expression closure registered against the implemented interface
///     -> InvalidProgramException.
///  2. Unregistered TLR closure hosted on a generic class via a non-generic type ref
///     -> InvalidOperationException (two shapes: an object-expression member holding a
///     `let rec`, and an [<InlineIfLambda>] member argument holding a `let rec`).
///  3. The same shape across assemblies (a realsig+ library consumed by a realsig+ exe)
///     -> InvalidOperationException.
///
/// Verification policy: compile + run + IL-verify only (validity, not IL content), per
/// the review discussion; no .bsl baselines are generated.
namespace EmittedIL.RealInternalSignature

open Xunit
open FSharp.Test
open FSharp.Test.Compiler

module Regression_Realsig_types =

    let private compileWithFlags realsig optimize source =
        FSharp source
        |> withRealInternalSignature realsig
        |> asExe
        |> withOptimization optimize
        |> ignoreWarnings

    /// What: an object expression implementing the GENERIC interface `IMy<'X>`; the
    /// interface member body contains a non-rec closure `g` capturing `seed` (from the
    /// enclosing generic function) and `x` (the member's argument), used via
    /// `List.map`.
    /// Why: the reviewer reports this shape as InvalidProgramException under --realsig+
    /// -O: the object-expression closure gets registered against the implemented
    /// interface. The generic-instantiation mismatch between the registered closure and
    /// its use site is what breaks codegen.
    /// Breaks if: the closure registration/hosting for object-expression members of
    /// generic interfaces is wrong under --realsig+ --optimize+ (InvalidProgramException
    /// at first invocation).
    [<Theory; InlineData(true, true); InlineData(true, false); InlineData(false, true); InlineData(false, false)>]
    let ``Object-expression closure in generic interface member runs`` (realsig: bool, optimize: bool) =
        let src = """
type IMy<'X> = abstract M : 'X -> int
let make (seed: 'a) =
    { new IMy<'a> with
        member _.M x = let g y = (y, seed, x) in [1] |> List.map g |> List.length }
printfn "%d" ((make 1).M 2)
"""
        src
        |> compileWithFlags realsig optimize
        |> compileAndRun
        |> shouldSucceed
        |> verifyPEFileWithSystemDlls
        |> shouldSucceed
        |> ignore

    /// What: a NON-generic interface `IMy` implemented by an object expression inside a
    /// GENERIC class `C<'T>`; the interface member body holds a `let rec go` (TLR) that
    /// captures the class constructor argument `seed`.
    /// Why: the reviewer reports InvalidOperationException under --realsig+ -O: the
    /// unregistered TLR closure is hosted on a generic class via a non-generic type ref,
    /// so the hosting/instantiation bookkeeping disagrees about the typars.
    /// Breaks if: TLR closures in object-expression members hosted on generic classes are
    /// mis-registered under --realsig+ --optimize+ (InvalidOperationException at first
    /// invocation).
    [<Theory; InlineData(true, true); InlineData(true, false); InlineData(false, true); InlineData(false, false)>]
    let ``TLR closure via non-generic interface member runs`` (realsig: bool, optimize: bool) =
        let src = """
type IMy = abstract M : unit -> int
type C<'T>(seed: int) =
    member _.Make() =
        { new IMy with
            member _.M () =
                let rec go n = if n = 0 then seed else go (n - 1) + 1
                go 3 }
printfn "%d" ((C<string>(1).Make()).M ())
"""
        src
        |> compileWithFlags realsig optimize
        |> compileAndRun
        |> shouldSucceed
        |> verifyPEFileWithSystemDlls
        |> shouldSucceed
        |> ignore

    /// What: an [<InlineIfLambda>] generic function `countIf` (holding a `let rec go` TLR
    /// over the list) invoked from a GENERIC class member `G<'T>.C`; the inline argument
    /// `p` is a lambda closing over nothing, but the rec must be lifted/hosted correctly
    /// for the instantiation `G([1;2;3])`.
    /// Why: the reviewer reports the same InvalidOperationException class as above under
    /// --realsig+ -O, triggered through the inline-if-lambda path instead of an object
    /// expression.
    /// Breaks if: TLR lifting of [<InlineIfLambda>] arguments used inside generic class
    /// members is wrong under --realsig+ --optimize+.
    [<Theory; InlineData(true, true); InlineData(true, false); InlineData(false, true); InlineData(false, false)>]
    let ``InlineIfLambda TLR closure via generic class member runs`` (realsig: bool, optimize: bool) =
        let src = """
module M =
    let inline countIf ([<InlineIfLambda>] f: 'a -> bool) (xs: 'a list) =
        let rec go acc l = match l with [] -> acc | h :: t -> go (if f h then acc + 1 else acc) t
        go 0 xs
type G<'T>(xs: 'T list) =
    member _.C(p) = M.countIf p xs
printfn "%d" (G([1;2;3]).C(fun x -> x > 1))
"""
        src
        |> compileWithFlags realsig optimize
        |> compileAndRun
        |> shouldSucceed
        |> verifyPEFileWithSystemDlls
        |> shouldSucceed
        |> ignore

    /// What: the cross-assembly version of the inline-member + TLR shape: a generic class
    /// `C<'T>` with an `inline` member `M` holding a `let rec go` lives in a LIBRARY, and
    /// a generic class `D<'U>` in the EXE calls it via `C<'U>(y).M()` at the
    /// instantiation `D<int>(3)`.
    /// Why: the reviewer reports InvalidOperationException under --realsig+ -O when the
    /// inline member (and its lifted rec) crosses an assembly boundary; this is also the
    /// shape the reviewer reproduced in fsi with C and D in separate submissions.
    /// Breaks if: the lifted/hosted closure of a cross-assembly inline member is
    /// mis-instantiated for the consumer's generic type argument under --realsig+
    /// --optimize+.
    [<Theory; InlineData(true, true); InlineData(true, false); InlineData(false, true); InlineData(false, false)>]
    let ``Cross-assembly inline member TLR rec runs`` (realsig: bool, optimize: bool) =
        let libSource = """
module L
type C<'T>(x: 'T) =
    member _.X = x
    member inline this.M() =
        let rec go n = if n = 0 then [] else (n, this.X) :: go (n - 1)
        go 2
"""
        let exeSource = """
module A
open L
type D<'U>(y: 'U) =
    member _.N() = C<'U>(y).M()
printfn "%A" (D<int>(3).N())
"""
        let lib =
            FSharp libSource
            |> withRealInternalSignature realsig
            |> asLibrary
            |> withOptimization optimize
            |> ignoreWarnings

        FSharp exeSource
        |> withReferences [ lib ]
        |> withRealInternalSignature realsig
        |> withOptimization optimize
        |> ignoreWarnings
        |> compileExeAndRun
        |> shouldSucceed
        |> verifyPEFileWithSystemDlls
        |> shouldSucceed
        |> ignore