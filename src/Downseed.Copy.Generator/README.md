# Downseed.Copy.Generator

A Roslyn source generator that reads the two tables in `Text.cs` and emits a typed surface (`TextKeys.g.cs`), so
`_text.RowPause` compiles and a misspelled key does not.

## Why it exists

A string lookup that misses returns the key, which a row then paints and a reader then speaks: «press.retargetUnavailable»
in the middle of the Arabic UI. With generated members, a key that does not exist is a compile error at the call site, and
the gaps between the two tables are published as data a test can pin.

## Inputs and outputs

- In: the compilation it is attached to (it reads the syntax it already has, never a file path, so it cannot go stale when
  the catalogue moves).
- Out: `Text.Catalogue.g.cs`, one member per key, plus two diagnostics:
  - `DSC001` (error) the catalogue could not be read. It reports an error rather than generating nothing, because an empty
    surface would compile and hide the problem the generator exists for.
  - `DSC002` (error) two keys want the same member name.

## Changing it safely

It is referenced as an analyzer from `Downseed.Copy.csproj` (`OutputItemType="Analyzer"`, `ReferenceOutputAssembly="false"`).
It targets `netstandard2.0`, as a Roslyn component must. If you change the shape of the emitted members, every call site
that used the old shape fails to compile, which is the point.

## Trap

The generator only sees **literal** keys. `_text["status." + StatusKey]` and `Text.Reason(code, ...)` build a key at
runtime, so those two paths are outside its guarantee, and they are the paths a row's own words take.
