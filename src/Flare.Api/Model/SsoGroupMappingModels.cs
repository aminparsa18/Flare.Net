using Flare.Identity.SsoGroups;
using Flare.Identity.Users;

namespace Flare.Api.Model;

/// <summary>One SSO group mapping rule (ADR-0292). <c>ProjectId</c> null means the role applies to the whole instance.</summary>
public sealed record SsoGroupMappingDto
{
    public Guid Id { get; init; }

    /// <summary><c>Entra</c>, <c>ActiveDirectory</c>, <c>Oidc</c> or <c>ReverseProxy</c>.</summary>
    public string Provider { get; init; } = "";
    public string GroupName { get; init; } = "";
    public Guid? ProjectId { get; init; }
    public UserRole Role { get; init; } = UserRole.Viewer;
}

public sealed record SsoGroupMappingListResponse
{
    public required IReadOnlyList<SsoGroupMappingDto> Mappings { get; init; }
}

public static class SsoGroupMappingModelExtensions
{
    public static SsoGroupMappingDto ToDto(this SsoGroupMapping m) =>
        new() { Id = m.Id, Provider = m.Provider, GroupName = m.GroupName, ProjectId = m.ProjectId, Role = m.Role };

    /// <summary>Null when valid, otherwise a message for a 400.</summary>
    public static string? Validate(this SsoGroupMappingDto dto)
    {
        if (!SsoGroupProviders.All.Contains(dto.Provider))
        {
            return $"Provider must be one of: {string.Join(", ", SsoGroupProviders.All)}.";
        }

        return string.IsNullOrWhiteSpace(dto.GroupName) || dto.GroupName.Trim().Length > 512
            ? "Group is required and at most 512 characters."
            : null;
    }
}
