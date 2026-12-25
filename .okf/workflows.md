---
type: Playbook
title: Workflows
description: Build, test, pack, publish, changelog, and FE-Docs commands for the FastEndpoints monorepo.
tags: [build]
---

# Workflows

## Setup
- SDK and runtime requirements: [dependencies.md](dependencies.md#runtime).

## Build and run
Run from the repository root and name the solution explicitly because there are two.

```bash
# Primary solution
dotnet build FastEndpoints.slnx -c Release

# AOT solution
dotnet build NativeAot.slnx -c Release

# Sample harness (dev)
dotnet run --project TestHarness/Web/Web.csproj --framework net10.0

# Optional destructive cleanup, from the repository root:
# recursively deletes all bin/obj directories beneath the current directory
./clean.sh
```

## Test
Commands, MTP runner, CI filter, and the Kiota skip: [testing.md](testing.md).

## Pack and publish
NuGet release automation and trusted publishing are defined in [publish-to-nuget.yml](../.github/workflows/publish-to-nuget.yml) (tags `v*`).

```bash
dotnet pack FastEndpoints.slnx -c Release
```

Publishing uses secretless OIDC for a short-lived NuGet key. The nuget.org username is `djnitehawk`, not GitHub `dj-nitehawk`; no long-lived API key secret is needed. Push with `--skip-duplicate` because unchanged independently versioned packages may already be published.

GitHub tests both TFMs with Native AOT disabled. Azure requests net11 for every `Tests/**/*.csproj`, including the AOT suite and both legacy Swagger projects omitted from the primary solution. This glob also selects net10-only `Unit.AspVersioning`, and the default Web harness lacks the NSwag registration required by `Int.Swagger`. Check actual results before assuming coverage. Both pipelines skip Kiota integration. See [testing.md](testing.md) for manual runs.

Changed Agents addons must receive a new independent version in their `.csproj` before release; `--skip-duplicate` skips updated assemblies packaged under an already-published version.

Trusted publishing policy on nuget.org must match: owner `FastEndpoints`, repo `FastEndpoints`, workflow file `publish-to-nuget.yml` (filename only).

## Changelog
Rolling current-cycle release notes: `Src/Library/changelog.md`. Non-beta tags dump the **entire file** as the GitHub release body. Entries are purged at every release, so this is not a permanent history or Keep-a-Changelog file. No version headers. During ordinary changes, preserve the sponsorship banner and unrelated entries; do not purge entries unless explicitly asked as part of release work.

FE-Docs-only edits need no entry. Update an existing `<details>` for the same change or prepend one under the matching heading using the file's template. Keep the existing headings.

Write short, conversational summaries in the maintainer's voice. Address users directly, explain who benefits and what changes, and include migration steps for breaking changes. Keep safety and compatibility warnings. Include before/after examples where helpful. Follow this guidance even when the rolling entries change. Link to public docs for setup, storage contracts and edge cases.

## Codegen
- Roslyn generators, serializer contexts, and OpenAPI export: [generated-code.md](generated-code.md).

## Public documentation
User-facing docs are the sibling `../FE-Docs/` SvelteKit site (`src/content/docs/` numbered topics). Published: https://fast-endpoints.com. Preview: https://dev.fastendpoints-doc-site.pages.dev. Setup commands are defined by [`package.json`](../../FE-Docs/package.json) and [`README.md`](../../FE-Docs/README.md).

Use `dev` for docs development. The site publishes from `main`. Check the sibling repo's instructions before editing. The FastEndpoints solutions and publish workflow do not build the site.

```bash
# from ../FE-Docs/
npm install   # first time
npm run dev
npm run build
```

## Sources
- `.github/workflows/publish-to-nuget.yml`
- `Src/Library/changelog.md`
- `azure-pipeline.yml`
- `clean.sh`
