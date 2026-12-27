# Security

This is a build-time developer tool: the generator reads source code passed to the Roslyn compiler and emits C# source. The generated methods compare strings with `StringComparison.Ordinal` or `StringComparison.OrdinalIgnoreCase` and perform bitwise operations on enum values; they contain no `System.Reflection` and no `Enum.Parse`.

## Defended

- Generated code does not use reflection or `Enum.Parse`, avoiding run-time metadata lookup and matching AOT requirements.
- Parse methods validate against the declared enum names and return `false` from `TryParseFast` for `null` or non-matching input; `ParseFast` throws `ArgumentException` with the message `'{text}' is not a value of <EnumName>`.
- Inaccessible (private or protected) enums are rejected at generation time with diagnostic `ENX001`, and no extension class is emitted.
- The generator does not read files, open network connections, or log or store secret material.

## Not defended

- The generated methods are not an input-sanitisation layer: they accept any string and only check exact (or case-insensitive) equality with declared names or `[EnumMember]` values.
- The generator analyses whatever source the compiler gives it; it does not sandbox or restrict the code it processes.
- Only public or internal enums are supported; enums in other assemblies and JSON/localisation concerns are outside this component.
- Visual Studio's generator host and NuGet packaging under `analyzers/dotnet/cs` are not covered; execution is via an `Analyzer` item during `dotnet build`.
