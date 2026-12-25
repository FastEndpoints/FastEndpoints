---
type: Generated
title: Generated Code
description: Roslyn generators, MSBuild targets, and build outputs agents must not hand-edit.
tags: [layout]
---

# Generated Code

## Roslyn generators (`Src/Generator`)
The package ships under `analyzers/dotnet/cs`, with `DevelopmentDependency=false`. Consume it as an analyzer (see the project-reference example below).

| Generator | Purpose |
| --- | --- |
| `DiscoveredTypesGenerator` | Emits discovered endpoint/handler/validator/etc. type lists (`DiscoveredTypes`) for AOT-friendly `AddFastEndpoints` |
| `AccessControlGenerator` | Permission constants/groups from `AccessControl(...)` calls (bare, `this.` or `base.`; calls binding to a method not declared on `FastEndpoints.Endpoint<TRequest, TResponse>` are skipped, unresolved ones kept); category args resolve as string literals or compile-time string constants (`const`, `nameof`, etc.) via semantic model. Permission codes come only from `Src/Generator/AclHash.cs`, which the library compiles by link (`BaseEndpoint.GetAclHash` delegates to it), so compile-time `Allow.*` codes match runtime `AccessControl(...)` hashes. Keep it self-contained (BCL only, netstandard2.0-compatible) and never change its output, since users persist codes. Endpoint permissions and hand-written partial properties both go through `AclHash.Compute`, so a partial property's code equals the `AccessControl(...)` code for the same name; distinct permission names colliding on a 3-char hash fail compilation with `FEAC001`. Hand-written `Allow` lookups cover every public `const`/`static` `System.String` field and partial string property in any partial part, minus `[HideFromDocs]` (the pre-v8.2 reflection contract, narrowed to strings): select per declarator and check the type and `static` semantically, since parts may omit `static` and spell the type `String` |
| `ReflectionGenerator` | Reflection cache support for reduced runtime reflection |
| `ServiceRegistrationGenerator` | DI registration from attributes. Registrations are sorted by lifetime, service type, then implementation type, so which duplicate registration wins in DI (the last one) never depends on source file order |
| `GenericProcessorTypesGenerator` | Generic pre/post processor type materialization |

The discovery whitelist is owned by `DiscoveredTypesGenerator`; check it when adding a discoverable contract. Its entries are exact metadata names, so list each generic arity (``FastEndpoints.ICommandHandler`1``).

Type identity checks (interfaces, attributes, the `Endpoint<,>` base, the generated `Allow` class) go through `Extensions.MetadataFullName()`: namespace-qualified (unescaped, so it also works as a `GetTypeByMetadataName()` key), arity-aware and `+`-separated for nested types, mirroring the runtime's exact `Type` checks. These checks run in per-edit transforms for every candidate type, so compare via `HasMetadataName()` (used by `ImplementsInterface()`, `HasAttribute()`, `AttributeData.Matches()`, `GetEndpointBase()`), or another simple-name prefilter such as `DiscoveredTypesGenerator`'s whitelist names, so the string is only built for symbols whose stored `Name` can match. Don't match by simple name, `ContainingNamespace` (a nested lookalike such as `{root}.Auth.Outer.Allow` shares it) or display-string prefix, which picks up lookalikes (`IEndpointFactory` for `IEndpoint`, a user's `MyApp.DontRegisterAttribute`) that reflection discovery ignores.

Type-discovering generators share `Extensions.IsCandidateTypeDeclaration()` (class or record with a base list, not nested in an open generic) and `IsRegistrable()` (mirrors `AssemblyScanner.IsTypeMatch`: not abstract, no `[DontRegister]`); change the rule there. Transforms call `IsRegistrable()` after the interface/base-type match, because it binds attributes and the match rejects most candidates. They skip open generic classes and non-generic classes nested inside an open generic (`IsNestedInGenericType()`): nested types inside open generics are generic at runtime (`Type.IsGenericType`), `AssemblyScanner` drops them, and emitting `Outer<T>.Inner` does not compile. `ReflectionGenerator` additionally requires class declarations (endpoints are classes). `GenericProcessorTypesGenerator` still matches open-generic processors while skipping open-generic endpoints; `AccessControlGenerator` inspects `AccessControl(...)` calls directly.

Incremental pipeline rules (all generators):
- No generator instance state. The root namespace comes from `RootNamespaceProvider()` (or a `CompilationProvider.Select`) combined into the output step, never from a field set in a transform.
- Transform results must be value-equal and hold no `ISymbol`/`SyntaxNode`: use records of strings, with `EquatableArray<T>` for collections. Store raw inputs and derive pure values (ACL hashes, sanitized identifiers) in the output step, which runs less often than the transforms. A partial comparer (span length, display name only) leaves stale output in the IDE; command-line builds won't show it, so cover it with a reused-driver test.
- Emit type names via `ToFullName()` (`global::`-qualified) and property names via `EscapeKeyword()`, because generated files live in `namespace {AssemblyName}` and user namespaces/types can shadow unqualified names. Emit user-supplied strings (permission codes, service keys) via `ToCSharpLiteral()`, never hand-quoted, since a quote or backslash breaks the build.
- Files that reference user types start with `Extensions.DisableObsoleteWarnings` (CS0612 for bare `[Obsolete]`, CS0618 for `[Obsolete("...")]`); users can't suppress either in generated code. Cover new renderers with `GeneratorTestHarness.AssertNoObsoleteWarningsInGeneratedCode`.
- Endpoint DTO types come from `GetEndpointBase()` (`FastEndpoints.Endpoint<TRequest, TResponse>`), not the immediate base type; `EndpointWithoutRequest*` resolves to `EmptyRequest`.

### Reflection and generic processors

- `ReflectionGenerator` uses the assembly name for registration. Emit `ReflectionData.g.cs` whenever `FastEndpoints.ReflectionCache` is available, even without non-generic classes. Messaging-only builds without that contract skip registration.
- `TypeCollector.CollectEndpoint` walks each request DTO graph separately, then the endpoint for property injection. It stops at `Endpoint<TRequest, TResponse>`. Public settable properties there and on its bases need `[DontInject]` (see `library_endpoint_base_declares_no_injectable_properties`). `Generate` merges by type name, first wins. Keep DTO models independent of which endpoint reached them.
- Select the most-derived property per name with `GetProperty(nameof(...), typeof(T))`. Name-only lookup can throw `AmbiguousMatchException` for a hidden property of another type. Known divergence at the request root is that runtime `BindableProps()` returns both and `RequestBinder` fails on the duplicate key. Follow `OverriddenProperty` for inherited attributes. Only `JsonIgnoreCondition.Always` excludes a property.
- Share file-level `pN` / `tN` aliases between lookup and setter casts. Strip top-level nullable annotations for `typeof`, preserve nested ones to avoid CS8619. Emit top-level `dynamic` as `object` and skip collecting it as a DTO (CS1962). Nested `dynamic` is legal.
- Choose the shortest public constructor and omit optional and `params` arguments. Skip `ObjectFactory` for abstract, partial, zero-property and endpoint injection types, or if no public constructor exists.
- `GenericProcessorTypesGenerator` closes post-processors with each endpoint's own request/response pair. Check `class`, `struct`, `unmanaged`, `new()` and fully qualified type constraints before emitting. Substitute DTOs into `{ordinal}` templates for constraints like `IResult<TRequest>` to avoid CS0311. For `new()`, a parameterless public constructor must leave no required members. Share `Extensions.UnsetRequiredMembers()` with the reflection initializer to honor `[SetsRequiredMembers]`.
- Keep only the endpoint metadata name in the transform. Resolve DTOs from the compilation in `Generate` only when processors exist. Test DTO-only edits with a reused driver because the endpoint transform stays unchanged. Always emit `GenericProcessorTypes.All`, even empty. `TestHarness/NativeAotChecker/Program.cs` passes it unconditionally.
- Keep generated usings above the namespace to avoid shadowing by `{root}.System`. Qualify framework names with `global::` outside the ACL generator. Check `Tests/UnitTests/FastEndpoints/*GeneratorTests.cs`, plus `ReflectionParityEndpoint` and `RecordEventHandlerEndpoint` in NativeAotChecker.

## MSBuild / CLI generation
- **`FastEndpoints.Generator.targets`:** when `GenerateSerializerContexts=true` (optional `SerializerContextOutputPath`, default `Generated/FastEndpoints`, and `GeneratorCliVersion`), runs Generator.Cli to emit STJ serializer contexts.
- **CLI type index:** `SourceFileWalker` records class, struct, record, and enum declarations so generic type arguments (including enum dictionary keys) emit fully qualified `typeof(...)` in `[JsonSerializable]`. The same single parse pass records endpoint classes (`EndpointDeclaration`, file then document order); do not re-walk syntax trees for discovery. Cache schema `v4` invalidates older `.fastendpoints-generator-cache` files; bump it whenever resolution results change for unchanged inputs. The cache also stores the root namespace, so an assembly name change regenerates. Zero serializable types still writes both files (comment-only context, no-op `AddSerializerContextsFrom*()`): STJ rejects a context without `[JsonSerializable]`, and output from an earlier run must not survive.
- **CLI external fallback:** unresolved capitalized names lazily load referenced-project sources, then NuGet metadata (prefetched in parallel on the first fallback). `AnalysisContext.ResolveType` owns lookup, fallback order, loader laziness, and prefetch; `NuGetPackagesInspected` must mean "loader consulted", not "prefetch started" (prefetch warnings surface only when consulted, and `Main` flushes diagnostics in `finally`). Because `*Inspected` flags force later cache checks to hash those inputs, `IsExternalFallbackCandidate` excludes `GeneratorConfig.WellKnownExternalTypes` (unqualified names only, so only add unambiguous BCL/framework names; qualified/alias-expanded names still fall back) and skipped names (`GeneratorConfig.IsSkippedNamespace` / `IsSkippedTypeName` own the `SkipNamespaces` / `SkipTypes` policy for both emission and fallback). `BuiltInCollectionTypes` blocks generic roots only, since non-generic `Queue` may be a user DTO. Generic lookups use ``Name`arity`` in every index (strip existing arity from NuGet display names before re-appending). `Program.Cache.cs` (`IsUpToDate`, `CreateCacheState`) reads lazy input hashes only when the matching `*Inspected` flag is true (or a skipped scan runs), and writes the cache after both generated files.
- **CLI namespace contract:** the targets pass `--assembly-name $(AssemblyName)` (standalone fallback: project file name). The CLI namespace and `AddSerializerContextsFrom*` suffix must use the same rules as the Roslyn generators. Those rules live only in `Src/Generator/NamespaceExtensions.cs`, which the CLI compiles by link (`ToValidNameSpace()` keeps dots and prefixes `_` to empty, digit-leading or keyword segments; `ToMethodSuffix()` strips all non-alphanumerics for the public `AddFrom*`, `RegisterServicesFrom*` and `AddSerializerContextsFrom*` names, so changing it renames user-facing APIs). Keep that file self-contained (BCL plus `Microsoft.CodeAnalysis.CSharp`, netstandard2.0-compatible), and don't re-add naming helpers to the CLI. `<RootNamespace>` is ignored on both sides. Divergence makes one `using` insufficient and breaks AOT setup for dotted names.
- **In-repo CLI builds.** `BuildFastEndpointsGeneratorCli` builds only a missing CLI DLL. After CLI edits run `dotnet build Src/Generator.Cli/FastEndpoints.Generator.Cli.csproj -c <Configuration>` before rebuilding a harness alone. Match the harness configuration.
- **Packaged CLI.** Pin the local tool to the generator package folder version (shared Library version). An empty `GeneratorCliVersion` retries install with `--prerelease` on every build. Update runs only on install failure. Keep `--allow-downgrade` for pinned updates so older manifests containing a newer prerelease work. Write `fastendpoints-tool.version` only on install or update success. A false success blocks retries even after `dotnet clean`.
- **OpenAPI export.** `Src/OpenApi/FastEndpoints.OpenApi.targets` runs `ExportOpenApiArtifactsBeforeAotPublish` for `ExportOpenApiDocs` / `ExportHttpFiles`, combining both flags in one JIT run. The app reads them via `ExportOpenApiArtifactsAndExitAsync` or the legacy aliases. A nonzero export exit produces a warning, so verify the requested JSON and HTTP files in publish output.
- NativeAotChecker includes generated contexts from `obj/$(Configuration)/$(TargetFramework)/SerializerCtx` even on clean builds. Keep old `Generated/` sources excluded. For checker binary isolation see [testing.md](testing.md#commands).

## Do not hand-edit
- Compiler-generated outputs under consumer `Generated/` folders
- NativeAotChecker `Generated/`, `wwwroot/openapi/`, publish `aot/` (gitignored)
- Packaged analyzer binary contents

Prefer changing **generator sources** under `Src/Generator/*.cs` or **targets**, then rebuild.

## Consuming in-repo
Harness example:
```xml
<ProjectReference Include="..\..\Src\Generator\FastEndpoints.Generator.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false"/>
```
And `AddFastEndpoints(DiscoveredTypes.All)` in `Program.cs`.

## Sources
- `Src/Generator/DiscoveredTypesGenerator.cs`
- `Src/Generator.Cli/`
- `Src/Generator/FastEndpoints.Generator.targets`
- `TestHarness/Web/Web.csproj`
- `TestHarness/NativeAotChecker/NativeAotChecker.csproj`
