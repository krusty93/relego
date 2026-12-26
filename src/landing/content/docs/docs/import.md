---
title: Import
description: Import highlights from your Kindle or Kobo, or sync your Kindle Notebook with the browser extension.
stage: 1
sidebar:
  order: 1
subtitle: "Bring highlights into your library from a Kindle or Kobo file, or sync eligible Kindle highlights from your browser."
---

## Your reader's file

| Reader | File to import | Note |
| --- | --- | --- |
| Kindle | `documents/My Clippings.txt` | Contains device highlights, notes, and bookmarks |
| Kobo | `.kobo/KoboReader.sqlite` | `.kobo` is a hidden folder |

Relego reads the passage, the book title, the author, your own note on the
passage, and where it sits in the book. You do not need SQLite tooling for Kobo,
upload the file as-is.

:::note
`My Clippings.txt` does not include highlights made in Kindle mobile or desktop
apps. Automatic background sync requires the [Kindle browser extension](/docs/reference/kindle-extension/),
which reads eligible highlights from your Kindle Notebook without needing
`My Clippings.txt`.
:::

## 1. Start the server

The server is where your highlights live. It is a single Docker container with a
SQLite database at `/data/relego.db`, one file on your disk that you can back
up by copying it.

From a checkout of the repository, or any directory containing the project's
`docker-compose.yml`:

```sh
docker compose --profile app up -d
```

Check it came up:

```sh
docker compose ps
```

Then open <http://localhost:8080>. That is the Relego web UI, served by the
server itself. If it loads, you are ready to import.

The server also runs the recap scheduler in the background. It does not need to
be reachable from the internet.

:::caution
The MVP server has no authentication. Do not expose its port to the public
internet. Run it on your own machine, your home network, or behind a VPN.
:::

### Mail settings can wait

The server reads its mail settings from the environment. Put them in a `.env`
file next to `docker-compose.yml`:

```ini
RELEGO_KINDLE_EMAIL=your-name@kindle.com
RELEGO_SMTP_HOST=smtp.your-relay.example
RELEGO_SMTP_PORT=587
RELEGO_SMTP_USER=relego
RELEGO_SMTP_PASSWORD=your-relay-password
```

You do not need working mail settings to import. Come back to this when you
reach [Deliver](/docs/deliver/), which covers choosing a relay; the
[environment variable reference](/docs/reference/environment/) has the full
list.

## 2. Get your highlights in

Drag your file onto the **Import** page or use the [CLI](/docs/reference/cli/).
Both upload the entire file to your Relego server. A Kobo database can also
contain reading progress and books without highlights, so only upload it to a
server you trust. The limit is **64 MiB** per file.
Kindle clipping dates use the importing device's local time zone.

After your next reading session, import the file again. Relego skips highlights
already in your library.

### When some entries cannot be read

Relego tells you what happened to every entry in the file. Besides new
highlights and the ones already in your library, the result can list:

- **Notes added to highlights**: notes saved with the passage they annotate
  rather than as separate quotes.
- **Notes from earlier imports moved to their highlights**: notes an earlier
  import kept as separate entries because it could not tell which passage they
  belong to. They now sit on their passage, and the separate entry is gone along
  with any weight or exclusion you gave it.
- **Repeated in the file**: the same highlight written more than once, kept once.
- **Nothing to import, such as bookmarks**: entries with no passage or note.
- **Could not be read**: entries Relego did not understand, so it left them out.

Unreadable entries never stop the rest of the file from importing. Relego
groups them by problem and names them by entry number: the first entry in
`My Clippings.txt` is entry 1, and each `==========` line ends an entry. Use
those numbers to find them in the file. A file in which no entry can be read
imports nothing and says why.

If an entry is not readable, check that the file is exactly as your reader
wrote it. If it is, the entry is probably in a layout or a language Relego does
not know yet. [Open an issue](https://github.com/Krusty93/relego/issues) with
your reader's language and the entry's header line (the line under the book
title), so Relego can learn it. Leave out the passage if it is private.

A note Relego could not read stays as it was in your library. A later import
never erases it, so you can import again once Relego reads the entry.

### Kindle

To sync eligible cloud highlights automatically, install and connect the
[Kindle browser extension](/docs/reference/kindle-extension/). The browser,
extension, and Relego server must be running for sync to work.

For a local import, including highlights that are not available in the Kindle
Notebook, use your Kindle over USB:

- Connect your Kindle over USB and wait for it to appear on your computer
- In Relego web, go to **Import**, then drop in
`documents/My Clippings.txt` or click to browse for it.

![Relego's web interface open to the Import page, showing the Kindle and Kobo file upload area.](/images/docs/relego-web-import.webp)

Relego reads `My Clippings.txt` from a Kindle set to any of these languages:
English (United Kingdom and United States), Italian, German, Spanish, French,
Brazilian Portuguese, Dutch, Russian, Japanese and Simplified Chinese. A file
that mixes languages, for example because you changed your Kindle's language,
imports in full. Entries written in another language are listed as not
readable; see
[When some entries cannot be read](#when-some-entries-cannot-be-read).

### Kobo

Importing from Kobo requires USB connection:

- Connect your Kobo over USB and wait for it to appear on your computer.
- Copy the `.kobo` directory from the device to your computer. If you don't see the directory, you have to enable hidden files in your file manager settings.
- In the Relego web, go to **Import**, then drop in `.kobo/KoboReader.sqlite` or click to browse for it.

## Your notes become chapters and tags

Your own notes are imported next to the passage they belong to, not as separate
quotes. Relego also reads the small vocabulary Readwise teaches, so a library you
already annotated keeps its meaning:

| At the start of a note | What Relego does |
| --- | --- |
| `.h1`, `.h2`, `.h3` | Makes the passage a chapter title at that level, and builds a chapter tree per book |
| `.h1` followed by text | Chapter title, with the remaining text as that chapter's summary |
| `.c1` … `.cN` | Marks a fragment of one continuous passage, so the fragments are shown joined in order |
| `.prob`, `.prob .review` | Files the passage under those tags |
| `.prob a real comment` | Tag `prob`, comment `a real comment` |

Only leading, space-separated dot-words are markers. Everything after them is
your comment, and your spelling is kept as written even though matching ignores
case. A note on its own, with no passage, is kept as a note.

:::note
Older Relego versions saved notes as separate highlights with a `[my note] `
prefix. That prefix is retired: an existing library is converted once on
upgrade, and it is never needed again or recognised on a new import.
:::

To update chapters or tags, edit or delete the marker on your device and import
the file again. The annotation stays in your library even if you remove its marker.

## Browse by chapter and tag

Open **Highlights** in the web interface: the contents list beside the highlights
narrows it to one chapter — on a narrow screen that list becomes a strip pinned
under the header, so it stays in reach while you scroll — and the tag chips
narrow it to one word, so `.prob` passages are one click away. Filtering by
chapter and by tag at the same time is allowed.

From a terminal, the same views:

```sh
relego highlights chapters --book 7
relego highlights list --book 7 --chapter 12
relego highlights list --tag prob
```

See the [CLI reference](/docs/reference/cli/#browsing-annotations) for all filters.

## Next

You have a library. [Deliver your first recap →](/docs/deliver/)
