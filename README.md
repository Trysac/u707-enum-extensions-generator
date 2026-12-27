# Trysac.EnumExtensionsGenerator

`Enum.ToString` and `Enum.Parse` read metadata at run time, and a cast accepts any number. This Roslyn incremental source generator writes switch expressions and explicit comparisons for every enum marked with `[EnumExtensions]`, so string, parse and validation calls avoid reflection and `Enum.Parse` and are safe for Native AOT.

## Installation

The package is not published. Install from the repository by adding the built generator DLL as an `Analyzer` item, so it runs during `dotnet build`:

```xml
<ItemGroup>
  <Analyzer Include="../path/to/Trysac.EnumExtensionsGenerator.dll" />
</ItemGroup>
```

Or reference the project directly as an analyzer:

```xml
<ProjectReference Include="../path/to/src/Library.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

Visual Studio's own generator host and packaging under `analyzers/dotnet/cs` are not covered. The tests drive the real Roslyn compiler in memory.

## Usage

Mark an enum with `[EnumExtensions]`; the generator adds the attribute and, for each marked enum, a static class named `<EnumName>Extensions` in the enum's namespace.

```csharp
using Trysac.EnumExtensionsGenerator;

var name = Color.Red.ToStringFast(); // "Red"
var defined = Color.Green.IsDefinedFast(); // true
if (ColorExtensions.TryParseFast("red", ignoreCase: true, out var parsed))
    System.Console.WriteLine(parsed); // Red

[EnumExtensions]
public enum Color { Red, Green }
```

Top-level statements must precede type declarations in the same file, so the enum is declared last. In a regular file, move the enum to its own file or wrap the statements in a method.

## Public API

The generator is `Trysac.EnumExtensionsGenerator.EnumExtensionsGenerator` (`IIncrementalGenerator`), and the post-initialization output adds `Trysac.EnumExtensionsGenerator.EnumExtensionsAttribute` (targets `Enum`, `Inherited = false`, `AllowMultiple = false`).

For an enum `T`, `<T>Extensions` contains:

- `string ToStringFast(this T value, bool useMemberValue = false)` — switch over declared values; returns `((underlyingType)value).ToString()` for undefined values, so `(Color)9` gives `"9"`. `[Flags]` enums decompose combinations in descending flag order, matching `Enum.ToString` output such as `Read, Write`.
- `bool IsDefinedFast(this T value)` — switch over declared values; `false` for undefined values.
- `bool TryParseFast(this string? text, out T result)`, `(this string? text, bool ignoreCase, out T result)` and `(this string? text, bool ignoreCase, bool useMemberValue, out T result)` — explicit `string.Equals` checks; null input returns `false` with `default`.
- `T ParseFast(this string? text, bool ignoreCase = false, bool useMemberValue = false)` — calls `TryParseFast` and throws `ArgumentException` with the message `'{text}' is not a value of <EnumName>` on failure.
- `IReadOnlyList<string> Names { get; }` and `IReadOnlyList<T> Values { get; }`.

`[EnumMember(Value = "...")]` is honoured only when `useMemberValue` is `true`, for both `ToStringFast` and the parse methods. All enum underlying types from `byte` to `ulong` are supported. When two names share a value, the first declared name is the text returned; `Enum.ToString` makes the same first-declared choice.

A private, protected or otherwise inaccessible enum produces diagnostic `ENX001` (`Enum '{0}' must be public or internal to generate extensions`) and no generated class.

## How to verify

```sh
dotnet build Library.sln
dotnet test Library.sln
```

The test project is `tests/Library.Tests.csproj` with `tests/EnumExtensionsGeneratorTests.cs`; it uses xUnit and FsCheck and runs the Roslyn compiler in memory without network access.

### Conformance suite

The conformance suite was not run for this release. No external public suite is used: `ci/conformance-setup.sh` is intentionally empty, and no tests carry `[Trait("Category","conformance")]`, so there is no conformance tier to execute. No checksum is recorded because nothing was run.

## Design notes

The generator uses `ForAttributeWithMetadataName` for the enum pipeline and `RegisterPostInitializationOutput` for the attribute source. Generated code contains no `System.Reflection` and no `Enum.Parse`, and uses only the enum's underlying type and string comparisons.

See [docs/SECURITY.md](docs/SECURITY.md) for the threat model.
