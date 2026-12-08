namespace Api.Data.Entities;

public sealed class SecretGrant
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SecretId { get; init; }
    public required VaultSecret Secret { get; init; }
    public Guid UserId { get; init; }
    public required User User { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
