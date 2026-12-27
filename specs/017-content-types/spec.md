# Feature Specification: Content Types Beyond Books

**Feature Branch**: `017-content-types`

**Created**: 2026-12-27

**Status**: Draft

**ADR**: [ADR-013 — Content Types, Source Identity and Typed Positions](../../docs/adr/013-content-types-and-source-identity.md)

**Input**: User description: "Implement FR-10 of the V1 PRD: the library holds highlights from books, articles, tweets, podcasts, and supplementals as first-class source documents, so content the competitor's exports carry is stored, organized, exported, and recapped without being forced into a book. FR-10 is a prerequisite of FR-03 (Readwise CSV/Markdown migration)." Decisions taken while specifying: the user can retype a source manually; a source that reports no type follows the competitor's default rule extended to tweet URLs; the library stays unified, with a type badge and a type filter.

## User Scenarios & Testing *(mandatory)*

### User Story 1 — Every Source Has a Content Type, and Existing Books Stay Intact (Priority: P1)

A reader upgrades Relego. Every source already in the library — everything imported from Kindle files, Kobo devices, and Kindle cloud sync — is now shown as a **book**, with every highlight, note, chapter, tag, weight, exclusion, and delivery history exactly as before. From now on every source in the library has exactly one content type: book, article, tweet, podcast, or supplemental. Local device imports and Kindle cloud sync keep producing books.

**Why this priority**: The content type is the foundation every other story and every later V1 feature (Readwise migration, organization, Notion export) builds on. Upgrading must never cost the reader anything they already have; if adopting content types disturbs existing data, nothing else in this feature is worth shipping.

**Independent Test**: Take a library created by the current release (books with highlights, notes, heading markers, tags, weights, exclusions, and recap history), upgrade it, and verify that every source is a book, that highlight and source counts are unchanged, that nothing was duplicated, and that re-importing the same Kindle and Kobo files afterwards reports only duplicates.

**Acceptance Scenarios**:

1. **Given** a library created by the earlier release, **When** the reader upgrades, **Then** every existing source is a book and keeps its title, author, highlights, notes, positions, chapters, tags, weights, exclusions, and recap history unchanged.
2. **Given** an upgraded library, **When** the reader re-imports the same Kindle or Kobo files, **Then** every entry is reported as a duplicate and no new source or highlight is created.
3. **Given** an upgraded library, **When** a Kindle file import, Kobo import, or Kindle cloud sync adds a new source, **Then** the new source is a book.
4. **Given** the upgrade has run once, **When** the server restarts, **Then** the upgrade does not run again and changes nothing.

---

### User Story 2 — See and Filter the Library by Content Type (Priority: P1)

A reader opens the library and sees a single list of sources, each with a badge naming its content type. They filter the library — and the highlights list — to one content type, for example only podcasts, alone or together with the existing book, chapter, tag, and text filters. Wording that used to say "book" now uses a neutral word wherever it covers every content type, while a source that is a book is still called a book.

**Why this priority**: Content types exist so a mixed library stays understandable. Without a visible type and a way to narrow by it, articles and tweets would sit among books with nothing to tell them apart.

**Independent Test**: With a library containing sources of several content types, verify that each source shows its type in the web interface and the CLI, that filtering by each type returns exactly the sources and highlights of that type, and that combining the type filter with an existing filter returns only highlights matching both.

**Acceptance Scenarios**:

1. **Given** a library with sources of several content types, **When** the reader opens the library, **Then** every source shows a badge with its content type.
2. **Given** the reader filters the library by "podcast", **When** the list is shown, **Then** only podcast sources are listed and the filter is visibly active.
3. **Given** the reader filters highlights by "article" and by a tag, **When** results are shown, **Then** only highlights from articles that also carry that tag are listed.
4. **Given** a content type has no sources, **When** the reader filters by it, **Then** an empty state explains that no sources of that type exist yet, rather than an error.
5. **Given** the reader lists sources or highlights from the CLI, **When** output is printed, **Then** each source shows its content type, and the same type filter is available.

---

### User Story 3 — Correct a Source's Content Type (Priority: P2)

A reader sent web articles to their Kindle with Send-to-Kindle, so Relego imported them as books. From the web interface or the CLI, they change one source's content type to "article". The change keeps every highlight, note, tag, weight, exclusion, and delivery record of that source, and later imports of the same source do not undo it.

**Why this priority**: Before the Readwise migration ships, this is the only way non-book content can appear in the library, and it fixes a real problem: Send-to-Kindle personal documents are imported as books today. It also lets the reader correct any type an import gets wrong later.

**Independent Test**: Retype an imported book to "article" from the web interface and another from the CLI, verify that the source and all its highlights now report the new type and keep every other attribute, then re-import the original file and verify the type stays "article" and nothing is duplicated.

**Acceptance Scenarios**:

1. **Given** a source imported as a book, **When** the reader changes its content type to "article", **Then** the source is shown as an article and its highlights, notes, tags, weights, exclusions, and recap history are unchanged.
2. **Given** a source the reader has retyped, **When** the same source is imported again from a source that reports a different type, **Then** the reader's chosen type is kept and no duplicate source or highlight is created.
3. **Given** a source the reader has retyped, **When** the reader changes it back to its original type, **Then** the source behaves as if it had never been retyped, and later imports may update its type again.
4. **Given** the reader requests an unknown content type, **When** the change is submitted, **Then** it is rejected with an actionable message listing the five valid types, and the source is unchanged.
5. **Given** the reader requests a change for a source that does not exist, **When** the change is submitted, **Then** an actionable not-found message is returned.

---

### User Story 4 — Import Non-Book Content with Its Own Metadata and Positions (Priority: P2)

Any import that carries non-book content — a future competitor-file import, a messaging capture, or a community source — hands Relego the content type it knows, the source's link, the link of an individual highlight (such as a single tweet or podcast clip), and a position in the form that content uses: a reading order, a character offset, a time into a recording, or no position at all. Relego stores all of it, orders each source's highlights by those positions, and presents each position in the form its kind implies — a podcast clip shows its timestamp, not a location. When an import does not report a content type, Relego applies the default rule instead of guessing from the text.

**Why this priority**: This is what makes FR-03 possible. It ships before any import path uses it, so its value is realized by the next feature; until then it is exercised through the import contract and its tests.

**Independent Test**: Through the import contract, submit a mixed batch containing a book, an article with a link, a tweet with a tweet link, a podcast with time positions, a supplemental, and records with no type; verify each source's type, links, and position kind are stored and presented as specified, that highlights are ordered by their positions, and that submitting the same batch again creates nothing new.

**Acceptance Scenarios**:

1. **Given** an import that reports a content type for a source, **When** it is stored, **Then** the source has exactly that type.
2. **Given** an import that reports no content type and no source link, **When** it is stored, **Then** the source is a book.
3. **Given** an import that reports no content type and a source link on `twitter.com` or `x.com` (including their subdomains), **When** it is stored, **Then** the source is a tweet.
4. **Given** an import that reports no content type and any other source link, **When** it is stored, **Then** the source is an article.
5. **Given** podcast highlights positioned by time into the recording, **When** the reader views them, **Then** each shows its timestamp (for example `1:02:15`) and they are listed in time order.
6. **Given** highlights positioned by reading order or by character offset, **When** the reader views them, **Then** they are listed in that order and the position is shown in a form that names its kind, never as a Kindle location.
7. **Given** a highlight with no position, **When** the reader views it, **Then** the position is shown as unknown and the highlight stays listed in the order it was received.
8. **Given** a source or highlight link is reported, **When** the reader views the source or highlight, **Then** the link is shown and can be opened.
9. **Given** a source that reports no title or no author, **When** it is stored, **Then** it is imported with that field unknown rather than rejected, and the import report counts it as added.
10. **Given** an import that reports an unsupported content type or position kind, **When** it is processed, **Then** the affected records are reported as rejected with a reason code, and the rest of the import is stored.
11. **Given** the same mixed import is submitted twice, **When** the second import completes, **Then** every record is reported as a duplicate.

---

### User Story 5 — Recaps Include Every Content Type (Priority: P3)

A reader with articles, tweets, and podcasts in their library receives a recap. Highlights from every content type are eligible for selection; weights and exclusions apply to them exactly as they do to books; and each section of the recap names its source and, when the source is not a book, its content type. Positions appear in the form their kind implies.

**Why this priority**: Recaps already work for books, and the PRD requires every content type to be eligible. It comes last because it changes presentation, not selection.

**Independent Test**: Build a library with one source of each content type, deliver a recap that selects from all of them, and verify each type can be selected, that excluding a podcast removes its highlights from selection, and that the recap labels non-book sources with their type and shows podcast timestamps.

**Acceptance Scenarios**:

1. **Given** a library with sources of every content type, **When** a recap is selected, **Then** highlights from any content type can be selected under the same weighting rules as books.
2. **Given** the reader excludes an article, **When** a recap is selected, **Then** none of that article's highlights are selected.
3. **Given** a recap includes a podcast highlight, **When** it is delivered by email or to the reading device, **Then** its section names the podcast, labels it as a podcast, and shows the highlight's timestamp.
4. **Given** a recap includes only books, **When** it is delivered, **Then** it reads the same as it did before this feature.

---

### Edge Cases

- A source imported as a book and later reported as an article by a different import (same title and author, no link): it stays one source; its type follows the newer report unless the reader has retyped it.
- Two articles with the same title and author but different source links: they stay two distinct sources.
- A source with no title: it is stored with an unknown title, is listed, filterable, and retypable, and is presented with its link or another non-invented placeholder; Relego never invents a title.
- A tweet with no author: imported with an unknown author rather than rejected.
- A source link that is not a valid URL: it is kept as reported but does not drive the default type rule; the source defaults to a book.
- A source link on a look-alike host (for example `nottwitter.com` or `x.com.example.org`): it is not treated as a tweet link and defaults to an article.
- Highlights within one source with mixed position kinds (for example some timed, some without a position): they keep a stable order — positioned highlights in position order, unpositioned ones in received order — and each shows its own kind.
- A time position of zero or one beyond the recording's length: stored and shown as reported; Relego does not validate recording lengths.
- Heading markers in a non-book source: chapters are derived exactly as for books; a source without markers simply has no chapters and stays fully usable.
- Retyping a source that is excluded from recaps: it stays excluded.
- A supplemental source: treated like any other content type, including retyping in either direction.
- Retyping a source while an import that touches it is running: the reader's choice is kept once both finish.

## Requirements *(mandatory)*

### Functional Requirements

**Content type model**

- **FR-001**: System MUST assign every source exactly one content type from the fixed set: book, article, tweet, podcast, supplemental.
- **FR-002**: System MUST NOT include the content type in a source's or a highlight's identity, so that retyping or a changed type report never creates a duplicate source or highlight.
- **FR-003**: System MUST treat two sources with the same title and author but different reported source links as distinct sources; sources with no link keep today's identity rules.
- **FR-004**: System MUST keep each highlight's existing identity unchanged, including its raw reported position, so that every record imported before this feature still matches on re-import.

**Upgrade of existing data**

- **FR-005**: System MUST make every source that exists when this feature is installed a book, preserving all of its highlights, notes, positions, chapters, tags, weights, exclusions, and recap history.
- **FR-006**: System MUST perform that upgrade at most once; running it again, or restarting, MUST change nothing.

**Type assignment on import**

- **FR-007**: System MUST accept an optional content type for each source on every import path, and use it when present.
- **FR-008**: System MUST, when an import reports no content type, assign: tweet if the source link's host is `twitter.com`, `x.com`, or a subdomain of either; article if the source has any other valid link; book otherwise. The type MUST never be inferred from the title, author, or highlight text.
- **FR-009**: System MUST keep assigning the book type to sources imported from local Kindle files, Kobo devices, and Kindle cloud sync.
- **FR-010**: System MUST, when a later import reports a different content type for an existing source, update the source's type to the reported one — unless the reader has retyped the source, in which case the reader's type is kept.
- **FR-011**: System MUST reject records that report an unsupported content type with a reason code in the import report, while storing the rest of the import.

**Metadata**

- **FR-012**: System MUST store, when the import provides them, a source link for each source and a link for each individual highlight, and present both to the reader as openable links.
- **FR-013**: System MUST accept sources whose title or author is missing, store those fields as unknown, and never synthesize them.

**Positions**

- **FR-014**: System MUST support these position kinds for highlights: Kindle location, page, reading order, character offset, time offset into a recording (in seconds), and no position.
- **FR-015**: System MUST order a source's highlights by their positions, keeping highlights with no position in the order they were received, so that the order is stable across reads.
- **FR-016**: System MUST present each position in the form its kind implies: location and page as today, a time offset as a timestamp in hours, minutes, and seconds, and reading order and character offset labeled with their kind; a missing position is shown as unknown.
- **FR-017**: System MUST reject records that report an unsupported position kind, or a position value that does not fit its kind, with a reason code in the import report, while storing the rest of the import.

**Manual retyping**

- **FR-018**: Users MUST be able to change a source's content type to any of the five types from the web interface and from the CLI.
- **FR-019**: System MUST keep every highlight, note, chapter, tag, weight, exclusion, and recap record of a retyped source unchanged.
- **FR-020**: System MUST remember that a source's type was chosen by the reader, until the reader sets it back to the type last reported by an import, after which imports may update it again.
- **FR-021**: System MUST reject a retype request naming an unknown type with an actionable error listing the valid types, and a request for an unknown source with an actionable not-found error.

**Library presentation and filtering**

- **FR-022**: System MUST show each source's content type wherever sources are listed or a source is shown, in the web interface and the CLI.
- **FR-023**: Users MUST be able to filter sources and highlights by content type, alone or combined with the existing book, chapter, tag, and text filters; combined filters MUST return only items matching all of them.
- **FR-024**: System MUST use neutral wording (for example "source") instead of "book" wherever the wording covers every content type, while still calling a book a book.
- **FR-025**: System MUST derive chapters from heading markers for every content type exactly as for books, and MUST keep sources without markers fully usable without chapters.

**Recaps**

- **FR-026**: System MUST make highlights of every content type eligible for recap selection under the existing weighting, exclusion, and delivery-history rules.
- **FR-027**: System MUST label each recap section with its source and, when the source is not a book, its content type, and show positions in the form their kind implies.
- **FR-028**: System MUST deliver recaps that contain only books exactly as before this feature.

**Downstream contracts**

- **FR-029**: System MUST expose each source's content type, links, and each highlight's position kind through the same read surfaces the web interface and CLI use, so later portable exports and the Notion export can carry them without another model change.

### Key Entities

- **Source**: A document the reader highlighted — formerly always a book. Has a title (may be unknown), an author (may be unknown), exactly one content type, an optional source link, and a marker of whether the reader chose its type. Owns its highlights; identity is title, author, and source link, never its type.
- **Content type**: One of book, article, tweet, podcast, supplemental. Book is the type of everything imported before this feature and of every local-device and Kindle cloud import.
- **Highlight**: A passage, note, or heading marker in a source. Gains an optional highlight link and one of the supported position kinds; its identity is unchanged.
- **Position**: Where a highlight sits in its source: a value plus its kind — location, page, reading order, character offset, time offset, or none. Determines ordering and how the position is presented.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: After upgrading a library created by the earlier release, 100% of existing sources are books, and source and highlight counts, notes, tags, weights, exclusions, and recap history are identical to before the upgrade.
- **SC-002**: Re-importing the same Kindle, Kobo, or mixed-type data after the upgrade creates zero new sources or highlights.
- **SC-003**: A reader can find every source of a given content type with one filter action, and the result contains no source of any other type.
- **SC-004**: A reader can change a source's content type in under 30 seconds from the web interface, and the change survives every later re-import of that source.
- **SC-005**: For a mixed import covering all five content types and all six position kinds, 100% of records are stored with the expected type and position, or reported as rejected with a reason; none are silently dropped.
- **SC-006**: 100% of podcast highlights with a time position show a timestamp rather than a location, in the library and in recaps.
- **SC-007**: A recap that contains only books is unchanged compared with the earlier release.

## Assumptions

- This feature delivers the model, presentation, filtering, retyping, and import contract for content types. The Readwise CSV and Markdown imports that first produce non-book content belong to FR-03 and are out of scope here, as are portable exports and the Notion export (FR-06), which build on the read surfaces in FR-029.
- Supplementals are treated like any other content type; Relego does not distinguish competitor-generated content beyond the type itself.
- The default rule for untyped imports follows the competitor's documented behavior (a link means an article, otherwise a book), extended so that `twitter.com` and `x.com` links mean tweets.
- Fetching, storing, or rendering the full content of articles, tweets, podcasts, or videos is out of scope; only highlights and their metadata are stored. The competitor's reading-application kinds (emails, RSS items, PDFs, videos) are not content types.
- Local device imports and Kindle cloud sync do not gain the ability to report other content types in this feature; a reader corrects such sources by retyping them.
- The library keeps a single list for all content types; separate sections per type were rejected in favor of a type badge and a type filter.
- The single-user, unauthenticated model is unchanged.
