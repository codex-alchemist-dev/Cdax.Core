# Cdax.Core

The CDAX core kernel for .NET 11: generic `Principal` and `Scope` types, the module manifest, and dependency ordering for modules.

- `src/Cdax.Core`: contracts and pure logic. No package dependencies.
- `src/Cdax.Core.Hosting`: the `Microsoft.Extensions` adapter (`AddCdaxModules`). Configuration keys are `Cdax:Modules:<id>:Enabled`. A host that renamed its keys passes `CdaxModuleOptions`.
- `tests/Cdax.Core.Tests`: unit tests with in-memory fakes only.
- `samples/Cdax.Core.Sample`: a small unrelated consumer that uses only the library surface (doc 85 P-06).

## Build and test

```sh
dotnet restore Cdax.Core.slnx
dotnet build Cdax.Core.slnx -c Release
dotnet test tests/Cdax.Core.Tests -c Release --no-build
dotnet run -c Release --project samples/Cdax.Core.Sample
dotnet format Cdax.Core.slnx --verify-no-changes
```

Requires the .NET 11 SDK (pinned in `global.json`).

## Licence

AGPL-3.0-only. Copyright The Bazaar Authors. See `LICENSE`.

## Provenance

Extracted from the Bazaar platform (`codex-alchemist-dev/Bazaar`, `src/Cdax.Core` and `src/Cdax.Core.Hosting`). Portability rules: `docs/design/85-extraction-portability.md` in that repository, sections 3a and 4.

## Open items

- `ComponentKind` still has `Adapter` and `ClientPane` values (audit C6); they need an owner decision.
- `ComponentManifest.MigrationNamespace` is a Postgres-style convention in the kernel (audit C7).
- Convergence section 4 change-now rows R-01 to R-07 (principal on-behalf-of, scope sub-path, manifest family and dataAuthority, provider multi-active kind, clock) are not in this extraction.
