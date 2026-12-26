# ADR-012: A Locale Table for `My Clippings.txt` Headers

**Status:** Accepted
**Date:** 2026-12-25
**Relates to:** [ADR-005](005-my-clippings-txt-highlight-source.md), which makes `My Clippings.txt` a highlight source, and [ADR-011](011-core-architecture.md), which makes the server its only parser.

## Context

A Kindle writes each entry of `My Clippings.txt` in the device's UI language at the time of the clipping. The server's parser ([`ClippingsParser`](../../src/Relego.Server/Parsing/ClippingsParser.cs)) recognises only the English header line, with one regex:

```text
^- Your (?<type>Highlight|Note|Bookmark) on (?<location>.+?) \| Added on (?<date>.+)$
```

It reads dates with an English format only. Other languages write other header lines, here Italian, German and Japanese:

```text
- La tua evidenziazione a pagina 12 | posizione 100-102 | Aggiunto in data lunedì 2 marzo 2026 20:41:00
- Ihre Markierung bei Position 120-121 | Hinzugefügt am Freitag, 26. April 2013 um 00:49:32 Uhr
- 位置No. 199-200のハイライト |作成日: 2018年1月1日 月曜日 12:00:00
```

Japanese puts the position before the type, and Chinese writes a page as `第222页`, with the number inside the word. Every entry the regex did not match was dropped without a word: the import reported 0 highlights and the CLI exited with code 0 ([#536](https://github.com/krusty93/relego/issues/536)).

One language is not one shape. A single Italian library produced nine header shapes, including page and location, location only, page only, bookmarks introduced by `Il tuo` where highlights and notes use `La tua`, Roman page numbers (`xxvii`), the word `Cover` as a page, page ranges such as `10-10`, and a double space after the leading dash. A file can also mix languages: changing the device language changes only the entries written afterwards.

Two constraints apply to any fix:

- **English must not change.** Annotation identity includes the raw `source_position`. If the stored text of an English position changed, re-importing an existing file would duplicate its highlights.
- **No silent loss.** An entry the parser cannot read must be reported, and must not clear what the server already stores.

## Options

### 1. One regex and date format per language

Each pattern is simple on its own, and English keeps its current regex. But shapes multiply per language (nine for Italian alone), every new language is new code and a server release, and a file that mixes languages still needs the right pattern chosen per entry.

### 2. Localized dates through .NET `CultureInfo`

.NET already knows month and day names for most cultures, so there is no list to maintain. But that data comes from ICU on the host and differs between Windows, used for development, and the Linux container Relego ships in. Kindle's strings do not always match CLDR either: genitive month names, abbreviations, `Uhr`, `上午`/`下午`, and two-digit years on old firmware. It also covers only the date; the rest of the header still needs per-language rules.

### 3. Reuse an existing parser

Parsers such as calibre plugins already read many languages. They are GPL-licensed and would add an external dependency. Only public facts about Kindle's UI strings may be reused, never another project's code or test fixtures.

### 4. A table of Kindle UI strings driving one header reader

Keep each language's strings as data and read every header with one structural reader that looks them up. A new language becomes a data change plus a test, and nothing depends on the host's culture data. The cost is a table that must be curated with its sources, and a reader more complex than one regex.

## Decision

Adopt **option 4**. The table is the JSON resource `src/Relego.Server/Parsing/Locales/kindle-clippings-locales.json`, embedded in the server.

Each locale entry records:

| Field | Content |
|---|---|
| `id`, `name` | Locale identifier and display name |
| `provenance` | `device-verified`, `parser-fixture` or `unverified` |
| `sources` | Public references for the strings |
| Type keywords | One list each for highlight, note and bookmark. Keywords rather than full phrases, so `Tu subrayado` and `Mi subrayado` both match |
| Connectors | Words joining type and position: `on`, `at`, `a`, `alla`, `sur la`, `の`… |
| Position kinds | Page and location, as prefix keywords or `{n}` patterns for suffix and circumfix forms (`第{n}页`, `{n}ページ`) |
| Range separators | `-`, `–`, `—`, `~`, `～`, `t/m`, shared by all locales |
| Position markers | `No.`, `Nr.`, `№`, `#`, `:` written between a position word and its number, shared by all locales |
| Added-on phrases | The words that introduce the date |
| Date words | Month names (nominative, genitive, abbreviated), the year, month and day markers of CJK dates, and meridiem strings |

The reader follows these rules:

- **Per entry, never per file.** Each header is matched against the union of all locales, so a file that mixes languages imports in full.
- **Header structure.** A header is a leading dash (`-`, `–` or `—`), a type keyword joined by a connector to the raw position, and an added-on part after the last `|`. In Japanese and Chinese the position comes before the type keyword instead. The reader ignores byte-order marks, bidi controls and the spacing after the dash. The entry separator is ten `=`, even with surrounding whitespace or a byte-order mark. A header with a date but no known type keyword is skipped as `unknown-entry-type`, because guessing a type would store an unstable identity; any other unreadable header is `header-unreadable`.
- **English stays byte-identical.** For an English entry, the stored raw position is exactly the substring the old regex captured, so existing annotations keep their identity on re-import. Oracle tests run the old regex and date format next to the new reader over an English corpus and require the same output.
- **Positions.** `SourcePosition` reads every page and location a raw position names, in any affix form, into a canonical kind (`location` or `page`) with `Start` and `End`. When a header has both, location is the counter used for ordering: it is finer, and Kindle books always have it. Roman numerals and words such as `Cover` keep the page kind with no number. A range end that repeats only the start's last digits, such as `143-46`, is written out (146).
- **Dates.** The reader takes year, month (name or number), day, time and meridiem using the table's strings, then converts the result with the existing device time zone logic, unchanged. The locale never selects a time zone.
- **Nothing is dropped silently.** An entry whose header cannot be read is skipped and reported with a reason, such as `header-unreadable` or `unknown-entry-type`. The import fails with 422 only when no entry at all could be read. A book whose export had an unreadable entry keeps its stored notes, because that entry may have been a note.

`provenance` states how each locale is known: `device-verified` strings were seen on a Kindle, `parser-fixture` strings appear in a header line from another project's public test data, and `unverified` strings come from other public sources with no real header line to confirm them.

### Languages covered

The table has a locale for every language in the Kindle language menu, as listed on the maintainer's Kindle on 2026-12-26:

| Kindle menu entry | Locale | Locale provenance |
|---|---|---|
| Deutsch | `de` | `parser-fixture` |
| English (United Kingdom) | `en` | `device-verified` |
| English (United States) | `en` | `device-verified` |
| Español | `es` | `parser-fixture` |
| Français | `fr` | `parser-fixture` |
| Italiano | `it` | `device-verified` |
| 日本語 | `ja` | `parser-fixture` |
| Nederlands | `nl` | `parser-fixture` |
| Português (Brasil) | `pt-BR` | `parser-fixture` |
| Русский | `ru` | `parser-fixture` |
| 简体中文 | `zh-Hans` | `parser-fixture` |

Both English entries write the same header words, so they share `en`. They differ only in the date: English (United States) writes `Monday, March 2, 2026 8:41:00 PM`, while public samples show English (United Kingdom) writing the day first with a 24-hour clock, `Monday, 2 March 2026 20:41:00`. The date reader reads both orders. Every English device file seen so far uses the US order.

A `parser-fixture` locale becomes `device-verified` once a file from a Kindle set to that language confirms its strings. Another Kindle model or firmware may offer a language this menu lacks: its entries are reported as not readable, and supporting it is a table change.

## Consequences

- **New languages are data.** Supporting a language, or a header shape Kindle changes, means editing the table and adding a test case, not writing parsing code. A locale matrix test reads a whole sample file for every entry of the Kindle language menu and requires a sample for every locale in the table, so a language added without its sample headers fails the build.
- **Mixed files import.** A library whose device language changed over time imports every readable entry, and the rest are reported per entry.
- **No host culture dependency.** Parsing gives the same result on a Windows development machine and in the Linux container.
- **English is unchanged.** Existing English imports keep their raw positions, dates and identity; the oracle tests guard this.
- **The table must be curated.** `unverified` locales may have gaps until someone reports a real header line. Because every header is matched against all locales, a new entry's keywords must not make another locale's headers ambiguous, and the per-locale tests must cover this.
- **Ordering changes for some books.** A book that mixes entries with both page and location and entries with location only used to fall back to date order, because the entries reported different counters. It is now ordered by location.
- **Raw positions stay in the device language.** A stored position such as `posizione 100-102` is kept and shown as written; only its parsed kind and numbers are canonical.
- **Other sources are unaffected.** Kobo imports ([ADR-008](008-kobo-reader-sqlite-source.md)) and cloud sync do not read `My Clippings.txt`.
