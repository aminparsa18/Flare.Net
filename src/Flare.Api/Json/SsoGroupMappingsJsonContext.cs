using System.Text.Json.Serialization;
using Flare.Api.Model;

namespace Flare.Api.Json;

/// <summary>Source-generated JSON contract for <see cref="Endpoints.SsoGroupMappingEndpoints"/> - camelCase, string enums.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(SsoGroupMappingDto))]
[JsonSerializable(typeof(SsoGroupMappingListResponse))]
public sealed partial class SsoGroupMappingsJsonContext : JsonSerializerContext;
