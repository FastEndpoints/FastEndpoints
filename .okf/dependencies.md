---
type: Reference
title: Dependencies
description: Runtimes, central package management, and key libraries with compatibility notes.
tags: [deps]
---

# Dependencies

## Runtime
- **TFMs (libraries):** net10.0; net11.0 (default from `Src/Directory.Build.props`, including OpenApi, OpenApi.Kiota and Agents)
- **Overrides:** Generator → netstandard2.0; Generator.Cli → net10.0 with major runtime roll-forward; Attributes → netstandard2.0 + net10/11; AspVersioning and its unit tests → net10.0 only. The netstandard targets support analyzer hosts, not older application runtimes.
- **SDK:** stable .NET 11 pinned in `global.json` with latest-patch roll-forward and prereleases disabled. Install the .NET 10 SDK alongside it for the dual-runtime test matrix.
- **Tests / integration and AOT harnesses:** net10.0; net11.0 (including `TestHarness/Sandbox/Contracts`). Benchmarks and standalone Sandbox app/test projects remain net10.0.

## Packages
- **Central versions:** root `Directory.Packages.props` (`ManagePackageVersionsCentrally`)
- **Do not** duplicate `PackageVersion` in leaf projects; use `PackageReference` Include only
- NuGet audit mode: `direct`

## Constraints
- `Microsoft.CodeAnalysis.CSharp` is pinned to **[5.0.0]**; minimum analyzer host is .NET 10 SDK / Visual Studio 2026 18.0. Kiota builder is pinned to **[1.29.2]** on net10 for OpenAPI 2.x compatibility; net11 uses the OpenAPI 3.x-compatible line. Bumping either needs explicit compatibility validation (comments and versions in `Directory.Packages.props`).
- Preserve TFM-conditional versions in `Directory.Packages.props`: OpenAPI 10 uses Microsoft.OpenApi 2.x; OpenAPI 11 uses 3.x. Netstandard analyzer targets keep the .NET 10 Microsoft.Extensions baseline.
- AspVersioning remains net10-only ([migration gate](#aspversioning-net11-migration)); built-in FastEndpoints route versioning works on both TFMs.
- MCP SDK 2.x uses stateless HTTP transport by default; existing list/call handler wiring remains. Caller context and tool visibility must be resolved per request, not per session (`Src/Agents/Mcp/Extensions.cs`).
- Scalar UI upgrades are not blocked by the package-DTO serializer tests (`TestHarness/NativeAotChecker/Endpoints/SerializerCtxGen/PackageDtoEndpoints.cs` uses FluentValidation `ValidationFailure`, not Scalar DTOs). Those tests do not prove Native AOT support for Scalar DTOs as endpoint contracts.
- OpenAPI media/response compatibility adapters: [openapi.md](openapi.md#tags-security-and-framework-compatibility).
- Strong-name key required for pack/sign; InternalsVisibleTo entries must use the public key.

## Kiota 1.29.2 CVE warnings

Both advisories were checked 2026-12-25. Assess each warning independently. Do not suppress the plugin manifest warning based on the Java/PHP fix or disable auditing.

- `CVE-2026-105796` (Java/PHP doc comments). The [1.29.2 release notes](https://github.com/microsoft/kiota/releases/tag/v1.29.2) confirm a backport. The [GitHub advisory](https://github.com/advisories/GHSA-rm89-rhwj-9j92) still includes 1.29.2. Recheck [open correction #10705](https://github.com/github/advisory-database/pull/10705) before changing the net10 pin.
- [`CVE-2026-105795`](https://github.com/advisories/GHSA-6gw6-rv2g-25mg) still affects 1.29.2. Use trusted descriptions and validate `oauth_card_path` references in generated API plugin manifests before deployment. The [1.35.0 fix](https://www.nuget.org/packages/Microsoft.OpenApi.Kiota.Builder/1.35.0#dependencies-body-tab) requires Microsoft.OpenApi 3.x, incompatible with the net10 stack.

## AspVersioning net11 migration

Keep the integration and its tests net10-only until a compatible package ships. When checked 2026-12-25, [Asp.Versioning.OpenApi 10.2.3](https://www.nuget.org/packages/Asp.Versioning.OpenApi) still required Microsoft.OpenApi `>= 2.7.5 && < 3.0.0`. [ASP.NET Core OpenAPI 11.0.0](https://www.nuget.org/packages/Microsoft.AspNetCore.OpenApi/11.0.0) requires `>= 3.11.0 && < 4.0.0`. [Issue #1239](https://github.com/dotnet/aspnet-api-versioning/issues/1239) remains open and [PR #1197](https://github.com/dotnet/aspnet-api-versioning/pull/1197) is a draft. Do not force a version or suppress restore warnings to bypass the conflict.

When restoring dual targeting in `Src/AspVersioning/FastEndpoints.AspVersioning.csproj` and `Tests/UnitTests/FastEndpoints.AspVersioning/Unit.AspVersioning.csproj`:
- Check released dependency ranges and API changes for compatible Http, Mvc.ApiExplorer, and OpenApi combinations on both TFMs; central conditional versions may still be needed.
- Run `Unit.AspVersioning.csproj` on net10/net11 and verify actual per-version document generation as well as routing. Built-in route-versioning snapshots alone are insufficient. Validate the published versioned OpenAPI path if claiming AOT support, and inspect locally packed target assets/dependencies without publishing.
- After verification, remove resolved net10-only guidance here and in [code-map.md](code-map.md#layout), plus the admonition under "Asp.Versioning.Http Package Support" in `../FE-Docs/src/content/docs/14-api-versioning.md` (FE-Docs `dev` branch). General test and release-documentation workflows remain in [testing.md](testing.md) and [workflows.md](workflows.md).

## Sources
- `global.json`
- `Directory.Packages.props`
- `Src/Directory.Build.props`
- `Src/Library/FastEndpoints.csproj`
- `Src/**/*.csproj`
