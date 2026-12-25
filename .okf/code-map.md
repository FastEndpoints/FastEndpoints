---
type: Reference
title: Code Map
description: Top-level layout and where endpoints, packages, tests, and generators live.
tags: [layout]
---

# Code Map

## Layout

| Path | Purpose |
| --- | --- |
| `Src/` | All shippable library packages |
| `Src/Library/` | Main `FastEndpoints` package (HTTP REPR runtime) |
| `Src/Core/` | `FastEndpoints.Core` (service resolver, `ServiceResolverClient` DI façade base, assembly scanner) |
| `Src/Attributes/` | Attributes + small contracts for generators/consumers |
| `Src/Messaging/` | Messaging.Core, Messaging, Messaging.Remote*, testing helpers |
| `Src/JobQueues/` | Job queues and consumer storage-provider contracts |
| `Src/CommandRules/` | Rule-based command dispatch package |
| `Src/Security/` | JWT/cookie/refresh/revocation |
| `Src/OData/`, `Src/HealthChecks/` | OData integration and health probes |
| `Src/OpenApi/`, `Src/OpenApi.Kiota/` | OpenAPI + Kiota client gen |
| `Src/AspVersioning/` | net10-only `Asp.Versioning.Http` and versioned OpenAPI integration |
| `Src/Swagger/`, `Src/ClientGen*` | Legacy NSwag-era packages (slnx “Legacy” folder) |
| `Src/Generator/`, `Src/Generator.Cli/` | Roslyn generators + CLI |
| `Src/Testing/` | `FastEndpoints.Testing` |
| `Src/Testing.OpenApi/` | Opt-in HTTP response contract validation for in-process fixtures |
| `Src/Agents/` | Mcp / A2A addons + Shared linked sources |
| `TestHarness/` | HTTP samples (`Web`, `OData`, `OpenApi.Kiota`), `Sandbox`, and AOT checkers (`NativeAotChecker`, messaging-only `MessagingAotChecker`) |
| `Tests/UnitTests/` | Unit tests (xunit v3) |
| `Tests/IntegrationTests/` | WAF/integration tests against harnesses |
| `Tests/NativeAotTests/` | AOT publish/check tests |
| `Benchmark/` | BenchmarkDotNet + load tests |
| `Directory.Packages.props` | Central NuGet versions |
| `Src/Directory.Build.props` | Shared version, TFMs, signing, package metadata |
| `FastEndpoints.slnx` | Primary solution: libraries, Agents addons, tests, harnesses, benchmarks; excludes the AOT checkers/tests (`NativeAot.slnx`) and the commented-out legacy Swagger test projects |
| `NativeAot.slnx` | HTTP and standalone messaging AOT checkers, their tests, library refs, and Sandbox contracts |
| `TestHarness/Sandbox/Sandbox.slnx` | Local sandbox for isolated experiments |
| `azure-pipeline.yml` | Tag-triggered Azure DevOps test pipeline |
| `.github/workflows/publish-to-nuget.yml` | Tag `v*` test → pack → OIDC NuGet login → push → GH release |
| `../FE-Docs/` (sibling) | Public docs site source; content under `src/content/docs/`; not in this solution |

## Packages and version lines
One root `.okf/` covers the whole repo (no per-package OKF). NuGet IDs normally follow `FastEndpoints.<Area>`; Library is `FastEndpoints`, and `Src/Agents/Mcp` / `Src/Agents/A2A` publish as `FastEndpoints.Mcp` / `FastEndpoints.A2A`.
- **Core line:** `Src/Directory.Build.props` `<Version>` (all standard Src packages unless overridden).
- **Agents line:** per-csproj `<Version>` under `Src/Agents/` (`Src/Agents/Directory.Build.props` documents independence). Binary contract with Library: [agents.md](agents.md).

## Modules (Library internals)

| Folder under `Src/Library/` | Concern |
| --- | --- |
| `Main/` | Startup, discovery, route mapping, and request dispatch; collaborator ownership: [architecture.md](architecture.md#components) |
| `Endpoint/` | Endpoint base, setup, send, validation, processors, mappers |
| `Binder/` | Request binding |
| `Config/` | Global `Config` options |
| `DTOs/` | Shared request/response DTOs (errors, SSE `StreamItem`, `EmptyRequest`/`EmptyResponse`) |
| `Extensions/` | Internal/public reflection, binding, and HTTP extensions |
| `Validation/` | FluentValidation wrappers |
| `Messaging/` | Command handlers living in Library surface |
| `Middleware/` | Antiforgery, HTTP `Idempotency/` (fingerprint) and `FinancialIdempotency/` (reservation) |
| `Auth/`, `X402/` | Auth hooks / payment protocol support |
| `Testing/` | Lightweight test helpers shipped with main package |

## Entry points
- **Test harness Web:** `TestHarness/Web/Program.cs`; full feature surface for integration tests.
- **Integration SUT fixture:** `Tests/IntegrationTests/FastEndpoints/Sut.cs` → `AppFixture<Web.Program>`.
- **Canonical endpoint layout:** `TestHarness/Web/[Features]/…` (e.g. `Admin/Login/Endpoint.cs`).

## Generated code
Generator inventory, consumption, and output editability: [generated-code.md](generated-code.md).

## Sources
- `FastEndpoints.slnx`
- `Src/Directory.Build.props`
- `Src/Agents/Directory.Build.props`
- `Src/Library/`
- `TestHarness/Web/Program.cs`
- `Tests/IntegrationTests/FastEndpoints/Sut.cs`
