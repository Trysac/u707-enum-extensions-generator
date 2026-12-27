# Stack

## Used

| Tool | Why |
|---|---|
| .NET 10 (LTS) + C# 14 | The generator project targets `net10.0` with nullable reference types enabled. |
| Microsoft.CodeAnalysis.CSharp 5.0.0 | Roslyn APIs for the incremental generator (`IIncrementalGenerator`, `ForAttributeWithMetadataName`, `RegisterPostInitializationOutput`, `RegisterSourceOutput`); dependency range `>=5.0,<5.1`. |
| dotnet CLI + MSBuild | Builds `Library.sln` and runs the test project. |
| xUnit | Example-based tests in `tests/EnumExtensionsGeneratorTests.cs`. |
| FsCheck / FsCheck.Xunit | Property tests, including the `[Flags]` combination check against `Enum.ToString`. |

## Discarded

| Tool | Why not |
|---|---|
| None recorded | The specification and the code do not record discarded alternatives. |
