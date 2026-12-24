using System.Data.Common;
using Flare.Identity.Users;

namespace Flare.Identity.SsoGroups;

public sealed class DbSsoGroupMappingStore(IdentityDbConnectionFactory connectionFactory, TimeProvider timeProvider) : ISsoGroupMappingStore
{
    private const string Columns = "Id, Provider, GroupName, ProjectId, Role";

    public async Task<IReadOnlyList<SsoGroupMapping>> ListAsync(string? provider = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken);
        return await ListAsync(connection, provider, cancellationToken);
    }

    public async Task<SsoGroupMapping> CreateAsync(string provider, string groupName, Guid? projectId, UserRole role, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken);
        // Compared here because SQLite's LOWER() only folds ASCII; the unique index is the backstop for a race.
        var existing = await ListAsync(connection, provider, cancellationToken);
        if (existing.Any(m => m.ProjectId == projectId && string.Equals(m.GroupName, groupName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"'{groupName}' is already mapped there. Delete that mapping first to change its role.");
        }

        var mapping = new SsoGroupMapping(Guid.NewGuid(), provider, groupName, projectId, role);
        await using var command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO SsoGroupMappings ({Columns}, CreatedAt) VALUES (@id, @provider, @groupName, @projectId, @role, @createdAt)";
        command.AddParameter("@id", mapping.Id.ToString());
        command.AddParameter("@provider", provider);
        command.AddParameter("@groupName", groupName);
        command.AddParameter("@projectId", (object?)projectId?.ToString() ?? DBNull.Value);
        command.AddParameter("@role", role.ToString());
        command.AddParameter("@createdAt", timeProvider.GetUtcNow().ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return mapping;
    }

    public async Task<SsoGroupMapping?> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM SsoGroupMappings WHERE Id = @id RETURNING {Columns}";
        command.AddParameter("@id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<SsoMembershipChange>> SyncMembershipsAsync(
        Guid userId, IReadOnlyDictionary<Guid, UserRole> desired, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken);

        var current = new Dictionary<Guid, (UserRole Role, bool FromSso)>();
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = "SELECT ProjectId, Role, Source FROM ProjectMembers WHERE UserId = @userId";
            select.AddParameter("@userId", userId.ToString());
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                current[Guid.Parse(reader.GetString(0))] = (Enum.Parse<UserRole>(reader.GetString(1)), reader.GetString(2) == "Sso");
            }
        }

        var changes = new List<SsoMembershipChange>();
        foreach (var (projectId, (role, fromSso)) in current)
        {
            if (fromSso && !desired.ContainsKey(projectId)
                && await ExecuteAsync(connection, "DELETE FROM ProjectMembers WHERE ProjectId = @projectId AND UserId = @userId AND Source = 'Sso'", projectId, userId, null, cancellationToken))
            {
                changes.Add(new SsoMembershipChange(projectId, role, null));
            }
        }

        foreach (var (projectId, role) in desired)
        {
            var exists = current.TryGetValue(projectId, out var member);
            if (exists && (!member.FromSso || member.Role == role))
            {
                continue;
            }

            // SELECT ... FROM Projects: a project deleted since the rules were read inserts nothing.
            if (await ExecuteAsync(
                connection,
                """
                INSERT INTO ProjectMembers (ProjectId, UserId, Role, Source)
                SELECT Id, @userId, @role, 'Sso' FROM Projects WHERE Id = @projectId
                ON CONFLICT (ProjectId, UserId) DO UPDATE SET Role = excluded.Role WHERE ProjectMembers.Source = 'Sso'
                """,
                projectId, userId, role, cancellationToken))
            {
                changes.Add(new SsoMembershipChange(projectId, exists ? member.Role : null, role));
            }
        }

        return changes;
    }

    private static async Task<bool> ExecuteAsync(DbConnection connection, string sql, Guid projectId, Guid userId, UserRole? role, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.AddParameter("@projectId", projectId.ToString());
        command.AddParameter("@userId", userId.ToString());
        if (role is { } value)
        {
            command.AddParameter("@role", value.ToString());
        }

        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private static async Task<IReadOnlyList<SsoGroupMapping>> ListAsync(DbConnection connection, string? provider, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM SsoGroupMappings" + (provider is null ? "" : " WHERE Provider = @provider") + " ORDER BY Provider, GroupName, ProjectId";
        if (provider is not null)
        {
            command.AddParameter("@provider", provider);
        }

        var mappings = new List<SsoGroupMapping>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            mappings.Add(Read(reader));
        }

        return mappings;
    }

    private static SsoGroupMapping Read(DbDataReader reader) => new(
        Guid.Parse(reader.GetString(0)),
        reader.GetString(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3)),
        Enum.Parse<UserRole>(reader.GetString(4)));
}
