# ADR-014: REST API Conventions and Route Map

**Status:** Accepted
**Date:** 2027-01-01
**Relates to:** [ADR-004](004-rest-http-protocol.md), which makes REST HTTP the protocol, [ADR-011](011-core-architecture.md), which makes the server the only parser and keeps Core to contracts, and [ADR-013](013-content-types-and-source-identity.md), which makes sources more than books. Tracking issue: [#583](https://github.com/krusty93/relego/issues/583).

## Context

The server's routes grew one feature at a time. Each route works, but together they use several naming styles and the same word for different things. Contributors, the CLI, web UI and extension maintainers, and future connector authors ([#368](https://github.com/krusty93/relego/issues/368)) all have to learn these quirks.

**"Sync" means two things.** `/sync/{providerId}/…` is the Kindle cloud sync used by the browser extension ([`CloudSyncEndpoints`](../../src/Relego.Server/Endpoints/CloudSyncEndpoints.cs)). The file import pipeline is also named sync: [`SyncRequest`](../../src/Relego.Server/Models/SyncRequest.cs), [`SyncResponse`](../../src/Relego.Server/Models/SyncResponse.cs) and [`SyncRepository`](../../src/Relego.Server/Data/SyncRepository.cs). A file upload (`POST /imports`, [`ImportEndpoints`](../../src/Relego.Server/Endpoints/ImportEndpoints.cs)) and a cloud batch ([`SyncService.CommitBatchAsync`](../../src/Relego.Server/Sync/SyncService.cs)) both end in `SyncRepository.ImportAsync`. The duplicate route for highlights already parsed by the CLI, `POST /highlights/import`, was removed after ADR-011, so only the naming problem remains.

**Actions use inconsistent shapes.**

- SMTP is tested with `POST /settings/smtp/test` ([`SmtpSettingsEndpoints`](../../src/Relego.Server/Endpoints/SmtpSettingsEndpoints.cs)), deliveries with `POST /settings/test-kindle-email` and `POST /settings/test-recap-email` ([`SettingsEndpoints`](../../src/Relego.Server/Endpoints/SettingsEndpoints.cs)).
- A book is renamed with `PUT /books/{id}/title` ([`BookEndpoints`](../../src/Relego.Server/Endpoints/BookEndpoints.cs)).
- Exclusion is toggled with `POST` and `DELETE /{highlights, books, authors}/{id}/exclusions`, but listed at `GET /exclusions` ([`ExclusionEndpoints`](../../src/Relego.Server/Endpoints/ExclusionEndpoints.cs)).
- Weight is set with `PUT /highlights/{id}/weight` and listed at `GET /highlights/weights`, next to `/highlights/{id}` ([`WeightEndpoints`](../../src/Relego.Server/Endpoints/WeightEndpoints.cs)).
- Cloud sync uses verb paths (`/pair`, `/heartbeat`, `/reminders/{id}/dismiss`, `/jobs/{jobId}/progress`, `/complete`, `/fail`) and one `PUT` per attribute (`/region`, `/schedule`). `GET /sync/providers` overlaps the `GET /sync/{providerId}` pattern.

**The API boundary is unclear.** The web UI's routes live under `/app` ([`main.tsx`](../../src/relego.web/src/main.tsx)), but the server ends its route table with `MapFallbackToFile("index.html")` ([`Program.cs`](../../src/Relego.Server/Program.cs)). Every unmatched path gets the SPA's HTML, so a mistyped API `GET` answers `200` with HTML instead of a JSON `404`. `/status` sits beside the probes `/healthz/live` and `/healthz/startup`. Swagger is enabled only in Development (`UseSwagger` in `Program.cs`), so there is no published schema to check clients against.

**There is no versioning.** No route carries a version prefix and no request header selects one.

**Sources are no longer only books.** ADR-013 adds content types, so a source may be an article or a document. `/books` and `bookId` would be wrong for those sources.

Relego is still v0. Breaking changes are acceptable, but each one means updating the server, CLI, web UI and extension, so it is cheaper to break once.

## Options

### 1. Fix routes one by one as they are touched

Each change stays small. But clients break once per touched route instead of once, and the overloaded terms and mixed styles stay until the last route is fixed.

### 2. Keep the old routes as aliases with a deprecation period

Old clients keep working during the transition. This suits a stable public API; for a v0 API it doubles the surface to document, test and maintain, for clients the user updates anyway.

### 3. Add an `/api` or `/api/v1` path prefix

A prefix separates API routes from web UI routes at a glance. But the web UI already owns `/app`, so restricting the SPA fallback to `/app` gives the same boundary without changing every route. A version in the path also forces every client to change its base path on each version, while a request header can select a version without touching routes.

### 4. One sub-resource per attribute and verb sub-paths for actions

Extend today's style consistently: `PUT /sources/{id}/title`, `PUT /highlights/{id}/weight`, `POST /…/dismiss`. Each route is simple, but the number of routes grows with every writable attribute, a client needs several requests to change several attributes, and verbs in paths are not resources.

### 5. One coherent REST schema, migrated in one change

Define conventions that follow general REST guidelines: nouns for resources, one `PATCH` per resource for its writable attributes, and actions modelled as resources that are created. Apply them to every route and migrate the server and all clients together.

## Decision

Adopt **option 5**.

### Conventions

- **Boundary.** No path prefix and no version in the path. The web UI owns `/app/**`: the SPA fallback answers only under `/app`, and `/` redirects to `/app`. Every other unmatched request gets a JSON `404` problem response. The probes stay at `/healthz/live` and `/healthz/startup` for infrastructure; `/status` is the user-facing summary.
- **Versioning.** None now. If a breaking change is ever needed after v1, the mechanism is an `Api-Version` request header, where an absent header means the current version. It is never a path segment.
- **Names.** Resources are plural kebab-case nouns. JSON properties and query parameters are camelCase. Identifiers are path segments.
- **Collections and items.** `GET /{collection}` lists, with query parameters as filters. `/{collection}/{id}` addresses an item; an item `GET` is added when a client needs it.
- **Methods.**
  - `PATCH` applies a JSON Merge Patch ([RFC 7396](https://www.rfc-editor.org/rfc/rfc7396)) of a resource's writable attributes: one `PATCH` per resource, not one route per attribute.
  - `PUT` creates or replaces a keyed singleton.
  - `DELETE` removes.
  - `POST` to a collection creates a resource, including action records: a test email, a pairing, a heartbeat, a recap, an import, a command, a batch.
  - State transitions are `PATCH`es of a status attribute, not verb paths. No path segment is a verb.
- **Status codes.** `200` with a body; `201` with `Location` when the created resource can be read back; `202` when work is queued; `204` with no body.
- **Errors.** Every error is an [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem details body: `400` malformed request, `401` missing or revoked extension token, `404` unknown resource or route, `409` conflict, `413` payload too large, `422` validation failure. Cloud sync job failures remain data, not HTTP errors, as today.
- **OpenAPI.** The OpenAPI document is published in every environment at `/openapi.json`. The interactive UI stays Development-only.
- **Terms.** **Import** means storing highlights from any ingestion path, a file upload or a cloud batch. **Sync** means only the cloud connection with a provider. The file import code is renamed: `SyncRepository` becomes `ImportRepository`, and `SyncRequest` and `SyncResponse` get import names. The cloud code (`SyncService`, `ICloudSyncProvider`, `CloudSync*`) keeps "sync".
- **Contracts.** Types in [`Relego.Core/Contracts`](../../src/Relego.Core/Contracts/) are renamed to match their resources, for example `BooksResponse` → `SourcesResponse`, and `RenameBookRequest` and `SetWeightRequest` → `Update*Request` for the `PATCH` bodies. The `*Request`, `*Response` and `*Dto` suffix rule in [ARCHITECTURE.md](../ARCHITECTURE.md) is unchanged.

### Route map

| Current | New |
|---|---|
| `GET /status` | Unchanged |
| `GET /healthz/live`, `GET /healthz/startup` | Unchanged |
| `POST /imports` | Unchanged. Returns the import result; the import is not stored as a resource, so `200` |
| `GET /settings`, `PATCH /settings` | Unchanged |
| `GET /settings/smtp` | Unchanged |
| `PUT /settings/smtp` | `PATCH /settings/smtp`. The password stays write-only |
| `POST /settings/smtp/test`, `POST /settings/test-kindle-email`, `POST /settings/test-recap-email` | `POST /email-tests` with `kind`: `smtp-connection`, `kindle` or `inbox` |
| `GET /recaps`, `POST /recaps` | Unchanged |
| `GET /highlights` (`bookId`, `chapterId`, `tag`, `q`) | `GET /highlights` (`sourceId`, `chapterId`, `tag`, `q`, `excluded`, `weighted`) |
| `DELETE /highlights/{id}` | Unchanged |
| `PUT /highlights/{id}/weight`, `POST` and `DELETE /highlights/{id}/exclusions` | `PATCH /highlights/{id}` (`weight`, `excluded`) |
| `GET /highlights/weights` | `GET /highlights?weighted=true` |
| `GET /books` | `GET /sources` |
| `PUT /books/{id}/title`, `POST` and `DELETE /books/{id}/exclusions` | `PATCH /sources/{id}` (`title`, `excluded`) |
| `GET /books/{id}/chapters` | `GET /sources/{id}/chapters` |
| `POST` and `DELETE /authors/{id}/exclusions` | `PATCH /authors/{id}` (`excluded`) |
| `GET /exclusions` | `GET /highlights?excluded=true`, `GET /sources?excluded=true`, and the new `GET /authors?excluded=true` |
| `GET /tags` | Unchanged |
| `GET /sync/providers` | `GET /sync-providers` |
| `GET /sync/{providerId}/regions` | `GET /sync-providers/{providerId}/regions` |
| `GET /sync/{providerId}` | `GET /sync-connections/{providerId}` |
| `POST /sync/{providerId}/connection` | `PUT /sync-connections/{providerId}` |
| `DELETE /sync/{providerId}/connection` | `DELETE /sync-connections/{providerId}` |
| `PUT /sync/{providerId}/region`, `PUT /sync/{providerId}/schedule` | `PATCH /sync-connections/{providerId}` (`region`, `schedule`) |
| `POST /sync/{providerId}/pair` | `POST /sync-connections/{providerId}/pairings` |
| `POST /sync/{providerId}/heartbeat` | `POST /sync-connections/{providerId}/heartbeats` |
| `POST /sync/{providerId}/commands` | `POST /sync-connections/{providerId}/commands` |
| `POST /sync/{providerId}/reminders/{id}/dismiss` | `PATCH /sync-connections/{providerId}/reminders/{id}` (`dismissed`) |
| `GET` and `POST /sync/{providerId}/jobs` | `GET` and `POST /sync-connections/{providerId}/jobs` |
| `POST /sync/{providerId}/jobs/{jobId}/batches` | `POST /sync-connections/{providerId}/jobs/{jobId}/batches` |
| `POST /sync/{providerId}/jobs/{jobId}/progress`, `/complete`, `/fail` | `PATCH /sync-connections/{providerId}/jobs/{jobId}`: progress counters, or `status` `completed` or `failed` with the failure code, detail and recovery steps |

ADR-013 (feature 017) builds on this map. It adds `contentType` and link fields to sources, a position kind to highlights, `contentType` as a writable attribute of `PATCH /sources/{id}`, and a `contentType` filter on `/sources` and `/highlights`. This redesign lands before feature 017 is implemented, so nothing is renamed twice.

### Rationale

- **One break instead of many.** Clients change once, and the old routes need no maintenance afterwards.
- **One meaning per term.** A contributor reading `import` or `sync` in a route, a type or a log knows which pipeline it belongs to.
- **Fewer routes.** One `PATCH` per resource replaces a route per attribute and the add/remove exclusion pairs, and filters replace separate listing routes such as `/exclusions` and `/highlights/weights`.
- **A clear boundary without a prefix.** Scoping the SPA fallback to `/app` is enough to make unknown API paths return JSON errors, and keeps routes short.
- **A checkable schema.** Publishing `/openapi.json` outside Development gives clients and contract tests one reference.
- **Neutral names.** `sources` fits books, articles and documents, so ADR-013 adds fields instead of renaming routes.

## Consequences

- **One coordinated breaking change.** The server, CLI, web UI and browser extension move to the new routes together, with no aliases. The CLI (winget and installers) and the extension (browser stores) ship separately from the Docker server, so the release notes must tell users to update all of them together. An outdated client gets `404` problem responses.
- **Documentation and clients.** The REST table, error-handling and contract-naming sections in `docs/ARCHITECTURE.md`, the CLI, web UI and extension API clients, and the tests are updated in the implementation pull requests that close #583, not by this ADR.
- **Related work follows this schema.** Contract tests for the JSON schema ([#580](https://github.com/krusty93/relego/issues/580)) and content-based upload dispatch ([#579](https://github.com/krusty93/relego/issues/579)) target the new routes. The connector extensibility model (#368) follows these conventions. Authentication stays out of scope (ADR-004).
- **OpenAPI becomes the reference.** The published document is what clients are checked against, so endpoint metadata (summaries, produced status codes and problem types) must stay accurate.
- **The SPA fallback covers `/app` only.** Deep links under `/app` keep working, and existing static files are still served by `UseStaticFiles`. Any other path that is neither an API route nor a file now returns a `404` problem response instead of the SPA.
