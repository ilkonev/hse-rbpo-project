namespace Api.Data.Entities;

public sealed class AuditEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public required Workspace Workspace { get; init; }
    public Guid ActorId { get; init; }
    public required User Actor { get; init; }
    public required string Action { get; init; }
    public Guid ObjectId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
