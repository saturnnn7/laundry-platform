using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Laundry.Telemetry.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialTelemetry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "telemetry");

            migrationBuilder.CreateTable(
                name: "device_events",
                schema: "telemetry",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    machine_id = table.Column<Guid>(type: "uuid", nullable: false),
                    boot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    device_ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_events", x => x.event_id);
                });

            migrationBuilder.CreateTable(
                name: "machine_states",
                schema: "telemetry",
                columns: table => new
                {
                    machine_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reported_online = table.Column<bool>(type: "boolean", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_device_ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    boot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false),
                    phase = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    step = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    program_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    remaining_sec = table.Column<int>(type: "integer", nullable: true),
                    door_closed = table.Column<bool>(type: "boolean", nullable: false),
                    locked = table.Column<bool>(type: "boolean", nullable: false),
                    vibration = table.Column<double>(type: "double precision", nullable: true),
                    current_a = table.Column<double>(type: "double precision", nullable: true),
                    temperature_c = table.Column<double>(type: "double precision", nullable: true),
                    fault_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_machine_states", x => x.machine_id);
                });

            migrationBuilder.CreateTable(
                name: "readings",
                schema: "telemetry",
                columns: table => new
                {
                    device_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    boot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false),
                    machine_id = table.Column<Guid>(type: "uuid", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    device_ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    phase = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    step = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    program_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    remaining_sec = table.Column<int>(type: "integer", nullable: true),
                    door_closed = table.Column<bool>(type: "boolean", nullable: false),
                    locked = table.Column<bool>(type: "boolean", nullable: false),
                    vibration = table.Column<double>(type: "double precision", nullable: true),
                    current_a = table.Column<double>(type: "double precision", nullable: true),
                    temperature_c = table.Column<double>(type: "double precision", nullable: true),
                    fault_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_readings", x => new { x.device_id, x.boot_id, x.seq });
                });

            migrationBuilder.CreateIndex(
                name: "ix_readings_received_at",
                schema: "telemetry",
                table: "readings",
                column: "received_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_events",
                schema: "telemetry");

            migrationBuilder.DropTable(
                name: "machine_states",
                schema: "telemetry");

            migrationBuilder.DropTable(
                name: "readings",
                schema: "telemetry");
        }
    }
}
