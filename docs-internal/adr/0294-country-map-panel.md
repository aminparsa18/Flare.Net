# ADR-0294: Country map dashboard panel

Status: Accepted

Date: 2026-12-24

Extends: [ADR-0059](0059-dashboard-panel-visualizations.md) (panel visualizations) and
[ADR-0293](0293-pipeline-rules-geoip.md) (the GeoIP action that writes `geo.country.iso_code`).

## Context

The GeoIP pipeline action adds a two-letter country code to each log, but nothing in Flare shows it as geography. A
Logs panel can only draw a volume chart, and its group-by keeps the 5 most frequent values
(`LogAggregateQueryBuilder.AttributeGroupLimit`), folding the rest into "other". A map needs every country, about 250
codes. The dashboard has no map or projection library, and Flare is self-hosted, so outlines can't come from a CDN.

## Decision

**A Logs panel gets a second visualization, `countryMap`, stored in the panel's existing `visualization` field, with
the attribute key in a new `countryKey` field (default `geo.country.iso_code`).** Both live in the dashboard's opaque
layout JSON, so there's no schema change. `parseLogsVisualization` reads anything but `countryMap` as the volume chart,
and the defaults are saved as absent, so existing dashboards and exports are unchanged.

- **Data: `POST /api/logs/attribute-values` with a new `IncludeMissing` flag, not the aggregate endpoint.** The map
  needs totals, not time buckets, and attribute-values already returns one `value, count()` row per distinct value
  under the full `LogFilter`, with a caller-chosen limit (the panel asks for 300). `IncludeMissing` drops the
  `mapContains` guard, so logs without the key count under `''` in the same scan. It is off by default, so
  autocomplete never suggests an empty value. The 5-value limit for charts is untouched.
- **Nothing is silently dropped.** Values are sorted into *mapped* (has an outline), *unmapped* (a real region code
  with no outline, such as `AQ`), *unknown* (not a region code, by `Intl.DisplayNames`) and *missing*. The last three
  are counted under the legend and listed in the table view. Reaching the 300-value limit is reported.
- **Filter: built without a `LogsExplorerState`.** `filterStateFromSavedView` and `buildLogFilter` were pulled out of
  the class as pure functions, and the panel applies them to `panelExplorerState`, the same state "Open in Logs"
  uses. So the map follows the time range, variables and panel filter by the same rules, and doesn't run the log
  search the explorer state starts on every change.
- **Outlines: Natural Earth 1:50m Admin 0 (public domain), via `world-atlas` 2.0.2 (ISC).** 1:110m leaves out
  Singapore, Malta, Bahrain and other small countries. `scripts/country-outlines` (its own `package.json` and
  lockfile, outside the dashboard) simplifies them to 7% of their points, projects them with Equal Earth and writes
  one SVG path per alpha-2 code: 235 countries, 125 KB, 43 KB gzipped. Antarctica is left out. Kosovo, Somaliland and
  Northern Cyprus have no numeric ISO id in Natural Earth and are assigned `XK`, `SO` and `CY`, the codes GeoIP
  databases report there. Borders are Natural Earth's de facto ones.
- **No runtime dependency.** The paths are pre-projected, so the panel draws plain `<path>` elements; neither `d3-geo`
  nor `topojson-client` is in the dashboard. The JSON is a dynamic import, so it is its own chunk, served by Flare and
  fetched only when a map panel is shown.
- **Color: up to five log-spaced classes of one blue ramp (`--map-1..5`).** Counts per country are heavy-tailed, so
  on a linear scale every country but the busiest would share the lightest color. The steps are the dataviz skill's
  documented sequential ramp (250 to 650 in light, 600 to 200 in dark, so the fewest logs recede toward the card),
  validated as an ordinal ramp in both themes. Countries without logs use a neutral `--map-empty`.
- **Not color alone.** A legend gives each class's range. Hovering shows the country name (localized by `Intl`),
  count and share. A table view lists every value with its count and share, and its rows are the keyboard route to
  the Logs explorer, since 235 focusable paths would bury the panel. Clicking a country or row opens the explorer
  with an attribute filter on the value, or an `Absent` filter for "no country".
- **Empty states.** No logs in range says so. Logs without any country explain that a GeoIP pipeline rule is needed
  and link to the pipeline rules page.
- **Grafana export: a Geomap, approximated.** An instant `sum by (<label>) (count_over_time(<selector> [$__range]))`,
  located with Grafana's built-in country lookup. Geomap can't shade countries, so they become markers sized and
  colored by count, and the "no country" count is left out; the panel description says both. The Grafana import maps
  a Geomap back to a Logs panel drawn as a country map.

## Consequences

- One more query shape on the attribute-values endpoint, covered by `LogAttributeValuesQueryBuilderTests`. A map over
  a long range scans the same rows the volume chart would; the endpoint's existing query caps apply.
- The dashboard gained its first unit tests outside benchmarks (`npm run test:unit`, `node:test` through the `tsx`
  it already had), for the map's classification and class breaks and the Grafana round trip.
- Changing the outlines means re-running the generator and committing the JSON. Disputed borders follow Natural
  Earth, not any one country's view.
- Only the `Log` attribute bag is read, which is where the GeoIP action writes. Coordinates, city points, and maps for
  traces or metrics are out of scope.
