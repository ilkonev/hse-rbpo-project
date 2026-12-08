namespace Api.Data.Entities;

public sealed class VaultSecret
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public required Workspace Workspace { get; init; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public required string Value { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
