import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useRef, useState, type DragEvent } from "react";
import { Link, useNavigate } from "react-router";
import { UploadIcon } from "../components/icons";
import { ErrorNote } from "../components/ui";
import { api, ApiError } from "../lib/api";
import { formatBytes, formatCount, plural } from "../lib/format";
import { useToasts } from "../lib/toasts";
import type { ImportDiagnostic, ImportResponse } from "../lib/types";

const MAX_BYTES = 64 * 1024 * 1024;

const ISSUES_URL = "https://github.com/Krusty93/relego/issues";

// Entries in a format Relego does not know yet, usually a reader set to a language it cannot read.
const UNKNOWN_FORMAT_REASONS = new Set([
  "header-unreadable",
  "unknown-entry-type",
]);

export function ImportPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { push } = useToasts();

  const inputRef = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false);
  const [progress, setProgress] = useState(0);
  const [fileName, setFileName] = useState("");
  const [result, setResult] = useState<ImportResponse | null>(null);
  const [error, setError] = useState<string | null>(null);

  const upload = useMutation({
    mutationFn: (file: File) => api.importFile(file, setProgress),
    onSuccess: (response) => {
      setResult(response);
      setError(null);
      void queryClient.invalidateQueries();
      push(importToast(response));
    },
    onError: (uploadError) => {
      setResult(null);
      setError(
        uploadError instanceof ApiError
          ? uploadError.message
          : "The upload failed. Check that the server is running and try again.",
      );
    },
  });

  function start(file: File | undefined) {
    if (!file) return;

    if (file.size === 0) {
      setResult(null);
      setError(
        `${file.name} is empty. Copy the file off your reader again and retry.`,
      );
      return;
    }

    if (file.size > MAX_BYTES) {
      setResult(null);
      setError(
        `${file.name} is ${formatBytes(file.size)}. The limit is ${formatBytes(MAX_BYTES)}.`,
      );
      return;
    }

    setFileName(file.name);
    setProgress(0);
    setError(null);
    setResult(null);
    upload.mutate(file);
  }

  function onDrop(event: DragEvent<HTMLDivElement>) {
    event.preventDefault();
    setDragging(false);
    start(event.dataTransfer.files[0]);
  }

  return (
    <section className="view" aria-labelledby="im-h">
      <div className="view-head">
        <div>
          <h1 id="im-h">Import highlights</h1>
          <p>
            Plug your reader into this computer and drop its highlight file
            here. Nothing leaves your network.
          </p>
        </div>
      </div>

      {/* The dropzone is a drop target for pointer users; the button inside is the
          keyboard and screen-reader path, so the div itself needs no tabindex. */}
      <div
        className="dropzone"
        data-over={dragging || undefined}
        onDragOver={(event) => {
          event.preventDefault();
          setDragging(true);
        }}
        onDragLeave={() => setDragging(false)}
        onDrop={onDrop}
      >
        <UploadIcon strokeWidth={1.5} />
        <h2 className="dz-title">
          Drop <code>My Clippings.txt</code> or <code>KoboReader.sqlite</code>
        </h2>
        <p>Files stay on your network. Up to {formatBytes(MAX_BYTES)}.</p>
        {/* The input is the real control, so it keeps its own label and focus ring;
            the label around it is what people see and click. */}
        <label
          className="btn dz-file"
          data-disabled={upload.isPending || undefined}
        >
          <span>{upload.isPending ? "Uploading…" : "Choose a file"}</span>
          <input
            ref={inputRef}
            className="sr-only"
            type="file"
            accept=".txt,.sqlite,.db,text/plain,application/vnd.sqlite3,application/octet-stream"
            disabled={upload.isPending}
            onChange={(event) => {
              start(event.target.files?.[0]);
              event.target.value = "";
            }}
          />
        </label>
      </div>

      <dl className="tips">
        <div className="tip">
          <dt>Kindle</dt>
          <dd>
            Connect by USB, open the <code>documents</code> folder, take{" "}
            <code>My Clippings.txt</code>.
          </dd>
        </div>
        <div className="tip">
          <dt>Kobo</dt>
          <dd>
            Connect by USB, show hidden files, take{" "}
            <code>.kobo/KoboReader.sqlite</code>.
          </dd>
        </div>
      </dl>

      <p className="subtle">
        No cable handy?{" "}
        <Link to="/app/kindle-sync">Connect your Kindle Notebook</Link> and
        Relego reads new highlights on its own.
      </p>

      <p className="subtle">
        Relego skips highlights it already has, so importing the same file twice
        is safe.
      </p>

      {upload.isPending ? (
        <div className="panel import-panel">
          <header>
            <h2>Uploading {fileName}</h2>
          </header>
          <div
            className="progress"
            role="progressbar"
            aria-valuenow={Math.round(progress * 100)}
            aria-valuemin={0}
            aria-valuemax={100}
            aria-label="Upload progress"
          >
            <i style={{ transform: `scaleX(${progress})` }} />
          </div>
          <p className="subtle hint-line">
            {progress >= 1
              ? "Uploaded. The server is reading the file…"
              : `${Math.round(progress * 100)}% sent.`}
          </p>
        </div>
      ) : null}

      {error ? (
        <div className="import-panel">
          <ErrorNote
            message={error}
            onRetry={() => inputRef.current?.click()}
          />
        </div>
      ) : null}

      {result ? (
        <div className="panel import-panel" aria-live="polite">
          <header>
            <h2>Imported {result.fileName}</h2>
            <p>
              Read as {result.sourceName}.{" "}
              {plural(result.entriesProcessed, "entry", "entries")} read.
            </p>
          </header>
          <ImportDiagnostics result={result} />
          <dl className="dl">
            <dt>New highlights</dt>
            <dd>{formatCount(result.newHighlights)}</dd>
            <dt>Already had</dt>
            <dd>{formatCount(result.duplicateHighlights)}</dd>
            {result.notesAttached > 0 ? (
              <>
                <dt>Notes added to highlights</dt>
                <dd>{formatCount(result.notesAttached)}</dd>
              </>
            ) : null}
            {result.notesReattached > 0 ? (
              <>
                <dt>Notes from earlier imports moved to their highlights</dt>
                <dd>{formatCount(result.notesReattached)}</dd>
              </>
            ) : null}
            {result.duplicatesInFile > 0 ? (
              <>
                <dt>Repeated in the file</dt>
                <dd>{formatCount(result.duplicatesInFile)}</dd>
              </>
            ) : null}
            {result.entriesIgnored > 0 ? (
              <>
                <dt>Nothing to import, such as bookmarks</dt>
                <dd>{formatCount(result.entriesIgnored)}</dd>
              </>
            ) : null}
            {result.entriesSkipped > 0 ? (
              <>
                <dt>Could not be read</dt>
                <dd>{formatCount(result.entriesSkipped)}</dd>
              </>
            ) : null}
            <dt>New books</dt>
            <dd>{formatCount(result.newBooks)}</dd>
            <dt>New authors</dt>
            <dd>{formatCount(result.newAuthors)}</dd>
          </dl>
          <div className="inline dialog-actions">
            <button
              className="btn btn--primary"
              type="button"
              onClick={() => navigate("/app")}
            >
              Go to library
            </button>
            <button
              className="btn"
              type="button"
              onClick={() => inputRef.current?.click()}
            >
              Import another file
            </button>
          </div>
        </div>
      ) : null}
    </section>
  );
}

function importToast(response: ImportResponse): string {
  const unread =
    response.entriesSkipped > 0
      ? ` ${plural(response.entriesSkipped, "entry", "entries")} could not be read.`
      : "";

  if (response.newHighlights > 0)
    return `Added ${plural(response.newHighlights, "highlight")}.${unread}`;
  if (response.entriesSkipped > 0) return `Nothing new was added.${unread}`;
  if (response.highlightsParsed === 0)
    return "That file has no highlights to import.";
  return "Nothing new — Relego already had every highlight in that file.";
}

function describeEntries(diagnostic: ImportDiagnostic): string {
  if (diagnostic.entries.length === 0)
    return `(${plural(diagnostic.count, "entry", "entries")})`;

  const label = diagnostic.entries.length === 1 ? "Entry" : "Entries";
  const more = diagnostic.count - diagnostic.entries.length;
  const listed = diagnostic.entries.join(", ");
  return more > 0
    ? `(${label} ${listed} and ${formatCount(more)} more)`
    : `(${label} ${listed})`;
}

/** Explains, by entry number, what Relego could not read in the imported file. */
function ImportDiagnostics({ result }: { result: ImportResponse }) {
  const skipped = result.diagnostics.filter(
    (diagnostic) => diagnostic.outcome === "skipped",
  );
  const caveats = result.diagnostics.filter(
    (diagnostic) => diagnostic.outcome === "warning",
  );
  if (skipped.length === 0 && caveats.length === 0) return null;

  const unknownFormat = skipped.some((diagnostic) =>
    UNKNOWN_FORMAT_REASONS.has(diagnostic.reason),
  );

  return (
    <div className="callout import-diagnostics" data-tone="warn">
      <svg
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        strokeWidth="1.8"
        strokeLinecap="round"
        aria-hidden="true"
      >
        <path d="M12 3.5 2.8 19.5h18.4L12 3.5Z" />
        <path d="M12 10v4.2M12 17.1v.6" />
      </svg>
      <div>
        {skipped.length > 0 ? (
          <>
            <p>
              <strong>
                {plural(result.entriesSkipped, "entry", "entries")} could not be
                read
              </strong>{" "}
              and {result.entriesSkipped === 1 ? "was" : "were"} not imported.
            </p>
            <ul className="plain-list">
              {skipped.map((diagnostic) => (
                <li key={diagnostic.reason}>
                  {diagnostic.message}{" "}
                  <span className="entries">{describeEntries(diagnostic)}</span>
                </li>
              ))}
            </ul>
          </>
        ) : null}
        {caveats.length > 0 ? (
          <>
            <p>
              <strong>
                {plural(result.warnings, "entry", "entries")}{" "}
                {result.warnings === 1 ? "was" : "were"} imported with a caveat.
              </strong>
            </p>
            <ul className="plain-list">
              {caveats.map((diagnostic) => (
                <li key={diagnostic.reason}>
                  {diagnostic.message}{" "}
                  <span className="entries">{describeEntries(diagnostic)}</span>
                </li>
              ))}
            </ul>
          </>
        ) : null}
        {unknownFormat ? (
          <p className="subtle">
            If the file is exactly as your reader wrote it,{" "}
            <a href={ISSUES_URL} target="_blank" rel="noreferrer noopener">
              tell us your reader&apos;s language
              <span className="sr-only"> (opens GitHub in a new tab)</span>
            </a>{" "}
            so Relego can read these entries.
          </p>
        ) : null}
      </div>
    </div>
  );
}
