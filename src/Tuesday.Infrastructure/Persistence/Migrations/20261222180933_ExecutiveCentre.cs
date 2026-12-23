using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tuesday.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExecutiveCentre : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CampaignId",
                table: "Deal",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DirectCost",
                table: "Deal",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PartnerId",
                table: "Deal",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExecutiveBrief",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Days = table.Column<int>(type: "integer", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Figures = table.Column<string>(type: "text", nullable: false),
                    Scheduled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutiveBrief", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExecutiveLayout",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Days = table.Column<int>(type: "integer", nullable: false),
                    Target = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    Widgets = table.Column<string>(type: "text", nullable: false),
                    DailyTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    NextDue = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutiveLayout", x => new { x.TenantId, x.OwnerId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_Deal_CampaignId",
                table: "Deal",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_Deal_PartnerId",
                table: "Deal",
                column: "PartnerId");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutiveBrief_TenantId_OwnerId_Days_Created",
                table: "ExecutiveBrief",
                columns: new[] { "TenantId", "OwnerId", "Days", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutiveLayout_NextDue",
                table: "ExecutiveLayout",
                column: "NextDue");

            migrationBuilder.AddForeignKey(
                name: "FK_Deal_Campaign_CampaignId",
                table: "Deal",
                column: "CampaignId",
                principalTable: "Campaign",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Deal_PartnerCompany_PartnerId",
                table: "Deal",
                column: "PartnerId",
                principalTable: "PartnerCompany",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Deal_Campaign_CampaignId",
                table: "Deal");

            migrationBuilder.DropForeignKey(
                name: "FK_Deal_PartnerCompany_PartnerId",
                table: "Deal");

            migrationBuilder.DropTable(
                name: "ExecutiveBrief");

            migrationBuilder.DropTable(
                name: "ExecutiveLayout");

            migrationBuilder.DropIndex(
                name: "IX_Deal_CampaignId",
                table: "Deal");

            migrationBuilder.DropIndex(
                name: "IX_Deal_PartnerId",
                table: "Deal");

            migrationBuilder.DropColumn(
                name: "CampaignId",
                table: "Deal");

            migrationBuilder.DropColumn(
                name: "DirectCost",
                table: "Deal");

            migrationBuilder.DropColumn(
                name: "PartnerId",
                table: "Deal");
        }
    }
}
