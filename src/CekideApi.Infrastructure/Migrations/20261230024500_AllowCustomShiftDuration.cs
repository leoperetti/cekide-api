using CekideApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CekideApi.Infrastructure.Migrations;

[DbContext(typeof(CekideDbContext))]
[Migration("20261230024500_AllowCustomShiftDuration")]
public partial class AllowCustomShiftDuration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_gym_shifts_duration",
            table: "gym_shifts");

        migrationBuilder.AddCheckConstraint(
            name: "CK_gym_shifts_duration",
            table: "gym_shifts",
            sql: "ends_at > starts_at");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_gym_shifts_duration",
            table: "gym_shifts");

        migrationBuilder.AddCheckConstraint(
            name: "CK_gym_shifts_duration",
            table: "gym_shifts",
            sql: "ends_at > starts_at AND DATEDIFF(MINUTE, starts_at, ends_at) = 60");
    }
}
