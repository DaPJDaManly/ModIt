# Dependency Register

Every third-party package must be listed here before it's added to `Directory.Packages.props` (policy: TECHNICAL_DESIGN.md §2.6). Versions are pinned exactly. Reviewed 2026-11-28.

## Shipped with the application

| Package | Version | License | Used by | Why | Maintenance / risk notes |
|---|---|---|---|---|---|
| Microsoft.Data.Sqlite | 10.0.15 | MIT | ModIt.Storage | SQLite access (library DB, journal) | Microsoft, released with .NET; bundles SQLitePCLRaw + e_sqlite3 (Apache-2.0 / public domain). Pinned to the .NET 10 servicing line rather than 11.x to match the LTS runtime. |
| System.IO.Hashing | 10.0.15 | MIT | ModIt.Installation | XxHash128 for fast change detection | Microsoft, part of dotnet/runtime. |
| SharpCompress | 0.50.12 | MIT | ModIt.Archives | Reading zip / 7z / rar / tar archives | Actively maintained, pure managed, no native code. The API changed in recent versions (`ArchiveFactory.OpenArchive`; the reader API only works for solid archives), so pin and re-test on upgrade. Archive parsers are attack surface: extraction moves into a sandboxed worker in Milestone 3. |

| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter | 12.1.6 | MIT | ModIt.UI, ModIt.Desktop | Cross-platform desktop UI (TECHNICAL_DESIGN.md §2.2) | Pinned to 12.1.6 (released 2026-11-09) rather than 12.2.0, which was 5 days old at adoption. Inter font is OFL-1.1. |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | ModIt.Desktop | Source-generated observable properties and commands | Microsoft / .NET Foundation. Uses C# partial properties. |

Not yet adopted, still candidates from TECHNICAL_DESIGN.md: Microsoft.Extensions.Hosting/Logging, Serilog, JsonSchema.Net. Each gets reviewed when its milestone starts.

## Test and development only (not shipped)

| Package | Version | License | Why |
|---|---|---|---|
| xunit.v3 | 4.0.3 | Apache-2.0 | Test framework (Microsoft.Testing.Platform runner) |
| xunit.runner.visualstudio | 4.0.1 | Apache-2.0 | Visual Studio Test Explorer integration |
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT | Test host for IDEs |
| Microsoft.Testing.Extensions.CodeCoverage | 18.12.0 | Microsoft proprietary (free to use) | Line coverage (`--coverage`). Test-time only and never redistributed. Replaceable with coverlet (MIT) if that matters. |
| Avalonia.Headless | 12.1.6 | MIT | Headless UI tests with real Skia rendering and screenshots |

## Deliberately avoided

| Package | Reason |
|---|---|
| FluentAssertions ≥ 8 | Changed to a commercial license. Plain xUnit asserts are used instead. |
| EF Core | Not needed for an explicit, performance-sensitive schema (TECHNICAL_DESIGN.md §2.3). |
| System.CommandLine | The M1 CLI needs only a tiny parser, so one less dependency. Revisit if the CLI grows. |
| FsCheck | The randomized tests use a seeded `Random` with seed replay, which covers the need without a dependency. |
| Avalonia.Controls.TreeDataGrid | The 12.x NuGet package carries no license metadata (it appears to have moved to Avalonia's commercial offerings). Large lists use the built-in virtualizing `ListBox` instead; revisit for Skyrim-scale views in M6. |
| Avalonia.Headless.XUnit | Built against xUnit v3 3.x and fails at test discovery with our xUnit v3 4.x (`MissingMethodException`). Tests drive `HeadlessUnitTestSession` directly instead. |
| Avalonia.Diagnostics | Still 11.x only. The 12.x dev tools are a separate commercial product. |
| StreamJsonRpc | Planned in TECHNICAL_DESIGN.md §2.4, replaced in M3 by a ~350-line in-house JSON-RPC 2.0 peer (`ModIt.Plugins.Protocol`). StreamJsonRpc pulls MessagePack, Nerdbank.Streams and Newtonsoft.Json into the most security-sensitive boundary (parsing input from untrusted plugin processes), and the protocol needs only framing, request/response, notifications, cancellation and timeouts. The in-house version uses only System.Text.Json and is covered by protocol tests. |
