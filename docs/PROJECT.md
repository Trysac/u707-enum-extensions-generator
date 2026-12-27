# Project record

## Objective

Roslyn source generator that gives enums fast `ToString`, `Parse` and validation methods without reflection or boxing: enum calls use generated switch expressions and explicit checks instead of run-time metadata, and the generated code is safe for Native AOT.

## Scope

- The `EnumExtensionsAttribute` injected by `RegisterPostInitializationOutput` and the `EnumExtensionsGenerator` incremental generator.
- Generated `<Enum>Extensions` members: `ToStringFast`, `IsDefinedFast`, `TryParseFast`, `ParseFast`, `Names` and `Values`.
- `[Flags]` decomposition matching `Enum.ToString`, `[EnumMember(Value = "...")]` support through `useMemberValue`, duplicate-value handling (first declared name), all underlying integer types, diagnostic `ENX001` for inaccessible enums, and the absence of `System.Reflection` / `Enum.Parse` in generated text.

## Out of scope

- JSON converters, localisation, and enums declared in other assemblies.
- Visual Studio's own generator host and packaging under `analyzers/dotnet/cs`; the component runs in `dotnet build` through an `Analyzer` item pointing at the built DLL.
- Publishing to a NuGet registry; publishing metadata and dry run are prepared, but nothing is uploaded. Installation is from the repository.

## Timeline

No dated milestones are recorded in the repository.

## Effort metrics

Measured values only; a value that has not been measured stays "pending measurement".

| Metric                  | Value               |
| ----------------------- | ------------------- |
| Tokens (input / output) | 3155114 / 164804    |
| Hours (human)           | pending measurement |
| Cost (USD)              | 0.2128              |
