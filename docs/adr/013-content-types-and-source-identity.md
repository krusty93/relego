# ADR-013: Content Types, Source Identity and Typed Positions

**Status:** Accepted
**Date:** 2026-12-27
**Relates to:** [ADR-009](009-reading-annotations-vocabulary-and-derived-context.md), which defines annotation identity, [ADR-011](011-core-architecture.md), which makes the server the only parser and keeps Core to contracts, and [ADR-008](008-kobo-reader-sqlite-source.md), which registers highlight sources. Requirements: [PRD V1](../prds/prd-v1.md) FR-10 and FR-03; specification: [`specs/017-content-types/spec.md`](../../specs/017-content-types/spec.md).

## Context

Every source in the library is a book. The schema has no other kind of document:

- `books (id, user_id, author_id, title)` holds sources, and `uq_books_user_author_title` on `books(user_id, author_id, title)` is their identity ([`SchemaBootstrap.cs`](../../src/Relego.Server/Infrastructure/Database/SchemaBootstrap.cs), table at line 30, index at line 108).
- A passage's identity is `uq_highlights_user_book_passage` on `highlights(user_id, book_id, text, coalesce(source_position, ''))`, and a note-only row's identity is `uq_highlights_user_book_note` on `highlights(user_id, book_id, note)` (same file, around line 488, set by ADR-009).
- `highlights.position_kind` is limited by a `CHECK` to `'location'` and `'page'` (same file, line 53).
- Imports find or create the source by user, author and title, then look a highlight up by its identity and update it in place ([`SyncRepository.cs`](../../src/Relego.Server/Data/SyncRepository.cs), lines 25–145).

FR-03 asks Relego to import the competitor's CSV and Markdown exports without loss, and FR-10, its prerequisite, asks for the content the competitor carries. [Readwise](https://readwise.io/api_deets) groups highlights under books, articles, tweets, podcasts and supplementals. Its location types are `page`, `location`, `order`, `offset`, `time_offset` (seconds into a recording) and `none`. It de-duplicates highlights by title, author, text and source URL, and when a record names no category it assumes an article if a source URL exists and a book otherwise.

Today none of that fits. An article, a tweet or a podcast would have to become a book, a time offset would have to pass as a location, and two articles with the same title and author but different URLs would merge into one source.

Three constraints apply to any change:

- **Existing data must not move.** Libraries created by earlier releases must upgrade without a duplicated, reset or reinterpreted record, and re-importing the same Kindle or Kobo file afterwards must report only duplicates. Highlight identity includes the raw `source_position` string, so that string must stay byte-identical.
- **Types are reported, not guessed.** FR-10 forbids inferring a type from title, author or text.
- **The reader can be right when the source is wrong.** Send-to-Kindle personal documents arrive as books today, though many are articles.

## Options

### 1. Keep the book-only model and map other content into books

No schema change: an article becomes a book whose title is the article's, and a podcast's timestamps become locations or plain text. The import is lossy by design. The library can no longer say what a source is, filters and recap labels cannot tell a podcast from a novel, and an export back to the competitor's format cannot restore the original type. This defeats the migration fidelity FR-03 exists for.

### 2. A separate table or entity per content type

`articles`, `tweets`, `podcasts` and so on, each with the columns its type needs. Each type stays explicit, but everything that hangs off a source today — highlights, exclusions, chapters, tags, weights, recap selection, filters, the REST read surfaces, the web and CLI listings — would have to be repeated or unioned for every type. Retyping a source would mean moving it and its highlights between tables. The types share almost all their data and behaviour, so the split costs far more than it separates.

### 3. Content type as an attribute of one generalized source

Keep a single source entity and give it a content type from a fixed set, an optional source link and a record of whether the reader chose the type. Highlights gain an optional link and more position kinds. Organization, recaps and filtering keep working on one entity; a type filter is one more predicate.

Within option 3, two further questions:

- **Is the content type part of identity?** Including it would keep a book and an article with the same title and author apart. But retyping a source, or an import that reports a different type for the same document, would then create a second source and duplicate every highlight, which FR-10 forbids.
- **Can a missing type be inferred from the text?** Heuristics on titles, authors or highlight text would sometimes be right, but their answers are unstable and cannot be explained to the reader. FR-10 forbids it.

## Decision

Adopt **option 3**, with the content type kept out of identity and never inferred from text.

1. **One content type per source.** Every source has exactly one of `book`, `article`, `tweet`, `podcast`, `supplemental`, matching the competitor's categories. Sources that exist at upgrade become books through a one-time migration recorded in `schema_migrations` (ADR-009), so restarting changes nothing.
2. **Type is not identity.** Neither source nor highlight identity includes the content type. Retyping a source, or a later import that reports another type, never creates a source or a highlight.
3. **Source identity gains the link.** A source is identified by user, title, author and source link. The link is optional; a source without one keeps today's identity of user, author and title. Two articles with the same title and author but different URLs stay two sources.
4. **Highlight identity is unchanged.** The ADR-009 indexes stay as they are, including the raw, byte-identical `source_position`, so every record imported before this decision still matches on re-import. Highlights gain an optional per-highlight link, which is not part of identity.
5. **Typed positions.** `position_kind` accepts `location`, `page`, `order` (reading order), `offset` (character offset), `time_offset` (seconds into a recording) and `none`. A source's highlights are ordered by position, with unpositioned highlights in received order. Presentation follows the kind: location and page as today, a time offset as `h:mm:ss`, order and offset labelled with their kind, and none as unknown. An unsupported kind, or a value that does not fit its kind, is rejected per record with a reason code; the rest of the import is stored.
6. **Default for untyped imports.** When an import reports no type, the server assigns `tweet` if the source link's host is `twitter.com`, `x.com` or a subdomain of either; `article` for any other valid link; and `book` otherwise, including invalid links. This is the competitor's documented rule extended to tweet links. Local Kindle files, Kobo imports and Kindle cloud sync always produce books. An unsupported reported type is rejected per record with a reason code.
7. **The reader's type wins.** The reader can retype a source from the web interface and the CLI. The server stores both the type last reported by an import and whether the current type was chosen by the reader. Without a reader choice, a later import reporting a different type updates the source. With one, imports never override it, until the reader sets it back to the last reported type, which clears the choice.
8. **One library.** Sources of every type stay in a single list with a type badge and a type filter, combinable with the existing book, chapter, tag and text filters. Separate sections per type were rejected: they split one library into several, each needing its own filters and empty states.

As ADR-011 requires, the default rule, the position kinds and their validation live on the server; Core carries only the request and response contracts, and clients send what the source reported.

**Rationale:** one entity with a type attribute is the smallest change that keeps every record meaningful. Everything a reader does with a source — curating, excluding, weighting, recapping, filtering — is independent of its type, so it should be written once. Keeping the type out of identity is what makes retyping and changed reports safe: the source and its highlights are the same records before and after. Adding the link to source identity matches how the competitor itself tells documents apart, without changing anything for the link-less sources every existing library is made of. Leaving highlight identity alone is the only way to guarantee that the upgrade and later re-imports duplicate nothing. Remembering the reader's choice separately from the last reported type lets imports keep correcting types the reader never touched, without undoing a correction the reader made.

## Consequences

- **Schema migration on existing databases.** The source table gains a content type, an optional source link, the last reported type and the reader-choice marker; its unique index changes to include the link; highlights gain an optional link and a wider `position_kind` check. SQLite cannot alter a `CHECK` in place, so `highlights` is rebuilt, with the same `PRAGMA foreign_keys` handling ADR-009 introduced. The migration is guarded by `schema_migrations`, keeps every id, and is one-way: rolling back means restoring the pre-upgrade `/data` volume.
- **"Book" naming in the interfaces.** The `/books` REST routes, the web library and the `relego` CLI say "book" where they now mean any source. Wording must become neutral wherever it covers every type, while a book is still called a book. For the REST API this is one more input to the planned redesign of the API surface ([#583](https://github.com/krusty93/relego/issues/583)): it must name sources neutrally, expose content type, links and position kind, and offer a route to retype a source, rather than adding these to `/books` and renaming them later.
- **Later features build on these fields.** FR-03 imports and portable exports and the Notion export (FR-06) carry content type, links and position kind through the same read surfaces the web and CLI use, without another model change.
- **Recaps.** Every type is eligible under the existing weighting, exclusion and delivery rules. Recap sections name non-book types and show positions in the form their kind implies; a recap of books only reads as before.
- **Chapters are not book-only.** Heading markers derive chapters for any type, as in ADR-009; a source without markers simply has none.
- **Risk: merges across types without a link.** Two different documents with the same title and author and no link — say, a book and a podcast episode named after it — are one source, and its type follows the newer report unless the reader retyped it. This is today's behaviour for books and the price of not putting the type in identity. Links, where the source reports them, keep such documents apart.
- **Existing sources stay books.** Local device imports and cloud sync gain no way to report another type in this feature; a reader fixes a mis-typed Send-to-Kindle document by retyping it, and the choice survives every re-import.
