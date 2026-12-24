# ADR-0291: Instance defaults for dashboard preferences

Status: Accepted

Date: 2026-12-24

Extends: [ADR-0110](0110-server-side-user-preferences.md) (per-user preferences) and
[ADR-0210](0210-runtime-settings-pii-toggle.md) (`runtime_settings`). Changes two details of ADR-0110: what
a browser uploads when the server has no preferences for the user, and what "Reset to defaults" does.

## Context

Every new user starts from the dashboard's built-in preferences: system theme, top navigation, browser time
zone. A team that reads its logs in UTC, or runs Flare on wall screens in dark mode, has to tell each new user
to change them.

ADR-0110 also gets in the way of any default set later. A browser whose user had no stored `regional`
preferences uploaded its current ones on first load, so after one visit every user looked like someone who had
chosen the built-in time zone.

## Decision

**An Admin sets a starting theme, navigation layout, density, content width and time zone. The dashboard applies
them to users who have no stored preferences, and does not store them for the user.**

- **Storage:** one `runtime_settings` row, key `ui.defaults`, so no migration. `ValueJson` holds only the fields
  that are set; a missing field means the built-in default. `Flare.Ingest` never reads this key.
- **API:** `GET /api/settings/ui-defaults` for any signed-in user, since every dashboard needs it. `PUT` and
  `DELETE` are Admin-only and in the audit log as `ui-defaults` with a before/after diff.
- **Validation:** the server checks the choices against fixed lists, but only the shape of the time zone. Which
  zone names exist depends on the browser's tz data; a browser ignores a zone it doesn't know.
- **Defaults are followed, not copied.** A user without stored preferences gets the current defaults on every
  page load, so a later change reaches them too. Their first change of their own stores the whole document
  (`appearance` or `regional`), and from then on the defaults no longer affect that document.
- **Each browser remembers the defaults it last applied** (`flare.instanceDefaults.appearance` and `.regional`
  in `localStorage`). A browser that still matches them is untouched and takes the new defaults. One that
  differs holds preferences from before ADR-0110 and uploads them, as before.
- **An untouched `regional` document is no longer uploaded.** Language is not part of that check: picking one
  already uploads the document.
- **Reset to defaults deletes the stored document** instead of storing the defaults, so the user follows the
  instance defaults again.

## Consequences

- Users who used the dashboard before this change already have a stored `regional` document, so a default time
  zone reaches new users only. A default theme or layout also reaches existing users who never changed theirs.
- On a new user's first page load the built-in look shows until the defaults arrive. Later loads replay the
  cached values before first paint. The sign-in page always uses the browser's own cached look.
- Changing one appearance preference also fixes the others at their current values for that user, because the
  document is stored whole.

## Alternatives considered

- **Copy the defaults into each account at creation.** Accounts are created in several places (invites, Entra,
  LDAP, OIDC, proxy headers), and a later change to the defaults would reach nobody who already has an account.
- **Merge the defaults into `GET /api/me/preferences/{key}` on the server.** The dashboard could no longer tell
  stored preferences from defaults, and the server would have to understand documents ADR-0110 keeps opaque.
- **Configuration (`Dashboard__Defaults__*`).** It needs a restart and shell access for what is a UI preference.
- **The Identity database.** It needs a migration for SQLite and one for Postgres, for one small row that fits
  the existing `runtime_settings` table.
