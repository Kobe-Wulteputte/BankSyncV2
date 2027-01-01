using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BS2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountCurrencyXxxToEur : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // PayPal accounts were stored with ISO 4217 XXX ("no currency"); the provider now maps that to EUR.
            migrationBuilder.Sql("UPDATE banksync.accounts SET currency = 'EUR' WHERE currency = 'XXX';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
