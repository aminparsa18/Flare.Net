# Investigation: tsrs for the dashboard's type checking

Date: 2026-12-23
Related: [oxc-project/tsrs](https://github.com/oxc-project/tsrs) (release
[v7.1.0](https://github.com/oxc-project/tsrs/releases/tag/v7.1.0), 2026-12-18),
[svelte-check's TypeScript 7 support](https://github.com/sveltejs/language-tools/tree/master/packages/svelte-check#typescript-7-experimental)
(tsrs support added in [sveltejs/language-tools#3214](https://github.com/sveltejs/language-tools/pull/3214)),
[dashboard-ci.yml](../../.github/workflows/dashboard-ci.yml), [the dashboard Dockerfile](../../src/dashboard/Dockerfile).

The question: can tsrs, a Rust port of the TypeScript 7 compiler, replace TypeScript 7.1.2 (Microsoft's Go
compiler) for the dashboard's `npm run check`, and is it worth it? The roadmap item asked for four checks: parity on
`npm run check`, whether `svelte-check` and `svelte-kit sync` run on it, packaging and the musl Docker build, and
release maturity.

**Outcome: tsrs works as a drop-in for the dashboard, but the gain is small (about 1.5 s, roughly 11% of a 14 s
check). The main gain is memory (about half). The investigation recommended waiting. The maintainer chose to switch
anyway, using setup B below.** See "Decision".

## Method

All runs on the maintainer's MacBook (Intel Core i5-1038NG7, 4 cores / 8 threads, macOS), warm, three runs each
unless noted. Versions: `svelte-check` 4.8.1, `@sveltejs/ts-content-mapper` 0.2.1, `typescript` 7.1.2, `tsrs` 7.1.0
(which reports `Version 7.1.2 (tsrs 7.1.0, microsoft/TypeScript@715a8bf8d11b)`, so it ports the same TypeScript
we run). The experiments ran in scratch copies of `src/dashboard` with generated MemoryPack and Paraglide sources
already in place, so the `precheck` codegen step (a `dotnet build`) is not included in any timing.

Two ways of installing it were tried:

- **A:** remove `typescript` from `devDependencies` and add `tsrs`.
- **B:** keep the name, point it at tsrs: `"typescript": "npm:tsrs@7.1.0"` in `devDependencies` plus
  `"overrides": { "typescript": "npm:tsrs@^7.1.0" }`.

## Findings

### 1. svelte-check runs on tsrs with no other change

`svelte-check` picks its compiler in `typescriptVersions.ts`: a `typescript` package of 7.1 or newer always wins.
tsrs is used only when no `typescript` resolves, or when `typescript` itself is tsrs (setup B).

- **A** works only because the dashboard's `.npmrc` sets `legacy-peer-deps=true` (for the bits-ui -> runed peer on
  Kit 2). `svelte-check` and `svelte2tsx` (a dependency of the content mapper) both declare a non-optional
  `typescript` peer, so with ordinary peer handling npm would install TypeScript 7.1.2 again, and `svelte-check`
  would quietly go back to it. The banner shows which one ran:
  `svelte-check: experimental TypeScript 7 support, with TypeScript 7.1.0 (tsrs)`.
- **B** does not depend on `.npmrc`: `require('typescript/package.json')` is tsrs, and `svelte-check` loads it
  through the same subpaths (`typescript/async` and so on), which tsrs provides. The banner then says
  `(typescript)`, so check the version (7.1.0 is tsrs, 7.1.2 is Microsoft's).

`svelte-kit sync`, `vite build`, `paraglide-js compile` and `oxlint` all ran unchanged without Microsoft's
`typescript` package. Nothing in `src/`, `bench/` or the build scripts imports `typescript` directly.

### 2. Same diagnostics

- Current tree: `0 ERRORS 0 WARNINGS` on both compilers.
- One error added to a `.ts` file (`src/lib/ai-api.ts`) and one to a `.svelte` file (`src/routes/+layout.svelte`):
  tsrs reported both at the same line:column with the same message as TypeScript.
- Bare compiler (`tsc` / `tsrs --noEmit --runExternalCode -p tsconfig.json`): the same two diagnostics on both,
  in `node_modules` `.svelte` files that `svelte-check` filters out.
- `--listFilesOnly`: the programs match apart from where lib files live (`node_modules/@tsrs/<platform>/lib.*.d.ts`)
  and the svelte2tsx shims' path. TypeScript's list also had three extra files, `.svelte-kit/ambient.d.ts`,
  `env.d.ts` and `non-ambient.d.ts`, but those are stale files from before the SvelteKit 3 upgrade that exist only
  in the local checkout. A fresh `svelte-kit sync` doesn't write them, so CI never sees them. This is not a tsrs
  difference (see "Side finding").

Both compilers need `--runExternalCode` for the `contentMappers` entry in `tsconfig.json`. `svelte-check` passes it
itself.

### 3. Timings: the checker isn't where the time goes

| Run | Wall | User CPU | Peak RSS |
| --- | --- | --- | --- |
| `svelte-check`, TypeScript 7.1.2 | 13.6–15.2 s | 28.5–29.3 s | 1.09–1.18 GB |
| `svelte-check`, tsrs | 12.4–12.6 s | 18.9–19.2 s | 0.60 GB |
| `svelte-check`, tsrs, `TSRS_FAST=1` | 12.5–12.9 s | 20.8–21.0 s | 0.61 GB |
| `tsc --noEmit --runExternalCode` | 10.4–10.9 s | 22.0–22.1 s | 1.16 GB |
| `tsrs --noEmit --runExternalCode` | 7.9–9.3 s | 12.7–13.5 s | 0.60 GB |
| `tsrs --noEmit --fast --runExternalCode` | 7.5–7.6 s | 14.4 s | 0.60 GB |

tsrs uses about a third less CPU and half the memory, but wall time drops only about 1.5 s. The vendor's "up to 8x"
figure doesn't apply here: most of the time goes to the content mapper, which runs `svelte2tsx` in Node for each
`.svelte` file, and to `svelte-check`'s own Svelte compiler and CSS diagnostics. Neither changes with the compiler.
Fast mode makes no real difference at this size.

### 4. Packaging and the musl Docker build

tsrs ships as one small npm package with native binaries in optional per-platform packages, as TypeScript 7 does:
`@tsrs/{darwin,win32}-{x64,arm64}`, `@tsrs/linux-{x64,arm64}-{gnu,musl}`. There is also a WebAssembly build
(`@tsrs/wasm`, WASI Preview 1), which we don't need. In `node:22-alpine` (x86_64), `npm ci` from a lockfile written
on macOS installed `@tsrs/linux-x64-musl`, and `tsrs --version` ran. A full `svelte-check` in that container:
`with TypeScript 7.1.0 (tsrs)`, `11587 FILES 0 ERRORS 0 WARNINGS`, the same as on macOS (about 54 s wall inside
Docker Desktop's VM on this machine, so not comparable to the timings above). The Docker build only runs `vite build` and never type-checks, so it doesn't depend on tsrs either way.
CI (`ubuntu-latest`) uses the `linux-x64-gnu` binary.

### 5. Maturity

- The repository is about three months old (created 2026-10-01). Since 7.1.0 (2026-12-18), tsrs takes its version
  from TypeScript (`7.1.x` ports TypeScript 7.1). Before that it was `0.x` and then `7.1.0-beta.tsrsN`.
- The README says the goal is "a stable version against TypeScript 7.1 with 100% conformance". It doesn't claim to
  have reached it yet, and [COMPATIBILITY.md](https://github.com/oxc-project/tsrs/blob/main/docs/COMPATIBILITY.md)
  still lists known parity gaps on top repositories. Content mappers (`.svelte`) are listed as supported.
- The 7.1.0 release notes are mostly crash fixes ("stop a panic …") and parity fixes, which is what a young port
  looks like.
- Pull requests are closed to outside contributors. Only issues are accepted.
- `svelte-check` still calls its whole TypeScript 7 path "experimental", but that is the path we already use with
  TypeScript 7.1.2.

## Recommendation

The investigation's recommendation was to wait. Saving 1.5 s on a 14 s check, locally or in CI, didn't seem to
justify running a young, not-yet-stable port as the dashboard's only type checker. The memory saving is real but
doesn't matter at this size.

## Decision

The maintainer switched anyway, the same day, using setup B: `"typescript": "npm:tsrs@^7.1.0"` in
`devDependencies` and `"overrides": { "typescript": "npm:tsrs@^7.1.0" }` in `src/dashboard/package.json`. Setup B was
chosen over A because it doesn't depend on `legacy-peer-deps`, and nothing else in the dashboard needs Microsoft's
package. After the switch, `package-lock.json` has all eight `@tsrs/*` platform packages and no `@typescript/*`
ones, and `npm run check` (codegen included) and `npm run lint` pass. The switch is easy to undo: set `typescript`
back to `^7.1.2` and remove the override.

The first version of the switch (PR #805) wrote the override as `"$typescript"`, npm's reference to the direct
dependency's spec. That broke the dashboard image build: the Dockerfile runs `npm ci` before copying `.npmrc`, and
without `legacy-peer-deps`, npm 10.9.9 (in `node:22-alpine`) fails with `Unable to resolve reference $typescript`
when the referenced spec is an `npm:` alias. The override now repeats the spec itself. Keep the two specs equal when
bumping tsrs.

Reasons to go back to Microsoft's TypeScript:

- A tsrs diagnostic that TypeScript 7.1 doesn't report, or the other way round, on dashboard code.
- A crash or panic in `npm run check`. The 7.1.0 release notes are mostly crash fixes.
- tsrs falling behind TypeScript releases, or a `svelte-check` release that drops tsrs support.

The speed gain will grow if `svelte2tsx` / the content mapper ever becomes native, because then the checker would
be most of the time.

## Side finding: stale `.svelte-kit` includes

`src/dashboard/tsconfig.json` still lists `.svelte-kit/ambient.d.ts`, `.svelte-kit/env.d.ts` and
`.svelte-kit/non-ambient.d.ts`. SvelteKit 3's `svelte-kit sync` no longer writes them: env types come in through
`$app/tsconfig` and `node_modules/$app/types`. In an old checkout the October files are still on disk and get
type-checked; in CI they don't exist. They are harmless today (0 errors both ways), but the entries are dead.

Fixed afterwards: the three entries were removed from `include`. `.svelte-kit/types/**/$types.d.ts` stays because
`svelte-kit sync` still generates that folder. With the entries gone, local and CI check the same 11,587 files.
