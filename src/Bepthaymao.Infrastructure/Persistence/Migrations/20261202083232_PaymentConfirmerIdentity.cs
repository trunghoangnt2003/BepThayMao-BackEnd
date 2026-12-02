using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bepthaymao.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PaymentConfirmerIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "confirmed_by_role",
                table: "payments",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "confirmed_telegram_username",
                table: "payments",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "confirmed_via",
                table: "payments",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            // Bản ghi xác nhận tay cũ: nút Telegram luôn ghi chú cố định này, route Web thì không.
            migrationBuilder.Sql("""
                UPDATE payments
                SET confirmed_via = CASE WHEN note = 'Xác nhận qua Telegram' THEN 'Telegram' ELSE 'Web' END
                WHERE method = 'MANUAL' AND confirmed_by_user_id IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "confirmed_by_role",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "confirmed_telegram_username",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "confirmed_via",
                table: "payments");
        }
    }
}
