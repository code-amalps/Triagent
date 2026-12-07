using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TokenGate.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBudgetsAndAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Alerts",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 26, nullable: false),
                    TenantId = table.Column<string>(type: "TEXT", maxLength: 26, nullable: false),
                    BudgetId = table.Column<string>(type: "TEXT", maxLength: 26, nullable: true),
                    Type = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    ThresholdPercent = table.Column<int>(type: "INTEGER", nullable: false),
                    Period = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Delivered = table.Column<bool>(type: "INTEGER", nullable: false),
                    DeliveryError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Alerts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Budgets",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 26, nullable: false),
                    TenantId = table.Column<string>(type: "TEXT", maxLength: 26, nullable: false),
                    TeamId = table.Column<string>(type: "TEXT", maxLength: 26, nullable: true),
                    App = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    MonthlyUsd = table.Column<long>(type: "INTEGER", nullable: false),
                    SoftPercent = table.Column<int>(type: "INTEGER", nullable: false),
                    HardLimit = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Budgets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_BudgetId_Period_ThresholdPercent",
                table: "Alerts",
                columns: new[] { "BudgetId", "Period", "ThresholdPercent" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_TenantId_CreatedAt",
                table: "Alerts",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Budgets_TenantId_TeamId_App",
                table: "Budgets",
                columns: new[] { "TenantId", "TeamId", "App" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Alerts");

            migrationBuilder.DropTable(
                name: "Budgets");
        }
    }
}
