using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tuesday.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutonomousExperts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Outcome",
                table: "ExpertTurn",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ParentId",
                table: "ExpertTurn",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PlanId",
                table: "ExpertTurn",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PlanRevision",
                table: "ExpertTurn",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Trigger",
                table: "ExpertTurn",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AgentPlan",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Expert = table.Column<string>(type: "text", nullable: false),
                    Mission = table.Column<string>(type: "text", nullable: false),
                    Knowledge = table.Column<string>(type: "text", nullable: false),
                    Frequency = table.Column<int>(type: "integer", nullable: false),
                    Day = table.Column<int>(type: "integer", nullable: false),
                    Time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Campaigns = table.Column<bool>(type: "boolean", nullable: false),
                    Pipeline = table.Column<bool>(type: "boolean", nullable: false),
                    Copy = table.Column<bool>(type: "boolean", nullable: false),
                    Handoff = table.Column<string>(type: "text", nullable: false),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    NextDue = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentPlan", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExpertTurn_TenantId_OwnerId_PlanId_State",
                table: "ExpertTurn",
                columns: new[] { "TenantId", "OwnerId", "PlanId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentPlan_TenantId_NextDue",
                table: "AgentPlan",
                columns: new[] { "TenantId", "NextDue" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentPlan_TenantId_OwnerId_Expert",
                table: "AgentPlan",
                columns: new[] { "TenantId", "OwnerId", "Expert" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AgentPlan");

            migrationBuilder.DropIndex(
                name: "IX_ExpertTurn_TenantId_OwnerId_PlanId_State",
                table: "ExpertTurn");

            migrationBuilder.DropColumn(
                name: "Outcome",
                table: "ExpertTurn");

            migrationBuilder.DropColumn(
                name: "ParentId",
                table: "ExpertTurn");

            migrationBuilder.DropColumn(
                name: "PlanId",
                table: "ExpertTurn");

            migrationBuilder.DropColumn(
                name: "PlanRevision",
                table: "ExpertTurn");

            migrationBuilder.DropColumn(
                name: "Trigger",
                table: "ExpertTurn");
        }
    }
}
