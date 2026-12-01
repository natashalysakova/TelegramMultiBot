using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TelegramMultiBot.Database.Migrations;

[DbContext(typeof(BoberDbContext))]
[Migration("20261201223000_AddScheduleImageCoverage")]
public partial class AddScheduleImageCoverage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "LastScheduleDay",
            table: "ElectricityHistory",
            type: "bigint",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "LastScheduleDay", table: "ElectricityHistory");
    }
}
