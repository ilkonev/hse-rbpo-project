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
[Route("api/workspaces")]
public sealed class WorkspacesController(VoltDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var owned = await db.Workspaces.AsNoTracking()
            .Where(item => item.OwnerId == userId)
            .Select(item => new WorkspaceResponse(item.Id, item.Name, "owner", item.CreatedAt))
            .ToListAsync(cancellationToken);
        var shared = await db.SecretGrants.AsNoTracking()
            .Where(item => item.UserId == userId)
            .Select(item => new WorkspaceResponse(item.Secret.Workspace.Id, item.Secret.Workspace.Name, "reader", item.Secret.Workspace.CreatedAt))
            .Distinct()
            .ToListAsync(cancellationToken);
        return Ok(owned.Concat(shared).DistinctBy(item => item.Id));
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateWorkspaceRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var owner = await db.Users.SingleOrDefaultAsync(item => item.Id == userId, cancellationToken);
        if (owner is null) return Unauthorized();
        var workspace = new Workspace { Name = request.Name.Trim(), OwnerId = userId, Owner = owner };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync(cancellationToken);
        return Created($"/api/workspaces/{workspace.Id}", new WorkspaceResponse(workspace.Id, workspace.Name, "owner", workspace.CreatedAt));
    }

    private bool TryGetUserId(out Guid userId) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
}
