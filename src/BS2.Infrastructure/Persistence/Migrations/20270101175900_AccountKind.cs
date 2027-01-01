using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BS2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "banksync",
                table: "accounts",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Cash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "kind",
                schema: "banksync",
                table: "accounts");
        }
    }
}
