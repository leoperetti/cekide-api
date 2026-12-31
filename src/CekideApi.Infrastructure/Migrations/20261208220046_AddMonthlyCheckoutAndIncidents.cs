using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CekideApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMonthlyCheckoutAndIncidents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "monthly_checkout_attempts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    student_id = table.Column<int>(type: "int", nullable: false),
                    period = table.Column<string>(type: "char(7)", unicode: false, fixedLength: true, maxLength: 7, nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    authcraft_attempt_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    checkout_url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    state = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    recovery_status = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    last_verified_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    block_status = table.Column<string>(type: "nvarchar(15)", maxLength: 15, nullable: false),
                    blocked_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    applied_provider_payment_id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    acknowledgement_status = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    next_attempt_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    failure_started_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    consecutive_failures = table.Column<int>(type: "int", nullable: false),
                    acknowledged_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    acknowledgement_conflict = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_monthly_checkout_attempts", x => x.id);
                    table.CheckConstraint("CK_monthly_checkout_attempts_amount", "amount > 0");
                    table.CheckConstraint("CK_monthly_checkout_attempts_currency", "LEN(currency) = 3 AND currency = UPPER(currency)");
                    table.ForeignKey(
                        name: "FK_monthly_checkout_attempts_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payment_incidents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    student_id = table.Column<int>(type: "int", nullable: false),
                    period = table.Column<string>(type: "char(7)", unicode: false, fixedLength: true, maxLength: 7, nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    provider_payment_id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    identity_key = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    reason = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    status = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    refunded_amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    evidence = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    resolved_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    resolved_by = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    resolution_note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_incidents", x => x.id);
                    table.CheckConstraint("CK_payment_incidents_amount", "amount > 0");
                    table.CheckConstraint("CK_payment_incidents_refund", "refunded_amount IS NULL OR refunded_amount >= 0 AND refunded_amount <= amount");
                    table.ForeignKey(
                        name: "FK_payment_incidents_monthly_checkout_attempts_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "monthly_checkout_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_payment_incidents_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payment_incident_verifications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    incident_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    actor = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    provider_payment_id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    external_reference = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    outcome = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    evidence = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    status = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    verified_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_incident_verifications", x => x.id);
                    table.ForeignKey(
                        name: "FK_payment_incident_verifications_monthly_checkout_attempts_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "monthly_checkout_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_payment_incident_verifications_payment_incidents_incident_id",
                        column: x => x.incident_id,
                        principalTable: "payment_incidents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_monthly_checkout_attempts_authcraft_attempt_id",
                table: "monthly_checkout_attempts",
                column: "authcraft_attempt_id",
                unique: true,
                filter: "[authcraft_attempt_id] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_monthly_checkout_attempts_next_attempt_at",
                table: "monthly_checkout_attempts",
                column: "next_attempt_at");

            migrationBuilder.CreateIndex(
                name: "IX_monthly_checkout_attempts_student_id_period",
                table: "monthly_checkout_attempts",
                columns: new[] { "student_id", "period" },
                unique: true,
                filter: "[state] IN ('Creating', 'Open', 'Approved', 'CreationUnknown', 'Review')");

            migrationBuilder.CreateIndex(
                name: "IX_payment_incident_verifications_attempt_id",
                table: "payment_incident_verifications",
                column: "attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_payment_incident_verifications_incident_id",
                table: "payment_incident_verifications",
                column: "incident_id");

            migrationBuilder.CreateIndex(
                name: "IX_payment_incidents_attempt_id",
                table: "payment_incidents",
                column: "attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_payment_incidents_identity_key",
                table: "payment_incidents",
                column: "identity_key",
                unique: true,
                filter: "[status] = 'Open'");

            migrationBuilder.CreateIndex(
                name: "IX_payment_incidents_status_created_at_id",
                table: "payment_incidents",
                columns: new[] { "status", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_payment_incidents_student_id",
                table: "payment_incidents",
                column: "student_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payment_incident_verifications");

            migrationBuilder.DropTable(
                name: "payment_incidents");

            migrationBuilder.DropTable(
                name: "monthly_checkout_attempts");
        }
    }
}
