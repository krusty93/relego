import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { useNavigate, useParams } from "react-router";
import { AsyncSection, EmptyState, Tag, WeightPips } from "../components/ui";
import { api } from "../lib/api";
import { copyToClipboard } from "../lib/clipboard";
import {
  capitalise,
  describeChapterPath,
  describeHeadingLevel,
  formatCount,
  formatReadingDate,
  formatReadingPosition,
  plural,
  UNKNOWN_AUTHOR,
} from "../lib/format";
import { useListKeys } from "../lib/listkeys";
import { useDebounced, useSearch } from "../lib/search";
import { useToasts } from "../lib/toasts";
import type {
  BookItem,
  ChapterItem,
  HighlightItem,
  TagSummary,
  UnknownChapterItem,
} from "../lib/types";

/** The chapter the list is narrowed to; `null` is the whole book. */
type ChapterFilter = number | "unknown" | null;

/** Stable identity, so downstream `useMemo`s do not re-run on every render. */
const NO_CHAPTERS: ChapterItem[] = [];
const NO_TAGS: TagSummary[] = [];

/**
 * One line of the list. A stitched passage is read as a single quoted item, so it is one line
 * even though it owns several annotations; its fragments stay reachable when it is opened.
 */
type ListRow =
  | { kind: "annotation"; item: HighlightItem }
  | {
      kind: "passage";
      id: number;
      lead: HighlightItem;
      fragments: HighlightItem[];
    };

type PassageRow = Extract<ListRow, { kind: "passage" }>;

/** A row together with where it sits in the server's reading order. */
type RowRef = { row: ListRow; index: number };

/**
 * One chapter of the list, keyed by the chapter id the server derived from the titling
 * annotation — never by its title, so two chapters that share a title stay apart. The heading
 * annotation is present only while it survives the current filters; when a filter hides it the
 * chapter still names itself, because its rows are still on screen (FR-030).
 */
type ChapterNode = {
  key: string;
  /** Chapter id, or null for the unknown-chapter bucket. */
  id: number | null;
  title: string;
  /** Heading level 1–3, or 0 for the unknown-chapter bucket. */
  level: number;
  /** Root to leaf; empty for the unknown-chapter bucket. */
  path: string[];
  head: RowRef | null;
  rows: RowRef[];
  children: ChapterNode[];
};

/** A book's list as the page draws it: chapters nested under their parents, unknown chapter last. */
type BookOutline = {
  chapters: ChapterNode[];
  unknown: ChapterNode | null;
  /** Every row in on-screen order, so keyboard order and visual order stay aligned. */
  order: ListRow[];
};

/** The annotation a row's curation keys act on: the fragment that opens a passage. */
function primaryOf(row: ListRow): HighlightItem {
  return row.kind === "passage" ? row.lead : row.item;
}

/** Tags as the reader wrote them, first spelling wins, compared without regard to case. */
function unionTags(items: HighlightItem[]): string[] {
  const seen = new Set<string>();
  const tags: string[] = [];

  for (const item of items) {
    for (const tag of item.tags) {
      const key = tag.toLowerCase();
      if (seen.has(key)) continue;
      seen.add(key);
      tags.push(tag);
    }
  }

  return tags;
}

/** Tags are matched without regard to letter case, exactly as the tag filter does. */
function sameTag(tag: string, other: string | null): boolean {
  return other !== null && tag.toLowerCase() === other.toLowerCase();
}

/** A drag that selects text also fires a click; expanding then would swallow the selection. */
function isSelectingWithin(container: HTMLElement): boolean {
  const selection = window.getSelection();
  if (!selection || selection.isCollapsed) return false;
  const anchor = selection.anchorNode;
  return anchor !== null && container.contains(anchor);
}

/**
 * Builds the chapter tree the book list draws. Chapters come from the derived table of contents
 * and, for a book whose markers never reach level 1, from the annotations' own chapter context.
 * A chapter whose heading annotation was filtered out is still created — as a name without a
 * card — so the rows beneath it never lose the chapter they belong to.
 */
function buildOutline(chapters: ChapterItem[], rows: ListRow[]): BookOutline {
  type ChapterMeta = {
    id: number;
    title: string;
    level: number;
    parentId: number | null;
    path: string[];
    order: number;
  };

  const tocById = new Map(
    chapters.map((chapter, index) => [chapter.id, { chapter, index }]),
  );
  const meta = new Map<number, ChapterMeta>();

  // The titles along a chapter's parent chain, resolved once per chapter.
  function pathOf(id: number, seen: Set<number> = new Set()): string[] {
    const entry = tocById.get(id);
    if (!entry || seen.has(id)) return [];
    seen.add(id);
    const parent =
      entry.chapter.parentId === null
        ? []
        : pathOf(entry.chapter.parentId, seen);
    return [...parent, entry.chapter.title];
  }

  for (const [id, { chapter, index }] of tocById) {
    meta.set(id, {
      id,
      title: chapter.title,
      level: chapter.level,
      parentId: chapter.parentId,
      path: pathOf(id),
      order: index,
    });
  }

  // Context the table of contents does not hold: a heading that never reaches level 1 is still
  // a heading and still gives its annotations a chapter id and a path.
  rows.forEach((row, index) => {
    const lead = primaryOf(row);
    const id = lead.chapterId;
    if (id === null || meta.has(id)) return;

    const path = lead.chapterPath.length > 0 ? lead.chapterPath : [lead.text];
    meta.set(id, {
      id,
      title:
        lead.headingLevel !== null
          ? lead.text
          : (path[path.length - 1] ?? lead.text),
      level: lead.headingLevel ?? path.length,
      parentId: null,
      path,
      order: chapters.length + index,
    });
  });

  // A chapter outside the table of contents has no parent id; its path is the only record of
  // where it sits, so match the parent by the whole path, never by a shared title.
  const byPath = new Map<string, number>();
  for (const info of meta.values()) {
    if (info.path.length > 0) byPath.set(info.path.join("\u0000"), info.id);
  }
  for (const info of meta.values()) {
    if (
      !tocById.has(info.id) &&
      info.parentId === null &&
      info.path.length > 1
    ) {
      const parent = byPath.get(info.path.slice(0, -1).join("\u0000"));
      info.parentId =
        parent !== undefined && parent !== info.id ? parent : null;
    }
  }

  const nodes = new Map<number, ChapterNode>();
  function nodeFor(id: number): ChapterNode {
    const existing = nodes.get(id);
    if (existing) return existing;

    const info = meta.get(id);
    const node: ChapterNode = {
      key: `chapter-${id}`,
      id,
      title: info?.title ?? "",
      level: info?.level ?? 1,
      path: info?.path ?? [],
      head: null,
      rows: [],
      children: [],
    };
    nodes.set(id, node);
    return node;
  }

  const unknown: ChapterNode = {
    key: "unknown",
    id: null,
    title: "Unknown chapter",
    level: 0,
    path: [],
    head: null,
    rows: [],
    children: [],
  };

  rows.forEach((row, index) => {
    const lead = primaryOf(row);
    const id = lead.chapterId;
    if (id === null) {
      unknown.rows.push({ row, index });
      return;
    }

    const node = nodeFor(id);
    if (lead.headingLevel !== null) {
      node.head = { row, index };
    } else {
      node.rows.push({ row, index });
    }
  });

  // Attach every chapter that holds something on screen to its parent — creating the ancestors
  // that only lend context — so a chapter's name survives a filter that hid its heading card.
  const content = [...nodes.values()].filter(
    (node) => node.head !== null || node.rows.length > 0,
  );
  const top: ChapterNode[] = [];

  for (const node of content) {
    let current: ChapterNode | undefined = node;
    const seen = new Set<number>();
    while (
      current !== undefined &&
      current.id !== null &&
      !seen.has(current.id)
    ) {
      seen.add(current.id);
      const parentId = meta.get(current.id)?.parentId ?? null;
      if (parentId !== null && meta.has(parentId)) {
        const parent = nodeFor(parentId);
        if (!parent.children.includes(current)) parent.children.push(current);
        current = parent;
      } else {
        if (!top.includes(current)) top.push(current);
        current = undefined;
      }
    }
  }

  const firstIndex = (node: ChapterNode): number => {
    const indexes = [
      ...(node.head === null ? [] : [node.head.index]),
      ...node.rows.map((ref) => ref.index),
      ...node.children.map(firstIndex),
    ];
    return indexes.length === 0
      ? Number.MAX_SAFE_INTEGER
      : Math.min(...indexes);
  };

  const orderNodes = (list: ChapterNode[]): void => {
    list.sort((left, right) => {
      const leftOrder = left.id === null ? undefined : meta.get(left.id)?.order;
      const rightOrder =
        right.id === null ? undefined : meta.get(right.id)?.order;
      if (
        leftOrder !== undefined &&
        rightOrder !== undefined &&
        leftOrder !== rightOrder
      ) {
        return leftOrder - rightOrder;
      }
      return firstIndex(left) - firstIndex(right);
    });
    for (const node of list) orderNodes(node.children);
  };
  orderNodes(top);

  // The contents list puts the unknown chapter last, so the list does too.
  const order: ListRow[] = [];
  const visit = (node: ChapterNode): void => {
    if (node.head !== null) order.push(node.head.row);
    for (const ref of node.rows) order.push(ref.row);
    for (const child of node.children) visit(child);
  };
  for (const node of top) visit(node);
  for (const ref of unknown.rows) order.push(ref.row);

  return {
    chapters: top,
    unknown: unknown.rows.length > 0 ? unknown : null,
    order,
  };
}

export function HighlightsPage() {
  const params = useParams<{ bookId?: string }>();
  const bookId = params.bookId ? Number(params.bookId) : null;
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { push } = useToasts();
  const { query } = useSearch();
  const debounced = useDebounced(query);

  const [openId, setOpenId] = useState<number | null>(null);
  const [confirmingId, setConfirmingId] = useState<number | null>(null);
  const [cursor, setCursor] = useState(0);
  const [chapterFilter, setChapterFilter] = useState<ChapterFilter>(null);
  const [tagFilter, setTagFilter] = useState<string | null>(null);
  const listRef = useRef<HTMLDivElement>(null);

  // The server narrows the list, so the whole book arrives in one page rather than
  // being filtered here: chapter paths are derived from every annotation in the book.
  const scope = useMemo(() => {
    if (bookId === null && tagFilter === null) return undefined;

    return {
      ...(bookId === null ? {} : { bookId }),
      ...(bookId === null || chapterFilter === null
        ? {}
        : { chapterId: chapterFilter }),
      ...(tagFilter === null ? {} : { tag: tagFilter }),
    };
  }, [bookId, chapterFilter, tagFilter]);

  const highlights = useQuery({
    queryKey: ["highlights", debounced, scope],
    queryFn: () => api.highlights(debounced || undefined, 1, 200, scope),
    retry: false,
  });

  // Every tag in the library, so the filter offers the reader's own spellings rather than
  // whatever this one book happens to contain.
  const tags = useQuery({
    queryKey: ["tags"],
    queryFn: api.tags,
    retry: false,
  });

  const toc = useQuery({
    queryKey: ["chapters", bookId],
    queryFn: async () => api.chapters(bookId as number),
    enabled: bookId !== null,
    retry: false,
  });

  const books = useQuery({
    queryKey: ["books", ""],
    queryFn: () => api.books(),
    retry: false,
  });
  const weights = useQuery({
    queryKey: ["weights"],
    queryFn: api.weights,
    retry: false,
  });
  const exclusions = useQuery({
    queryKey: ["exclusions"],
    queryFn: api.exclusions,
    retry: false,
  });

  const book: BookItem | undefined = bookId
    ? books.data?.items.find((candidate) => candidate.id === bookId)
    : undefined;

  const weightById = useMemo(() => {
    const map = new Map<number, number>();
    for (const entry of weights.data ?? []) map.set(entry.id, entry.weight);
    return map;
  }, [weights.data]);

  const excludedIds = useMemo(
    () => new Set((exclusions.data?.highlights ?? []).map((entry) => entry.id)),
    [exclusions.data],
  );

  const items = useMemo(() => {
    const all = highlights.data?.items ?? [];
    return bookId ? all.filter((item) => item.bookId === bookId) : all;
  }, [highlights.data, bookId]);

  // Stitched fragments are stored as their own annotations; the list reads them as one quoted
  // item, in the order their markers were read. A passage of one is the annotation it is.
  const rows = useMemo<ListRow[]>(() => {
    const built: ListRow[] = [];
    const passages = new Map<number, PassageRow>();

    for (const item of items) {
      if (item.stitchGroupId === null) {
        built.push({ kind: "annotation", item });
        continue;
      }

      const open = passages.get(item.stitchGroupId);
      if (open) {
        open.fragments.push(item);
        continue;
      }

      const row = {
        kind: "passage" as const,
        id: item.stitchGroupId,
        lead: item,
        fragments: [item],
      };
      passages.set(item.stitchGroupId, row);
      built.push(row);
    }

    return built.flatMap((row): ListRow[] => {
      if (row.kind !== "passage") return [row];

      // Each fragment reports its own index; the list order is not the reading order.
      row.fragments.sort(
        (left, right) => (left.stitchIndex ?? 0) - (right.stitchIndex ?? 0),
      );

      return row.fragments.length < 2
        ? [{ kind: "annotation", item: row.lead }]
        : [row];
    });
  }, [items]);

  const tagItems = tags.data?.tags ?? NO_TAGS;

  const chapters = useMemo(
    () => (toc.data?.hasTableOfContents ? toc.data.chapters : NO_CHAPTERS),
    [toc.data],
  );

  // Grouping happens here, not on the server: the chapter of a highlight arrives with it, and
  // nesting the list by chapter is a reading concern. Library-wide there is no single book's
  // structure to draw, so that list stays flat. A book with no level-1 marker has no named
  // chapters (FR-026), but its unknown-chapter bucket is still a place the reader can reach.
  const outline = useMemo(
    () => (bookId === null ? null : buildOutline(chapters, rows)),
    [bookId, chapters, rows],
  );

  const order = outline?.order ?? rows;

  // The page draws its rows in the outline's order (the unknown chapter closes the list), so the
  // cursor and every list shortcut follow that same order instead of arrival order.
  const rowIndex = useMemo(() => {
    const map = new Map<ListRow, number>();
    order.forEach((row, index) => map.set(row, index));
    return map;
  }, [order]);

  // The real book total, never a sum of the table of contents: a book whose markers start at
  // level 2 has annotations outside every listed chapter, and a filtered list is not a smaller
  // book. The server's own count stays current when the library is refreshed after a delete.
  const bookTotal = book?.highlightCount ?? null;

  const unknownCount = toc.data?.unknownChapter.annotationCount ?? 0;
  const hasContents =
    bookId !== null &&
    !toc.isError &&
    (toc.data === undefined || chapters.length > 0 || unknownCount > 0);

  const activeChapter: ChapterItem | UnknownChapterItem | null =
    chapterFilter === null
      ? null
      : chapterFilter === "unknown"
        ? (toc.data?.unknownChapter ?? null)
        : (chapters.find((chapter) => chapter.id === chapterFilter) ?? null);

  useEffect(() => {
    setCursor(0);
    setOpenId(null);
  }, [debounced, bookId, chapterFilter, tagFilter]);

  // A chapter belongs to one book; carrying the filter into another would show an
  // empty list with no visible cause.
  useEffect(() => {
    setChapterFilter(null);
  }, [bookId]);

  // A selected chapter can disappear while it is selected (its heading was deleted, or the
  // markers were removed and the book re-imported). Falling back to the whole book is better
  // than leaving the reader in an empty list with no visible cause.
  useEffect(() => {
    if (
      chapterFilter === null ||
      chapterFilter === "unknown" ||
      toc.data === undefined
    ) {
      return;
    }

    const stillThere =
      toc.data.hasTableOfContents &&
      toc.data.chapters.some((chapter) => chapter.id === chapterFilter);
    if (!stillThere) setChapterFilter(null);
  }, [chapterFilter, toc.data]);

  // A pending delete confirmation belongs to one open row; collapsing or moving
  // to another row must not leave a live "Yes, delete" behind.
  useEffect(() => {
    setConfirmingId(null);
  }, [openId]);

  function refreshAll() {
    void queryClient.invalidateQueries({ queryKey: ["highlights"] });
    void queryClient.invalidateQueries({ queryKey: ["chapters"] });
    void queryClient.invalidateQueries({ queryKey: ["tags"] });
    void queryClient.invalidateQueries({ queryKey: ["exclusions"] });
    void queryClient.invalidateQueries({ queryKey: ["weights"] });
    void queryClient.invalidateQueries({ queryKey: ["books"] });
    void queryClient.invalidateQueries({ queryKey: ["status"] });
  }

  function reportError(error: unknown) {
    push(error instanceof Error ? error.message : "That didn't work.", {
      tone: "bad",
    });
  }

  async function copyHighlight(text: string) {
    const copied = await copyToClipboard(text);
    push(copied ? "Highlight copied." : "Couldn't copy that highlight.", {
      tone: copied ? "ok" : "bad",
    });
  }

  const setWeight = useMutation({
    mutationFn: ({ id, weight }: { id: number; weight: number }) =>
      api.setWeight(id, weight),
    onSuccess: refreshAll,
    onError: reportError,
  });

  const toggleHighlight = useMutation({
    mutationFn: ({ id, excluded }: { id: number; excluded: boolean }) =>
      excluded ? api.include("highlights", id) : api.exclude("highlights", id),
    onSuccess: (_result, variables) => {
      refreshAll();
      push(
        variables.excluded
          ? "Highlight is back in your recaps."
          : "Highlight won't appear in recaps.",
        {
          action: {
            label: "Undo",
            run: () =>
              toggleHighlight.mutate({
                id: variables.id,
                excluded: !variables.excluded,
              }),
          },
        },
      );
    },
    onError: reportError,
  });

  const removeHighlight = useMutation({
    mutationFn: (id: number) => api.deleteHighlight(id),
    onSuccess: () => {
      setConfirmingId(null);
      refreshAll();
      push("Highlight deleted. Re-import the file to bring it back.");
    },
    onError: reportError,
  });

  const toggleBook = useMutation({
    mutationFn: ({ id, excluded }: { id: number; excluded: boolean }) =>
      excluded ? api.include("books", id) : api.exclude("books", id),
    onSuccess: (_result, variables) => {
      refreshAll();
      push(
        variables.excluded
          ? "Book is back in your recaps."
          : "Book excluded from recaps.",
      );
    },
    onError: reportError,
  });

  const toggleAuthor = useMutation({
    mutationFn: ({ id, excluded }: { id: number; excluded: boolean }) =>
      excluded ? api.include("authors", id) : api.exclude("authors", id),
    onSuccess: (_result, variables) => {
      refreshAll();
      push(
        variables.excluded
          ? "Author is back in your recaps."
          : "Author excluded from recaps.",
      );
    },
    onError: reportError,
  });

  function focusCard(index: number) {
    const clamped = Math.max(0, Math.min(index, order.length - 1));
    setCursor(clamped);
    // The outline reorders rows on screen (a chapter's rows hang under its heading, and the
    // unknown chapter closes the list), so each summary carries its on-screen index instead of
    // relying on DOM order.
    const cards = listRef.current?.querySelectorAll<HTMLElement>(
      ".hl-summary[data-row]",
    );
    Array.from(cards ?? [])
      .find((card) => card.dataset.row === String(clamped))
      ?.focus();
  }

  useListKeys({
    count: order.length,
    cursor,
    containerRef: listRef,
    focusAt: focusCard,
    actions: {
      e: (index) => {
        const row = order[index];
        if (row) {
          const item = primaryOf(row);
          toggleHighlight.mutate({
            id: item.id,
            excluded: excludedIds.has(item.id),
          });
        }
      },
      ...Object.fromEntries(
        [1, 2, 3, 4, 5].map((weight) => [
          String(weight),
          (index: number) => {
            const row = order[index];
            if (row) setWeight.mutate({ id: primaryOf(row).id, weight });
          },
        ]),
      ),
    },
  });

  // Escape is contextual to the focused card, so it stays here rather than moving to the
  // page-level layer where it would collide with dialogs and the search field.
  function onCardKeyDown(event: React.KeyboardEvent, item: HighlightItem) {
    if (event.key !== "Escape") return;

    if (confirmingId === item.id) {
      event.preventDefault();
      setConfirmingId(null);
    } else if (openId === item.id) {
      event.preventDefault();
      setOpenId(null);
    }
  }

  /**
   * One annotation. The annotation that titles a chapter renders as that chapter's head, where
   * the chapter's own name, size and nesting take the place of a crumb every row used to repeat.
   */
  function annotationCard(
    item: HighlightItem,
    index: number,
    options?: { chapterHead?: boolean; parents?: string[] },
  ) {
    const open = openId === item.id;
    const excluded = excludedIds.has(item.id);
    const weight = weightById.get(item.id) ?? 3;

    return (
      <article
        className={options?.chapterHead ? "hl hl--chapter-head" : "hl"}
        key={item.id}
        data-open={open}
      >
        {/* A div rather than a button: button labels can't be selected, and the quote
            is exactly what people want to drag-select and copy. */}
        <div
          className="hl-summary"
          role="button"
          data-row={index}
          aria-expanded={open}
          aria-controls={`hlb-${item.id}`}
          tabIndex={index === cursor ? 0 : -1}
          onFocus={() => setCursor(index)}
          onClick={(event) => {
            if (isSelectingWithin(event.currentTarget)) return;
            setOpenId(open ? null : item.id);
          }}
          onKeyDown={(event) => {
            if (event.key === "Enter" || event.key === " ") {
              event.preventDefault();
              setOpenId(open ? null : item.id);
              return;
            }
            onCardKeyDown(event, item);
          }}
        >
          <span>
            {item.chapterPath.length > 0 && item.headingLevel === null ? (
              <span className="subtle hl-crumb">
                <span className="sr-only">Chapter: </span>
                {describeChapterPath(item.chapterPath)}
              </span>
            ) : null}
            {options?.parents && options.parents.length > 0 ? (
              <span className="subtle hl-parents">
                <span className="sr-only">Inside: </span>
                {describeChapterPath(options.parents)}
              </span>
            ) : null}
            {item.headingLevel !== null ? (
              <span className="hl-heading" data-level={item.headingLevel}>
                <span className="hl-eyebrow">
                  {describeHeadingLevel(item.headingLevel)}
                </span>
                <span className="hl-quote hl-quote--heading">{item.text}</span>
              </span>
            ) : item.text ? (
              <span className="hl-quote">{item.text}</span>
            ) : null}
            {item.note ? (
              <span
                className={
                  item.headingLevel !== null
                    ? "hl-note hl-note--summary"
                    : "hl-note"
                }
              >
                <span className="sr-only">
                  {item.headingLevel !== null ? "Section summary: " : "Note: "}
                </span>
                {item.note}
              </span>
            ) : null}
            <span className="hl-meta">
              {book ? null : (
                <span className="subtle">
                  {`${item.bookTitle} · ${item.authorName ?? UNKNOWN_AUTHOR}`}
                </span>
              )}
              {/* Only the library-wide list shows a path per item: inside a book the chapter
                  is the tree the row hangs from, so no row repeats it as a crumb. */}

              {excluded ? <Tag tone="excluded">Excluded</Tag> : null}
              {/* Tags are shown as the reader spelled them, and name the filter that
                  would narrow the list to them. */}
              {item.tags.length > 0 ? (
                <span className="hl-tags">
                  {item.tags.map((tag) => (
                    <span
                      className="hl-tag"
                      key={tag}
                      data-active={sameTag(tag, tagFilter)}
                    >
                      {tag}
                    </span>
                  ))}
                </span>
              ) : null}
            </span>
          </span>
          <span className="hl-side">
            <WeightPips value={weight} />
          </span>
        </div>

        <div className="hl-body" id={`hlb-${item.id}`} hidden={!open}>
          <div className="hl-actions">
            <span className="seg-label" id={`w-${item.id}`}>
              Weight
            </span>
            <div className="seg" role="group" aria-labelledby={`w-${item.id}`}>
              {[1, 2, 3, 4, 5].map((step) => (
                <button
                  key={step}
                  type="button"
                  aria-pressed={weight === step}
                  onClick={() =>
                    setWeight.mutate({ id: item.id, weight: step })
                  }
                >
                  {step}
                </button>
              ))}
            </div>
            <button
              className="btn btn--sm"
              type="button"
              onClick={() => toggleHighlight.mutate({ id: item.id, excluded })}
            >
              {excluded ? "Include again" : "Exclude highlight"}
            </button>
            <button
              className="btn btn--sm"
              type="button"
              aria-label="Copy highlight text"
              onClick={() => void copyHighlight(item.text)}
            >
              Copy
            </button>
            {/* Deleting is not reversible on the server, so it takes two
                deliberate steps rather than one stray click. */}
            {confirmingId === item.id ? (
              <span
                className="confirm"
                role="group"
                aria-label="Confirm delete"
              >
                <span className="confirm-q">Delete permanently?</span>
                <button
                  className="btn btn--sm btn--danger"
                  type="button"
                  disabled={removeHighlight.isPending}
                  onClick={() => removeHighlight.mutate(item.id)}
                >
                  {removeHighlight.isPending ? "Deleting…" : "Yes, delete"}
                </button>
                <button
                  className="btn btn--sm btn--ghost"
                  type="button"
                  onClick={() => setConfirmingId(null)}
                >
                  Keep
                </button>
              </span>
            ) : (
              <button
                className="btn btn--sm btn--danger"
                type="button"
                onClick={() => setConfirmingId(item.id)}
              >
                Delete
              </button>
            )}
          </div>
          {/* Where and when the source said this was marked. Reference data, so it
              closes the card; a value the source never reported keeps its row and says
              it is unknown instead of vanishing (FR-006, FR-007). */}
          <dl className="hl-provenance">
            <div>
              <dt>Position</dt>
              <dd data-unknown={item.position === null}>
                {formatReadingPosition(item.position)}
              </dd>
            </div>
            <div>
              <dt>Added</dt>
              <dd data-unknown={item.addedOn === null}>
                {formatReadingDate(item.addedOn)}
              </dd>
            </div>
          </dl>
        </div>
      </article>
    );
  }

  function rowCard(
    row: ListRow,
    index: number,
    options?: { chapterHead?: boolean; parents?: string[] },
  ) {
    return row.kind === "passage"
      ? passageCard(row, index)
      : annotationCard(row.item, index, options);
  }

  /**
   * One chapter of the book: its heading (or, when a filter hid the heading annotation, its
   * name), then the highlights that belong to it inset beneath it, then its nested chapters.
   * Keyed by chapter id; the unknown bucket is drawn the same way without a gutter line.
   */
  function chapterBlock(node: ChapterNode) {
    const loose = node.id === null;
    const label = node.path.length > 0 ? node.path.join(" › ") : node.title;
    const body = node.rows.length > 0 || node.children.length > 0;
    const headIndex =
      node.head === null ? undefined : rowIndex.get(node.head.row);

    return (
      <div
        className={loose ? "hl-chapter hl-chapter--unknown" : "hl-chapter"}
        key={node.key}
        role="group"
        aria-label={label}
        data-level={loose ? undefined : Math.min(node.level, 4)}
      >
        {node.head !== null && headIndex !== undefined ? (
          rowCard(node.head.row, headIndex, {
            chapterHead: true,
            parents: node.path.slice(0, -1),
          })
        ) : (
          <header className="hl-chapter-head">
            {loose ? (
              <h2 className="hl-chapter-title">{node.title}</h2>
            ) : (
              <span className="hl-heading" data-level={Math.min(node.level, 4)}>
                {node.path.length > 1 ? (
                  <span className="subtle hl-parents">
                    {describeChapterPath(node.path.slice(0, -1))}
                  </span>
                ) : null}
                <span className="hl-eyebrow">
                  {describeHeadingLevel(node.level)}
                </span>
                <span className="hl-quote hl-quote--heading">{node.title}</span>
              </span>
            )}
          </header>
        )}
        {body ? (
          <div className="hl-chapter-body">
            {node.rows.map((ref) => {
              const index = rowIndex.get(ref.row);
              return index === undefined ? null : rowCard(ref.row, index);
            })}
            {node.children.map((child) => chapterBlock(child))}
          </div>
        ) : null}
      </div>
    );
  }

  /**
   * A passage the reader linked with `.c1`, `.c2` … markers reads as one quoted item, because
   * that is how it was read. The gaps between the parts are silent on the card — the label says
   * the passage is linked, and opening it hands back the highlights it was built from, each with
   * its own note, tags, position and curation controls.
   */
  function passageCard(row: PassageRow, index: number) {
    const { lead, fragments } = row;
    const open = openId === lead.id;
    const weight = weightById.get(lead.id) ?? 3;
    // One sentence again. The server's join marks each gap so no client invents continuity;
    // on screen the gaps are spoken by the label below, not drawn into the reader's words.
    const passage = fragments.map((part) => part.text).join(" ");
    const passageTags = unionTags(fragments);
    const excludedCount = fragments.filter((item) =>
      excludedIds.has(item.id),
    ).length;

    function fragmentActions(item: HighlightItem) {
      const fragmentExcluded = excludedIds.has(item.id);
      const fragmentWeight = weightById.get(item.id) ?? 3;

      return (
        <div className="hl-actions">
          <span className="seg-label" id={`w-${item.id}`}>
            Weight
          </span>
          <div className="seg" role="group" aria-labelledby={`w-${item.id}`}>
            {[1, 2, 3, 4, 5].map((step) => (
              <button
                key={step}
                type="button"
                aria-pressed={fragmentWeight === step}
                onClick={() => setWeight.mutate({ id: item.id, weight: step })}
              >
                {step}
              </button>
            ))}
          </div>
          <button
            className="btn btn--sm"
            type="button"
            onClick={() =>
              toggleHighlight.mutate({
                id: item.id,
                excluded: fragmentExcluded,
              })
            }
          >
            {fragmentExcluded ? "Include again" : "Exclude fragment"}
          </button>
          <button
            className="btn btn--sm"
            type="button"
            aria-label="Copy fragment text"
            onClick={() => void copyHighlight(item.text)}
          >
            Copy
          </button>
          {confirmingId === item.id ? (
            <span className="confirm" role="group" aria-label="Confirm delete">
              <span className="confirm-q">Delete permanently?</span>
              <button
                className="btn btn--sm btn--danger"
                type="button"
                disabled={removeHighlight.isPending}
                onClick={() => removeHighlight.mutate(item.id)}
              >
                {removeHighlight.isPending ? "Deleting…" : "Yes, delete"}
              </button>
              <button
                className="btn btn--sm btn--ghost"
                type="button"
                onClick={() => setConfirmingId(null)}
              >
                Keep
              </button>
            </span>
          ) : (
            <button
              className="btn btn--sm btn--danger"
              type="button"
              onClick={() => setConfirmingId(item.id)}
            >
              Delete
            </button>
          )}
        </div>
      );
    }

    return (
      <article
        className="hl hl--stitch"
        key={`passage-${row.id}`}
        data-open={open}
      >
        <div
          className="hl-summary"
          role="button"
          data-row={index}
          aria-expanded={open}
          aria-controls={`hlb-${lead.id}`}
          tabIndex={index === cursor ? 0 : -1}
          onFocus={() => setCursor(index)}
          onClick={(event) => {
            if (isSelectingWithin(event.currentTarget)) return;
            setOpenId(open ? null : lead.id);
          }}
          onKeyDown={(event) => {
            if (event.key === "Enter" || event.key === " ") {
              event.preventDefault();
              setOpenId(open ? null : lead.id);
              return;
            }
            onCardKeyDown(event, lead);
          }}
        >
          <span>
            {lead.chapterPath.length > 0 ? (
              <span className="subtle hl-crumb">
                <span className="sr-only">Chapter: </span>
                {describeChapterPath(lead.chapterPath)}
              </span>
            ) : null}
            <span className="hl-quote hl-quote--passage">{passage}</span>
            <span className="hl-meta">
              {book ? null : (
                <span className="subtle">
                  {`${lead.bookTitle} · ${lead.authorName ?? UNKNOWN_AUTHOR}`}
                </span>
              )}
              {/* Inside a book the chapter is the rail this hangs from, so the path is stated
                  once at the region head instead of on every item. */}
              <span className="hl-stitch-count">
                Linked from {plural(fragments.length, "highlight")} ·{" "}
                <span className="hl-stitch-toggle">
                  {open ? "hide them" : "show them"}
                </span>
              </span>
              {excludedCount > 0 ? (
                <Tag tone="excluded">
                  {excludedCount === fragments.length
                    ? "Excluded"
                    : `${excludedCount} of ${fragments.length} excluded`}
                </Tag>
              ) : null}
              {passageTags.length > 0 ? (
                <span className="hl-tags">
                  {passageTags.map((tag) => (
                    <span
                      className="hl-tag"
                      key={tag}
                      data-active={sameTag(tag, tagFilter)}
                    >
                      {tag}
                    </span>
                  ))}
                </span>
              ) : null}
            </span>
          </span>
          <span className="hl-side">
            <WeightPips value={weight} />
          </span>
        </div>

        <div className="hl-body" id={`hlb-${lead.id}`} hidden={!open}>
          <p className="subtle hl-stitch-intro">
            {capitalise(plural(fragments.length, "highlight"))} linked into one
            passage; each keeps its own note, tags, position and weight.
          </p>
          <ol className="hl-fragments">
            {fragments.map((item, position) => (
              <li className="hl-fragment" key={item.id}>
                <span className="hl-fragment-mark" aria-hidden="true">
                  {position + 1}
                </span>
                <div className="hl-fragment-body">
                  <span className="sr-only">
                    Highlight {position + 1} of {fragments.length}.{" "}
                  </span>
                  <span className="hl-quote">{item.text}</span>
                  {item.note ? (
                    <span className="hl-note">
                      <span className="sr-only">Note: </span>
                      {item.note}
                    </span>
                  ) : null}
                  {/* Which highlight a word belongs to is answered by the metadata each one
                      carries here: its own tags, position and date, not the passage's union. */}
                  {item.tags.length > 0 ? (
                    <span className="hl-tags">
                      {item.tags.map((tag) => (
                        <span
                          className="hl-tag"
                          key={tag}
                          data-active={sameTag(tag, tagFilter)}
                        >
                          {tag}
                        </span>
                      ))}
                    </span>
                  ) : null}
                  <dl className="hl-provenance">
                    <div>
                      <dt>Position</dt>
                      <dd data-unknown={item.position === null}>
                        {formatReadingPosition(item.position)}
                      </dd>
                    </div>
                    <div>
                      <dt>Added</dt>
                      <dd data-unknown={item.addedOn === null}>
                        {formatReadingDate(item.addedOn)}
                      </dd>
                    </div>
                  </dl>
                  {fragmentActions(item)}
                </div>
              </li>
            ))}
          </ol>
          {/* Exclusion and weight are per annotation, so they belong to the fragments below.
              `e` and `1`–`5` on a passage row act on its first fragment, which is the
              annotation the group's id and text come from. */}
          <div className="hl-actions">
            <button
              className="btn btn--sm"
              type="button"
              onClick={() => void copyHighlight(passage)}
            >
              Copy passage
            </button>
          </div>
        </div>
      </article>
    );
  }

  const heading = book ? book.title : "Highlights";
  const isLoading =
    highlights.isPending ||
    weights.isPending ||
    exclusions.isPending ||
    (bookId !== null && toc.isPending);

  return (
    <section className="view" aria-labelledby="hl-h">
      {book ? (
        <nav className="breadcrumb" aria-label="Breadcrumb">
          <button
            className="btn btn--ghost btn--sm"
            type="button"
            onClick={() => navigate("/app")}
          >
            Library
          </button>
          <span aria-hidden="true">/</span>
          <b>{book.title}</b>
        </nav>
      ) : null}

      <div className="view-head">
        <div>
          <h1 id="hl-h">{heading}</h1>
          <p className="muted">
            {book ? (
              <>
                {book.authorName ?? UNKNOWN_AUTHOR} ·{" "}
                {plural(book.highlightCount, "highlight")} ·{" "}
                {book.excluded ? (
                  <Tag tone="excluded">Excluded</Tag>
                ) : (
                  <Tag tone="ok">In recaps</Tag>
                )}
              </>
            ) : debounced ? (
              `${plural(items.length, "highlight")} matching “${debounced}”.`
            ) : (
              "Every highlight Relego knows about. Weight the ones you want to see more often."
            )}
          </p>
        </div>

        <div className="actions">
          {book ? (
            <>
              <button
                className="btn btn--sm"
                type="button"
                onClick={() =>
                  toggleBook.mutate({ id: book.id, excluded: book.excluded })
                }
              >
                {book.excluded ? "Include book" : "Exclude book"}
              </button>
              <button
                className="btn btn--sm"
                type="button"
                onClick={() =>
                  toggleAuthor.mutate({
                    id: book.authorId,
                    excluded: book.authorExcluded,
                  })
                }
              >
                {book.authorExcluded ? "Include author" : "Exclude author"}
              </button>
            </>
          ) : null}
          {/* Sized to match its neighbours: full size on its own, small beside the book actions. */}
          <button
            className={book ? "btn btn--sm" : "btn"}
            type="button"
            onClick={() => navigate("/app/import")}
          >
            Import highlights
          </button>
        </div>
      </div>

      {/* The book's own structure, kept beside the list so it stays in view while the list
          scrolls; on a narrow screen it becomes a strip under the header. The layout follows
          the route, not the loaded book, so a book page never renders a flash of the
          library-wide column before its own structure arrives. */}
      <div className={hasContents ? "book-layout" : undefined}>
        {hasContents ? (
          <aside className="book-toc">
            {toc.data ? (
              <TableOfContents
                chapters={chapters}
                unknown={toc.data.unknownChapter}
                total={bookTotal}
                selected={chapterFilter}
                onSelect={setChapterFilter}
              />
            ) : null}
          </aside>
        ) : null}

        <div className={hasContents ? "book-main" : undefined}>
          {/* A library with no tags offers no tag filter, rather than an empty row that
              implies tagging is a thing this reader has forgotten to do (Story 7 AS-5). */}
          {tagItems.length > 0 ? (
            <div className="tag-filter" role="group" aria-label="Filter by tag">
              <span className="seg-label">Tag</span>
              <div className="tag-filter-chips">
                {tagItems.map((tag) => {
                  const active = sameTag(tag.name, tagFilter);

                  return (
                    <button
                      className="tag-filter-chip"
                      key={tag.name}
                      type="button"
                      aria-pressed={active}
                      data-active={active}
                      onClick={() => {
                        setTagFilter(active ? null : tag.name);
                        setOpenId(null);
                      }}
                    >
                      {tag.name}
                      <span className="tag-filter-count">{tag.count}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          ) : null}

          {/* The current chapter, stated where the list begins and with the way back: the
              contents entry carries the same state, but a narrow strip can scroll it out of
              view, and an empty chapter needs the way out next to the message. */}
          {bookId !== null && activeChapter ? (
            <div className="chapter-scope">
              <span className="seg-label">Showing</span>
              <span className="chapter-scope-name">{activeChapter.title}</span>
              <button
                className="btn btn--sm btn--ghost"
                type="button"
                onClick={() => setChapterFilter(null)}
              >
                Show all highlights
              </button>
            </div>
          ) : null}

          <AsyncSection
            isLoading={isLoading}
            error={highlights.error ?? weights.error ?? exclusions.error}
            onRetry={() => void highlights.refetch()}
            isEmpty={items.length === 0}
            empty={
              tagFilter !== null ? (
                <EmptyState
                  title="Nothing tagged that"
                  action={
                    <button
                      className="btn btn--sm"
                      type="button"
                      onClick={() => setTagFilter(null)}
                    >
                      Show every tag
                    </button>
                  }
                >
                  No highlight tagged “{tagFilter}”
                  {activeChapter ? ` in “${activeChapter.title}”` : ""}
                  {debounced ? `, and none of those match “${debounced}”` : ""}.
                </EmptyState>
              ) : activeChapter ? (
                <EmptyState
                  title="No highlights here"
                  action={
                    <button
                      className="btn btn--sm"
                      type="button"
                      onClick={() => setChapterFilter(null)}
                    >
                      Show the whole book
                    </button>
                  }
                >
                  {debounced
                    ? `Nothing in “${activeChapter.title}” matches “${debounced}”.`
                    : toc.data?.hasTableOfContents
                      ? `“${activeChapter.title}” has nothing of its own. Pick another entry in Contents.`
                      : `“${activeChapter.title}” has nothing of its own yet.`}
                </EmptyState>
              ) : debounced ? (
                <EmptyState title="No highlights match that search">
                  Nothing matches “{debounced}”. Try a shorter word, or clear
                  the search box.
                </EmptyState>
              ) : (
                <EmptyState
                  title="No highlights yet"
                  action={
                    <button
                      className="btn btn--primary"
                      type="button"
                      onClick={() => navigate("/app/import")}
                    >
                      Import highlights
                    </button>
                  }
                >
                  Connect your Kindle or Kobo by USB and drop its highlight file
                  in. Relego takes it from there.
                </EmptyState>
              )
            }
          >
            <p className="subtle hint-line">
              <kbd>j</kbd> <kbd>k</kbd> move · <kbd>Enter</kbd> expand ·{" "}
              <kbd>e</kbd> exclude · <kbd>1</kbd>–<kbd>5</kbd> weight
            </p>

            <div
              className={
                bookId !== null ? "hl-list hl-list--chapters" : "hl-list"
              }
              ref={listRef}
            >
              {outline ? (
                <>
                  {outline.chapters.map((node) => chapterBlock(node))}
                  {outline.unknown ? chapterBlock(outline.unknown) : null}
                </>
              ) : (
                rows.map((row, index) => rowCard(row, index))
              )}
            </div>
          </AsyncSection>
        </div>
      </div>
    </section>
  );
}

/**
 * The book's chapter structure as a filterable contents list: a margin column beside the list on
 * a wide screen, a strip under the header on a narrow one. Levels nest by indentation rather than
 * nesting lists: the reading order is already linear, and a flat list of buttons keeps the
 * keyboard path obvious.
 */
function TableOfContents({
  chapters,
  unknown,
  total,
  selected,
  onSelect,
}: {
  chapters: ChapterItem[];
  unknown: UnknownChapterItem;
  /** The book's own total, or null until the library has reported it. */
  total: number | null;
  selected: ChapterFilter;
  onSelect: (next: ChapterFilter) => void;
}) {
  const listRef = useRef<HTMLUListElement>(null);

  // On the narrow strip the entries scroll sideways; keep the current one in view.
  useEffect(() => {
    const list = listRef.current;
    if (!list || list.scrollWidth <= list.clientWidth) return;

    const target =
      list.querySelector<HTMLElement>('[aria-current="true"]') ??
      list.querySelector<HTMLElement>(".toc-entry");
    if (!target) return;

    const listBox = list.getBoundingClientRect();
    const targetBox = target.getBoundingClientRect();
    if (targetBox.left < listBox.left || targetBox.right > listBox.right) {
      list.scrollTo({
        left: list.scrollLeft + (targetBox.left - listBox.left) - 16,
        behavior: window.matchMedia("(prefers-reduced-motion: reduce)").matches
          ? "auto"
          : "smooth",
      });
    }
  }, [selected, chapters.length]);

  // Named chapters only exist with a level-1 marker (FR-026). The unknown-chapter bucket is
  // reachable in every book (FR-027), so a book without named chapters still has a contents
  // entry for it instead of offering nothing to navigate.
  const showUnknown = unknown.annotationCount > 0 || chapters.length === 0;

  return (
    <nav className="toc" aria-labelledby="toc-h">
      <div className="toc-head">
        <h2 className="toc-title" id="toc-h">
          Contents
        </h2>
        {chapters.length > 0 ? (
          <span className="subtle">{plural(chapters.length, "chapter")}</span>
        ) : null}
      </div>

      <ul className="toc-list" ref={listRef}>
        <li>
          <button
            className="toc-entry"
            type="button"
            aria-current={selected === null ? "true" : undefined}
            onClick={() => onSelect(null)}
          >
            <span className="toc-label">All highlights</span>
            {total !== null ? (
              <span className="toc-count">{formatCount(total)}</span>
            ) : null}
          </button>
        </li>

        {chapters.map((chapter) => (
          <li key={chapter.id} data-level={Math.min(chapter.level, 4)}>
            <button
              className="toc-entry"
              type="button"
              aria-current={selected === chapter.id ? "true" : undefined}
              onClick={() => onSelect(chapter.id)}
            >
              <span className="toc-label">
                <span className="sr-only">
                  {describeHeadingLevel(chapter.level)}:{" "}
                </span>
                {chapter.title}
              </span>
              <span className="toc-count">
                {formatCount(chapter.annotationCount)}
              </span>
            </button>
          </li>
        ))}

        {showUnknown ? (
          <li data-level={1}>
            <button
              className="toc-entry toc-entry--unknown"
              type="button"
              aria-current={selected === "unknown" ? "true" : undefined}
              onClick={() => onSelect("unknown")}
            >
              <span className="toc-label">{unknown.title}</span>
              <span className="toc-count">
                {formatCount(unknown.annotationCount)}
              </span>
            </button>
          </li>
        ) : null}
      </ul>
    </nav>
  );
}
