# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Flare is a self-hosted, OpenTelemetry-native observability platform for .NET — logs, traces, and metrics correlated in one place, with threshold/query-based alert rules (webhook/Slack, Telegram, email). Full architecture: [docs/explanation/architecture.md](docs/explanation/architecture.md). Design decisions: [docs-internal/adr/](docs-internal/adr/) (numbered, sequential, never edited in place — a changed decision gets a new ADR that supersedes the old one). Forward-looking work: [docs-internal/planning/roadmap.md](docs-internal/planning/roadmap.md) (completed items are deleted, not checked off).

**Before any structural/architecture question, query `graphify-out/` (a pre-built knowledge graph) rather than doing a fresh Explore/grep sweep.**

## Repo layout

```
src/Flare.Ingest         OTLP receiver (gRPC :4317, HTTP :4318) -> LogEvent -> Redis Streams -> ClickHouse
src/Flare.Api             Query API over ClickHouse: search/aggregate/live-tail (WebSocket)/alerts/views
src/Flare.Identity        Auth: local accounts, Entra ID, LDAP, OIDC, reverse-proxy trusted headers (embedded SQLite by default, optional Postgres)
src/Flare.AppHost         .NET Aspire local orchestration (the dev inner loop)
src/Flare.Cli             Global dotnet tool ("flare start/stop/status/...") managing a standing standalone stack
src/Flare.Mcp             Read-only MCP tools shared by `flare mcp` (stdio) and Flare.Api's `/mcp` streamable HTTP endpoint; carries the CLI/MCP wire DTOs
src/Aspire.Hosting.Flare  NuGet PackageId Flare.Hosting.Aspire — DEPRECATED (0.5.1 last, no new releases), superseded by CommunityToolkit.Aspire.Hosting.Flare; kept only because examples/ExampleApp.AppHost needs WithPersistentStorage (ADR-0281)
src/Aspire.Flare          NuGet PackageId Flare.Aspire — client-side AddFlareOtlpExporter reading ConnectionStrings:flare; kept, to be folded into Flare.OpenTelemetry (ADR-0281)
src/Flare.ServiceDefaults Shared Aspire service defaults + ClickHouseMigrations runner
src/dashboard             SvelteKit 3 (Svelte 5 runes) + Tailwind 4 + shadcn-svelte SPA — talks to Flare.Api over HTTP/WS
src/website               Next.js marketing site (separate from the dashboard app)
src/grafana-datasource    Grafana data source plugin (TypeScript frontend + Go backend in pkg/) for sessions/errors/release health; own package.json and go.mod, outside Flare.slnx
src/flare-browser-replay  npm `@apardev/flare-browser-replay`: rrweb recorder that posts to Flare.Ingest's `POST /v1/replay` (ADR-0264); own package.json, outside Flare.slnx
src/*.Tests               xUnit unit tests, one per testable project (Flare.Ingest.Tests, Flare.Api.Tests, Flare.Identity.Tests)
db/clickhouse             Numbered .sql migrations, mounted at container init (docker-entrypoint-initdb.d convention)
db/clickhouse-cluster     Same migrations, cluster-mode variant
examples/                 ExampleApp.AppHost (live demo: Flare + multi-role ExampleApp.Shop + Kafka/Postgres/otelcol),
                          ExampleApp.Seeder (backdated per-docs-page OTLP/JSON backfill)
docs/                     User-facing docs (Diátaxis: tutorials/how-to/reference/explanation); how-to/ is split into topic subfolders
                          (deploy, admin, instrument, monitor, investigate, alerting, dashboards, data, integrations)
docs-internal/            Maintainer docs: adr/, investigations/, planning/roadmap.md
```

The projects named `Aspire.Flare`/`Aspire.Hosting.Flare` on disk deliberately do **not** match their NuGet `PackageId`s (`Flare.Aspire`/`Flare.Hosting.Aspire`) — the `Aspire.*` prefix is reserved on nuget.org. See the comment at the top of each `.csproj`.

Solution file is **`Flare.slnx`** (not `.sln`).

## Commands

**.NET** (targets `net11.0`, SDK pinned via `global.json` to `11.0.100`, Aspire `17.0.2` — AppHosts are plain `Microsoft.NET.Sdk` + `Aspire.Hosting.AppHost`/`Aspire.Hosting.Dotnet` with `AddDotnetProject`, and need Aspire CLI 17; `Aspire.Hosting.ClickHouse`/`Aspire.ClickHouse.Driver` stay on 13.5.3, the newest published):
```bash
dotnet build Flare.slnx
dotnet test --solution Flare.slnx    # all tests (xUnit v3 on Microsoft.Testing.Platform, set in global.json)
dotnet test --project src/Flare.Ingest.Tests --filter-class "*OtlpLogMapperTests"   # single class; --filter-method / --filter-not-class also exist
dotnet run --project src/Flare.Ingest.Tests   # test projects are executables; -? lists the xUnit switches
dotnet run --project src/Flare.AppHost   # whole stack via Aspire (recommended dev inner loop)
dotnet run --project src/Flare.Ingest    # or standalone, per-project
```
Tests are plain xUnit, no hosting/network/containers — classes that need real ClickHouse/Redis/HTTP I/O (`ClickHouseFlushWorker`, `LogQueryService`, `LogTailBroadcaster`, `AlertEvaluationWorker`, etc.) are deliberately **not** unit-tested against a fake; they're covered by real end-to-end runs instead (see each project's own README's "Tests" section for exactly what is/isn't covered and why).

If a `dotnet restore`/build hangs, stop and run `scripts/kill-build-processes.sh` (`--dry-run` to just list) before retrying — known issue on this machine, including orphaned Aspire CLI helper processes that ignore SIGTERM.

**Dashboard** (`src/dashboard`):
```bash
npm install
npm run dev -- --open    # requires Flare.Api running first; PUBLIC_API_URL in .env (copy .env.example)
npm run build && npm run preview
npm run check             # svelte-check type checking
npm run lint              # oxlint (.oxlintrc.json), --deny-warnings; also runs in CI (.github/workflows/dashboard-ci.yml)
```
Uses `@sveltejs/adapter-node` (not `adapter-static`) — required because `PUBLIC_API_URL` is a runtime (non-static) variable declared in `src/env.ts` and read via `$app/env/public`, not baked in at build time.

**Whole stack, no Aspire:**
```bash
docker compose up            # standalone stack: clickhouse, redis, ingest, api, dashboard
./scripts/run-full-stack.sh  # same, plus waits for health + runs the example log generator for sample data
```

**Docs:** `python3 scripts/check-docs-links.py` after touching Markdown under `docs/`, `docs-internal/`, `README.md`, or `CONTRIBUTING.md` — validates relative links/anchors and that every `docs/{tutorials,how-to,reference,explanation}/` page is reachable from `docs/README.md`'s index. Also runs in CI (`.github/workflows/docs-links.yml`).

**Docs site** (docfx → GitHub Pages, https://aminparsa18.github.io/Flare.Net/): `dotnet tool restore && python3 scripts/build-docs-site.py --strict`, preview with `dotnet docfx serve artifacts/docs-site/_site`. The script stages one site per language (English at the root, `/ru/`, `/fr/`, `/zh-CN/`) and builds its navigation from each `docs/README.<lang>.md` "All pages" list, so a translated index must list exactly the same pages as the English one (the build fails otherwise). Relative links that leave `docs/` become GitHub URLs. Template tweaks are in `docs/site/template/` (the edit link, and the `locales` list for docfx's built-in language selector); translated UI labels ("Search", "In this article", alert titles) are in `docs/site/tokens.json`; the generated home page's text (all four languages) is in `docs/site/strings.json`. Section landing pages, page descriptions, "Last updated" dates and social-preview tags are generated, so there's nothing to maintain per page beyond the index entry. The Reference section's Configuration options, ClickHouse schema and `flare --help` pages are generated from the code by `scripts/docs_reference.py` (the `*Options` classes with a `SectionName`, the migrations, a Release build of the CLI), and its Changelog page from the GitHub release notes. The API section (`/api/`) is docfx metadata over the Release builds of Flare.OpenTelemetry and Flare.Aspire (`--no-api` skips it) (the release job in `docker-publish.yml` dispatches the docs workflow). The build warns about translations whose English page changed since (`--list-stale` names them). Deployed by `.github/workflows/docs-site.yml` on push to main.

## Architecture

```
apps (Serilog/NLog/ZLogger/MS ILogger/any OTLP source)
  --OTLP (gRPC :4317 / HTTP :4318)--> Flare.Ingest --Redis Streams (buffer)--> ClickHouse
                                                                                    |
                                                              Flare.Api (query/aggregate/live-tail WS)
                                                                                    |
                                                              Flare.Dashboard (SvelteKit SPA)
```

- **One protocol in: OTLP only** (ADR-0012). No per-logger ingestion adapters.
- **ClickHouse is the storage engine** (ADR-0013), wrapped rather than reinvented. Migrations in `db/clickhouse/*.sql` are numbered and applied in order at container init; each new one is additive (`ALTER TABLE ... ADD COLUMN`, new table), never edited retroactively.
- **Redis Streams, not an in-memory buffer**, sits between Ingest and ClickHouse specifically so buffered-but-unflushed events survive `Flare.Ingest` restarting (ADR-0002). `ClickHouseFlushWorker` reads via a consumer group and only ACKs after a successful insert (at-least-once). Live-tail (`Flare.Api`'s `LogTailBroadcaster`) reads the same stream with a plain `XREAD`, not the consumer group — it doesn't touch Ingest's PEL/delivery accounting.
- **`Model`/`Query` layers are pure and ClickHouse-free** in both `Flare.Ingest` and `Flare.Api` (`OtlpLogMapper`, `ClickHouseRowMapper`, `LogFilterSqlBuilder`, `LogSearchQueryBuilder`, `LogAggregateQueryBuilder`, `LogSearchCursor`, `LogFilterMatcher`) — this is what's unit-tested. The one seam that actually talks to ClickHouse is `LogQueryService`.
- **`LogFilter`** (in `Flare.Api/Model`) is the one shared filter shape reused verbatim for both `/api/logs/*` endpoints *and* as an alert rule's condition — an alert rule is a saved `LogFilter` plus a threshold and notification target.
- **`/api/logs/search` and `/api/logs/aggregate` are POST**, not GET-with-query-string, because filters are multi-valued/structured (service lists, attribute key/value pairs).
- **Keyset pagination** via `(Timestamp, EventId) < (cursor)` tuple comparison, not offset — `EventId` (a `UUID` added in `db/clickhouse/0002_logs_event_id.sql`) is the tiebreaker for same-`Timestamp` rows. The returned cursor is an opaque base64 token, not a public contract.
- **Every ClickHouse query sets execution caps** (`max_execution_time`, `max_rows_to_read`, `max_result_rows`, etc. via `QueryOptions.CustomSettings`) — self-hosted ClickHouse has no defaults for these. `/api/logs/search` also defaults to a 1-hour lookback when `From`/`To` are omitted, so an unfiltered request can't scan the whole table.
- **`LogEventDto`/`BufferedLogEvent` in `Flare.Api` deliberately mirror, rather than reference, `Flare.Ingest`'s `LogEvent`** — same convention repeated at each API-facing boundary rather than sharing a type across projects.
- **Identity is embedded SQLite by default**, not a fourth backing-store container — `Flare.Ingest` and `Flare.Api` both resolve to the same `Identity__DbPath` file (a gitignored `.data/identity/` dir locally under Aspire; a named Docker volume in `docker-compose.yml`). `Identity__Provider=Postgres` + `Identity__ConnectionString` switches it to Postgres (ADR-0111; `docker-compose.cluster.yml` does). The stores are provider-neutral `Db*Store` classes; schema changes need a numbered migration in **both** `Flare.Identity/Migrations/Sqlite` and `/Postgres`. Run the Identity tests with `FLARE_TEST_POSTGRES="Host=...;Username=...;Password=..."` to cover Postgres.
- **Log pattern clustering (Drain) happens at ingest/flush time**, not query time (ADR-0007) — `PatternId`/`PatternTemplate` columns are computed once and just `GROUP BY`'d later, not recomputed per query.
- **Aspire wiring lives only in `src/Flare.AppHost/AppHost.cs`** — read its inline comments before changing resource wiring; they record non-obvious constraints (e.g. ClickHouse's init password must avoid shell-special characters or the official image's init script breaks; the OTLP ports are fixed/unproxied on purpose so external loggers can point at conventional port numbers).
- **Three legitimate install paths**, not redundant: Aspire integration (`CommunityToolkit.Aspire.Hosting.Flare`, maintained in the CommunityToolkit/Aspire repo, not here; ties Flare's lifecycle to a consumer AppHost), standalone `docker compose up` (one-off local eval), and the `flare` CLI (a standing instance shared across unrelated local projects, independent of any one AppHost).

## Where documentation goes

Read [docs-internal/README.md](docs-internal/README.md)'s decision tree before adding docs. Short version: user-facing "how do I / what is the exact value / why does it work this way" → `docs/` (Diátaxis-typed, use the `diataxis` skill); a significant, hard-to-reverse architectural decision → a new `docs-internal/adr/NNNN-*.md`; a debugging/benchmark finding with real evidence → `docs-internal/investigations/`; still-open future work → one line in `docs-internal/planning/roadmap.md`; anything scoped to building/testing one project → that project's own `src/*/README.md`. A PR that changes user-visible behavior, adds a config option, or makes an architectural call updates the matching doc (or adds the ADR) in the *same* PR, not after.
