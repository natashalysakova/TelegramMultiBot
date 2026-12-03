using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TelegramMultiBot.Database.Migrations;

[DbContext(typeof(BoberDbContext))]
[Migration("20261203100000_AddAllGroupsScheduleComparisonSnapshot")]
public partial class AddAllGroupsScheduleComparisonSnapshot : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PreviousAllGroupsScheduleSnapshot", table: "ElectricityGroups", type: "longtext", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "PreviousAllGroupsScheduleSnapshot", table: "ElectricityGroups");
    }
}
