using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Api.Data;

#nullable disable

namespace Api.Migrations;

[DbContext(typeof(VoltDbContext))]
partial class VoltDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "8.0.11");
        modelBuilder.HasAnnotation("Relational:MaxIdentifierLength", 63);
        modelBuilder.Entity("Api.Data.Entities.User", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            entity.Property<string>("DisplayName").IsRequired().HasMaxLength(80).HasColumnType("character varying(80)");
            entity.Property<string>("Email").IsRequired().HasMaxLength(320).HasColumnType("character varying(320)");
            entity.Property<string>("PasswordHash").IsRequired().HasColumnType("text");
            entity.HasKey("Id");
            entity.HasIndex("Email").IsUnique();
            entity.ToTable("users");
        });
        modelBuilder.Entity("Api.Data.Entities.Workspace", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            entity.Property<string>("Name").IsRequired().HasMaxLength(120).HasColumnType("character varying(120)");
            entity.Property<Guid>("OwnerId").HasColumnType("uuid");
            entity.HasKey("Id");
            entity.HasIndex("OwnerId");
            entity.ToTable("workspaces");
        });
        modelBuilder.Entity("Api.Data.Entities.VaultSecret", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            entity.Property<string>("Description").HasMaxLength(1000).HasColumnType("character varying(1000)");
            entity.Property<string>("Name").IsRequired().HasMaxLength(120).HasColumnType("character varying(120)");
            entity.Property<DateTimeOffset>("UpdatedAt").HasColumnType("timestamp with time zone");
            entity.Property<string>("Value").IsRequired().HasColumnType("text");
            entity.Property<Guid>("WorkspaceId").HasColumnType("uuid");
            entity.HasKey("Id");
            entity.HasIndex("WorkspaceId");
            entity.ToTable("secrets");
        });
        modelBuilder.Entity("Api.Data.Entities.SecretGrant", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            entity.Property<Guid>("SecretId").HasColumnType("uuid");
            entity.Property<Guid>("UserId").HasColumnType("uuid");
            entity.HasKey("Id");
            entity.HasIndex("SecretId", "UserId").IsUnique();
            entity.HasIndex("UserId");
            entity.ToTable("secret_grants");
        });
        modelBuilder.Entity("Api.Data.Entities.AuditEvent", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            entity.Property<string>("Action").IsRequired().HasMaxLength(40).HasColumnType("character varying(40)");
            entity.Property<Guid>("ActorId").HasColumnType("uuid");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            entity.Property<Guid>("ObjectId").HasColumnType("uuid");
            entity.Property<Guid>("WorkspaceId").HasColumnType("uuid");
            entity.HasKey("Id");
            entity.HasIndex("ActorId");
            entity.HasIndex("WorkspaceId", "CreatedAt");
            entity.ToTable("audit_events");
        });
        modelBuilder.Entity("Api.Data.Entities.Workspace", entity =>
        {
            entity.HasOne("Api.Data.Entities.User", "Owner").WithMany().HasForeignKey("OwnerId").OnDelete(DeleteBehavior.Cascade).IsRequired();
            entity.Navigation("Owner").IsRequired();
        });
        modelBuilder.Entity("Api.Data.Entities.VaultSecret", entity =>
        {
            entity.HasOne("Api.Data.Entities.Workspace", "Workspace").WithMany().HasForeignKey("WorkspaceId").OnDelete(DeleteBehavior.Cascade).IsRequired();
            entity.Navigation("Workspace").IsRequired();
        });
        modelBuilder.Entity("Api.Data.Entities.SecretGrant", entity =>
        {
            entity.HasOne("Api.Data.Entities.VaultSecret", "Secret").WithMany().HasForeignKey("SecretId").OnDelete(DeleteBehavior.Cascade).IsRequired();
            entity.HasOne("Api.Data.Entities.User", "User").WithMany().HasForeignKey("UserId").OnDelete(DeleteBehavior.Cascade).IsRequired();
            entity.Navigation("Secret").IsRequired();
            entity.Navigation("User").IsRequired();
        });
        modelBuilder.Entity("Api.Data.Entities.AuditEvent", entity =>
        {
            entity.HasOne("Api.Data.Entities.User", "Actor").WithMany().HasForeignKey("ActorId").OnDelete(DeleteBehavior.Restrict).IsRequired();
            entity.HasOne("Api.Data.Entities.Workspace", "Workspace").WithMany().HasForeignKey("WorkspaceId").OnDelete(DeleteBehavior.Cascade).IsRequired();
            entity.Navigation("Actor").IsRequired();
            entity.Navigation("Workspace").IsRequired();
        });
    }
}
