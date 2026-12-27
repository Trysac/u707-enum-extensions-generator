# Source generator for fast enum extensions

Status: accepted (generated, pending human review)

## Context

Enum.ToString and Enum.Parse use runtime reflection/metadata and are not AOT-friendly. Developers need fast, allocation-free alternatives for enums they control.

## Decision

Implement a Roslyn incremental source generator that generates switch-based extension methods for enums annotated with a custom attribute.

## Consequences

Generated code is fast and AOT-safe. The generator adds build-time complexity and requires the attribute to be emitted into the compilation. Flags enums require careful decomposition logic. Accessibility of enums must be considered to avoid inconsistent accessibility errors.
