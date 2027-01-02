using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GestionQ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSupportIncidents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SupportIncidents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Type = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Module = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ClientName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    HardwareId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    BranchName = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    UserName = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    RouteUrl = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    AppVersion = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    UserMessage = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RawError = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ScreenshotPath = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: true),
                    AiAnalyzed = table.Column<bool>(type: "bit", nullable: false),
                    AiModelUsed = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    AiSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    AiProbableCause = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: true),
                    AiSuggestedAction = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: true),
                    FingerprintHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    OccurrenceCount = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastOccurredAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NotifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NotificationChannel = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    NotificationStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    NotificationError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ResolutionNotes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportIncidents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupportIncidents_CreatedAt",
                table: "SupportIncidents",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SupportIncidents_FingerprintHash",
                table: "SupportIncidents",
                column: "FingerprintHash");

            migrationBuilder.CreateIndex(
                name: "IX_SupportIncidents_Status",
                table: "SupportIncidents",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupportIncidents");
        }
    }
}
