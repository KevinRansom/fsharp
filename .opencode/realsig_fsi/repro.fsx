open System.IO

let writeScriptFile script =
    let scriptName = System.IO.Path.Combine(__SOURCE_DIRECTORY__, "a.fsx")
    File.WriteAllText(scriptName, script)
    printfn "%s"

let a1 = """// a.fsx, version 1
[<Sealed>]
type Container<'V>(x: 'V) =
    member _.M() =
        let rec go n = if n = 0 then [] else (n, x) :: go (n - 1)
        go 2
"""
let a2 = """// a.fsx, version 2 (method 'V at the same line/column)
type D<'T>(x: 'T) =
    member _.M<'V>(v: 'V) =
        let rec go n = if n = 0 then [] else (n, x, v) :: go (n - 1)
        go 2
"""
;;

//Load a.fsx V1
writeScriptFile a1;;
#load "a.fsx";;   // v1;;

//Load a.fsx V2
writeScriptFile a2;;
#load "a.fsx";;   // v2, after the edit
A.D("d").M(2.0);;
printfn "Finished"

// fresh session, --realsig-, or 'V moved one column in v1: [(2, "d", 2.0); (1, "d", 2.0)]