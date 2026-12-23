using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DeviceSimulator.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "mqtt_brokers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name_key = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, computedColumnSql: "lower(name)", stored: true),
                    host = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: false),
                    username = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    password_encrypted = table.Column<string>(type: "text", nullable: true),
                    use_tls = table.Column<bool>(type: "boolean", nullable: false),
                    allow_untrusted_certificate = table.Column<bool>(type: "boolean", nullable: false),
                    default_topic_prefix = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mqtt_brokers", x => x.id);
                    table.CheckConstraint("ck_mqtt_brokers_port", "port BETWEEN 1 AND 65535");
                });

            migrationBuilder.CreateTable(
                name: "seed_histories",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_seed_histories", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "energy_meters",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    voltage = table.Column<double>(type: "double precision", nullable: false),
                    running_current = table.Column<double>(type: "double precision", nullable: false),
                    standby_current = table.Column<double>(type: "double precision", nullable: false),
                    reversed = table.Column<bool>(type: "boolean", nullable: false),
                    state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    total_energy = table.Column<double>(type: "double precision", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    broker_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    topic_prefix = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    interval_ms = table.Column<int>(type: "integer", nullable: false),
                    publish_enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_energy_meters", x => x.id);
                    table.ForeignKey(
                        name: "fk_energy_meters_brokers_broker_id",
                        column: x => x.broker_id,
                        principalTable: "mqtt_brokers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "itri_devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    part_count = table.Column<int>(type: "integer", nullable: false),
                    runtime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    operation_time = table.Column<TimeSpan>(type: "interval", nullable: false),
                    program = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    active_alarm_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    broker_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    topic_prefix = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    interval_ms = table.Column<int>(type: "integer", nullable: false),
                    publish_enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_itri_devices", x => x.id);
                    table.ForeignKey(
                        name: "fk_itri_devices_brokers_broker_id",
                        column: x => x.broker_id,
                        principalTable: "mqtt_brokers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "plcs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    running = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    broker_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    topic_prefix = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    interval_ms = table.Column<int>(type: "integer", nullable: false),
                    publish_enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plcs", x => x.id);
                    table.ForeignKey(
                        name: "fk_plcs_mqtt_brokers_broker_id",
                        column: x => x.broker_id,
                        principalTable: "mqtt_brokers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "itri_alarm_logs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    alarm_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    level = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    message = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    raised_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_itri_alarm_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_itri_alarm_logs_itri_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "itri_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "cnc_states",
                columns: table => new
                {
                    plc_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    cycle_seconds = table.Column<double>(type: "double precision", nullable: false),
                    operation_seconds = table.Column<double>(type: "double precision", nullable: false),
                    part_count = table.Column<int>(type: "integer", nullable: false),
                    alarm_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cnc_states", x => x.plc_id);
                    table.ForeignKey(
                        name: "fk_cnc_states_plcs_plc_id",
                        column: x => x.plc_id,
                        principalTable: "plcs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plc_tags",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    plc_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    address = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    data_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    initial_value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    min_value = table.Column<decimal>(type: "numeric", nullable: false),
                    max_value = table.Column<decimal>(type: "numeric", nullable: false),
                    step_value = table.Column<decimal>(type: "numeric", nullable: false),
                    signal = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    current_value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plc_tags", x => x.id);
                    table.ForeignKey(
                        name: "fk_plc_tags_plcs_plc_id",
                        column: x => x.plc_id,
                        principalTable: "plcs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_energy_meters_broker_id_topic_prefix_name",
                table: "energy_meters",
                columns: new[] { "broker_id", "topic_prefix", "name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_itri_alarm_logs_device_id_raised_at",
                table: "itri_alarm_logs",
                columns: new[] { "device_id", "raised_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_itri_devices_broker_id_topic_prefix_name",
                table: "itri_devices",
                columns: new[] { "broker_id", "topic_prefix", "name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_mqtt_brokers_name_key",
                table: "mqtt_brokers",
                column: "name_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_plc_tags_plc_id_name",
                table: "plc_tags",
                columns: new[] { "plc_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_plcs_broker_id_topic_prefix_name",
                table: "plcs",
                columns: new[] { "broker_id", "topic_prefix", "name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cnc_states");

            migrationBuilder.DropTable(
                name: "energy_meters");

            migrationBuilder.DropTable(
                name: "itri_alarm_logs");

            migrationBuilder.DropTable(
                name: "plc_tags");

            migrationBuilder.DropTable(
                name: "seed_histories");

            migrationBuilder.DropTable(
                name: "itri_devices");

            migrationBuilder.DropTable(
                name: "plcs");

            migrationBuilder.DropTable(
                name: "mqtt_brokers");
        }
    }
}
