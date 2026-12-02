using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TelegramMultiBot.Database.Migrations;

[DbContext(typeof(BoberDbContext))]
[Migration("20261202100000_AddScheduleComparisonSnapshots")]
public partial class AddScheduleComparisonSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ScheduleSnapshot", table: "ElectricityGroups", type: "longtext", nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "PreviousScheduleSnapshot", table: "ElectricityGroups", type: "longtext", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ScheduleSnapshot", table: "ElectricityGroups");
        migrationBuilder.DropColumn(name: "PreviousScheduleSnapshot", table: "ElectricityGroups");
    }
}
