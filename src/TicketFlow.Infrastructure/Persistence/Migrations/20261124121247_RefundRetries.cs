using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TicketFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RefundRetries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_reservations_refund_not_issued",
                table: "reservations");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextRefundAttemptAt",
                table: "reservations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RefundAttempts",
                table: "reservations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancellationCompletedAt",
                table: "events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_reservations_refund_not_issued",
                table: "reservations",
                column: "RefundedAt",
                filter: "\"Status\" = 'Refunded' AND \"PaymentId\" IS NOT NULL AND \"RefundIssuedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_reservations_refund_not_issued",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "NextRefundAttemptAt",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "RefundAttempts",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "CancellationCompletedAt",
                table: "events");

            migrationBuilder.CreateIndex(
                name: "IX_reservations_refund_not_issued",
                table: "reservations",
                column: "RefundedAt",
                filter: "\"Status\" = 'Refunded' AND \"RefundIssuedAt\" IS NULL");
        }
    }
}
