using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Sostavok.Api.Data;

#nullable disable

namespace Sostavok.Api.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261209210000_AddRequestRateLimits")]
public partial class AddRequestRateLimits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RequestRateLimits",
            columns: table => new
            {
                Key = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                WindowStartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Count = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_RequestRateLimits", x => x.Key));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "RequestRateLimits");
}
