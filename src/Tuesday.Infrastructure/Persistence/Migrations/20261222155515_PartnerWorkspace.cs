using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tuesday.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssetId",
                table: "CreativeReview",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Channel",
                table: "CreativeReview",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Copy",
                table: "CreativeReview",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateOnly>(
                name: "Day",
                table: "CreativeReview",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<Guid>(
                name: "ReviewerId",
                table: "CreativeReview",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "Time",
                table: "CreativeReview",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(0, 0, 0));

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "CreativeReview",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "RequestedBy",
                table: "Creative",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PartnerLogo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mime = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartnerLogo", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PartnerNote",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ShareId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartnerNote", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PartnerCompany",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Accent = table.Column<string>(type: "text", nullable: false),
                    LogoId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartnerCompany", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PartnerCompany_PartnerLogo_LogoId",
                        column: x => x.LogoId,
                        principalTable: "PartnerLogo",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "PartnerCampaign",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PartnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartnerCampaign", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PartnerCampaign_Campaign_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "Campaign",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PartnerCampaign_PartnerCompany_PartnerId",
                        column: x => x.PartnerId,
                        principalTable: "PartnerCompany",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PartnerFile",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PartnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    UploaderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Mime = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartnerFile", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PartnerFile_PartnerCompany_PartnerId",
                        column: x => x.PartnerId,
                        principalTable: "PartnerCompany",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PartnerMember",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PartnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartnerMember", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PartnerMember_PartnerCompany_PartnerId",
                        column: x => x.PartnerId,
                        principalTable: "PartnerCompany",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PartnerCampaign_CampaignId",
                table: "PartnerCampaign",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_PartnerCampaign_PartnerId",
                table: "PartnerCampaign",
                column: "PartnerId");

            migrationBuilder.CreateIndex(
                name: "IX_PartnerCampaign_TenantId_PartnerId_CampaignId",
                table: "PartnerCampaign",
                columns: new[] { "TenantId", "PartnerId", "CampaignId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PartnerCompany_LogoId",
                table: "PartnerCompany",
                column: "LogoId");

            migrationBuilder.CreateIndex(
                name: "IX_PartnerCompany_TenantId_Name",
                table: "PartnerCompany",
                columns: new[] { "TenantId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PartnerFile_PartnerId",
                table: "PartnerFile",
                column: "PartnerId");

            migrationBuilder.CreateIndex(
                name: "IX_PartnerFile_TenantId_PartnerId_Created",
                table: "PartnerFile",
                columns: new[] { "TenantId", "PartnerId", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_PartnerMember_PartnerId",
                table: "PartnerMember",
                column: "PartnerId");

            migrationBuilder.CreateIndex(
                name: "IX_PartnerMember_TenantId_PartnerId_UserId",
                table: "PartnerMember",
                columns: new[] { "TenantId", "PartnerId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PartnerNote_TenantId_ShareId_Created",
                table: "PartnerNote",
                columns: new[] { "TenantId", "ShareId", "Created" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PartnerCampaign");

            migrationBuilder.DropTable(
                name: "PartnerFile");

            migrationBuilder.DropTable(
                name: "PartnerMember");

            migrationBuilder.DropTable(
                name: "PartnerNote");

            migrationBuilder.DropTable(
                name: "PartnerCompany");

            migrationBuilder.DropTable(
                name: "PartnerLogo");

            migrationBuilder.DropColumn(
                name: "AssetId",
                table: "CreativeReview");

            migrationBuilder.DropColumn(
                name: "Channel",
                table: "CreativeReview");

            migrationBuilder.DropColumn(
                name: "Copy",
                table: "CreativeReview");

            migrationBuilder.DropColumn(
                name: "Day",
                table: "CreativeReview");

            migrationBuilder.DropColumn(
                name: "ReviewerId",
                table: "CreativeReview");

            migrationBuilder.DropColumn(
                name: "Time",
                table: "CreativeReview");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "CreativeReview");

            migrationBuilder.DropColumn(
                name: "RequestedBy",
                table: "Creative");
        }
    }
}
