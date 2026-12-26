import { expect, test } from "@playwright/test";
import { fileURLToPath } from "node:url";

const CLIPPINGS = fileURLToPath(
  new URL("../../Relego.Tests/Fixtures/kindle-highlights.txt", import.meta.url),
);

test("re-importing a known file reports its duplicates", async ({ page }) => {
  await page.goto("/app/import", { waitUntil: "networkidle" });
  await page.locator("input[type=file]").setInputFiles(CLIPPINGS);

  const panel = page.locator(".import-panel");
  await expect(panel.locator(".dl")).toBeVisible();
  await expect(panel).toContainText("Already had");
});

test("entries the server could not read are named by number with a way to report them", async ({
  page,
}) => {
  await page.route("**/imports", (route) =>
    route.fulfill({
      json: {
        fileName: "My Clippings.txt",
        sourceName: "Kindle",
        highlightsParsed: 2,
        entriesProcessed: 30,
        duplicatesInFile: 0,
        newHighlights: 2,
        duplicateHighlights: 0,
        newBooks: 1,
        newAuthors: 1,
        notesAttached: 1,
        notesReattached: 1,
        entriesIgnored: 2,
        entriesSkipped: 25,
        warnings: 0,
        diagnostics: [
          {
            outcome: "skipped",
            reason: "header-unreadable",
            message:
              "The header line under the book title is not in a recognized Kindle format.",
            count: 25,
            entries: Array.from({ length: 20 }, (_, index) => index + 3),
          },
        ],
      },
    }),
  );
  await page.goto("/app/import", { waitUntil: "networkidle" });
  await page.locator("input[type=file]").setInputFiles(CLIPPINGS);

  const panel = page.locator(".import-panel");
  const warning = panel.locator(".import-diagnostics");
  await expect(warning).toContainText(
    "25 entries could not be read and were not imported.",
  );
  await expect(warning).toContainText("(Entries 3, 4, 5");
  await expect(warning).toContainText("22 and 5 more)");
  await expect(
    warning.getByRole("link", { name: /tell us your reader's language/ }),
  ).toHaveAttribute("href", "https://github.com/Krusty93/relego/issues");
  await expect(panel.locator(".dl")).toContainText("Could not be read");
  await expect(panel.locator(".dl")).toContainText("Notes added to highlights");
  await expect(panel.locator(".dl")).toContainText(
    "Notes from earlier imports moved to their highlights",
  );
  await expect(page.locator(".toast")).toContainText(
    "Added 2 highlights. 25 entries could not be read.",
  );
});

test("a fully read file shows no warning", async ({ page }) => {
  await page.goto("/app/import", { waitUntil: "networkidle" });
  await page.locator("input[type=file]").setInputFiles(CLIPPINGS);

  const panel = page.locator(".import-panel");
  await expect(panel.locator(".dl")).toBeVisible();
  await expect(panel.locator(".import-diagnostics")).toHaveCount(0);
  await expect(panel.locator(".dl")).not.toContainText("Could not be read");
});

// Cloud sync is the other way in, so the manual route has to name it rather than leave the
// reader to find it.
test("import points at cloud sync as the way to stop doing this by hand", async ({
  page,
}) => {
  await page.goto("/app/import", { waitUntil: "networkidle" });

  const link = page.getByRole("link", { name: "Connect your Kindle Notebook" });
  await expect(link).toHaveAttribute("href", "/app/kindle-sync");

  await link.click();
  await expect(page).toHaveURL(/\/app\/kindle-sync$/);
});

// Import is reachable from both list views, not just the library.
for (const [name, path] of [
  ["library", "/app"],
  ["highlights", "/app/highlights"],
  ["a book's highlights", "/app/books/1"],
] as const) {
  test(`${name} offers a route to import`, async ({ page }) => {
    await page.goto(path, { waitUntil: "networkidle" });

    await page
      .locator(".view-head")
      .getByRole("button", { name: "Import highlights" })
      .click();
    await expect(page).toHaveURL(/\/import$/);
  });
}
