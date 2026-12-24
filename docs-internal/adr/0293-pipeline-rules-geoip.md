# ADR-0293: `GeoIp` pipeline-rule action

Status: Accepted

Date: 2026-12-24

Extends: [ADR-0033](0033-pipeline-rules-extraction-redaction.md) and [ADR-0034](0034-pipeline-rules-preview.md)
(pipeline rules and their preview).

## Context

Logs carry client IP addresses, but "failed logins by country" or "requests by network" need data the address
doesn't contain. That mapping is compiled by third parties and changes as address blocks change hands. The common
distribution format is a `.mmdb` file, published by MaxMind, DB-IP and IPinfo among others.

## Decision

**Add a fourth `RuleActionKind`, `GeoIp`. It reads an IP address from a log attribute, looks it up in `.mmdb` files
the operator supplies, and adds location and network attributes.**

- **Flare ships no IP data.** The operator sets `GeoIp__LocationDatabase` and `GeoIp__AsnDatabase` (either or both).
  Bundling a file would make Flare a redistributor bound by the publisher's license, add tens of megabytes to the
  images, and go stale between releases.
- **Local lookup, not a web API.** A call per event would be slow and rate-limited, and would send users' addresses
  to a third party.
- **Reader:** `MaxMind.Db` (Apache-2.0, no dependencies), which reads the format whoever published the file. The
  lookup lives in `Flare.ServiceDefaults` and is used by both `Flare.Ingest` and `Flare.Api`. It is not mirrored like
  the rule executors, because it depends on neither project's event type and holds file-handling logic that should
  exist once.
- **Attributes:** `geo.continent.code`, `geo.country.iso_code`, `geo.region.iso_code` and `geo.locality.name` follow
  OpenTelemetry's conventions. `as.number` and `as.organization.name` follow Elastic Common Schema. An optional
  `KeyPrefix` (`client.`) keeps two addresses in one event apart.
- **No coordinates or postal codes.** They are the most identifying fields and Flare has no map to show them on.
- **A source attribute is required.** A whole log body is never an address. A port is stripped, and the first entry of
  a comma-separated list is used.
- **The address is kept.** An operator who wants only the country adds a `RedactRegex` action after this one; actions
  already run in order.
- **Files reload without a restart.** They are polled every minute (`GeoIp__ReloadInterval`), following symlinks,
  since that is how Kubernetes swaps mounted files. They are read into memory rather than memory-mapped, so
  overwriting one in place can't disturb a running lookup.
- **Failure never blocks ingest.** A missing or corrupt file is logged and the last good copy stays in use. With no
  file at all the action does nothing; `Flare.Ingest` logs one warning if a rule needs it.
- **The rule form warns when the API has no file.** `GET /api/pipeline-rules/geoip` lists what `Flare.Api` loaded.
  Saving isn't blocked, because `Flare.Ingest` has its own configuration, which the API can't see.
- **Helm:** `ingest` and `api` accept `extraVolumes` and `extraVolumeMounts`, since there was no way to mount a file.

No migration: `pipeline_rules.ActionsJson` is opaque JSON. `GeoIp` is a new last member of the MemoryPack type.

## Consequences

- Country and network become ordinary attributes: facets, group-by and alert conditions work on them.
- Enrichment happens at ingest, so it records what the file said that day and doesn't cover logs stored earlier.
- Each process that has the files holds them in memory (tens of megabytes for a city file).
- An older `Flare.Ingest` doesn't know the `GeoIp` kind. Upgrade it before creating such a rule.
- Spans aren't covered, as pipeline rules only apply to logs.
