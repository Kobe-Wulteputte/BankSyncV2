using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BS2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ManualBalances : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_manual",
                schema: "banksync",
                table: "account_balances",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_manual",
                schema: "banksync",
                table: "account_balances");
        }
    }
}
