using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orchestrator.Hub.Data.Migrations
{
    /// <inheritdoc />
    public partial class AccountLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountLimits",
                columns: table => new
                {
                    Account = table.Column<string>(type: "TEXT", nullable: false),
                    Max = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountLimits", x => x.Account);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountLimits");
        }
    }
}
