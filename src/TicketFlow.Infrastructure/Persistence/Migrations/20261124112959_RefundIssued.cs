using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TicketFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RefundIssued : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RefundIssuedAt",
                table: "reservations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_reservations_refund_not_issued",
                table: "reservations",
                column: "RefundedAt",
                filter: "\"Status\" = 'Refunded' AND \"RefundIssuedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_reservations_refund_not_issued",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "RefundIssuedAt",
                table: "reservations");
        }
    }
}
