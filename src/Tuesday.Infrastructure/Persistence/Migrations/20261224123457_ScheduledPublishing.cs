using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tuesday.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScheduledPublishing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ScheduleRevision",
                table: "Delivery",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduleTokenId",
                table: "Delivery",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ScheduledAt",
                table: "Delivery",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Delivery_State_ScheduledAt",
                table: "Delivery",
                columns: new[] { "State", "ScheduledAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Delivery_State_ScheduledAt",
                table: "Delivery");

            migrationBuilder.DropColumn(
                name: "ScheduleRevision",
                table: "Delivery");

            migrationBuilder.DropColumn(
                name: "ScheduleTokenId",
                table: "Delivery");

            migrationBuilder.DropColumn(
                name: "ScheduledAt",
                table: "Delivery");
        }
    }
}
