using Microsoft.EntityFrameworkCore;
using Api.Data.Entities;

namespace Api.Data;

public sealed class VoltDbContext(DbContextOptions<VoltDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<VaultSecret> Secrets => Set<VaultSecret>();
    public DbSet<SecretGrant> SecretGrants => Set<SecretGrant>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var user = modelBuilder.Entity<User>();
        user.ToTable("users");
        user.HasKey(item => item.Id);
        user.Property(item => item.Email).HasMaxLength(320).IsRequired();
        user.HasIndex(item => item.Email).IsUnique();
        user.Property(item => item.DisplayName).HasMaxLength(80).IsRequired();
        user.Property(item => item.PasswordHash).IsRequired();
        user.Property(item => item.CreatedAt).IsRequired();

        var workspace = modelBuilder.Entity<Workspace>();
        workspace.ToTable("workspaces");
        workspace.HasKey(item => item.Id);
        workspace.Property(item => item.Name).HasMaxLength(120).IsRequired();
        workspace.Property(item => item.CreatedAt).IsRequired();
        workspace.HasOne(item => item.Owner).WithMany().HasForeignKey(item => item.OwnerId).OnDelete(DeleteBehavior.Cascade);
        workspace.HasIndex(item => item.OwnerId);

        var secret = modelBuilder.Entity<VaultSecret>();
        secret.ToTable("secrets");
        secret.HasKey(item => item.Id);
        secret.Property(item => item.Name).HasMaxLength(120).IsRequired();
        secret.Property(item => item.Description).HasMaxLength(1000);
        secret.Property(item => item.Value).IsRequired();
        secret.Property(item => item.CreatedAt).IsRequired();
        secret.Property(item => item.UpdatedAt).IsRequired();
        secret.HasOne(item => item.Workspace).WithMany().HasForeignKey(item => item.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        secret.HasIndex(item => item.WorkspaceId);

        var grant = modelBuilder.Entity<SecretGrant>();
        grant.ToTable("secret_grants");
        grant.HasKey(item => item.Id);
        grant.Property(item => item.CreatedAt).IsRequired();
        grant.HasOne(item => item.Secret).WithMany().HasForeignKey(item => item.SecretId).OnDelete(DeleteBehavior.Cascade);
        grant.HasOne(item => item.User).WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
        grant.HasIndex(item => new { item.SecretId, item.UserId }).IsUnique();

        var audit = modelBuilder.Entity<AuditEvent>();
        audit.ToTable("audit_events");
        audit.HasKey(item => item.Id);
        audit.Property(item => item.Action).HasMaxLength(40).IsRequired();
        audit.Property(item => item.CreatedAt).IsRequired();
        audit.HasOne(item => item.Workspace).WithMany().HasForeignKey(item => item.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        audit.HasOne(item => item.Actor).WithMany().HasForeignKey(item => item.ActorId).OnDelete(DeleteBehavior.Restrict);
        audit.HasIndex(item => new { item.WorkspaceId, item.CreatedAt });
    }
}
