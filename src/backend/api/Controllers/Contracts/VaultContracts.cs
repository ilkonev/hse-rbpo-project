using System.ComponentModel.DataAnnotations;

namespace Api.Controllers.Contracts;

public sealed class CreateWorkspaceRequest
{
    [Required, StringLength(120, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;
}

public sealed class CreateSecretRequest
{
    [Required, StringLength(120, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;

    [StringLength(1000)]
    public string? Description { get; init; }

    [Required, StringLength(8192, MinimumLength = 1)]
    public string Value { get; init; } = string.Empty;
}

public sealed class UpdateSecretRequest
{
    [Required, StringLength(120, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;

    [StringLength(1000)]
    public string? Description { get; init; }

    [Required, StringLength(8192, MinimumLength = 1)]
    public string Value { get; init; } = string.Empty;
}

public sealed class GrantReaderRequest
{
    [Required, EmailAddress, StringLength(320)]
    public string Email { get; init; } = string.Empty;
}

public sealed record WorkspaceResponse(Guid Id, string Name, string Role, DateTimeOffset CreatedAt);
public sealed record SecretSummaryResponse(Guid Id, Guid WorkspaceId, string Name, string? Description, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record SecretResponse(Guid Id, Guid WorkspaceId, string Name, string? Description, string Value, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record ReaderResponse(Guid UserId, string Email, DateTimeOffset GrantedAt);
public sealed record AuditEventResponse(Guid Id, string Action, Guid ObjectId, Guid ActorId, DateTimeOffset CreatedAt);
