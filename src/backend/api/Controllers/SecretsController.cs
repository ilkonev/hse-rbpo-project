using System.Security.Claims;
using Api.Controllers.Contracts;
using Api.Data;
using Api.Data.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SecretsController(VoltDbContext db, Api.Services.SecretValueProtector protector) : ControllerBase
{
    [HttpGet("api/workspaces/{workspaceId:guid}/secrets")]
    public async Task<IActionResult> List(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var workspace = await db.Workspaces.SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace is null) return NotFound();

        var secrets = await db.Secrets.AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId &&
                (workspace.OwnerId == userId || db.SecretGrants.Any(grant => grant.SecretId == item.Id && grant.UserId == userId)))
            .Select(item => new SecretSummaryResponse(item.Id, item.WorkspaceId, item.Name, item.Description, item.CreatedAt, item.UpdatedAt))
            .ToListAsync(cancellationToken);
        if (workspace.OwnerId != userId && secrets.Count == 0 && !await db.SecretGrants.AnyAsync(item => item.UserId == userId && item.Secret.WorkspaceId == workspaceId, cancellationToken))
            return NotFound();
        return Ok(secrets);
    }

    [HttpPost("api/workspaces/{workspaceId:guid}/secrets")]
    public async Task<IActionResult> Create(Guid workspaceId, CreateSecretRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var workspace = await db.Workspaces.SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace is null) return NotFound();
        if (workspace.OwnerId != userId) return Forbid();
        var actor = await db.Users.SingleAsync(item => item.Id == userId, cancellationToken);
        var secret = new VaultSecret
        {
            WorkspaceId = workspace.Id, Workspace = workspace, Name = request.Name.Trim(),
            Description = NormalizeDescription(request.Description), Value = protector.Protect(request.Value)
        };
        db.Secrets.Add(secret);
        AddAudit(workspace, actor, "secret.created", secret.Id);
        await db.SaveChangesAsync(cancellationToken);
        return Created($"/api/secrets/{secret.Id}", ToResponse(secret));
    }

    [HttpGet("api/secrets/{secretId:guid}")]
    public async Task<IActionResult> Get(Guid secretId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var secret = await db.Secrets.Include(item => item.Workspace).SingleOrDefaultAsync(item => item.Id == secretId, cancellationToken);
        if (secret is null || !await CanReadAsync(secret, userId, cancellationToken)) return NotFound();
        var actor = await db.Users.SingleAsync(item => item.Id == userId, cancellationToken);
        AddAudit(secret.Workspace, actor, "secret.read", secret.Id);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(secret));
    }

    [HttpPut("api/secrets/{secretId:guid}")]
    public async Task<IActionResult> Update(Guid secretId, UpdateSecretRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var secret = await db.Secrets.Include(item => item.Workspace).SingleOrDefaultAsync(item => item.Id == secretId, cancellationToken);
        if (secret is null) return NotFound();
        if (secret.Workspace.OwnerId != userId)
            return await HasGrantAsync(secret.Id, userId, cancellationToken) ? Forbid() : NotFound();
        secret.Name = request.Name.Trim();
        secret.Description = NormalizeDescription(request.Description);
        secret.Value = protector.Protect(request.Value);
        secret.UpdatedAt = DateTimeOffset.UtcNow;
        AddAudit(secret.Workspace, await db.Users.SingleAsync(item => item.Id == userId, cancellationToken), "secret.updated", secret.Id);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(secret));
    }

    [HttpDelete("api/secrets/{secretId:guid}")]
    public async Task<IActionResult> Delete(Guid secretId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var secret = await db.Secrets.Include(item => item.Workspace).SingleOrDefaultAsync(item => item.Id == secretId, cancellationToken);
        if (secret is null) return NotFound();
        if (secret.Workspace.OwnerId != userId)
            return await HasGrantAsync(secret.Id, userId, cancellationToken) ? Forbid() : NotFound();
        AddAudit(secret.Workspace, await db.Users.SingleAsync(item => item.Id == userId, cancellationToken), "secret.deleted", secret.Id);
        db.Secrets.Remove(secret);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpGet("api/secrets/{secretId:guid}/readers")]
    public async Task<IActionResult> ListReaders(Guid secretId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var secret = await db.Secrets.Include(item => item.Workspace).SingleOrDefaultAsync(item => item.Id == secretId, cancellationToken);
        if (secret is null) return NotFound();
        if (secret.Workspace.OwnerId != userId) return Forbid();
        var readers = await db.SecretGrants.AsNoTracking().Where(item => item.SecretId == secretId)
            .OrderBy(item => item.CreatedAt)
            .Select(item => new ReaderResponse(item.UserId, item.User.Email, item.CreatedAt))
            .ToListAsync(cancellationToken);
        return Ok(readers);
    }

    [HttpPost("api/secrets/{secretId:guid}/readers")]
    public async Task<IActionResult> GrantReader(Guid secretId, GrantReaderRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var secret = await db.Secrets.Include(item => item.Workspace).SingleOrDefaultAsync(item => item.Id == secretId, cancellationToken);
        if (secret is null) return NotFound();
        if (secret.Workspace.OwnerId != userId) return Forbid();
        var email = request.Email.Trim().ToLowerInvariant();
        var reader = await db.Users.SingleOrDefaultAsync(item => item.Email == email, cancellationToken);
        if (reader is null) return NotFound(new { message = "Пользователь не найден." });
        if (reader.Id == userId) return BadRequest(new { message = "Владелец уже имеет доступ к секрету." });
        if (await HasGrantAsync(secretId, reader.Id, cancellationToken)) return Conflict(new { message = "Доступ уже выдан." });

        db.SecretGrants.Add(new SecretGrant { SecretId = secret.Id, Secret = secret, UserId = reader.Id, User = reader });
        AddAudit(secret.Workspace, await db.Users.SingleAsync(item => item.Id == userId, cancellationToken), "access.granted", secret.Id);
        await db.SaveChangesAsync(cancellationToken);
        return StatusCode(StatusCodes.Status201Created, new ReaderResponse(reader.Id, reader.Email, DateTimeOffset.UtcNow));
    }

    [HttpDelete("api/secrets/{secretId:guid}/readers/{readerId:guid}")]
    public async Task<IActionResult> RevokeReader(Guid secretId, Guid readerId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var secret = await db.Secrets.Include(item => item.Workspace).SingleOrDefaultAsync(item => item.Id == secretId, cancellationToken);
        if (secret is null) return NotFound();
        if (secret.Workspace.OwnerId != userId) return Forbid();
        var grant = await db.SecretGrants.SingleOrDefaultAsync(item => item.SecretId == secretId && item.UserId == readerId, cancellationToken);
        if (grant is null) return NotFound();
        db.SecretGrants.Remove(grant);
        AddAudit(secret.Workspace, await db.Users.SingleAsync(item => item.Id == userId, cancellationToken), "access.revoked", secret.Id);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpGet("api/workspaces/{workspaceId:guid}/audit")]
    public async Task<IActionResult> Audit(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var workspace = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace is null) return NotFound();
        if (workspace.OwnerId != userId) return Forbid();
        var events = await db.AuditEvents.AsNoTracking().Where(item => item.WorkspaceId == workspaceId)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new AuditEventResponse(item.Id, item.Action, item.ObjectId, item.ActorId, item.CreatedAt))
            .Take(200).ToListAsync(cancellationToken);
        return Ok(events);
    }

    private async Task<bool> CanReadAsync(VaultSecret secret, Guid userId, CancellationToken cancellationToken) =>
        secret.Workspace.OwnerId == userId || await HasGrantAsync(secret.Id, userId, cancellationToken);

    private Task<bool> HasGrantAsync(Guid secretId, Guid userId, CancellationToken cancellationToken) =>
        db.SecretGrants.AnyAsync(item => item.SecretId == secretId && item.UserId == userId, cancellationToken);

    private void AddAudit(Workspace workspace, User actor, string action, Guid objectId) =>
        db.AuditEvents.Add(new AuditEvent { WorkspaceId = workspace.Id, Workspace = workspace, ActorId = actor.Id, Actor = actor, Action = action, ObjectId = objectId });

    private bool TryGetUserId(out Guid userId) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
    private static string? NormalizeDescription(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private SecretResponse ToResponse(VaultSecret item) => new(item.Id, item.WorkspaceId, item.Name, item.Description, protector.Unprotect(item.Value), item.CreatedAt, item.UpdatedAt);
}
