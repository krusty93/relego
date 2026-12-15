# Contract: Browser Extension ↔ Kindle Notebook (parse profile)

**Spec**: FR-002, FR-003, FR-007, FR-008 | **Research**: R1, R3, R6, R9

## Permissions (Manifest V3, Chrome & Firefox)

- `storage`, `alarms` (two named alarms: `kindle-sync` at the chosen frequency and `kindle-heartbeat` fixed at 60 s)
- `host_permissions`: none granted at install
- `optional_host_permissions`: the selected region's notebook host (allowlist only: `read.amazon.com`, `read.amazon.ca`, `read.amazon.co.uk`, `lesen.amazon.de`, `lire.amazon.fr`, `leggi.amazon.it`, `leer.amazon.es`, `ler.amazon.com.br`, `read.amazon.com.au`, `read.amazon.in`, `leer.amazon.com.mx`, `lezen.amazon.nl`) and the user's Relego server origin, requested at runtime; the previous region's host permission is released on region change
- No `cookies`, `webRequest`, `tabs`-wide, or `<all_urls>` permission. The extension never reads or
  exports cookies; page HTML never leaves the browser.

## Sync flow (in the user's browser)

```mermaid
sequenceDiagram
    participant Alarm as Browser alarm kindle-sync (chosen frequency, e.g. 6h) / on start
    participant Ext as Extension service worker
    participant Amz as Region notebook host (user session)
    participant Srv as Relego server
    Note over Ext,Srv: Separately, alarm kindle-heartbeat (fixed 60 s) reports liveness, applied frequency and next due time, and fetches user-requested commands and the stored frequency. It never starts a routine sync.
    Alarm->>Ext: tick (extension-owned schedule)
    Ext->>Ext: single-flight check (skip if a sync is running)
    Ext->>Srv: start job (idempotencyKey, trigger=scheduled)
    Srv-->>Ext: jobId + reused + status + knownBooks
    Note over Ext,Srv: Reused running/completed jobs do not execute again. After stale interruption, start a fresh job/key before rebuilding batches.
    Ext->>Amz: load /notebook (same-origin, user's session)
    alt sign-in page / form detected
        Ext->>Srv: fail(code=auth_expired)
    else layout invariants violated
        Ext->>Srv: fail(code=provider_contract_changed, diagnostics)
    else ok
        loop each changed book (all on full_resync)
            Ext->>Amz: load book highlights
            Ext->>Srv: batch (idempotent)
        end
        Ext->>Srv: complete (booksTotal == booksDone)
    end
```

Amazon authentication, CAPTCHA, and MFA are completed **by the user on Amazon's page**; when
sign-in is needed the extension opens the notebook tab and waits. It never fills credentials.
The authentication retry retains the interrupted mode in local extension storage and restores its
alarm after a worker/browser restart. A pending full reread is never downgraded by a routine alarm.

## Parse-profile invariants (checked every run)

1. Notebook container and library list present.
2. Library non-empty ⇒ ≥ 1 book parsed; each book has a title.
3. Each highlight has non-empty text.
4. Export-limit warning element → `truncated = true` for that book (never an error).
5. Unrecognized required structure ⇒ `provider_contract_changed` (code + selector id + counts only).

Zero matching annotations are accepted only when the library advertises zero
highlights; positive or unknown counts without recognized annotation markup are
a contract failure, not an empty success. Publisher truncation is still permitted.
Each notebook request has a 60-second abortable deadline, including body reading.
Routine skipping uses stable provider book keys; a title-derived lookup key is
never trusted as a fingerprint identity.

### Anchor matching is structural, not literal

Anchors are the id or the class **token** of an opening tag, read from parsed attributes; `tag` is
only a narrowing hint. Added classes, single quotes, unquoted attributes and reordered attributes
therefore do not break the profile, and a few anchors carry tolerated alternatives tried in order:

| Anchor | Accepted shapes |
|--------|-----------------|
| library list / empty | `div#kp-notebook-library`, `div#kp-notebook-empty` or `.kp-notebook-empty` |
| book row | any tag whose class tokens include `kp-notebook-library-each-book` |
| book key | `data-book-key`, `data-asin`, then an ASIN embedded in the row `id` (e.g. `id="B00LIVE001"`), then the normalized title |
| row title | `h2#kp-notebook-book-title`, any `h2`, or `.kp-notebook-book-title` |
| row author | `p#kp-notebook-book-author`, `.kp-notebook-book-author`, or the row's `p` |
| annotations | `div#kp-notebook-annotations` |
| annotation block | `.kp-notebook-annotation`, an `annotation-…` id, or `.kp-notebook-highlight` |
| highlight text | `span#highlight`, a `highlight-…` id, or `span.highlight` |
| book page title / author | `h2#kp-notebook-book-title` then any `h2`; the author stays id/class-only because a bare `<p>` there could be highlight prose |

A missing `data-highlight-count` yields `highlightCount = null`, which means "unknown", never zero.

When the row anchor still misses, the diagnostics carry a text-free fingerprint of the list —
`bookRows`, `listElements`, `keyedRows`, `titleAnchors` — so a renamed wrapper is distinguishable
from an empty document without shipping page content. The server stores these diagnostics with the
failed job and returns them on `GET /sync/{provider}`, which is what makes the "report the
diagnostics" step actionable.

## Failure codes → user recovery (surfaced in the web UI)

| Code | Meaning | Recovery steps shown |
|------|---------|----------------------|
| `auth_expired` | Notebook redirected to Amazon sign-in | Open the Kindle notebook in this browser and sign in on Amazon; sync resumes automatically |
| `provider_contract_changed` | Page layout no longer matches profile | Update the extension; meanwhile use local My Clippings/Kobo import; report the diagnostics |
| `network` | Amazon or server unreachable | Check connectivity; the next cycle retries without duplicates |
| `server_rejected` | Relego rejected a batch | Check server version/logs; retry or run full resync |
| `interrupted` | Browser closed mid-run | Keep the browser open; retry (idempotent) |

## Tests

Committed HTML fixtures under `src/relego.extension/tests/fixtures/<regionId>/` (library list, book
page, truncation warning, sign-in redirect, changed layout, empty) for each allowlisted region. A
fixture update requires a profile version bump. Extension tests also cover: picker lists exactly the
allowlist, permission requested only for the selected host, denial leaves state unchanged, the `kindle-sync`
alarm period equals each of the ten frequencies and is re-created on startup/frequency change, the
`kindle-heartbeat` period stays 60 s for all ten, the heartbeat never starts a sync, and overdue or
overlapping alarm firings produce at most one sync.
