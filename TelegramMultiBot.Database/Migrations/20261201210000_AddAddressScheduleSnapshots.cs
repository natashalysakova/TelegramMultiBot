using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TelegramMultiBot.Database.Migrations;

[DbContext(typeof(BoberDbContext))]
[Migration("20261201210000_AddAddressScheduleSnapshots")]
public partial class AddAddressScheduleSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "LastSentScheduleSnapshots",
            table: "AddressJobs",
            type: "longtext",
            nullable: true)
            .Annotation("MySql:CharSet", "utf8mb4");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "LastSentScheduleSnapshots", table: "AddressJobs");
    }
}
