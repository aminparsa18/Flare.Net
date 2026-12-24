# How to map SSO groups to roles and projects

Give everyone in a group from your identity provider a role in Flare, on the whole instance or in one [project](organize-teams-with-projects.md). Flare applies the mappings each time someone signs in, so access follows the group.

This works with all four external sign-in methods. Set one up first: see [Configure authentication](configure-authentication.md).

## Before you start

Keep a local Admin account that you can sign in with. If a mapping is wrong, that account is how you fix it.

## Make your provider send groups

| Method | What Flare reads | What to enter as the group |
|---|---|---|
| Microsoft Entra ID | The token's `groups` and `roles` claims | The group's **Object ID**, or the **Value** of an App Role |
| Active Directory | `memberOf`, including nested groups on Microsoft AD | The group's full DN |
| OpenID Connect | The claim set as **Role claim name** | The value exactly as your provider sends it |
| Reverse proxy | The header set as **Groups header name** | The group name in that header |

- **Entra ID** sends no groups by default. In the app registration, open **Token configuration > Add groups claim** and choose **Groups assigned to the application**. The other choices include every group a person is in, and above about 200 Entra leaves the list out.
- **OpenID Connect** providers must put the claim in the ID token. Flare doesn't call the UserInfo endpoint. Some need an extra scope: add it under **Scopes**. Keycloak's group mapper sends full paths such as `/payments` unless you turn off **Full group path**.

## Add a mapping

1. Sign in as a global Admin, open `/auth` and find **SSO group mappings**.
2. Choose the sign-in method and enter the group.
3. Choose **Whole instance** or a project, then the role.
4. Select **Add mapping**.

To change a mapping, delete it and add it again. The same rules are available at `GET`, `POST` and `DELETE /api/settings/sso-group-mappings`.

A person in several mapped groups gets the highest role for each project and for the instance. Group names match exactly, ignoring case.

## What a sign-in changes

- **Project mappings** add the person to the project, change their role there, and remove them when they leave the group. Members you added by hand are never changed. A member from a mapping has an **SSO** badge in the project's **Members** list; changing their role there makes the membership manual.
- **Whole-instance mappings** take over the account's role for that sign-in method. From the first one on, every sign-in sets the role from the groups, and a role set in the Users table lasts only until the next sign-in. Someone in no mapped group gets the method's default role.
- **Without whole-instance mappings**, the role is set at first sign-in and then managed in the Users table.

A project role can't raise the instance role: a global Viewer can't edit even as a project Member.

Every change of access is in the [audit log](configure-authentication.md#audit-log), marked **via SSO**.

## Take access away now

Mappings apply at sign-in, so someone removed from a group keeps their access until their session ends, 14 days by default (`Auth:SessionLifetime`). To apply the change now, end their sessions with `POST /api/users/{id}/sign-out` (Admin-only). To block them completely, disable the account in the Users table, which also stops their personal access tokens.

## If a mapping doesn't apply

- **The person hasn't signed in again.** Ask them to sign out and in.
- **The group doesn't match.** Compare it with what the provider sends. For Entra it's the Object ID, not the display name.
- **Flare didn't get the groups.** The `Flare.Api` log then has a warning that the method `did not report the groups`, and access stays as it was. For Entra, limit the claim to groups assigned to the application. For a reverse proxy, set **Groups header name**.
- **They are the last enabled Admin.** Flare doesn't demote the last one and logs a warning.
