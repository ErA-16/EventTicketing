using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EventTicketing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformSettingsAndMainAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsMainAdmin",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PlatformSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    CommissionPercent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformSettings", x => x.Id);
                    table.CheckConstraint("CK_PlatformSettings_CommissionPercent_Range", "\"CommissionPercent\" >= 10 AND \"CommissionPercent\" <= 50");
                });

            migrationBuilder.InsertData(
                table: "PlatformSettings",
                columns: new[] { "Id", "CommissionPercent", "UpdatedAt", "UpdatedByUserId" },
                values: new object[] { 1, 10m, null, null });

            migrationBuilder.Sql(
                """
                UPDATE "AspNetUsers"
                SET "IsMainAdmin" = TRUE
                WHERE "Id" = (
                    SELECT u."Id"
                    FROM "AspNetUsers" u
                    INNER JOIN "AspNetUserRoles" ur ON ur."UserId" = u."Id"
                    INNER JOIN "AspNetRoles" r ON r."Id" = ur."RoleId"
                    WHERE r."Name" = 'Admin'
                    ORDER BY (
                        SELECT MIN(a."CreatedAt")
                        FROM "AdminAuditLogs" a
                        WHERE a."Action" = 'AdminBootstrap' AND a."TargetUserId" = u."Id"
                    ) NULLS LAST, u."Id"
                    LIMIT 1
                );
                """);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_IsMainAdmin",
                table: "AspNetUsers",
                column: "IsMainAdmin",
                unique: true,
                filter: "\"IsMainAdmin\" = true");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlatformSettings");

            migrationBuilder.DropIndex(
                name: "IX_AspNetUsers_IsMainAdmin",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "IsMainAdmin",
                table: "AspNetUsers");
        }
    }
}
