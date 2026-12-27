# Architecture

## Overview

`Trysac.EnumExtensionsGenerator` is a single-file Roslyn incremental source generator (`src/EnumExtensionsGenerator.cs`) in namespace `Trysac.EnumExtensionsGenerator`, built against `Microsoft.CodeAnalysis.CSharp` 5.0.0 and targeting `net10.0`. It finds enums annotated with `[EnumExtensions]` and emits one static extension class per enum.

## Key decisions

1. **Incremental pipeline**: `Initialize` uses `SyntaxProvider.ForAttributeWithMetadataName` to find attributed enum declarations and `RegisterSourceOutput` to emit the generated class. Enum members are collected into a model (name, numeric value, member value, declaration order, underlying type) before source is produced.
2. **Attribute injected by post-initialization**: `RegisterPostInitializationOutput` emits `Trysac.EnumExtensionsGenerator.EnumExtensionsAttribute` as an internal attribute class in the consuming compilation, so consumers do not reference the generator assembly at run time.
3. **No reflection in generated code**: `ToStringFast` and `IsDefinedFast` use switch statements over declared values; the parse methods use explicit `string.Equals` comparisons with `StringComparison.Ordinal` or `StringComparison.OrdinalIgnoreCase`. The generated text contains no `System.Reflection` and no `Enum.Parse`.
4. **Undefined values**: for a value not declared on a non-flags enum, `ToStringFast` casts to the underlying integer type and calls `ToString()`, matching `Enum.ToString` (for example `"9"`).
5. **Flags**: for `[Flags]` enums, `ToStringFast` first checks exact declared values, then casts to `ulong` and iterates declared flag values in descending order, clearing matched bits and appending `, ` separated names; any remaining bits fall back to the underlying type's `ToString()`.
6. **Duplicate values**: unique entries are kept in declaration order for text lookup, so the first declared name wins when two names share a value; `IsDefinedFast` and parse checks cover each declared name.
7. **EnumMember**: `[EnumMember(Value = "...")]` is read during generation and used only when the caller passes `useMemberValue: true`.
8. **Diagnostic ENX001**: an enum whose effective accessibility is not public or internal reports `ENX001` (severity Error) and no source is emitted for it.
9. **Analyzer-project rules**: the project file is fixed and does not enable extended analyzer rules or release tracking, so `RS1041`, `RS2008` and `RS1036` are disabled in source with a comment stating that reason.

## Structure

- `src/EnumExtensionsGenerator.cs` — the generator implementation (`EnumExtensionsGenerator`, `IIncrementalGenerator`).
- `src/Library.csproj` — project file producing `Trysac.EnumExtensionsGenerator`.
- `tests/Library.Tests.csproj` and `tests/EnumExtensionsGeneratorTests.cs` — xUnit and FsCheck tests that compile source with the real Roslyn compiler in memory.

## Evolution

No decision records are present in the repository; the rationale above is taken from the generator source.
