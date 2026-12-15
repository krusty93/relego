import { readFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import { expect, test, type Locator } from "@playwright/test";
import { API_URL } from "../playwright.config";

/**
 * SC-016: what the page shows for an annotation is what the API reports for it. Every assertion
 * below reads the payload the server returns and holds the DOM to it, so this spec fails if the
 * two ever describe the same annotation differently.
 *
 * The shared fixtures declare no markers, so this journey imports clippings of its own: a chapter,
 * a section and a subsection, two tags, a reader note and a two-fragment passage.
 */
const CLIPPINGS = fileURLToPath(
  new URL(
    "../../Relego.Tests/Fixtures/annotation-vocabulary.txt",
    import.meta.url,
  ),
);
const BOOK_TITLE = "Relego Annotation Vocabulary";

/**
 * A book whose only marker is `.h2`: no level-1 heading, so the API offers no named chapters
 * (FR-026) and three of its four annotations sit in the unknown chapter.
 */
const SECTION_ONLY_TITLE = "Section Only";
const SECTION_ONLY_CLIPPINGS = `Section Only (Anon)
- Your Highlight on page 11 | Location 100-102 | Added on Monday, January 3, 2022 9:00:00 AM

First unmarked passage.
==========
Section Only (Anon)
- Your Highlight on page 48 | Location 300-302 | Added on Monday, January 3, 2022 9:01:00 AM

Second unmarked passage.
==========
Section Only (Anon)
- Your Highlight on page 67 | Location 500-502 | Added on Monday, January 3, 2022 9:02:00 AM

Third unmarked passage.
==========
Section Only (Anon)
- Your Highlight on page 90 | Location 1150-1152 | Added on Monday, January 3, 2022 9:03:00 AM

Chapter 3: Functions
==========
Section Only (Anon)
- Your Note on page 90 | Location 1150 | Added on Monday, January 3, 2022 9:03:00 AM

.h2
==========
`;

/** A book with no heading markers at all: every annotation is in the unknown chapter. */
const UNMARKED_TITLE = "Unmarked Only";
const UNMARKED_CLIPPINGS = `Unmarked Only (Anon)
- Your Highlight on page 1 | Location 10-12 | Added on Monday, January 3, 2022 9:00:00 AM

A plain passage with no markers.
==========
Unmarked Only (Anon)
- Your Highlight on page 2 | Location 20-22 | Added on Monday, January 3, 2022 9:01:00 AM

Another plain passage.
==========
`;

/** One chapter and two passages, so a delete can be followed through the contents. */
const DELETE_TITLE = "Delete Book";
const DELETE_CLIPPINGS = `Delete Book (Anon)
- Your Highlight on page 5 | Location 100-102 | Added on Monday, January 3, 2022 9:00:00 AM

Delete Chapter
==========
Delete Book (Anon)
- Your Note on page 5 | Location 100 | Added on Monday, January 3, 2022 9:00:00 AM

.h1
==========
Delete Book (Anon)
- Your Highlight on page 6 | Location 120-122 | Added on Monday, January 3, 2022 9:01:00 AM

First passage of the chapter.
==========
Delete Book (Anon)
- Your Highlight on page 7 | Location 140-142 | Added on Monday, January 3, 2022 9:02:00 AM

Second passage of the chapter.
==========
`;

type Annotation = {
  id: number;
  bookId: number;
  text: string;
  note: string | null;
  tags: string[];
  headingLevel: number | null;
  chapterId: number | null;
  chapterPath: string[];
  stitchGroupId: number | null;
  stitchIndex: number | null;
  position: string | null;
};

type Chapter = {
  id: number;
  title: string;
  level: number;
  parentId: number | null;
  annotationCount: number;
};

type ChapterList = {
  hasTableOfContents: boolean;
  chapters: Chapter[];
  unknownChapter: { title: string; annotationCount: number };
};

/** The heading level word the page shows, mirroring `describeHeadingLevel` in the app. */
function levelWord(level: number): string {
  if (level <= 1) return "Chapter";
  return level === 2 ? "Section" : "Subsection";
}

/**
 * How many list rows the page will draw for these annotations: a passage of two or more fragments
 * is one row, and a fragment whose passage is not in this scope is the annotation it is.
 */
function rowCount(items: Annotation[]): number {
  const passages = new Set<number>();
  let rows = 0;

  for (const item of items) {
    if (item.stitchGroupId === null) {
      rows++;
      continue;
    }

    if (passages.has(item.stitchGroupId)) continue;
    passages.add(item.stitchGroupId);
    rows++;
  }

  return rows;
}

async function getJson<T>(path: string): Promise<T> {
  const response = await fetch(`${API_URL}${path}`);
  if (!response.ok) {
    throw new Error(`GET ${path} failed: HTTP ${response.status}`);
  }

  return (await response.json()) as T;
}

async function annotations(bookId: number, filter = ""): Promise<Annotation[]> {
  const response = await getJson<{ items: Annotation[] }>(
    `/highlights?page=1&pageSize=200&bookId=${bookId}${filter}`,
  );

  return response.items;
}

async function importClippings(fileName: string, content: string) {
  const body = new FormData();
  body.append("file", new Blob([content]), fileName);

  const response = await fetch(`${API_URL}/imports`, {
    method: "POST",
    body,
  });
  if (!response.ok) {
    throw new Error(
      `Importing ${fileName} failed: HTTP ${response.status} ${await response.text()}`,
    );
  }
}

async function bookByTitle(
  title: string,
): Promise<{ id: number; highlightCount: number }> {
  const library = await getJson<{
    items: { id: number; title: string; highlightCount: number }[];
  }>("/books?page=1&pageSize=200");
  const book = library.items.find((item) => item.title === title);
  if (!book) throw new Error(`“${title}” is not in the library`);
  return book;
}

let bookId = 0;
let bookTotal = 0;
let sectionOnlyId = 0;
let unmarkedId = 0;

test.beforeAll(async () => {
  await importClippings(
    "annotation-vocabulary.txt",
    await readFile(CLIPPINGS, "utf8"),
  );
  await importClippings("section-only.txt", SECTION_ONLY_CLIPPINGS);
  await importClippings("unmarked-only.txt", UNMARKED_CLIPPINGS);

  const vocabulary = await bookByTitle(BOOK_TITLE);
  bookId = vocabulary.id;
  bookTotal = vocabulary.highlightCount;
  sectionOnlyId = (await bookByTitle(SECTION_ONLY_TITLE)).id;
  unmarkedId = (await bookByTitle(UNMARKED_TITLE)).id;
});

test.beforeEach(async ({ page }) => {
  await page.goto(`/app/books/${bookId}`, { waitUntil: "networkidle" });
});

test("a heading reads as a heading, and only as the level the payload reports", async ({
  page,
}) => {
  const payload = await annotations(bookId);
  const headings = payload.filter((item) => item.headingLevel !== null);
  expect(headings.length).toBeGreaterThan(0);

  for (const heading of headings) {
    const card = page
      .locator(".hl")
      .filter({ has: page.locator(".hl-quote--heading") })
      .filter({ has: page.getByText(heading.text, { exact: true }) });

    await expect(card).toHaveCount(1);
    await expect(card.locator(".hl-heading")).toHaveAttribute(
      "data-level",
      String(heading.headingLevel),
    );
    await expect(card.locator(".hl-eyebrow")).toHaveText(
      levelWord(heading.headingLevel!),
    );
    await expect(card.locator(".hl-quote--heading")).toHaveText(heading.text);
    // No row repeats its chapter as a crumb: the nesting and the gutter line say where it sits.
    await expect(card.locator(".hl-crumb")).toHaveCount(0);
  }

  // Everything else is a passage, never promoted to a heading.
  for (const item of payload.filter((entry) => entry.headingLevel === null)) {
    const card = page.locator(".hl").filter({ hasText: item.text });

    await expect(card.locator(".hl-quote--heading")).toHaveCount(0);
    await expect(card.locator(".hl-heading")).toHaveCount(0);
  }
});

test("a note and its tags read the way the payload reports them", async ({
  page,
}) => {
  const payload = await annotations(bookId);
  const annotated = payload.find(
    (item) => item.note?.includes("whole design principle") ?? false,
  );
  if (!annotated) throw new Error("The fixture lost its annotated highlight");

  const card = page.locator(".hl").filter({ hasText: annotated.text });

  await expect(card.locator(".hl-quote")).toHaveText(annotated.text);
  await expect(card.locator(".hl-note")).toContainText(annotated.note!);
  // The markers are vocabulary, not commentary: none of them is left in the note.
  await expect(card.locator(".hl-note")).not.toContainText(".prob");
  await expect(card.locator(".hl-note")).not.toContainText(".review");
  await expect(card.locator(".hl-tag")).toHaveText(annotated.tags);
});

test("a chapter's rows hang from its heading, nested by level, joined by a gutter line", async ({
  page,
}) => {
  const payload = await annotations(bookId);
  const foundations = payload.find((item) => item.headingLevel === 1);
  const section = payload.find((item) => item.headingLevel === 2);
  const subsection = payload.find((item) => item.headingLevel === 3);
  if (!foundations || !section || !subsection) {
    throw new Error("The fixture lost its chapter levels");
  }

  // Groups are keyed by chapter id, so the nesting is by chapter, not by a joined title.
  const chapter = (label: string) =>
    page.locator(`.hl-chapter[aria-label="${label}"]`);
  const level1 = chapter("Foundations");
  const level2 = chapter("Foundations › The Eight Fallacies");
  const level3 = chapter("Foundations › The Eight Fallacies › Fallacy One");
  await expect(level1).toHaveCount(1);
  await expect(level2).toHaveCount(1);
  await expect(level3).toHaveCount(1);

  // Each chapter is a heading card at its own level, and a nested chapter sits inside its
  // parent's body rather than beside it.
  const heading = (group: Locator, level: number) =>
    group.locator(
      `:scope > .hl--chapter-head .hl-heading[data-level="${level}"]`,
    );
  await expect(heading(level1, 1)).toHaveCount(1);
  await expect(heading(level2, 2)).toHaveCount(1);
  await expect(heading(level3, 3)).toHaveCount(1);
  await expect(
    level1.locator(":scope > .hl-chapter-body > .hl-chapter"),
  ).toHaveCount(1);
  await expect(level2.locator(":scope > .hl-chapter-body > .hl")).toHaveCount(
    2,
  );
  await expect(
    level2.locator(":scope > .hl-chapter-body > .hl-chapter"),
  ).toHaveCount(1);

  // No row repeats its chapter as a crumb: the tree and the line say where it sits.
  await expect(level2.locator(".hl-crumb")).toHaveCount(0);

  // The connection is drawn: every row in a chapter's body carries a run of the gutter line
  // and a stop, and the group sits one step in from its heading.
  const row = level2.locator(":scope > .hl-chapter-body > .hl").first();
  expect(
    await row.evaluate((el) => getComputedStyle(el, "::before").content),
  ).not.toBe("none");
  expect(
    await row.evaluate((el) => getComputedStyle(el, "::after").content),
  ).not.toBe("none");

  const level1Box = (await heading(level1, 1).boundingBox())!;
  const level2Box = (await heading(level2, 2).boundingBox())!;
  const rowBox = (await row.boundingBox())!;
  expect(level2Box.x).toBeGreaterThan(level1Box.x + 8);
  expect(rowBox.x).toBeGreaterThan(level2Box.x + 8);

  // Every highlight is a standalone card on the page column: a bordered, rounded box whose
  // text sits well inside its edge, separated from its neighbours by space, not by a rule.
  const cardStyle = await row.evaluate((el) => {
    const style = getComputedStyle(el);
    return {
      border: parseFloat(style.borderTopWidth),
      radius: parseFloat(style.borderTopLeftRadius),
    };
  });
  expect(cardStyle.border).toBeGreaterThan(0);
  expect(cardStyle.radius).toBeGreaterThan(0);
  const cardBox = (await row.boundingBox())!;
  const quoteBox = (await row.locator(".hl-quote").first().boundingBox())!;
  expect(quoteBox.x - cardBox.x).toBeGreaterThanOrEqual(8);

  const siblings = level2.locator(":scope > .hl-chapter-body > .hl");
  const firstCard = (await siblings.nth(0).boundingBox())!;
  const secondCard = (await siblings.nth(1).boundingBox())!;
  expect(secondCard.y - (firstCard.y + firstCard.height)).toBeGreaterThan(0);

  // The tick ends exactly on the card's border, level with its first line of text.
  const tick = await row.evaluate((el) => {
    const style = getComputedStyle(el, "::after");
    return {
      left: parseFloat(style.left),
      width: parseFloat(style.width),
      top: parseFloat(style.top),
    };
  });
  expect(tick.left + tick.width + 1).toBeCloseTo(0, 0);
  expect(tick.top).toBeGreaterThan(0);

  // A chapter title is a section title on the page column, not a box.
  const headStyle = await level1
    .locator(":scope > .hl--chapter-head")
    .evaluate((el) => {
      const style = getComputedStyle(el);
      return {
        background: style.backgroundColor,
        border: style.borderTopColor,
      };
    });
  expect(headStyle.background).toBe("rgba(0, 0, 0, 0)");
  expect(headStyle.border).toBe("rgba(0, 0, 0, 0)");
  const columnX = (await page.locator("h1").first().boundingBox())!.x;
  const titleBox = (await level1
    .locator(":scope > .hl--chapter-head .hl-quote--heading")
    .boundingBox())!;
  expect(titleBox.x).toBeCloseTo(columnX, 0);
  expect(cardBox.x).toBeGreaterThan(columnX);
  const listBox = (await page.locator(".hl-list").boundingBox())!;
  expect(listBox.x).toBeCloseTo(columnX, 0);

  // Typography steps down with the nesting: chapter, section and subsection are not peers.
  const fontSize = async (locator: Locator) =>
    parseFloat(await locator.evaluate((el) => getComputedStyle(el).fontSize));
  const chapterSize = await fontSize(
    level1.locator(":scope > .hl--chapter-head .hl-quote--heading"),
  );
  const sectionSize = await fontSize(
    level2.locator(":scope > .hl--chapter-head .hl-quote--heading"),
  );
  const subsectionSize = await fontSize(
    level3.locator(":scope > .hl--chapter-head .hl-quote--heading"),
  );
  expect(chapterSize).toBeGreaterThan(sectionSize);
  expect(sectionSize).toBeGreaterThan(subsectionSize);
});

test("a linked passage reads as one item that keeps every highlight", async ({
  page,
}) => {
  const payload = await annotations(bookId);
  const fragments = payload
    .filter((item) => item.stitchGroupId !== null)
    .sort((left, right) => (left.stitchIndex ?? 0) - (right.stitchIndex ?? 0));
  const lead = fragments.find((item) => item.stitchIndex === 0);
  if (!lead) throw new Error("The fixture lost its linked passage");

  // The card reads the parts as one sentence: no separator is drawn between the reader's
  // words. The label says how many highlights it came from, and that it can be opened.
  const joined = fragments.map((item) => item.text).join(" ");
  const passage = page.locator(".hl--stitch");
  await expect(passage).toHaveCount(1);
  await expect(passage.locator(".hl-quote--passage")).toHaveText(joined);
  await expect(passage.locator(".hl-stitch-count")).toContainText(
    `Linked from ${fragments.length} highlights`,
  );
  await expect(passage.locator(".hl-stitch-toggle")).toHaveText("show them");

  // The passage carries the union of its fragments' tags, once each. The label is the only
  // place the union is shown; inside, each highlight keeps its own tags.
  const tags = [...new Set(fragments.flatMap((item) => item.tags))];
  await expect(passage.locator(".hl-summary .hl-tag")).toHaveText(tags);

  await passage.locator(".hl-summary").click();
  await expect(passage.locator(".hl-stitch-toggle")).toHaveText("hide them");

  // Which highlights are linked is answered here: one numbered row per highlight, each with
  // its own words, tags, note and position.
  const cards = passage.locator(".hl-fragment");
  await expect(cards).toHaveCount(fragments.length);

  for (const [index, fragment] of fragments.entries()) {
    const card = cards.nth(index);
    await expect(card.locator(".hl-quote")).toHaveText(fragment.text);
    await expect(card.locator(".hl-provenance dd").first()).toHaveText(
      fragment.position ?? "Unknown",
    );

    if (fragment.tags.length > 0) {
      await expect(card.locator(".hl-tag")).toHaveText(fragment.tags);
    } else {
      await expect(card.locator(".hl-tag")).toHaveCount(0);
    }

    if (fragment.note) {
      await expect(card.locator(".hl-note")).toContainText(fragment.note);
    } else {
      await expect(card.locator(".hl-note")).toHaveCount(0);
    }
  }
});

test("the contents list and its filter agree with the chapter payload", async ({
  page,
}) => {
  const toc = await getJson<ChapterList>(`/books/${bookId}/chapters`);
  expect(toc.hasTableOfContents).toBe(true);

  // All highlights carries the book's real total, not a sum of the table of contents.
  await expect(
    page.locator(".toc-entry").first().locator(".toc-count"),
  ).toHaveText(String(bookTotal));

  for (const chapter of toc.chapters) {
    const entry = page
      .locator(".toc-entry")
      .filter({ hasText: chapter.title })
      .first();
    await expect(entry.locator(".toc-count")).toHaveText(
      String(chapter.annotationCount),
    );
    await expect(entry.locator("..")).toHaveAttribute(
      "data-level",
      String(Math.min(chapter.level, 4)),
    );
  }

  const section = toc.chapters.find((chapter) => chapter.level === 2);
  if (!section) throw new Error("The fixture lost its section");

  const scoped = await annotations(bookId, `&chapterId=${section.id}`);
  expect(scoped.length).toBeGreaterThan(0);

  await page
    .locator(".toc-entry")
    .filter({ hasText: section.title })
    .first()
    .click();

  await expect(
    page.locator(".toc-entry", { hasText: section.title }).first(),
  ).toHaveAttribute("aria-current", "true");
  await expect(page.locator(".hl")).toHaveCount(rowCount(scoped));

  // Every row in the scope belongs to the chapter the payload says it does.
  for (const item of scoped) {
    await expect(
      page.locator(".hl").filter({ hasText: item.text }).first(),
    ).toBeVisible();
  }

  // The contents is a margin column that stays put while the list scrolls: sticky, and still
  // on screen once the page has scrolled. The viewport is shortened so the page can scroll
  // past the rail at all.
  const rail = page.locator(".book-toc");
  await expect(rail).toHaveCSS("position", "sticky");
  await page.setViewportSize({ width: 1440, height: 560 });
  await page.evaluate(() => window.scrollTo(0, 300));
  expect(await page.evaluate(() => window.scrollY)).toBeGreaterThan(0);
  await expect(rail.locator(".toc")).toBeInViewport();
  const railBox = (await rail.boundingBox())!;
  // Pinned just under the header: top bar (66) plus the page's own spacing.
  expect(railBox.y).toBeGreaterThanOrEqual(84);
  expect(railBox.y).toBeLessThanOrEqual(96);
  await page.setViewportSize({ width: 1440, height: 950 });
  await page.evaluate(() => window.scrollTo(0, 0));
});

test("the contents becomes a strip that stays on screen on a narrow page", async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(`/app/books/${bookId}`, { waitUntil: "networkidle" });

  const rail = page.locator(".book-toc");
  await expect(rail).toHaveCSS("position", "sticky");
  expect(await page.locator(".toc-entry").count()).toBeGreaterThan(1);

  // Always visible: at the end of the list the strip is still pinned under the header.
  await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
  await expect(rail.locator(".toc")).toBeInViewport();
  const box = (await rail.boundingBox())!;
  expect(box.y).toBeGreaterThanOrEqual(0);
  expect(box.y).toBeLessThan(130);

  // And it filters exactly as the margin column does.
  const toc = await getJson<ChapterList>(`/books/${bookId}/chapters`);
  const section = toc.chapters.find((chapter) => chapter.level === 2);
  if (!section) throw new Error("The fixture lost its section");

  await page
    .locator(".toc-entry")
    .filter({ hasText: section.title })
    .first()
    .click();
  await expect(
    page.locator(".toc-entry", { hasText: section.title }).first(),
  ).toHaveAttribute("aria-current", "true");
  await expect(page.locator(".hl")).toHaveCount(
    rowCount(await annotations(bookId, `&chapterId=${section.id}`)),
  );

  // The strip scrolls sideways, so the current entry has to be brought back into view.
  await expect
    .poll(async () => {
      const list = await page.locator(".toc-list").boundingBox();
      const active = await page
        .locator('.toc-entry[aria-current="true"]')
        .boundingBox();
      if (!list || !active) return false;
      return (
        active.x >= list.x - 0.5 &&
        active.x + active.width <= list.x + list.width + 0.5
      );
    })
    .toBe(true);
});

test("a book without named chapters still gets a contents entry for the unknown chapter", async ({
  page,
}) => {
  // `.h2` only: no level-1 heading, so the API offers no named chapters (FR-026). The web
  // contents still offers the unknown chapter the payload always reports (FR-027).
  const toc = await getJson<ChapterList>(`/books/${sectionOnlyId}/chapters`);
  expect(toc.hasTableOfContents).toBe(false);
  expect(toc.chapters).toEqual([]);
  expect(toc.unknownChapter.annotationCount).toBe(3);
  const book = await bookByTitle(SECTION_ONLY_TITLE);
  expect(book.highlightCount).toBe(4);

  await page.goto(`/app/books/${sectionOnlyId}`, { waitUntil: "networkidle" });

  // All highlights is the book's real total (4); Unknown chapter is its own count (3).
  const entries = page.locator(".toc-entry");
  await expect(entries).toHaveCount(2);
  await expect(entries.nth(0)).toContainText("All highlights");
  await expect(entries.nth(0).locator(".toc-count")).toHaveText(
    String(book.highlightCount),
  );
  await expect(entries.nth(1)).toContainText("Unknown chapter");
  await expect(entries.nth(1).locator(".toc-count")).toHaveText("3");

  // No misleading "0 chapters" label, and the `.h2` is not offered as a named chapter.
  await expect(page.locator(".toc-head")).not.toContainText("chapter");
  await expect(
    page.locator(".toc-entry").filter({ hasText: "Chapter 3: Functions" }),
  ).toHaveCount(0);

  // The `.h2` still reads as a section heading in the list, above the unknown bucket.
  await expect(
    page.locator(
      '.hl-chapter:not(.hl-chapter--unknown) > .hl--chapter-head .hl-heading[data-level="2"] .hl-quote--heading',
    ),
  ).toHaveText("Chapter 3: Functions");
  await expect(page.locator(".hl")).toHaveCount(4);
  await expect(
    page.locator(".hl-chapter--unknown > .hl-chapter-head"),
  ).toHaveText("Unknown chapter");
  await expect(page.locator(".hl-chapter--unknown .hl")).toHaveCount(3);

  // Selecting the unknown chapter narrows to the three unassigned annotations, states the
  // current filter, and offers the way back to the whole book.
  await entries.nth(1).click();
  await expect(entries.nth(1)).toHaveAttribute("aria-current", "true");
  await expect(entries.nth(0)).not.toHaveAttribute("aria-current", "true");
  await expect(page.locator(".hl")).toHaveCount(3);
  await expect(page.locator(".hl-heading")).toHaveCount(0);

  const scoped = await annotations(sectionOnlyId, "&chapterId=unknown");
  expect(scoped).toHaveLength(3);
  for (const item of scoped) {
    await expect(
      page.locator(".hl").filter({ hasText: item.text }),
    ).toBeVisible();
  }

  const scope = page.locator(".chapter-scope");
  await expect(scope).toContainText("Showing");
  await expect(scope).toContainText("Unknown chapter");

  await scope.getByRole("button", { name: "Show all highlights" }).click();
  await expect(entries.nth(0)).toHaveAttribute("aria-current", "true");
  await expect(page.locator(".chapter-scope")).toHaveCount(0);
  await expect(page.locator(".hl")).toHaveCount(4);
});

test("a book with no heading markers names the unknown chapter in the list too", async ({
  page,
}) => {
  const toc = await getJson<ChapterList>(`/books/${unmarkedId}/chapters`);
  expect(toc.hasTableOfContents).toBe(false);
  expect(toc.unknownChapter.annotationCount).toBe(2);
  const book = await bookByTitle(UNMARKED_TITLE);

  await page.goto(`/app/books/${unmarkedId}`, { waitUntil: "networkidle" });

  const entries = page.locator(".toc-entry");
  await expect(entries).toHaveCount(2);
  await expect(entries.nth(0).locator(".toc-count")).toHaveText(
    String(book.highlightCount),
  );
  await expect(entries.nth(1)).toContainText("Unknown chapter");
  await expect(entries.nth(1).locator(".toc-count")).toHaveText("2");
  await expect(page.locator(".toc-head")).not.toContainText("chapter");

  // The list is headed by the unknown chapter, set apart as cards under the label, with no rules and joined by no
  // gutter line: these rows belong to no chapter and must not pretend to.
  await expect(
    page.locator(".hl-chapter--unknown > .hl-chapter-head"),
  ).toHaveText("Unknown chapter");
  await expect(page.locator(".hl")).toHaveCount(2);
  const rows = page.locator(".hl-chapter--unknown .hl");
  expect(
    await rows
      .first()
      .evaluate((el) => getComputedStyle(el, "::before").content),
  ).toBe("none");
  await expect(
    page.locator(".hl-chapter--unknown > .hl-chapter-head"),
  ).toHaveCSS("border-bottom-style", "none");
  await expect(rows.nth(1)).toHaveCSS("border-top-style", "solid");
  const [upper, lower] = await Promise.all([
    rows.nth(0).boundingBox(),
    rows.nth(1).boundingBox(),
  ]);
  expect(lower!.y).toBeGreaterThan(upper!.y + upper!.height);

  // The entry filters exactly like a named chapter.
  await entries.nth(1).click();
  await expect(entries.nth(1)).toHaveAttribute("aria-current", "true");
  await expect(page.locator(".hl")).toHaveCount(2);
  await expect(page.locator(".chapter-scope")).toContainText("Unknown chapter");
  await page
    .locator(".chapter-scope")
    .getByRole("button", { name: "Show all highlights" })
    .click();
  await expect(entries.nth(0)).toHaveAttribute("aria-current", "true");
  await expect(page.locator(".hl")).toHaveCount(2);
});

test("the tag chips agree with the tag payload and filter to the same annotations", async ({
  page,
}) => {
  const tags = await getJson<{ tags: { name: string; count: number }[] }>(
    "/tags",
  );
  const prob = tags.tags.find((tag) => tag.name.toLowerCase() === "prob");
  if (!prob) throw new Error("The fixture lost its tag");

  const chip = page
    .locator(".tag-filter-chip")
    .filter({ hasText: prob.name })
    .first();
  await expect(chip.locator(".tag-filter-count")).toHaveText(
    String(prob.count),
  );

  const scoped = await annotations(bookId, `&tag=${prob.name}`);
  expect(scoped.length).toBeGreaterThan(0);

  await chip.click();

  await expect(chip).toHaveAttribute("aria-pressed", "true");
  await expect(page.locator(".tag-filter-chip[data-active=true]")).toHaveCount(
    1,
  );
  await expect(page.locator(".hl")).toHaveCount(rowCount(scoped));

  // Nothing survives the filter that the payload does not tag, and no dot-marker is left behind
  // as if it were part of the reader's words.
  const shown = await page.locator(".hl").allInnerTexts();
  for (const text of shown) {
    expect(text).toContain(prob.name);
    expect(text).not.toContain(`.${prob.name.toLowerCase()}`);
  }

  // The heading annotations do not carry the tag, so the filter hides their cards; the tree
  // still names the chapters the matching rows belong to, so the reader never loses context.
  await expect(
    page.locator('.hl-chapter[aria-label="Foundations"] > .hl-chapter-head'),
  ).toContainText("Foundations");
  await expect(
    page.locator(
      '.hl-chapter[aria-label="Foundations › The Eight Fallacies"] > .hl-chapter-head',
    ),
  ).toContainText("The Eight Fallacies");
});

test("deleting a chapter's heading keeps the contents and the filter current", async ({
  page,
}) => {
  // A book of its own, restored by re-import if a retry needs it.
  await importClippings("delete-book.txt", DELETE_CLIPPINGS);
  const book = await bookByTitle(DELETE_TITLE);
  await page.goto(`/app/books/${book.id}`, { waitUntil: "networkidle" });

  const entries = page.locator(".toc-entry");
  const chapterEntry = entries.filter({ hasText: "Delete Chapter" });
  await expect(entries.nth(0).locator(".toc-count")).toHaveText("3");
  await expect(chapterEntry.locator(".toc-count")).toHaveText("3");

  // Narrow to the chapter, then delete one of its passages.
  await chapterEntry.click();
  await expect(page.locator(".hl")).toHaveCount(3);
  const second = page
    .locator(".hl")
    .filter({ hasText: "Second passage of the chapter." });
  await second.locator(".hl-summary").click();
  await second.getByRole("button", { name: "Delete", exact: true }).click();
  await second.getByRole("button", { name: "Yes, delete" }).click();

  // The contents refetch with the list: the chapter and the book each hold one fewer.
  await expect(page.locator(".hl")).toHaveCount(2);
  await expect(chapterEntry.locator(".toc-count")).toHaveText("2");
  await expect(entries.nth(0).locator(".toc-count")).toHaveText("2");
  await expect(page.locator(".chapter-scope")).toContainText("Delete Chapter");

  // Deleting the chapter's heading removes the chapter itself: the filter resets to the whole
  // book rather than leaving the reader on a chapter that no longer exists, and the remaining
  // passage moves to the unknown chapter.
  const heading = page.locator(".hl--chapter-head");
  await heading.locator(".hl-summary").click();
  await heading.getByRole("button", { name: "Delete", exact: true }).click();
  await heading.getByRole("button", { name: "Yes, delete" }).click();

  await expect(page.locator(".chapter-scope")).toHaveCount(0);
  await expect(entries).toHaveCount(2);
  await expect(entries.nth(0).locator(".toc-count")).toHaveText("1");
  await expect(
    entries.filter({ hasText: "Unknown chapter" }).locator(".toc-count"),
  ).toHaveText("1");
  await expect(
    page.locator(".hl-chapter--unknown > .hl-chapter-head"),
  ).toHaveText("Unknown chapter");
  await expect(page.locator(".hl")).toHaveCount(1);
  await expect(
    page.locator(".hl").filter({ hasText: "First passage of the chapter." }),
  ).toBeVisible();
});
