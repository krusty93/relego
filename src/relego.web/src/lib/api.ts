import type {
  BooksResponse,
  CreateSyncConnectionResponse,
  ExclusionsResponse,
  HighlightsResponse,
  ImportResponse,
  RecapHistoryResponse,
  SettingsResponse,
  SmtpSettingsResponse,
  SmtpTestResponse,
  StatusResponse,
  SyncCommandResponse,
  SyncProviderSummary,
  SyncRegionsResponse,
  SyncScheduleChangeResponse,
  SyncStatusResponse,
  TableOfContentsResponse,
  TagsResponse,
  UpdateSettingsRequest,
  UpdateSmtpSettingsRequest,
  WeightedHighlight,
} from "./types";

/**
 * Which slice of the library a highlight query covers. `chapterId` needs `bookId`; the server
 * ignores it on its own. The literal `"unknown"` selects annotations outside every chapter.
 * `tag` matches any spelling of the tag, so the list narrows without regard to letter case.
 */
export interface HighlightScope {
  bookId?: number;
  chapterId?: number | "unknown";
  tag?: string;
}

/**
 * An error the UI can show verbatim. `fieldErrors` carries RFC 9457 validation
 * problems so a form can put the message next to the field that caused it.
 */
export class ApiError extends Error {
  readonly status: number;
  readonly fieldErrors: Record<string, string[]>;

  constructor(
    message: string,
    status: number,
    fieldErrors: Record<string, string[]> = {},
  ) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.fieldErrors = fieldErrors;
  }

  /** The first message for a field, if the server reported one. */
  field(name: string): string | undefined {
    const key = Object.keys(this.fieldErrors).find(
      (k) => k.toLowerCase() === name.toLowerCase(),
    );
    return key ? this.fieldErrors[key]?.[0] : undefined;
  }
}

interface ProblemDetails {
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
}

async function toError(response: Response): Promise<ApiError> {
  let problem: ProblemDetails = {};

  try {
    problem = (await response.json()) as ProblemDetails;
  } catch {
    // Not a problem+json body; fall through to the generic message.
  }

  const fieldErrors = problem.errors ?? {};
  const firstFieldMessage = Object.values(fieldErrors)[0]?.[0];

  const message =
    problem.detail ??
    firstFieldMessage ??
    problem.title ??
    `The server responded with ${response.status}.`;

  return new ApiError(message, response.status, fieldErrors);
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response;

  try {
    response = await fetch(path, {
      ...init,
      headers: {
        Accept: "application/json",
        ...(init?.body instanceof FormData
          ? {}
          : { "Content-Type": "application/json" }),
        ...init?.headers,
      },
    });
  } catch {
    throw new ApiError(
      "Could not reach the Relego server. Check that it is running and try again.",
      0,
    );
  }

  if (!response.ok) {
    throw await toError(response);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

export const api = {
  status: () => request<StatusResponse>("/status"),

  books: (query?: string) =>
    request<BooksResponse>(
      `/books?pageSize=500${query ? `&q=${encodeURIComponent(query)}` : ""}`,
    ),

  renameBook: (id: number, title: string) =>
    request<void>(`/books/${id}/title`, {
      method: "PUT",
      body: JSON.stringify({ title }),
    }),

  chapters: (bookId: number) =>
    request<TableOfContentsResponse>(`/books/${bookId}/chapters`),

  highlights: (
    query?: string,
    page = 1,
    pageSize = 200,
    scope?: HighlightScope,
  ) => {
    const params = new URLSearchParams({
      page: String(page),
      pageSize: String(pageSize),
    });
    if (query) params.set("q", query);
    if (scope?.bookId !== undefined) params.set("bookId", String(scope.bookId));
    if (scope?.chapterId !== undefined)
      params.set("chapterId", String(scope.chapterId));
    if (scope?.tag) params.set("tag", scope.tag);

    return request<HighlightsResponse>(`/highlights?${params.toString()}`);
  },

  tags: () => request<TagsResponse>("/tags"),

  deleteHighlight: (id: number) =>
    request<void>(`/highlights/${id}`, { method: "DELETE" }),

  weights: () => request<WeightedHighlight[]>("/highlights/weights"),

  setWeight: (id: number, weight: number) =>
    request<void>(`/highlights/${id}/weight`, {
      method: "PUT",
      body: JSON.stringify({ weight }),
    }),

  exclusions: () => request<ExclusionsResponse>("/exclusions"),

  exclude: (kind: "highlights" | "books" | "authors", id: number) =>
    request<void>(`/${kind}/${id}/exclusions`, { method: "POST" }),

  include: (kind: "highlights" | "books" | "authors", id: number) =>
    request<void>(`/${kind}/${id}/exclusions`, { method: "DELETE" }),

  settings: () => request<SettingsResponse>("/settings"),

  updateSettings: (body: UpdateSettingsRequest) =>
    request<SettingsResponse>("/settings", {
      method: "PATCH",
      body: JSON.stringify(body),
    }),

  testKindleEmail: (toAddress?: string) =>
    request<unknown>("/settings/test-kindle-email", {
      method: "POST",
      ...(toAddress !== undefined
        ? { body: JSON.stringify({ toAddress }) }
        : {}),
    }),

  testRecapEmail: (toAddress?: string) =>
    request<unknown>("/settings/test-recap-email", {
      method: "POST",
      ...(toAddress !== undefined
        ? { body: JSON.stringify({ toAddress }) }
        : {}),
    }),

  smtp: () => request<SmtpSettingsResponse>("/settings/smtp"),

  updateSmtp: (body: UpdateSmtpSettingsRequest) =>
    request<SmtpSettingsResponse>("/settings/smtp", {
      method: "PUT",
      body: JSON.stringify(body),
    }),

  testSmtp: (settings: UpdateSmtpSettingsRequest, toAddress?: string) =>
    request<SmtpTestResponse>("/settings/smtp/test", {
      method: "POST",
      body: JSON.stringify({ settings, toAddress: toAddress ?? null }),
    }),

  recapHistory: () => request<RecapHistoryResponse>("/recaps?limit=20"),

  sendRecapNow: () => request<unknown>("/recaps", { method: "POST" }),

  /** Uploads an export file. `onProgress` reports 0–1 so the UI can show real progress. */
  importFile: (file: File, onProgress?: (fraction: number) => void) =>
    new Promise<ImportResponse>((resolve, reject) => {
      const form = new FormData();
      form.append("file", file);
      const timeZoneId = Intl.DateTimeFormat().resolvedOptions().timeZone;
      if (timeZoneId) form.append("timeZoneId", timeZoneId);

      const xhr = new XMLHttpRequest();
      xhr.open("POST", "/imports");
      xhr.responseType = "json";

      xhr.upload.addEventListener("progress", (event) => {
        if (event.lengthComputable) onProgress?.(event.loaded / event.total);
      });

      xhr.addEventListener("load", () => {
        const body = xhr.response as (ProblemDetails & ImportResponse) | null;

        if (xhr.status >= 200 && xhr.status < 300) {
          onProgress?.(1);
          resolve(body as ImportResponse);
          return;
        }

        const fieldErrors = body?.errors ?? {};
        reject(
          new ApiError(
            body?.detail ??
              Object.values(fieldErrors)[0]?.[0] ??
              body?.title ??
              `The server responded with ${xhr.status}.`,
            xhr.status,
            fieldErrors,
          ),
        );
      });

      xhr.addEventListener("error", () =>
        reject(new ApiError("Could not reach the Relego server.", 0)),
      );

      xhr.addEventListener("abort", () =>
        reject(new ApiError("Upload cancelled.", 0)),
      );

      xhr.send(form);
    }),
};

/**
 * Cloud sync channel calls. `status` reads the provider status payload used by the Sync page;
 * `createConnection` starts (or re-keys) the pairing, `command` queues work for the extension,
 * `regions` lists the validated Amazon regions, `schedule` stores the frequency, `dismissReminder`
 * clears the inactivity banner and `disconnect` revokes the pairing.
 */
export const syncApi = {
  providers: () => request<SyncProviderSummary[]>("/sync/providers"),

  status: (providerId: string) =>
    request<SyncStatusResponse>(`/sync/${encodeURIComponent(providerId)}`),

  /** The validated regions the connection may read; fixed per server, so it is fetched once. */
  regions: (providerId: string) =>
    request<SyncRegionsResponse>(
      `/sync/${encodeURIComponent(providerId)}/regions`,
    ),

  /** Stores a routine-sync frequency; the extension applies it on its next heartbeat. */
  schedule: (providerId: string, intervalMinutes: number) =>
    request<SyncScheduleChangeResponse>(
      `/sync/${encodeURIComponent(providerId)}/schedule`,
      {
        method: "PUT",
        body: JSON.stringify({ intervalMinutes }),
      },
    ),

  /** Dismisses the inactivity reminder so the banner stops coming back. */
  dismissReminder: (providerId: string, reminderId: number) =>
    request<void>(
      `/sync/${encodeURIComponent(providerId)}/reminders/${reminderId}/dismiss`,
      {
        method: "POST",
      },
    ),

  createConnection: (providerId: string) =>
    request<CreateSyncConnectionResponse>(
      `/sync/${encodeURIComponent(providerId)}/connection`,
      {
        method: "POST",
      },
    ),

  /** Queues a command the extension picks up on its next heartbeat. */
  command: (providerId: string, command: "sync" | "full_resync") =>
    request<SyncCommandResponse>(
      `/sync/${encodeURIComponent(providerId)}/commands`,
      {
        method: "POST",
        body: JSON.stringify({ command }),
      },
    ),

  disconnect: (providerId: string) =>
    request<void>(`/sync/${encodeURIComponent(providerId)}/connection`, {
      method: "DELETE",
    }),
};
