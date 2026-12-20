# ADR-011: The Role of `Relego.Core`

**Status:** Accepted
**Date:** 2026-12-20
**Supersedes in part:** [ADR-005](005-my-clippings-txt-highlight-source.md) and [ADR-008](008-kobo-reader-sqlite-source.md), where they place file parsing in the CLI.

## Context

What belongs in `Relego.Core`: Relego's domain rules, code that both .NET applications execute, or just the data types they exchange? Where Kindle and Kobo files are parsed determines how much executable code the CLI and server have in common. It does not determine whether they need a shared assembly for their HTTP contracts.

**One implementation is not the same as one place of execution.** Today a file is parsed once per import, not once on each side of the connection. Sharing the reader avoids maintaining two implementations. Running it only on the server would also give one deployed version authority over both import paths.

`Relego.Cli` and `Relego.Server` both reference Core. [Core is versioned](../../VERSIONING.md), but it is not deployed separately. Each application ships the version it was built with. The CLI and server can be updated independently (ADR-001, ADR-006), so sharing C# types at build time does not guarantee compatibility over HTTP (ADR-004).

## What is shared today?

| Responsibility | Where it runs today | What Core contributes |
|---|---|---|
| Locate mounted readers | CLI | `HighlightSourceResolver` and the device detectors. The server identifies uploads by content instead. |
| Read Kindle text and Kobo SQLite | CLI for local imports; server for web uploads | The same readers, parsed models and `HighlightAggregator` attach notes and remove duplicates within a file. [CLI](../../src/Relego.Cli/Import/ClippingsImportWorkflow.cs) and [server](../../src/Relego.Server/Services/UploadImportService.cs) separately map `ParseResult` to `SyncRequest`. |
| Interpret annotations | Server | `AnnotationMarkerParser`, reading order, chapter and stitch builders. `SourcePosition.Parse` is also used during file aggregation. |
| Exchange HTTP data | CLI and server | Shared request and response types for sync, settings, highlights and other commands. Core also contains types the CLI does not use, including `ImportResponse` and cloud sync DTOs. |
| Apply EPUB colours | Server | `EpubComposer` uses `BrandColors`. This is presentation code, not an import rule. |

Neither browser client references Core. The web UI uploads files to `POST /imports`. The [extension](../../src/relego.extension/src/notebook-parser.ts) reads Kindle Notebook HTML, a different format, and sends structured batches without forwarding the page. The server normalizes these batches into `SyncRequest`. Neither browser client needs a Kindle text or Kobo database parser in any option.

All paths converge on [`SyncRepository.ImportAsync`](../../src/Relego.Server/Data/SyncRepository.cs). The server checks for existing highlights and interprets raw notes according to [ADR-009](009-reading-annotations-vocabulary-and-derived-context.md). For example, matching a note to its Kindle passage is file parsing; deciding that `.h1` starts a chapter is a server rule. Moving the file reader need not move that rule.

## Options

### 1. Keep the mixed Core

Keep the source registry, readers, annotation rules, branding and API contracts together. A source can own both discovery and reading as in ADR-008, and the domain rules remain testable apart from either application. The project boundary does not distinguish shared behaviour from single-application concerns: a change to EPUB colours or device probing affects the same versioned dependency as an API change. Even a consumer of DTOs alone takes a dependency on SQLite through the Kobo reader.

### 2. Limit Core to shared code and contracts

Keep the file readers, parsed models, aggregation, `SourcePosition` and DTOs used by both applications. One shared `ParseResult` → `SyncRequest` mapping could prevent the two import paths from dropping different fields. Device discovery could live in the CLI; upload handling, server-only DTOs, marker interpretation, chapter and stitch derivation, and EPUB branding could live in the server.

This makes ownership explicit but separates `Locate` from `ReadAsync` in [ADR-008](008-kobo-reader-sqlite-source.md)'s source abstraction. As in option 1, both applications ship SQLite and parser fixes must reach both releases. An older CLI can parse the same file differently from a newer server. In return, CLI users can process files locally and send only the extracted books and annotations.

### 3. Keep Core as a domain boundary

Core could instead group the rules for turning clippings into annotations and deriving reading context, even where the server is the only caller. A rule such as "an orphaned stitch marker becomes a tag" could be tested without HTTP, SQLite or a running server. Device probing, file I/O, upload handling and EPUB styling would stay with their respective applications. Shared HTTP types could remain in `Contracts/` alongside the rules, provided the rules do not depend on the transport types.

The benefit here is isolating rules from infrastructure, not avoiding duplicate callers. The cost is that the CLI still references rules it never executes, and keeping contracts in the same assembly makes the separation a convention rather than a compiler check. This boundary is possible with either parsing location. With local parsing, the file readers would still need a shared home, so keeping them in Core would weaken the separation from I/O.

### 4. Reduce Core to contracts or remove it with server-only parsing

Instead of parsing locally (ADR-005, ADR-008), the CLI could upload each file to `/imports` like the web UI, retaining device discovery and per-source failure reporting. One server image update would change parsing for both paths. The CLI could drop its SQLite dependency, at the cost of relying on the server's format support, upload limits and temporary storage. Older CLIs would still need `/highlights/import` while supported.

This changes what crosses the trusted LAN. A full `KoboReader.sqlite` includes reading state and books unrelated to the imported annotations. The server would receive and temporarily store that database, not just the selected rows. A file can exceed the upload service's 64 MiB limit even when its extracted highlights fit in a JSON request.

Two boundaries are possible with this arrangement:

- **Contracts-only Core.** Share `ImportResponse` and the other DTOs the CLI consumes. This preserves compile-time checks without pulling in readers, but retains a versioned project and still requires compatibility checks across releases.
- **No Core.** The server could own the API models and the CLI could generate the types it uses from a versioned OpenAPI document. This removes the project reference but requires accurate endpoint schemas, regeneration and checks for drift against supported server versions.

## Import benchmarks

For 1,000 highlights, the two paths finished within **2 ms** of each other at the median on the compact inputs. Adding 8 MiB of unrelated data to the Kobo database changed the comparison: **89.78 ms** for local parsing and JSON sync versus **170.19 ms** for file upload. The two readers still took about **11 ms** each. The larger difference came from moving and staging the database, not interpreting more highlights.

These measurements compare **where the reader runs**, not the cost of a project reference. Options 1 and 2 run the same code on the same side of the connection. Option 3 allows either path. The contracts-only and no-Core variants of option 4 have the same data flow.

- **Local**: the existing CLI import workflow reads the file and sends JSON to `POST /highlights/import`. The server does not parse the file again.
- **Upload**: a .NET benchmark client resolves the same path and streams the file as multipart data to the existing `POST /imports` endpoint. This models a CLI using the web upload route; it is not a shipping CLI mode.

Times are in milliseconds. Columns are medians except for the last column. Body sizes include multipart framing where applicable, not HTTP headers.

| Input | Path | Request bytes | Parse | Send + bind | Other server work | Total | Total p95 |
|---|---|---:|---:|---:|---:|---:|---:|
| Kindle, 100 | Local | 20,979 | 1.38 | 1.25 | 19.67 | 23.94 | 31.21 |
| Kindle, 100 | Upload | 25,406 | 1.26 | 1.02 | 21.79 | 26.01 | 31.79 |
| Kobo, 100 | Local | 20,087 | 3.90 | 1.15 | 16.58 | 22.52 | 27.76 |
| Kobo, 100 | Upload | 37,057 | 3.76 | 0.85 | 18.09 | 24.47 | 28.96 |
| Kindle, 1,000 | Local | 210,664 | 4.08 | 1.37 | 82.29 | 91.93 | 123.57 |
| Kindle, 1,000 | Upload | 253,377 | 3.72 | 2.23 | 81.69 | 90.84 | 118.46 |
| Kobo, 1,000 | Local | 200,771 | 6.85 | 1.21 | 77.64 | 87.13 | 100.31 |
| Kobo, 1,000 | Upload | 192,705 | 6.80 | 1.74 | 79.28 | 88.90 | 107.52 |
| Kobo, 1,000 + 8 MiB | Local | 200,771 | 10.99 | 1.19 | 75.34 | 89.78 | 98.45 |
| Kobo, 1,000 + 8 MiB | Upload | 8,593,601 | 11.16 | 64.37 | 92.33 | 170.19 | 193.63 |

### Measurement method and limits

Measured on 2026-12-20 at revision `1061f49`, .NET 11.0.1 Release, Windows 11 Pro, Intel Core i7-7820X. A temporary harness and instrumented server ran in separate processes on the same machine using Kestrel over HTTP loopback, a reused connection, local files and a dedicated on-disk SQLite database. No device or personal data was used.

1. Generate 50 distinct 120-character passages per book, with a tagged note on every tenth passage. Kindle has a separate clipping for each note; Kobo stores it on the bookmark row. For the size comparison, add an unrelated table containing an 8 MiB zero-filled blob to the same Kobo database.
2. For each input, alternate which path goes first. Discard five warm-up pairs, then measure 30 pairs sequentially. Clear highlights, books and authors before each request, outside the timer. Check new-book and highlight counts, zero stored duplicates and matching stored annotation values across both paths.
3. Use `Stopwatch` timestamps. **Parse** covers the source reader, including aggregation and Kobo's protective database copy. **Send + bind** runs from the HTTP handler's send call until the server has decoded the JSON or read the multipart form. It includes serialization or file streaming and server buffering, not just network time. **Other server work** runs from that point until the response object is ready, excluding parsing but including upload staging, format detection, validation and SQLite work as applicable.
4. **Total** runs from explicit-path resolution through reading the response, including client work and the return trip. It is measured independently, not the sum of column medians. The p95 is the 29th of 30 sorted totals.

These are warm first imports, not repeat syncs, cold CLI launches or USB discovery. They do not characterize a remote NAS, Docker volume or Wi-Fi link. The extra Kobo table is a sensitivity test, not an estimate of typical device size. Small timing differences are within the observed variation. A compact SQLite file can even be smaller than JSON; the full database size matters more than the highlight count alone.

## Decision

Adopt **option 4 with a contracts-only Core**. The server is the only component that parses Kindle and Kobo files, and `Relego.Core` keeps only the request and response types of the REST API.

| Responsibility | Owner |
|---|---|
| Locate mounted readers | CLI. The device detectors move out of Core. |
| Read Kindle text and Kobo SQLite, attach notes, remove in-file duplicates | Server |
| Interpret markers, order annotations, derive chapters and stitched passages | Server. ADR-009's rules are unchanged; only their home moves. |
| REST request and response types | Core |
| EPUB colours | Server |

The CLI uploads each file it detects to the server's file import route, as the web UI does. The route that accepts highlights already parsed from those files (`POST /highlights/import`) is removed. Data from sources that have no file, such as the extension's Kindle cloud batches, keeps its own route. Route names and shapes are redesigned in [#583](https://github.com/krusty93/relego/issues/583).

Core contains no behaviour and no SQLite or other infrastructure dependency, and keeps its own version. Generated client types (the no-Core variant) are not adopted now: OpenAPI is served only in Development, and both consumers are C#. This can be revisited once the API schema is published (#583) or a non-.NET client needs the types.

### Rationale

- **One deployed parser.** A parsing fix or a new format ships in the server image alone, so users update one component. Today one implementation ships inside two components that are released independently.
- **New clients upload, they don't parse.** A future client, such as a mobile app, sends the file it can read instead of embedding another parser.
- **Connectors target the server only.** Reading a file format becomes a server concern, so a community connector (#368) can be released for the server alone. The connector interface itself remains a separate decision.
- **The upload cost is acceptable.** Imports are occasional. With compact inputs both paths finished within 2 ms at the median, and the 8 MiB sensitivity case added about 80 ms on loopback. The only real Kobo database available is under 2 MB. A server reached over the internet would be slower, but no current deployment uses one.
- **No new privacy exposure.** The server is run by the user ([ADR-001](001-client-server-architecture.md), [ADR-006](006-docker-only-distribution.md)), and the web UI already uploads the whole database. A CLI upload reaches the same recipient.
- **Breaking changes are acceptable.** Relego is still v0, so older CLIs get no compatibility period.

### Options not chosen

- **Option 1** keeps single-application code in a shared, versioned dependency and makes every consumer of the types depend on SQLite.
- **Option 2** keeps two deployed parsers. Every parsing fix needs two releases, and mismatched CLI and server versions can parse the same file differently.
- **Option 3** isolates the annotation rules from infrastructure. That benefit is kept inside the server, where the rules stay pure and unit-tested, without the CLI referencing rules it never runs.

## Consequences

- **CLI:** keeps device discovery, multi-device import and per-device failure reporting ([ADR-008](008-kobo-reader-sqlite-source.md) §3), and drops local parsing and its SQLite dependency. It can only report unreadable files or files without highlights once the server answers. It must tell a rejected file apart from an unreachable server.
- **Server:** owns the file readers, note aggregation and upload dispatch ([#579](https://github.com/krusty93/relego/issues/579)), plus the annotation rules from ADR-009. These remain pure code, testable without HTTP or a running server.
- **Source registry:** ADR-008 §5 let one `IHighlightSource` cover detection and reading on both surfaces. Detection now stays in the CLI and reading moves to the server, so a new file source needs a server reader, plus a CLI locator if it should be found on a mounted device. Device detection is consolidated in [#578](https://github.com/krusty93/relego/issues/578).
- **Upload size:** the whole file crosses the network and is staged on the server, twice for Kobo (the upload and the reader's protective copy). The service accepts up to 64 MiB, but ASP.NET Core's default 30,000,000-byte request limit applies first unless raised, and a reverse proxy may be stricter. The limits must be aligned and a rejection must tell the user what to do.
- **API:** removing `POST /highlights/import` and renaming the import contracts are part of #583. `SyncRepository.ImportAsync` remains the single storage path for every source.
- **Documentation:** `ARCHITECTURE.md`, `DX.md` and `CONTRIBUTING.md` describe the current Core layout. They are updated with the implementation, not by this ADR.
