using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Api.Data;

#nullable disable

namespace Api.Migrations;

[DbContext(typeof(VoltDbContext))]
[Migration("202612080001_AddVaultAndAccessControl")]
public partial class AddVaultAndAccessControl : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "workspaces",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_workspaces", x => x.Id);
                table.ForeignKey("FK_workspaces_users_OwnerId", x => x.OwnerId, "users", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "secrets",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                Value = table.Column<string>(type: "text", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_secrets", x => x.Id);
                table.ForeignKey("FK_secrets_workspaces_WorkspaceId", x => x.WorkspaceId, "workspaces", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "audit_events",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                Action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                ObjectId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_audit_events", x => x.Id);
                table.ForeignKey("FK_audit_events_users_ActorId", x => x.ActorId, "users", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_audit_events_workspaces_WorkspaceId", x => x.WorkspaceId, "workspaces", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "secret_grants",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                SecretId = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_secret_grants", x => x.Id);
                table.ForeignKey("FK_secret_grants_secrets_SecretId", x => x.SecretId, "secrets", "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_secret_grants_users_UserId", x => x.UserId, "users", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_workspaces_OwnerId", table: "workspaces", column: "OwnerId");
        migrationBuilder.CreateIndex(name: "IX_secrets_WorkspaceId", table: "secrets", column: "WorkspaceId");
        migrationBuilder.CreateIndex(name: "IX_secret_grants_SecretId_UserId", table: "secret_grants", columns: new[] { "SecretId", "UserId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_secret_grants_UserId", table: "secret_grants", column: "UserId");
        migrationBuilder.CreateIndex(name: "IX_audit_events_ActorId", table: "audit_events", column: "ActorId");
        migrationBuilder.CreateIndex(name: "IX_audit_events_WorkspaceId_CreatedAt", table: "audit_events", columns: new[] { "WorkspaceId", "CreatedAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "secret_grants");
        migrationBuilder.DropTable(name: "audit_events");
        migrationBuilder.DropTable(name: "secrets");
        migrationBuilder.DropTable(name: "workspaces");
    }
}
