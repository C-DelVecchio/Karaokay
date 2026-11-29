# ADR-013: Keep invariant globalization by default, but override it where SqlClient runs

- **Status:** Accepted
- **Date:** 2026-11-29
- **Deciders:** Architect
- **Context level:** Build configuration / database provider runtime
- **Related:** [ADR-005](005-slice-1-blueprint-reconciliations.md) (Slice 1 reconciliations that introduced the shared build props), [ADR-012](012-slice-6a-cloud-persistence-and-deployment.md) (SQL Server provider and the Slice 6a deployment shape), [ARCHITECTURE.md §1.2](../ARCHITECTURE.md#12-hard-constraints) (C2 byte-exact fixtures), [ARCHITECTURE.md §7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap) (Slice 6a), [slice-1 walkthrough](../learning/slice-1-walkthrough.md) (the original invariant-mode rationale)

## Context

Slice 1 put `<InvariantGlobalization>true</InvariantGlobalization>` in `Directory.Build.props` so every
project — the API, the importer, the clients' contract serializer, and the test hosts — would produce
the same bytes on every machine. That was not a stylistic preference: the golden fixtures compare
`lyrics.json` and renderer decisions byte-for-byte in CI, and invariant mode removes the machine's
locale from the number-formatting and casing paths those fixtures exercise. It also trims the runtime
image, because no ICU data has to be present.

Slice 6a (commit `345f1f2`, [ADR-012](012-slice-6a-cloud-persistence-and-deployment.md)) added the
first `Microsoft.Data.SqlClient` code path: `Database:Provider=sqlserver` selects
`Microsoft.EntityFrameworkCore.SqlServer` in `src/apps/Karaokay.Api/Program.cs`, startup runs the SQL
Server migrations, and new Testcontainers integration tests open a real SQL Server. SqlClient does not
degrade under invariant mode — `SqlConnection.TryOpen` throws
`System.NotSupportedException: Globalization Invariant Mode is not supported` before any network I/O,
because it needs culture data for collation and type conversions.

The failure was therefore structural, not environmental:

- On CI (GitHub's Ubuntu runner) the integration testhost ran invariant and the SQL Server tests
  failed at connect time — eleven failures — even though the provider wiring and schema were correct.
- The development machine has no Docker, so those tests skip there and the defect was invisible
  locally.
- The deployed Azure API container inherits the same invariant runtimeconfig, so the cloud demo would
  have crashed at the first SQL open, after the startup probe had already been satisfied.

## Decision

### 1. Invariant globalization stays the repository-wide default

`Directory.Build.props` keeps `<InvariantGlobalization>true</InvariantGlobalization>`. Every project
that never opens SqlClient — the importer, `Karaokay.Contracts`, the domain and application
libraries, the web-facing code, and `Karaokay.UnitTests` — keeps the byte-exact behavior the golden
fixtures depend on. The override is an exception, not a reversal.

### 2. Only the two projects whose processes open SqlClient set it to `false`

- **`src/apps/Karaokay.Api/Karaokay.Api.csproj`** sets
  `<InvariantGlobalization>false</InvariantGlobalization>` in its main `PropertyGroup`, because the
  SQL Server provider is selected at runtime by configuration.
- **`src/tests/Karaokay.IntegrationTests/Karaokay.IntegrationTests.csproj`** sets the same value,
  because the testhost boots the API in-process through `WebApplicationFactory` and opens SqlClient
  against the SQL Server Testcontainer. Project properties do not flow from a referenced project's
  runtimeconfig into the referencing host, so the test project needs its own declaration.

The property is declared in the project file rather than toggled per configuration or per
environment, so Debug, Release, CI, and the container image all agree. Each declaration carries a
one-line comment pointing at this ADR so a future reader does not mistake it for drift.

### 3. `Karaokay.Migrations.SqlServer` needs no override

It is a class library: it compiles migration classes but produces no runtimeconfig and opens no
connection. `dotnet ef` runs inside the API or `Karaokay.Infrastructure` context, both of which already
carry the override where it matters.

### 4. No container-image change

`infra/azure/api.Dockerfile` builds on `mcr.microsoft.com/dotnet/aspnet:10.0`, which is Ubuntu Noble
and ships ICU and tzdata. Flipping the property is sufficient: the runtime finds the culture data it
now asks for. The image grows only by the ICU payload the base image already contains, not by any new
layer we add.

## Consequences

**Positive**

- SqlClient opens connections in the API process, in the integration testhost, and in the Azure
  container. The eleven CI failures disappear for the right reason rather than by skipping the tests.
- The determinism argument for the golden fixtures is untouched: the projects that produce and compare
  those fixtures remain invariant.
- The change is two lines of project configuration, with no C# behavior, no API surface, and no
  Dockerfile edit. A bisect lands on an obvious cause.

**Negative / Accepted risks**

- The API and its testhost now load ICU and culture data, so their startup footprint is slightly
  larger and their formatting paths can see the host locale. The code already formats and parses with
  explicit `CultureInfo.InvariantCulture` and compares with ordinal semantics everywhere; explicit
  culture is the real guarantee, and invariant mode was only a backstop. Behavior is unchanged.
- Every future project that opens SqlClient must repeat the override. The alternative — a shared
  `Directory.Build.props` condition keyed on package references — is not expressible cleanly in MSBuild
  (`PackageReference` is not reliably available when the props file is imported) and would hide the
  requirement. A comment plus this ADR is the cheaper guardrail.
- Two projects now intentionally diverge from the shared default, so a reader of
  `Directory.Build.props` alone no longer sees the whole story. The `PROJECT_STATE.md` table and the
  project comments close that gap.

**Governance**

- This ADR supersedes the earlier claim, recorded in `docs/PROJECT_STATE.md` and the Slice 1
  walkthrough, that invariant globalization is a one-way door whose only future override would be a
  translated UI. The real forcing function arrived earlier and for a different reason: a database
  driver that refuses invariant mode. The Slice 1 walkthrough is a preserved historical snapshot and
  is not edited; `docs/PROJECT_STATE.md` carries the current statement.
- `docs/ARCHITECTURE.md` does not describe the globalization policy, so it needs no revision and keeps
  its v1.5 header.
- No golden fixture is regenerated: the projects that generate them are unchanged.

## Alternatives considered

| Alternative | Why rejected |
|---|---|
| Turn `InvariantGlobalization` off for the whole repository | Discards the determinism the golden fixtures rely on and grows every image, including the importer and CLI tools, for a requirement that only the SqlClient hosts have. |
| Keep invariant mode and skip the SQL Server tests in CI | Would leave the deployed cloud demo broken — the exact failure the tests exist to catch — and turn a real defect into a green build. |
| Add ICU to the image and keep the property `true` | Invariant mode is enforced by the runtimeconfig, not by the presence of ICU data; the process still refuses to open a SqlClient connection. |
| Configure culture at runtime (`CultureInfo.DefaultThreadCurrentCulture`) instead of the build property | The check is a hard `NotSupportedException` in the driver keyed off the runtimeconfig switch, not a culture lookup. A runtime assignment cannot satisfy it. |
| Introduce a `Directory.Build.props` condition on `PackageReference` | MSBuild evaluates the props file before package references are known, and a hidden condition makes the next SqlClient project fail the same way with no obvious local cause. |
| Put the override only on the test project and rely on the API's referenced runtimeconfig | The testhost is its own executable with its own runtimeconfig; the referenced project's setting does not flow into it. Both hosts need the declaration. |

## Validation plan

- `dotnet build --configuration Release` is clean (warnings are errors).
- The regenerated runtimeconfigs show the split:
  `Karaokay.Api.runtimeconfig.json` and `Karaokay.IntegrationTests.runtimeconfig.json` contain
  `"System.Globalization.Invariant": false`, while `Karaokay.UnitTests.runtimeconfig.json` still
  contains `true`.
- `dotnet test --configuration Release --no-build` passes: 242 unit tests and 13 architecture tests;
  the Docker-gated PostgreSQL and SQL Server container tests skip locally (no Docker) and run in CI,
  where the eleven previously failing SQL Server tests now pass.
- The golden-fixture regeneration step in CI still produces no diff, proving the override did not leak
  into the deterministic path.
- The deploy workflow's post-deploy health check exercises the first SQL open in the cloud profile,
  covering the container's runtimeconfig.
