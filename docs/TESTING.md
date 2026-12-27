# Testing

## Running

```sh
dotnet test Library.sln
```

The test project is `tests/Library.Tests.csproj`; the tests live in `tests/EnumExtensionsGeneratorTests.cs` in namespace `Trysac.EnumExtensionsGenerator.Tests`.

## Policy

- Tests run the real Roslyn compiler in memory: they compile source containing `[EnumExtensions]` enums and inspect the generated source and behaviour.
- The suite uses xUnit for example tests and FsCheck for property tests, such as comparing `[Flags]` `ToStringFast` output with `Enum.ToString` over all combinations of four flags.
- Tests use no network and no remote service.
- The in-memory compiler tests cover undefined values, duplicate enum values, all underlying types from `byte` to `ulong`, `[EnumMember(Value = "...")]` with `useMemberValue`, diagnostic `ENX001` for inaccessible enums, absence of `System.Reflection` and `Enum.Parse` in generated text, and incremental caching when an unrelated file changes.

## Tiers

The repository contains a single test project and one test file; there is no trait-based tier split or conformance tier in the sources present.

## Layout

All tests are in `tests/EnumExtensionsGeneratorTests.cs`; the test project references `src/Library.csproj` and the Roslyn packages needed to run the compiler in memory.
