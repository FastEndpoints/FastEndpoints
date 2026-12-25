---
type: Architecture
title: Architecture
description: REPR endpoint pipeline, package graph, messaging, auth, and discovery invariants.
tags: [architecture]
---

# Architecture

## Style
- **Library monorepo** of ASP.NET Core packages (not a multi-service deployable).
- **REPR** endpoints declare routes through either `Configure()` or HTTP attributes. Implement exactly one handler, `HandleAsync` or `ExecuteAsync`.
- Vertical-slice friendly: features group Request/Endpoint/Validator/Mapper; no MVC controllers required.
- Dual registration modes: **reflection scan** (dev default) vs **source-generated type lists** (AOT / trimmed).

## Components

Project references (arrows point to dependencies):

```text
Library → Attributes, JobQueues, Messaging
JobQueues → Messaging → Core, Messaging.Core
CommandRules → JobQueues, Messaging, Messaging.Core
Security / OpenApi / OData / AspVersioning / Swagger (legacy) / Agents.* → Library
Messaging.Remote → Messaging.Remote.Core → Messaging.Core
Messaging.Remote.Reflection → Messaging.Remote
Messaging.Remote.Testing → Messaging.Core
Testing.OpenApi → Testing
Generator → Attributes
```

`HealthChecks`, `OpenApi.Kiota`, `Testing`, `ClientGen*` and `Generator.Cli` have no project reference to Library. `Generator` is consumed as an analyzer; `Generator.Cli` runs through MSBuild targets.

`Testing.OpenApi` validates published JSON on explicitly opted-in WAF clients only. Keep the handler and Corvus runtime evaluator in that test package, independent of both OpenAPI generators, server registration and native hosts.

Package locations and version lines: [code-map.md](code-map.md).

### Request execution

1. `FeRequestHandler` checks for a started response, rate limits and required content type before `EndpointBootstrap` creates the endpoint.
2. `Endpoint.ExecAsync` checks for required financial idempotency and x402 middleware **before** its `try`. Missing middleware throws without running post-processors.
3. Inside the `try`, check feature flags, bind, validate and run pre-processors. A started response stops execution here. After `OnBeforeHandle*`, only `SkipHandlerIfResponseStarted` enables that check again.
4. Run `HandleAsync` or `ExecuteAsync`, send the automatic response unless disabled or already started, then run `OnAfterHandle*`. Post-processors run in `finally`, including on returns and errors inside the `try`.

### Registration and mapping

In `Src/Library/Main/`, keep `AddFastEndpoints`, `UseFastEndpoints` and `MapFastEndpoints` on `MainExtensions`, alongside internal `BuildRoute` for OpenApi and Agents. `EndpointRouteMapper` coordinates mapping. `EndpointSecurityPolicies` builds authorization policies, `EndpointProducesMetadata` supplies API Explorer defaults and `EndpointWarmup` precompiles binders and validators.

**Discovery ownership:** `AddFastEndpoints` resolves the type list once (`EndpointData.DiscoverTypes` for reflection, or source-generated `DiscoveredTypes`), and `AddFastEndpointsCore` builds both catalogs from it. `EndpointData` builds the HTTP endpoint definition catalog only (`Found`). `MessagingDiscovery` builds the command registry and event catalog for both full and standalone registration; one instance per provider owns both, registered through the shared `AddMessagingServices` helper. `AddFastEndpoints` registers it last-wins and `AddMessaging`/`AddJobQueues` use `TryAdd`, so when both run (any order) commands and events come from FE's type list only. `Factory.AddServicesForUnitTesting` registers an empty `MessagingDiscovery` the same way, so an `AddFastEndpoints` call in the `AddTestServices` callback wins, but `AddMessaging` there does not. Event ownership/configuration contracts: [messaging.md](messaging.md#in-process-event-ownership-and-inheritance). Skip `AddMessaging` when `AddFastEndpoints` already ran; do not invent a second registration owner.

## Dependency rules
- Preserve the dependency direction above; do not introduce reverse dependencies such as Core → Library.
- Library friend internals for independently versioned Agents addons are a binary contract: [agents.md](agents.md).
- OpenAPI validation has separate discovery, orchestration, application, child-scope and mutation owners: [openapi.md](openapi.md#generation-and-ownership).

## Communication
- **HTTP:** endpoints mapped into ASP.NET routing; config via `UseFastEndpoints(c => …)` (`Config` / `Cfg`).
- **In-process messaging:** command/event/stream handlers discovered by `MessagingDiscovery` (from `AddMessaging` or as a side path of `AddFastEndpoints`), or DI/test helpers.
- **Remote:** gRPC handler server (`AddHandlerServer`) and client connections default to MessagePack. Wire-format selection and client/server compatibility: [messaging.md](messaging.md#remote-rpc-and-reflection).
- **Remote events:** ordinary server-streaming delivery and opt-in durable inbox ACK delivery. Protocol/storage contracts, worker ownership, deadlines, retention and isolation: [remote-events.md](remote-events.md).
- **Remote reflection:** the opt-in `Messaging.Remote.Reflection` satellite owns protobuf and gRPC server reflection, keeping those dependencies out of `Messaging.Remote`.
- **Jobs:** consumer-owned `IJobStorageProvider` / `IJobStorageRecord` persistence, not a framework-owned app DB. AOT construction and business-key dedupe contracts: [messaging.md](messaging.md#commands-and-jobs).
- **HTTP idempotency:** fingerprint mode is an output-cache policy (`AddIdempotency` + `Idempotency()`). Financial mode is a separate reservation pipeline (`AddFinancialIdempotency` + `UseFinancialIdempotency` + `FinancialIdempotency()`). Do not combine both on one endpoint. Not shared with job-queue `IdempotencyKeyFor`. Settlement and identity traps: [financial-idempotency.md](financial-idempotency.md).

## Security / auth
- Auth is ASP.NET Core middleware + optional `FastEndpoints.Security` (`Src/Security`): JWT bearer, cookies, refresh, revocation.
- Endpoint `Configure()`: `AllowAnonymous()`, roles/permissions/policies; `AccessControl(...)` can emit constants via Generator. Global options: `Config.Security`.
- `FeatureFlag<T>()` checks `IFeatureFlag.IsEnabledAsync` before binding. A disabled flag short-circuits with 404 unless the response already started.
- MCP and A2A invoke `ExecAsync` directly. Endpoint HTTP roles, permissions and `AllowAnonymous()` do not govern agent access. Authorize transport routes separately and use `ToolVisibilityFilter` / `SkillVisibilityFilter` for listing and invocation. Both default to authenticated callers.
- Remote messaging is trusted-network RPC unless the consumer adds auth.

## Invariants
1. Endpoint types implement `IEndpoint`; public base is `Endpoint<TRequest[, TResponse]>`.
2. AOT: do **not** rely on reflection discovery; use `AddFastEndpoints(DiscoveredTypes.All)` (+ generator), adding `GenericProcessorTypes.All` when open-generic pre/post processors are used (see `TestHarness/NativeAotChecker/Program.cs`).
3. Mappers/validators discovered types are typically treated as singletons for performance; no per-request state in mappers.

## Sources
- `Src/Library/Main/MainExtensions.cs`
- `Src/Library/Main/EndpointRouteMapper.cs`
- `Src/Library/Endpoint/Endpoint.cs`
- `Src/**/*.csproj`
- `Src/Agents/`
