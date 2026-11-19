using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TicketFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TicketCheckIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CheckedInAt",
                table: "tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CheckedInBy",
                table: "tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "tickets",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateIndex(
                name: "IX_tickets_CheckedInBy",
                table: "tickets",
                column: "CheckedInBy");

            migrationBuilder.CreateIndex(
                name: "IX_tickets_EventId",
                table: "tickets",
                column: "EventId");

            migrationBuilder.AddForeignKey(
                name: "FK_tickets_users_CheckedInBy",
                table: "tickets",
                column: "CheckedInBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_tickets_users_CheckedInBy",
                table: "tickets");

            migrationBuilder.DropIndex(
                name: "IX_tickets_CheckedInBy",
                table: "tickets");

            migrationBuilder.DropIndex(
                name: "IX_tickets_EventId",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "CheckedInAt",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "CheckedInBy",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "tickets");
        }
    }
}
