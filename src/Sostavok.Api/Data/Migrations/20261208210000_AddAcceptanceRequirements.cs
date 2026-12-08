using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Sostavok.Api.Data;

#nullable disable

namespace Sostavok.Api.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261208210000_AddAcceptanceRequirements")]
public partial class AddAcceptanceRequirements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ScanCount", table: "History", type: "integer", nullable: false, defaultValue: 1);

        migrationBuilder.CreateTable(
            name: "RefreshTokens",
            columns: table => new
            {
                TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                FamilyId = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_RefreshTokens", x => x.TokenHash));

        migrationBuilder.CreateIndex(name: "IX_RefreshTokens_FamilyId", table: "RefreshTokens", column: "FamilyId");
        migrationBuilder.CreateIndex(name: "IX_RefreshTokens_UserId", table: "RefreshTokens", column: "UserId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "RefreshTokens");
        migrationBuilder.DropColumn(name: "ScanCount", table: "History");
    }
}
