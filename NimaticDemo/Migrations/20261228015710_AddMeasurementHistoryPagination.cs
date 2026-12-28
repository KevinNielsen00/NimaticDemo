using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddMeasurementHistoryPagination : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Measurements_UnitId_MeasuredAt",
                table: "Measurements");

            migrationBuilder.CreateIndex(
                name: "IX_Measurements_UnitId_MeasuredAt_Id",
                table: "Measurements",
                columns: new[] { "UnitId", "MeasuredAt", "Id" },
                descending: new[] { false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Measurements_UnitId_MeasuredAt_Id",
                table: "Measurements");

            migrationBuilder.CreateIndex(
                name: "IX_Measurements_UnitId_MeasuredAt",
                table: "Measurements",
                columns: new[] { "UnitId", "MeasuredAt" });
        }
    }
}
