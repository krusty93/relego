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

Add file readers to the server, not `Relego.Core`, which contains only REST contracts ([ADR-011](docs/adr/011-core-architecture.md)).

1. Implement `IHighlightSource` in `src/Relego.Server/Sources/`. Give it a stable `SourceDescriptor` and use `CanRead` to recognize the contents, not the filename or source ID.
2. Return a `ParseResult` from `ReadAsync`. Use `HighlightAggregator` to group clippings, attach notes and remove duplicates. Preserve positions and dates when available, and leave note markers intact ([ADR-009](docs/adr/009-reading-annotations-vocabulary-and-derived-context.md)).
3. Register the reader in `src/Relego.Server/Program.cs`. The first match wins, so register specific formats before the Kindle text reader.
4. For automatic device detection only, implement `ISourceLocator` in `src/Relego.Cli/Sources/` and register it in `src/Relego.Cli/Program.cs`.
5. Add focused tests in `src/Relego.Tests/Sources/` and a small fixture in `src/Relego.Tests/Fixtures/`.

## Code of Conduct

This project follows the [Contributor Covenant Code of Conduct](CODE_OF_CONDUCT.md). By participating, you agree to its terms.
