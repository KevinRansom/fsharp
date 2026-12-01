I am investigating a bug in the F# compiler related to a realsig implementation.

Current architecture:

- Type checking discovers closure ownership.
- Ownership information is stored in a registry attached to TcGlobals.
- The registry is later consumed by InnerLambdasToTopLevelFuncs during TLR/codegen.
- Owner typars are currently matched using Name + Range.
- TLR operates on an fclass, not an individual closure. env.reqdTypars is computed as the union of the requirements of the entire closure group (including the closure-fixpoint propagation performed by CloseReqdTypars), and packEnv creates a single shared environment for that group. By the time realsig filtering happens, we're no longer reasoning about one closure's typars, but about the typars required by the whole TLR environment.

The suspect code is:

    let ownerTypars = g.RealsigOwnerTypars()

    let isClassHosted =
        fc.Vals
        |> List.exists (fun (v: Val) ->
            match g.RealsigClosureParentTryGet v with
            | Some info -> info.ownerTycon.IsSome
            | None -> false)

    let reqdTypars =
        if g.realsig && isClassHosted && not (List.isEmpty ownerTypars) then
            env.reqdTypars
            |> Zset.filter (fun (tp: Typar) ->
                not (
                    List.exists (fun (o: Typar) ->
                        tp.Name = o.Name &&
                        tp.Range = o.Range)
                    ownerTypars))
        else
            env.reqdTypars

The repro is:

```fsharp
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

// Load a.fsx V1
writeScriptFile a1;;
#load "a.fsx";;

// Load a.fsx V2
writeScriptFile a2;;
#load "a.fsx";;

A.D("d").M(2.0);;
printfn "Finished"
```

Observed behavior:

- With --realsig+:
    InvalidProgramException

- With --realsig-:
    [(2, "d", 2.0); (1, "d", 2.0)]

- If I move this line in version 2:

    member _.M<'V>(v: 'V) =

  by a single column (for example one extra space indentation),
  the program succeeds.

Important observations:

- The registry is built during type checking and consumed during codegen.
- The registry currently lives on TcGlobals.
- This looks like a collision between two distinct typars occupying the same source coordinates across successive script generations.
- Version 1 uses a type typar 'V.
- Version 2 uses a method typar 'V.
- The source coordinates are intentionally preserved.

Please:

1. Explain the likely failure mechanism in detail.
2. Determine whether this is fundamentally:
   - an identity problem,
   - a lifetime problem,
   - or both.
3. Propose multiple fixes, not just one.
4. Consider at least:
   - clearing the registry at compilation boundaries,
   - moving the registry to compilation-scoped state,
   - generation/build IDs,
   - stronger typar identities,
   - storing actual typar identity instead of Name+Range matching,
   - any compiler-specific alternatives.
5. For each fix:
   - explain why it works,
   - identify the invariant it restores,
   - discuss pros/cons,
   - discuss implications for FSI, FCS, incremental builds, and maintenance.
6. Finally, recommend the approach you consider architecturally strongest and explain why.