using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddMqttDeviceTelemetry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "NetworkRegistrationSeconds",
                table: "Measurements",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NextSleepSeconds",
                table: "Measurements",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RunMode",
                table: "Measurements",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SignalQuality",
                table: "Measurements",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "UnitDeviceStates",
                columns: table => new
                {
                    UnitId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FirmwareEpoch = table.Column<int>(type: "integer", nullable: true),
                    RunMode = table.Column<int>(type: "integer", nullable: true),
                    NextSleepSeconds = table.Column<int>(type: "integer", nullable: true),
                    ModeConfiguration = table.Column<string>(type: "jsonb", nullable: true),
                    ModeConfigurationReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TimingConfiguration = table.Column<string>(type: "jsonb", nullable: true),
                    TimingConfigurationReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastPayload = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitDeviceStates", x => x.UnitId);
                    table.ForeignKey(
                        name: "FK_UnitDeviceStates_Units_UnitId",
                        column: x => x.UnitId,
                        principalTable: "Units",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UnitDeviceStates");

            migrationBuilder.DropColumn(
                name: "NetworkRegistrationSeconds",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "NextSleepSeconds",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "RunMode",
                table: "Measurements");

            migrationBuilder.DropColumn(
                name: "SignalQuality",
                table: "Measurements");
        }
    }
}
