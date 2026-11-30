# Cdax.Core

The CDAX module kernel, for any .NET 11 project. It holds the generic building blocks that a module system needs:

- **Principal**: who performed an action (`agent`, `user`, `service` or `system`), with the canonical text form `kind:id`.
- **PrincipalAction**: a principal acting on behalf of another, for example a service acting for a signed-in person.
- **Scope**: where data lives (`install`, `tenant` with optional sub-units, or `user`), with containment checks.
- **ComponentManifest** and **ComponentGraph**: a module's identity and edges, validated and ordered so dependencies start first. Failed components produce an impact report.
- **HybridLogicalClock**: timestamps that respect causality across machines whose wall clocks disagree, with a refusal rule for clocks that run too far ahead.
- **Cdax.Core.Hosting**: a thin `Microsoft.Extensions` adapter that registers enabled modules in dependency order.

The core library has **no package dependencies**. It works without a dependency-injection container, and it takes time as an input, so tests need no clock, database or network.

## Install

```sh
dotnet add package Cdax.Core
dotnet add package Cdax.Core.Hosting   # only when you use Microsoft.Extensions hosting
```

Requires the .NET 11 SDK (or .NET 10 and 12 for the other matrix lines; see CI).

## Usage

### Principals and actions

```csharp
using Cdax.Core;

var user = Principal.User("dom");
var nightly = Principal.Service("nightly-export");

Console.WriteLine(user);                                  // user:dom
var action = new PrincipalAction(nightly, user);
Console.WriteLine(action);                                // service:nightly-export on behalf of user:dom

var parsed = Principal.Parse("agent:ada");                // throws FormatException on bad input
bool ok = Principal.TryParse("User:dom", out _);          // false: kinds are lowercase
```

### Scopes

```csharp
var acme = Scope.Tenant("acme");
var branch = Scope.Tenant("acme", "branch", "7");

acme.Contains(branch);   // true: a tenant contains its sub-units
branch.IsWithin(acme);   // true
Scope.Parse("tenant:acme/branch/7") == branch;   // true
```

### Manifests and start order

```csharp
using Cdax.Core;

var manifests = new[]
{
    new ComponentManifest("reports", "1.0.0", ComponentKind.Feature, ["storage"], ["report:pdf"]),
    new ComponentManifest("storage", "1.0.0", ComponentKind.Provider, [], ["storage:provider:memory"], Family: "storage"),
};

var order = ComponentGraph.Order(manifests);             // storage, then reports

var impact = ComponentGraph.Impact(manifests, "storage");
// impact.Blocked  -> ["reports"]   (hard dependents stop)
// impact.Degraded -> []            (soft dependents keep running with less)
```

Unknown ids, self-dependencies and duplicates throw `ComponentGraphException` with the ids named. Hard dependencies may be mutual: `ComponentGraph.Plan` returns start groups, and the members of a cycle start together (see `ModuleSupervisor`). Inside a cycle a failed member degrades its partners instead of blocking them.

### Hybrid logical clocks

```csharp
using Cdax.Core;

var clock = new HybridLogicalClock("node-a", maxDrift: TimeSpan.FromSeconds(5));

long physicalNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
HybridTimestamp local = clock.Now(physicalNow);

// A timestamp arrived from another machine:
if (clock.TryReceive(remoteStamp, physicalNow, out var receipt))
{
    // receipt orders after both the remote event and every local event so far
}
else
{
    // the remote clock leads by more than 5 seconds; raise an attention, do not merge
}
```

Physical time is always passed in, so the clock is deterministic under test.

### Hosting modules

```csharp
using Cdax.Core;
using Cdax.Core.Hosting;

services.AddCdaxModules(configuration, new ICdaxModule[] { new ReportsModule(), new StorageModule() });
```

A module is enabled by `Cdax:Modules:<id>:Enabled`. With no setting, the manifest's `EnabledByDefault` decides. A host that renamed keys passes `CdaxModuleOptions` with its legacy prefixes and renamed ids, so existing settings keep working.

## Public API stability

- Versions follow SemVer. Contract breaks bump the major version.
- Record and constructor parameters are only added with defaults, so existing callers keep compiling.
- All public members carry XML documentation; a missing one fails the build.

## Build and test

```sh
dotnet restore Cdax.Core.slnx
dotnet build Cdax.Core.slnx -c Release
dotnet test tests/Cdax.Core.Tests -c Release --no-build
dotnet run -c Release --project samples/Cdax.Core.Sample
dotnet format Cdax.Core.slnx --verify-no-changes
```

Libraries multi-target `net10.0` (LTS) and `net11.0` (stable). To build one line, pass `-p:TargetFrameworks=net10.0` with that SDK installed. Add `-p:IncludeNet12=true` with the .NET 12 preview SDK for the advisory net12.0 leg. CI runs all three lines.

## Projects

| Project | What it is |
|---|---|
| `Cdax.Core` | Contracts and pure logic. No package dependencies. |
| `Cdax.Core.Hosting` | `Microsoft.Extensions` adapter. Depends on `Cdax.Core`. |
| `Cdax.Core.Tests` | Unit tests with in-memory fakes only. |
| `Cdax.Core.Sample` | A small unrelated consumer that uses only the package surface. |

## Licence

AGPL-3.0-only. Copyright The Bazaar Authors. See `LICENSE`.

## Provenance and portability

Extracted from the Bazaar platform (`codex-alchemist-dev/Bazaar`). The portability rules it follows (no host names, no providers, no product vocabulary, `cdax.*` keys) are in Bazaar's `docs/design/85-extraction-portability.md`.

## Open items

- `ComponentKind.Adapter` and `ClientPane` are still in the enum (they come from the Bazaar origin); their removal needs an owner decision.
- `ComponentManifest.MigrationNamespace` is a Postgres-style naming convention in the kernel.
