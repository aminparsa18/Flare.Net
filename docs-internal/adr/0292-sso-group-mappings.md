# ADR-0292: SSO group mappings, applied at every sign-in

Status: Accepted

Date: 2026-12-24

Extends: [ADR-0123](0123-projects-team-scoping.md) (projects). Changes one rule all SSO methods shared: that
an account's role is taken from the identity provider at first sign-in only.

## Context

LDAP and reverse-proxy sign-in could map three groups to Flare's three roles. Entra and OpenID Connect matched
claim values against the literal names `Admin`, `Member` and `Viewer`, so an organization's own group names didn't
work. None of the four could put anyone in a project.

All of it ran once, when the account was created. Someone who left the admin group at the identity provider stayed
an Admin in Flare until a person noticed.

The Entra and OpenID Connect matching also never worked for the default claim, `roles`. The ASP.NET Core handler
renames that claim to a long URI while it validates the token, and Flare looked for the short name. Accounts got the
default role instead.

## Decision

**An Admin defines rules: a group at a sign-in method gives a role, on the whole instance or in one project. Every
sign-in applies them.**

- **Storage:** `SsoGroupMappings` in the Identity database (SQLite 0040, Postgres 0015). One table for all four
  methods, managed at `/api/settings/sso-group-mappings` (Admin-only) and on `/auth`.
- **Having a rule is the opt-in.** A method without instance-wide rules never changes the role of an existing
  account, exactly as before. With at least one, its groups decide the role at every sign-in: the highest matching
  rule wins, and no match gives what the method's own settings give (App Role, group DNs, default role). An upgrade
  therefore can't undo roles an Admin set by hand.
- **Memberships record who made them.** `ProjectMembers.Source` is `Manual` or `Sso`. Sign-in adds, changes and
  removes `Sso` rows only. Setting a member's role by hand turns the row into `Manual`. Existing rows are `Manual`.
- **Unknown groups are not "no groups".** With more than about 200 groups, Entra sends a pointer to Microsoft Graph
  instead of the list. A reverse proxy may have no groups header configured. Flare then changes nothing and logs a
  warning. A groups claim or header that is just absent counts as no groups, because providers commonly omit it when
  it's empty, and treating that as unknown would keep access that was taken away.
- **The last enabled Admin is never demoted,** the same guard the Users table has.
- **Changes are audited** as the person signing in, with actor kind `sso`. Sign-ins themselves still aren't.
- **The claim lookup accepts both names.** Turning the renaming off (`MapInboundClaims = false`) would be simpler,
  but it also changes which claim Entra accounts are keyed on, so every existing Entra user would get a second
  account.

## Consequences

- A group change reaches Flare at the person's next sign-in, not immediately. The upper bound is
  `Auth:SessionLifetime` (14 days by default). For urgent cases an Admin can sign the user out or disable them.
- Personal access tokens carry the account's current role, so they also change only at the next sign-in. An account
  that never signs in again keeps its tokens until an Admin disables it.
- Entra App Roles and an OpenID Connect `roles` claim now work as documented. New accounts can get `Admin` where they
  used to get the default role. Existing accounts keep their role.
- Rules match the name exactly, ignoring case. There are no patterns.

## Alternatives considered

- **Three more group fields on the Entra and OpenID Connect forms.** It fits the existing forms, but has no place for
  projects and allows one group per role.
- **A "sync roles" switch per method.** A second thing to get wrong: rules without the switch would do nothing.
- **Fetch Entra groups from Microsoft Graph on overage.** It needs an extra permission with admin consent and a stored
  token. Limiting the claim to groups assigned to the application, or using App Roles, solves it in Entra.
- **SCIM.** It would push changes immediately and handle people who leave, but it's a whole provisioning API. Rules
  don't get in its way.

## Related documentation

- [How-to: Map SSO groups to roles and projects](../../docs/how-to/admin/map-sso-groups.md)
