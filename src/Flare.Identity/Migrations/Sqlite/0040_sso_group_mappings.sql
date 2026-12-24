-- SSO group mappings (ADR-0292): a group reported by an SSO method grants a role, either on the
-- whole instance (ProjectId NULL) or in one project. Evaluated at every sign-in.
CREATE TABLE IF NOT EXISTS SsoGroupMappings
(
    Id TEXT PRIMARY KEY,
    Provider TEXT NOT NULL CHECK (Provider IN ('Entra', 'ActiveDirectory', 'Oidc', 'ReverseProxy')),
    GroupName TEXT NOT NULL,
    ProjectId TEXT NULL REFERENCES Projects (Id) ON DELETE CASCADE,
    Role TEXT NOT NULL CHECK (Role IN ('Admin', 'Member', 'Viewer')),
    CreatedAt TEXT NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS UX_SsoGroupMappings_Rule
    ON SsoGroupMappings (Provider, LOWER(GroupName), COALESCE(ProjectId, ''));
-- Who owns a membership: 'Manual' (an Admin added it) or 'Sso' (a mapping did). Sign-in sync only
-- ever changes 'Sso' rows, so every existing membership stays as it is.
ALTER TABLE ProjectMembers ADD COLUMN Source TEXT NOT NULL DEFAULT 'Manual' CHECK (Source IN ('Manual', 'Sso'));
