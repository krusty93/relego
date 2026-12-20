# Contributing to Relego

Thank you for your interest in contributing. Relego uses an issue-first workflow: work starts from a GitHub issue or a tracked spec package, and lands in a pull request that references it.

If you are changing user-facing behavior, review [README.md](README.md) and [docs/DX.md](docs/DX.md) first so the implementation, wording, and examples stay aligned.

## Development setup

Open the repository in the dev container, or [install mise](https://mise.jdx.dev/getting-started.html) locally. From the repository root, review `mise.toml`, then run:

```sh
mise trust
mise install
```

The dev container runs these steps automatically. Locally, [activate mise in your shell](https://mise.jdx.dev/cli/activate.html) to run tools directly, or prefix commands with `mise exec --` as shown below. Install [Docker](https://docs.docker.com/get-docker/) separately if you need Compose or image builds.

Install workspace dependencies once from the repository root before building the solution (which includes the web UI) or working on the browser extension or landing page:

```sh
mise exec -- pnpm install --frozen-lockfile
mise exec -- dotnet build src/Relego.slnx
mise exec -- dotnet test src/Relego.Tests/Relego.Tests.csproj
mise exec -- pnpm run lint
mise exec -- pnpm run format:check
```

Use `mise exec -- pnpm run lint:fix` and `mise exec -- pnpm run format` to apply fixes. Run component-specific scripts from the relevant directory under `src/`. Docs-only changes usually need only a proofread and link check.

## Issues and pull requests

Use the repository templates when opening a new issue:

- [Bug report](https://github.com/Krusty93/relego/issues/new?template=bug_report.md) issues default to the `bug` label.
- [Feature request](https://github.com/Krusty93/relego/issues/new?template=feature_request.md) issues default to `enhancement`.
- [Documentation](https://github.com/Krusty93/relego/issues/new?template=documentation.md) issues default to the `documentation` label.

For a first contribution, look for `documentation` or `good first issue`. Add new issues to the GitHub Project board and comment on the issue before starting. Branch from `main`, keep the change focused, and use the pull request template. Link the issue with `Closes #N` for ordinary changes or `Relates to #N` for spec tasks. Update tests and living docs when behavior changes.

### Spec Kit workflow for tracked features

Use [GitHub Spec Kit](https://github.com/github/spec-kit) for tracked features, not routine fixes, docs, or chores.

1. Review at each checkpoint and capture user or maintainer decisions instead of letting the tool guess scope or behavior.
2. After `spec.md` is ready, create exactly one GitHub issue for the spec and add it to the kanban. Feature issues carry the `enhancement` label, and the issue links the spec on `main`:

   ```sh
   gh issue create --title "<feature name>" --label enhancement --body "Spec: https://github.com/Krusty93/relego/blob/main/specs/00X-name/spec.md"
   gh project item-add 2 --owner Krusty93 --url <issue-url>
   ```

3. Merge the spec package to `main` before implementation starts.
4. Implement one task per PR. `/speckit-implement` runs as designed; deliver the stack in the dependency and execution order from `tasks.md`.
5. When a task is completed on a branch, mark it `[X]` in `tasks.md` on that same branch before pushing.

The spec package is the single source of truth for the feature; issues and PRs link to it and never restate requirements. Do not add ad-hoc files under `specs/` or run spec-kit for work that is not tied to a tracked feature. Ask the user whether to record an ADR whenever a significant decision is made during spec generation.

For stacked delivery, install the [GitHub CLI](https://cli.github.com/) and [`gh-stack`](https://github.com/github/gh-stack) extension if you aren't using the dev container:

```sh
gh stack init task/TXXX-short-description   # first task
gh stack add task/TXXX-short-description    # each following task
gh stack submit                             # open the chained PRs
gh stack sync                               # after merges
```

Parallel `[P]` tasks may run concurrently with parallel agents or separate git worktrees.

## Adding a new highlight source

Relego's import side is intentionally open for new highlight sources. The architecture is documented in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and the Kobo decision record in [docs/adr/008-kobo-reader-sqlite-source.md](docs/adr/008-kobo-reader-sqlite-source.md). In short: a source owns its own identity, detection, and reading logic, then feeds the same `ParseResult` model as every other source.

To add a source:

1. Implement `IHighlightSource` in `src/Relego.Core/Sources/`, next to `KindleClippingsSource` and `KoboReaderSource`, so both the CLI and the server's `POST /imports` get it.
2. Give it a stable `SourceDescriptor`, for example `new("kobo", "Kobo")`. The id is for reporting and logs only; do not branch on it.
3. Implement `Locate(string? userPath)` so the source owns its filename, directory, export, or device-detection rules and returns all probed locations in `SourceProbe`.
4. Implement `ReadAsync(...)` so it returns the shared `ParseResult` shape. For row-oriented sources, normalize raw records to `RawClipping` and run them through `HighlightAggregator.Aggregate(...)` so deduplication, note attachment, and grouping stay consistent.
5. Report everything the source knows, per annotation, in `ParsedHighlight`: the passage `Text` (`string.Empty` for a note with no passage), the reader's `Note` **exactly as written**, the source `Position` and `Location`, and `AddedOn` when the source dates the annotation. A source that reports no position keeps text-only identity, so indistinguishable records collapse into one annotation; reporting a position keeps two identical passages apart.
6. Register one line in `src/Relego.Cli/Program.cs`, for example `builder.Services.AddSingleton<IHighlightSource, KoboSource>();`. Registration order is processing order when several sources are detected.
7. Add focused tests under `src/Relego.Tests/Sources/`. Include a small fixture in `src/Relego.Tests/Fixtures/` for test stability; add a docs-facing example under `docs/examples/` when it helps contributors or users understand the format.

Never interpret the reader's markers in a source. `.h1`–`.h3`, `.c1`–`.cN`, `.tag` words and the retired `[my note] ` prefix belong to `Relego.Core.Parsing.AnnotationMarkerParser`, and the server applies it to the raw note once, on the way in. A source that stripped or translated markers would give the web UI, the CLI and recaps three different meanings for the same note, and the marker grammar is the reader's existing Readwise vocabulary rather than something a source may reinterpret. Reporting the note and the position is all a source has to do; chapters, tags and stitched passages follow from them (see [ADR-009](docs/adr/009-reading-annotations-vocabulary-and-derived-context.md)).

Do not edit `HighlightSourceResolver`, `ClippingsImportWorkflow`, `ImportCommand`, or a central enum to add source-specific handling. There is no central enum by design: the resolver iterates the DI-registered sources and the workflow imports every resolved source with per-source failure isolation. Keeping that Open/Closed guarantee is part of the contributor contract.

## Code of Conduct

This project follows the [Contributor Covenant Code of Conduct](CODE_OF_CONDUCT.md). By participating, you agree to its terms.
