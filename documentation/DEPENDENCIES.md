# Dependency Register

Every third-party package must be listed here before it's added to `Directory.Packages.props` (policy: TECHNICAL_DESIGN.md §2.6). Versions are pinned exactly. Reviewed 2026-11-28.

## Shipped with the application

| Package | Version | License | Used by | Why | Maintenance / risk notes |
|---|---|---|---|---|---|
| Microsoft.Data.Sqlite | 10.0.15 | MIT | ModIt.Storage | SQLite access (library DB, journal) | Microsoft, released with .NET; bundles SQLitePCLRaw + e_sqlite3 (Apache-2.0 / public domain). Pinned to the .NET 10 servicing line rather than 11.x to match the LTS runtime. |
| System.IO.Hashing | 10.0.15 | MIT | ModIt.Installation | XxHash128 for fast change detection | Microsoft, part of dotnet/runtime. |
| SharpCompress | 0.50.12 | MIT | ModIt.Archives | Reading zip / 7z / rar / tar archives | Actively maintained, pure managed, no native code. The API changed in recent versions (`ArchiveFactory.OpenArchive`; the reader API only works for solid archives), so pin and re-test on upgrade. Archive parsers are attack surface: extraction moves into a sandboxed worker in Milestone 3. |

Not yet adopted, still candidates from TECHNICAL_DESIGN.md: CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting/Logging, Serilog, JsonSchema.Net, StreamJsonRpc, Avalonia. Each gets reviewed when its milestone starts.

## Test and development only (not shipped)

| Package | Version | License | Why |
|---|---|---|---|
| xunit.v3 | 4.0.3 | Apache-2.0 | Test framework (Microsoft.Testing.Platform runner) |
| xunit.runner.visualstudio | 4.0.1 | Apache-2.0 | Visual Studio Test Explorer integration |
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT | Test host for IDEs |
| Microsoft.Testing.Extensions.CodeCoverage | 18.12.0 | Microsoft proprietary (free to use) | Line coverage (`--coverage`). Test-time only and never redistributed. Replaceable with coverlet (MIT) if that matters. |

## Deliberately avoided

| Package | Reason |
|---|---|
| FluentAssertions ≥ 8 | Changed to a commercial license. Plain xUnit asserts are used instead. |
| EF Core | Not needed for an explicit, performance-sensitive schema (TECHNICAL_DESIGN.md §2.3). |
| System.CommandLine | The M1 CLI needs only a tiny parser, so one less dependency. Revisit if the CLI grows. |
| FsCheck | The randomized tests use a seeded `Random` with seed replay, which covers the need without a dependency. |
