using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Sostavok.Api.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261210170000_CascadeAccountRefreshTokens")]
public partial class CascadeAccountRefreshTokens : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM "RefreshTokens" AS token
            WHERE NOT EXISTS (
                SELECT 1 FROM "AspNetUsers" AS account WHERE account."Id" = token."UserId"
            );
            """);

        migrationBuilder.AddForeignKey(
            name: "FK_RefreshTokens_AspNetUsers_UserId",
            table: "RefreshTokens",
            column: "UserId",
            principalTable: "AspNetUsers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropForeignKey(name: "FK_RefreshTokens_AspNetUsers_UserId", table: "RefreshTokens");
}
